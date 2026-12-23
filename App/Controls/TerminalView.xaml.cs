namespace Accel.App.Controls;

using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Accel.App.Services;
using Microsoft.Web.WebView2.Core;

/// <summary>
/// P2-T5: WebView2-hosted xterm.js terminal shell. P2-T5b (this class's <see cref="AttachPtyAsync"/>)
/// wires the rendered xterm.js instance up to a live <c>PtySession</c> over the <c>/pty/{tabId}</c>
/// WebSocket route — see <c>wwwroot/xterm/terminal.js</c> for the actual attach/onData/resize glue
/// and <c>Server/PtyRoutes.cs</c> for the binary-vs-text framing convention it matches.
///
/// <para><b>Vendoring / serving choice:</b> xterm.js + its addons (Fit, WebGL) are vendored on disk under
/// <c>App/Controls/wwwroot/xterm/</c> (Content-copied to the build/publish output — see
/// <c>Accel.csproj</c>'s explicit <c>ItemGroup</c>; exact versions/licenses recorded in that
/// folder's <c>THIRD_PARTY_NOTICES.txt</c>) rather than compiled in as true assembly
/// <c>EmbeddedResource</c> bytes extracted to a temp file at runtime. The on-disk choice was
/// picked as simpler and just as robust: no temp-file extraction/cleanup lifecycle to get wrong,
/// and these files already sit next to <c>Accel.exe</c> in both build and publish output
/// (<c>PublishSingleFile</c> only folds managed assemblies into the single-file payload — this
/// project does not set <c>IncludeAllContentForSelfExtract</c>, so <c>Content</c> items, these
/// included, remain ordinary loose files beside the exe). They're served to the WebView2
/// instance via <see cref="CoreWebView2.SetVirtualHostNameToFolderMapping"/>, mapping the virtual
/// host <see cref="VirtualHostName"/> onto that on-disk folder, then navigating to
/// <c>https://accel-terminal/index.html</c> — no CDN, no npm-at-build dependency, works fully
/// offline.</para>
///
/// <para><b>User-data folder:</b> WebView2's own default user-data-folder resolution is keyed off
/// the hosting exe's path/name, which collides across unrelated apps embedding WebView2 from the
/// same directory (and across separate dev/publish copies of this same exe). Accel's other
/// per-user state already lives under <c>%USERPROFILE%\.claude\</c> (see
/// <see cref="Accel.Cli.AccelPaths.DefaultSettingsPath"/>, <c>accel-state.json</c>,
/// <c>accel-folders.json</c>) — <see cref="WebView2UserDataFolder"/> reuses that convention with
/// its own subfolder, <c>accel-webview2\</c>, instead of a third location.</para>
/// </summary>
public partial class TerminalView : UserControl, IDisposable
{
    /// <summary>The virtual host name the vendored xterm.js assets are served under.</summary>
    public const string VirtualHostName = "accel-terminal";

    /// <summary>How long <see cref="AttachPtyAsync"/>/<see cref="DetachPtyAsync"/> wait for their
    /// <c>ExecuteScriptAsync</c> call before giving up - see <see cref="WebView2ProcessRecovery"/>.
    /// </summary>
    private static readonly TimeSpan ScriptTimeout = TimeSpan.FromSeconds(10);

    private TaskCompletionSource initializationTcs =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool _browserUsed;
    private string? _attachedTabId;
    private int _attachedWebSocketPort;

    /// <summary>
    /// Where the user's chosen terminal font size lives between launches (<c>accel-ui.json</c>). Read
    /// once per (re-)initialization to seed the page, written on every <c>terminal-font</c> message
    /// the page posts back - see <see cref="TerminalFontSizeStore"/> for why the host owns this and not
    /// the page's own <c>localStorage</c>.
    /// </summary>
    private readonly TerminalFontSizeStore _fontSizeStore = new(TerminalFontSizeStore.DefaultPath());

    public TerminalView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    /// <summary>
    /// Completes once <c>CoreWebView2</c> is initialized and the vendored xterm.js page has been
    /// navigated to (or faults if initialization failed) — awaited by <see cref="AttachPtyAsync"/>
    /// before it pushes the tabId/port into the page, and by `terminal-e2e-smoke-test` (see
    /// <c>Program.cs</c>) so it can then query <c>document.title</c> via
    /// <c>CoreWebView2.ExecuteScriptAsync</c> for proof the page actually loaded and xterm.js
    /// initialized without a JS error, rather than assuming success once WPF measured a non-zero
    /// control size.
    /// </summary>
    public Task Initialization => initializationTcs.Task;

    /// <summary>Raised (on the UI thread) when the user pressed Ctrl+Tab (<c>true</c>) or Ctrl+Shift+Tab
    /// (<c>false</c>) while the terminal page had keyboard focus - the page reports it because WPF never sees keys
    /// delivered to a WebView2. The window turns it into a tab switch.</summary>
    public event Action<bool>? TabCycleRequested;

    /// <summary>Ctrl+Shift+A typed in the terminal page.</summary>
    public event Action? AttentionCycleRequested;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await CompleteInitializationAsync(initializationTcs);
    }

    /// <summary>Runs <see cref="InitializeAsync"/> and completes <paramref name="tcs"/> with its
    /// outcome - factored out of <see cref="OnLoaded"/> so <see cref="OnProcessFailed"/> can rerun
    /// the same sequence against a fresh <see cref="TaskCompletionSource"/> after a dead
    /// browser/render/GPU process, without duplicating the try/catch.</summary>
    private async Task CompleteInitializationAsync(TaskCompletionSource tcs)
    {
        try
        {
            await InitializeAsync();
            tcs.TrySetResult();
        }
        catch (Exception ex)
        {
            tcs.TrySetException(ex);
        }
    }

    /// <summary>
    /// <c>CoreWebView2.ProcessFailed</c> handler: a resume from sleep can
    /// kill WebView2's out-of-process browser/render process outright, with nothing else in
    /// Accel ever detecting it - <see cref="initializationTcs"/> was a one-shot
    /// <see cref="TaskCompletionSource"/> that, without this, stayed completed forever, so every
    /// later <see cref="AttachPtyAsync"/>/<see cref="DetachPtyAsync"/> call would sail past
    /// <c>await Initialization</c> and call <c>ExecuteScriptAsync</c> against a defunct
    /// <c>CoreWebView2</c>. For a failure kind that actually requires it
    /// (<see cref="WebView2ProcessRecovery.RequiresReinitialization"/>), replace
    /// <see cref="initializationTcs"/> with a fresh one and rerun <see cref="InitializeAsync"/>
    /// from scratch (new control, new environment, new navigation); if a session was attached at the time,
    /// re-attach it once the page is back, since the fresh navigation lost xterm.js's in-page
    /// state along with the process.
    /// </summary>
    private async void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        UiPerf.Log($"terminal browser: {e.ProcessFailedKind} ({e.Reason})");
        if (!WebView2ProcessRecovery.RequiresReinitialization(e.ProcessFailedKind))
        {
            return;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        initializationTcs = tcs;

        // Out of the event first: the control raising it is about to be disposed.
        await System.Windows.Threading.Dispatcher.Yield();
        await CompleteInitializationAsync(tcs);

        if (tcs.Task.IsCompletedSuccessfully && _attachedTabId is { } tabId)
        {
            try
            {
                await WebView2ProcessRecovery.WithTimeout(
                    Browser.CoreWebView2.ExecuteScriptAsync(BuildAttachScript(tabId, _attachedWebSocketPort)),
                    ScriptTimeout,
                    "PTY re-attach after WebView2 process recovery");
            }
            catch
            {
                // Best-effort - the pty session itself is unaffected by the renderer dying; a
                // manual tab switch (which calls AttachPtyAsync again) will retry.
            }
        }
    }

    private async Task InitializeAsync()
    {
        if (_browserUsed)
        {
            Browser = WebView2ProcessRecovery.ReplaceControl(Browser);
        }

        _browserUsed = true;

        var userDataFolder = WebView2UserDataFolder();
        Directory.CreateDirectory(userDataFolder);

        // WebView2's own default fill (opaque white) is what the compositor paints into any area
        // of the control its surface hasn't caught up to yet - normally invisible, but during a
        // live window/panel resize (dragging the window border, or panel D's own splitters) the
        // WPF control's bounds update a frame or more ahead of the browser process's own resized
        // paint, so that gap - briefly - shows this default instead of whatever was already
        // rendered. Against xterm's near-black theme (#000000, matching index.html's body and
        // this control's own Grid background above) that reads as a jarring white flash exactly
        // while resizing, i.e. "the terminal doesn't resize well" - not a rendering bug in the
        // page itself, just the wrong fallback color for the gap. Must be set before
        // EnsureCoreWebView2Async - DefaultBackgroundColor only takes effect at controller
        // creation, not on an already-initialized one.
        Browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xFF, 0x00, 0x00, 0x00);

        // Disables Chromium's overlay scrollbars (the auto-hiding, native-drawn Fluent style
        // Windows 11 ships by default) for this WebView2 instance only. Confirmed empirically
        // (screenshots of a live terminal with far more scrollback than fits the viewport): with
        // overlay scrollbars on, index.html's `.xterm-viewport::-webkit-scrollbar*` rules are
        // silently ignored by Chromium - not just unstyled, genuinely never painted, even while
        // actively scrolling - because an overlay-mode scrollbar is a native compositor overlay,
        // not part of the page's own paint/CSS box model the way a classic scrollbar is. Classic
        // scrollbars (this flag's effect) are the one scrollbar mode `::-webkit-scrollbar-*`
        // pseudo-elements actually apply to, which is what index.html was already written
        // assuming. See MicrosoftEdge/WebView2Feedback#2796 for the flag names.
        var environmentOptions = new CoreWebView2EnvironmentOptions
        {
            AdditionalBrowserArguments =
                "--disable-features=OverlayScrollbar,OverlayScrollbarWinStyle,OverlayScrollbarWinStyleAnimation",
        };
        var environment = await CoreWebView2Environment.CreateAsync(
            userDataFolder: userDataFolder,
            options: environmentOptions);
        await Browser.EnsureCoreWebView2Async(environment);

        // Re-subscribed on every (re-)initialization, which has a new control - see OnProcessFailed.
        Browser.CoreWebView2.ProcessFailed += OnProcessFailed;

        // Chromium's built-in page zoom (Ctrl+= / Ctrl+- / Ctrl+0 / Ctrl+wheel, on by default in
        // WebView2) must be off: those exact gestures are terminal.js's font-size shortcuts, and page
        // zoom scales the whole page by a fractional factor - which multiplies xterm's cell metrics by
        // that factor too and undoes snapCellWidthToIntegerPixels()' whole-pixel cells (the smearing /
        // column-misalignment the snap exists to prevent). Changing xterm's own integer fontSize
        // instead, then re-snapping, is the only zoom that keeps the cells integral.
        Browser.CoreWebView2.Settings.IsZoomControlEnabled = false;

        // Paste (Ctrl+V, terminal.js's handlePaste) reads the clipboard via
        // navigator.clipboard.readText(), which Chromium/WebView2 gates behind an explicit
        // permission grant (CoreWebView2PermissionKind.ClipboardRead) - unlike writeText() (used
        // for copy), which is allowed for a user-gesture-triggered call with no prompt. Without
        // this handler, WebView2's default is to silently deny the request, so readText() rejects
        // and paste does nothing with no visible error. Auto-allow unconditionally: this is
        // Accel's own vendored page (accel-terminal), never third-party/remote content, so there
        // is no cross-origin clipboard-snooping risk to gate behind a user prompt.
        Browser.CoreWebView2.PermissionRequested += (_, e) =>
        {
            if (e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead)
            {
                e.State = CoreWebView2PermissionState.Allow;
            }
        };

        // TERMINAL_RENDERER_AUDIT.md Step 1: terminal.js's logTerminalEvent posts renderer-state
        // messages (WebGL active/failed/context-lost, cell metrics on attach) over this bridge so
        // they land in Accel's own console output instead of only being visible in a live DevTools
        // session - turning "sometimes, not systematic" ghosting reports into a yes/no field
        // signal (a "dom" renderer report at/near the time an artifact was seen).
        Browser.CoreWebView2.WebMessageReceived += (_, e) =>
        {
            try
            {
                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                var root = message.RootElement;
                if (!root.TryGetProperty("source", out var source))
                {
                    return;
                }

                switch (source.GetString())
                {
                    case "terminal-renderer":
                    {
                        var level = root.TryGetProperty("level", out var levelProp) ? levelProp.GetString() : "log";
                        var text = root.TryGetProperty("message", out var messageProp) ? messageProp.GetString() : null;
                        Console.WriteLine($"[TerminalRenderer:{level}] {text}");
                        break;
                    }

                    // Ctrl+Tab / Ctrl+Shift+Tab inside the page: xterm would send a plain Tab to the child, and WPF
                    // never sees keys that go to a WebView2, so the page swallows the gesture and reports it here.
                    case "terminal-key":
                    {
                        if (root.TryGetProperty("action", out var actionProp))
                        {
                            switch (actionProp.GetString())
                            {
                                case "next-tab":
                                    TabCycleRequested?.Invoke(true);
                                    break;
                                case "previous-tab":
                                    TabCycleRequested?.Invoke(false);
                                    break;
                                case "next-attention":
                                    AttentionCycleRequested?.Invoke();
                                    break;
                            }
                        }

                        break;
                    }

                    // Slow attaches / long page tasks (terminal.js postPerf) go to the same log as the host's own
                    // UI-thread measurements.
                    case "terminal-perf":
                    {
                        if (root.TryGetProperty("message", out var perfProp) && perfProp.GetString() is { } perfText)
                        {
                            UiPerf.Log("page: " + perfText);
                        }

                        break;
                    }

                    // terminal.js's setFontSize reports every applied zoom step here (keyboard, wheel,
                    // or SetFontSizeAsync alike) so it can be restored on the next launch - the page
                    // itself has already re-fitted/re-snapped/resized the child by the time this
                    // arrives, so persistence is the only thing left to do. The value is already
                    // clamped page-side; Save clamps again because the two sides' bounds are mirrored
                    // constants, not shared code.
                    case "terminal-font":
                    {
                        if (root.TryGetProperty("fontSize", out var fontSizeProp) &&
                            fontSizeProp.TryGetInt32(out var fontSize))
                        {
                            _fontSizeStore.Save(fontSize);
                        }

                        break;
                    }
                }
            }
            catch (JsonException)
            {
                // Best-effort - an unrecognized/malformed web message is not actionable here.
            }
        };

        var assetsRoot = XtermAssetsFolder();
        Browser.CoreWebView2.SetVirtualHostNameToFolderMapping(
            VirtualHostName,
            assetsRoot,
            CoreWebView2HostResourceAccessKind.DenyCors);

        // Reported bug: an edit to terminal.js (or index.html/xterm.css) did not take effect after a
        // rebuild and app relaunch. Root cause: WebView2UserDataFolder() is a PERSISTENT profile
        // (deliberately, so the clipboard permission grant above survives restarts) - not a fresh
        // temp folder per run - and SetVirtualHostNameToFolderMapping serves these local files with a
        // real Last-Modified header, which is enough for Chromium's HTTP disk cache to keep serving a
        // stale copy of index.html/terminal.js/xterm.css across app restarts, indefinitely, even after
        // the on-disk file changes. A manual cache-busting query string on one script tag (index.html's
        // own history) only ever fixes that one file for one edit; wiping the disk cache here, once
        // per launch, fixes every file in this mapping for every future edit instead. Scoped to only
        // this profile/user-data-folder's cache (Accel's own vendored page), never a stray path.
        await Browser.CoreWebView2.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);

        // terminal.js reads this to configure xterm's `windowsPty` option instead of the legacy
        // `windowsMode` - see the comment on that option for why the distinction matters and what it
        // fixes. AddScriptToExecuteOnDocumentCreatedAsync (not an ExecuteScriptAsync after
        // navigation) because terminal.js builds the Terminal during its own initial load: anything
        // pushed in afterwards would arrive too late to be part of the constructor's options.
        await Browser.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
            $"window.accelConPtyBuildNumber = {ConPtyBuildNumber().ToString(CultureInfo.InvariantCulture)};");

        // Same mechanism, same reason, for the persisted font size: terminal.js reads
        // window.accelTerminalFontSize in the Terminal constructor's options (see its
        // initialFontSize()), so it has to be in place before the document's own scripts run. Read
        // from disk here rather than cached in a field so a WebView2 process recovery
        // (OnProcessFailed -> InitializeAsync again) seeds the fresh page with the latest saved value.
        await Browser.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
            BuildFontSizeInitScript(_fontSizeStore.Load()));

        await Browser.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
            BuildNativeSelectionInitScript(_fontSizeStore.LoadNativeSelection()));

        // Navigate() only starts the navigation - it returns long before index.html's own
        // <script> has run, let alone set document.title. Wait for NavigationCompleted so
        // Initialization (and thus any caller's verification query of document.title) only
        // completes once the page - and therefore xterm.js/FitAddon - has actually finished
        // loading, instead of racing it.
        var navigationCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            Browser.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
            navigationCompletion.TrySetResult();
        }

        Browser.CoreWebView2.NavigationCompleted += OnNavigationCompleted;
        Browser.CoreWebView2.Navigate($"https://{VirtualHostName}/index.html");
        await navigationCompletion.Task;
    }

    /// <summary>
    /// P2-T5b: attaches the already-rendered xterm.js instance to a live pty over
    /// <c>/pty/{tabId}</c>, by calling <c>window.accelAttachPty(tabId, port)</c> in
    /// <c>terminal.js</c> once <see cref="Initialization"/> has completed (i.e. xterm.js already
    /// exists in the page).
    ///
    /// <para><b>tabId/port-passing mechanism (this task's stopgap).</b> Rather than encoding the
    /// tabId/port in the navigation URL (which would force a fresh <c>Navigate</c>/page reload for
    /// every new session and lose the whole point of having a single hosted xterm.js instance),
    /// the values are pushed into the already-loaded page via
    /// <see cref="CoreWebView2.ExecuteScriptAsync(string)"/> — the same mechanism used to read
    /// <c>document.title</c> back out for verification. The caller
    /// (currently <c>MainWindow.CreateSession_Click</c>, itself explicitly marked as a stopgap
    /// pending Phase 3's real tab/registry) is responsible for actually registering the session
    /// under <paramref name="tabId"/> in the server's <c>PtyRouteRegistry</c> before calling this,
    /// and for the WebSocket port matching whatever <c>EventServer</c>/Kestrel instance owns that
    /// registry.</para>
    ///
    /// <para><b>Why <c>ws://</c> and a real loopback address, not <c>wss://accel-terminal</c>.</b>
    /// <see cref="CoreWebView2.SetVirtualHostNameToFolderMapping"/> only intercepts document/
    /// subresource GET requests for the folder it maps — it does not proxy a WebSocket upgrade to
    /// an arbitrary local TCP listener, and the virtual host name is not a real, resolvable
    /// address. See <c>terminal.js</c>'s <c>accelAttachPty</c> for the client-side connection
    /// logic and rationale in full, and this task's report for what was actually observed running
    /// it end to end (there is no real TLS listener on the loopback PTY port, so <c>ws://</c>, not
    /// <c>wss://</c>, is correct — not merely "likely", per the task's own framing).</para>
    /// </summary>
    /// <param name="tabId">The tabId the session is registered under in the server's
    /// <c>PtyRouteRegistry</c>. Passed through JSON string encoding so it is safe even if it ever
    /// contained characters that would otherwise break out of the generated script (it is expected
    /// to always be a GUID in practice).</param>
    /// <param name="webSocketPort">The port the owning <c>EventServer</c>'s Kestrel instance is
    /// bound to (loopback only — see <c>EventServer</c>'s class doc).</param>
    public async Task AttachPtyAsync(string tabId, int webSocketPort)
    {
        ArgumentException.ThrowIfNullOrEmpty(tabId);
        await Initialization;
        await WebView2ProcessRecovery.WithTimeout(
            Browser.CoreWebView2.ExecuteScriptAsync(BuildAttachScript(tabId, webSocketPort)),
            ScriptTimeout,
            $"PTY attach for tab {tabId}");

        _attachedTabId = tabId;
        _attachedWebSocketPort = webSocketPort;

        // terminal.js's own accelAttachPty already calls term.focus(), but that only moves focus
        // within the page - inert unless the WebView2 control itself holds actual Win32/WPF
        // keyboard focus. Without this, a freshly created session left focus wherever it last was
        // in the host window (e.g. panel A's tree), so the user's first keystrokes went nowhere
        // until they clicked into panel D themselves.
        Browser.Focus();
    }

    /// <summary>
    /// Closes any live pty socket and wipes the xterm.js screen buffer, via
    /// <c>window.accelDetachPty()</c> - used when panel C has no tab left to show (the last open
    /// session's tab just closed), so panel D goes back to a blank black surface instead of
    /// freezing on the closed session's last rendered frame.
    /// </summary>
    public async Task DetachPtyAsync()
    {
        await Initialization;
        await WebView2ProcessRecovery.WithTimeout(
            Browser.CoreWebView2.ExecuteScriptAsync("window.accelDetachPty();"),
            ScriptTimeout,
            "PTY detach");

        _attachedTabId = null;
    }

    /// <summary>
    /// Sets the terminal font size from the host, via <c>window.accelSetTerminalFontSize(px)</c> - the
    /// exact routine terminal.js's Ctrl+= / Ctrl+- / Ctrl+0 / Ctrl+wheel shortcuts run, so it clamps
    /// to [<see cref="TerminalFontSize.Minimum"/>, <see cref="TerminalFontSize.Maximum"/>], re-fits,
    /// re-snaps the cell width, resizes the child pty and posts the value back for persistence, all
    /// page-side. Not used by any shortcut today (those are handled inside the page, where the
    /// keystrokes land); it exists for a host-side caller - a menu item, a future settings UI, a smoke
    /// test - so it never has to reach into the page with an ad-hoc script.
    /// </summary>
    public async Task SetFontSizeAsync(int fontSize)
    {
        await Initialization;
        await WebView2ProcessRecovery.WithTimeout(
            Browser.CoreWebView2.ExecuteScriptAsync(BuildSetFontSizeScript(fontSize)),
            ScriptTimeout,
            "terminal font size change");
    }

    /// <summary>
    /// The <c>window.accelTerminalFontSize = N;</c> document-created script that seeds terminal.js's
    /// initial font size. Clamps so a hand-edited <c>accel-ui.json</c> can never push an absurd value
    /// into the page. Pure, for the same unit-testability reason as <see cref="BuildAttachScript"/>.
    /// </summary>
    internal static string BuildNativeSelectionInitScript(bool enabled) =>
        $"window.accelNativeSelection = {(enabled ? "true" : "false")};";

    internal static string BuildFontSizeInitScript(int fontSize) =>
        $"window.accelTerminalFontSize = {TerminalFontSize.Clamp(fontSize).ToString(CultureInfo.InvariantCulture)};";

    /// <summary>The <c>window.accelSetTerminalFontSize(N);</c> call <see cref="SetFontSizeAsync"/> runs,
    /// clamped host-side too so the two sides can never disagree about what was requested.</summary>
    internal static string BuildSetFontSizeScript(int fontSize) =>
        $"window.accelSetTerminalFontSize({TerminalFontSize.Clamp(fontSize).ToString(CultureInfo.InvariantCulture)});";

    /// <summary>
    /// Builds the <c>window.accelAttachPty(tabId, port)</c> call, JSON-encoding
    /// <paramref name="tabId"/> so it cannot break out of the generated script regardless of its
    /// contents. Pure and side-effect-free — split out from <see cref="AttachPtyAsync"/> purely so
    /// it is unit-testable without a real WebView2 (the JS side itself is not unit-testable in
    /// this stack, per the task's own note — this is the closest C#-side seam to it).
    /// </summary>
    internal static string BuildAttachScript(string tabId, int webSocketPort)
    {
        ArgumentException.ThrowIfNullOrEmpty(tabId);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(webSocketPort, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(webSocketPort, 65535);

        return $"window.accelAttachPty({JsonSerializer.Serialize(tabId)}, {webSocketPort.ToString(System.Globalization.CultureInfo.InvariantCulture)});";
    }

    /// <summary>
    /// This machine's Windows build number, which is also the ConPTY version xterm.js's
    /// <c>windowsPty</c> option wants (there is no separate ConPTY version — the pseudoconsole ships
    /// with conhost, so the OS build <i>is</i> its version, and 21376 is the build xterm compares
    /// against for whether ConPTY can report line wrapping itself).
    /// </summary>
    private static int ConPtyBuildNumber() => Environment.OSVersion.Version.Build;

    /// <summary>
    /// <c>%USERPROFILE%\.claude\accel-webview2\</c> — the WebView2 user-data folder. See the
    /// class doc for why this location (never WebView2's own default resolution).
    /// </summary>
    public static string WebView2UserDataFolder() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".claude",
            "accel-webview2");

    /// <summary>
    /// The vendored xterm.js/FitAddon/index.html folder, Content-copied beside Accel.exe at
    /// <c>wwwroot\xterm\</c> (see <c>Accel.csproj</c>'s explicit <c>ItemGroup</c>), resolved
    /// relative to <see cref="AppContext.BaseDirectory"/> so it resolves identically for a plain
    /// build output and a <c>PublishSingleFile</c> publish — see the class doc's vendoring note.
    /// </summary>
    public static string XtermAssetsFolder() =>
        Path.Combine(AppContext.BaseDirectory, "wwwroot", "xterm");

    /// <summary>
    /// Disposes the underlying <c>WebView2</c> control (which tears down its
    /// <c>CoreWebView2Controller</c> and, in turn, closes its out-of-process browser/renderer/GPU
    /// processes). Found necessary empirically: a WPF <c>Window.Close()</c> alone is not enough
    /// - a dev-time repro process exited cleanly (exit code 0) while its
    /// <c>msedgewebview2.exe</c> child processes were still observed alive several seconds later
    /// (via <c>Get-Process msedgewebview2</c> filtered by <c>StartTime</c>) until this Dispose was
    /// added and wired into the window's Closed handler (see <c>Program.cs</c>'s
    /// <c>RunCombinedAsync</c>, the real startup path).
    /// </summary>
    public void Dispose()
    {
        Browser.Dispose();
    }
}
