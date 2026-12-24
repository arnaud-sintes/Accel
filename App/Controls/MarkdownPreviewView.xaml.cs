namespace Accel.App.Controls;

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Accel.App.Services;
using Microsoft.Web.WebView2.Core;

/// <summary>
/// WebView2-hosted, read-only rendered-HTML preview for the FILE/GIT panel markdown toggle (see
/// <c>TabViewModel.IsMarkdown</c>/<c>IsPreviewMode</c> and
/// <c>MainWindow.ShowMarkdownPreviewAsync</c>, its only caller). Deliberately much smaller than
/// <see cref="TerminalView"/>: no PTY to attach, no JS to vendor - <see cref="RenderAsync"/> wraps the
/// already-rendered markdown body HTML (produced by Markdig) in a small inline-styled shell and pushes it
/// straight in via <c>NavigateToString</c>. Images with relative paths are read through a virtual host
/// mapped to the document's project (or own) folder. Scripts are off: a README may carry raw HTML.
///
/// <para><b>Own user-data folder.</b> Kept separate from <see cref="TerminalView.WebView2UserDataFolder"/>
/// so this control's <c>CoreWebView2Environment</c> never contends with the terminal's - both are
/// long-lived, panel-D-singleton controls (this one behind <c>MarkdownPreviewHost</c>, reused
/// across every markdown tab exactly like <c>TerminalView</c> is reused across every session tab),
/// so each gets its own profile rather than racing to create/open the same one.</para>
/// </summary>
public partial class MarkdownPreviewView : UserControl, IDisposable
{
    private const string HostPrefix = "accel-doc-";

    private Task? _initialization;
    private bool _browserUsed;

    // One host name per folder, so two projects' "images/logo.png" never share a cache entry.
    private readonly Dictionary<string, string> _mappedHosts = new(StringComparer.OrdinalIgnoreCase);
    private string? _baseUrl;

    public MarkdownPreviewView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Completes once <c>CoreWebView2</c> is initialized, starting that initialization on first
    /// access - awaited by <see cref="RenderAsync"/> before it navigates. The
    /// check below makes this idempotent: only the first access calls <see cref="InitializeAsync"/>,
    /// and then only the first one after a process died or an initialization failed.
    ///
    /// <para><b>Caller must make this control visible/laid-out before awaiting this for the first
    /// time.</b> Unlike <see cref="TerminalView"/> (whose host starts <c>Visibility="Visible"</c> -
    /// it IS the initially-shown pane), <see cref="MarkdownPreviewHost"/> starts
    /// <c>Visibility="Collapsed"</c>. Confirmed empirically (via <c>markdown-preview-smoke-test</c>
    /// while building this feature): <c>WebView2.EnsureCoreWebView2Async</c> hangs forever - never
    /// throwing, never completing - if called while this control is still part of a
    /// <c>Collapsed</c>/zero-size subtree; it needs an actual laid-out HWND to parent the browser
    /// process's controller against. <c>MainWindow.ShowMarkdownPreviewAsync</c> (the only caller)
    /// calls <c>ShowMarkdownPreviewPane()</c> <b>before</b> this - the pane was going to be shown
    /// regardless, so there is no extra flicker, just the same "blank pane until content loads" gap
    /// <see cref="TerminalView"/>'s own <c>DefaultBackgroundColor</c> fix already accepts.</para>
    /// </summary>
    public Task Initialization =>
        _initialization is null or { IsFaulted: true } ? _initialization = InitializeAsync() : _initialization;

    private async Task InitializeAsync()
    {
        if (_browserUsed)
        {
            Browser = WebView2ProcessRecovery.ReplaceControl(Browser);
        }

        _browserUsed = true;

        var userDataFolder = WebView2UserDataFolder();
        Directory.CreateDirectory(userDataFolder);

        // Same white-flash fix as TerminalView.InitializeAsync - must be set before
        // EnsureCoreWebView2Async, and must match this control's own HTML shell's body background
        // (BuildHtmlDocument below) rather than the terminal's.
        Browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xFF, 0x00, 0x00, 0x00);

        var environment = await CoreWebView2Environment.CreateAsync(
            userDataFolder: userDataFolder, options: new CoreWebView2EnvironmentOptions(WebScrollbars.BrowserArguments));
        await Browser.EnsureCoreWebView2Async(environment);

        // A rendered document needs no script, and must not run one now that it can reach local files.
        // ExecuteScriptAsync from this class still works.
        Browser.CoreWebView2.Settings.IsScriptEnabled = false;

        // Re-subscribed on every (re-)initialization - see OnProcessFailed.
        Browser.CoreWebView2.ProcessFailed += OnProcessFailed;
        Browser.CoreWebView2.NavigationStarting += OnNavigationStarting;
        _mappedHosts.Clear();
    }

    /// <summary>
    /// <c>CoreWebView2.ProcessFailed</c> handler - same reasoning as
    /// <see cref="TerminalView.OnProcessFailed"/>: without this, <see cref="_initialization"/> would stay
    /// completed forever after the browser or render process died, so the next <see cref="RenderAsync"/> call
    /// would navigate a defunct <c>CoreWebView2</c>. Unlike <see cref="TerminalView"/> there is no live
    /// session state to re-attach - dropping <see cref="_initialization"/> is enough; the next
    /// <see cref="RenderAsync"/> call's <see cref="Initialization"/> access re-runs
    /// <see cref="InitializeAsync"/> on a new control and navigates it to whatever markdown it's given at
    /// that point.
    /// </summary>
    private void OnProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        UiPerf.Log($"markdown preview browser: {e.ProcessFailedKind} ({e.Reason})");
        if (WebView2ProcessRecovery.RequiresReinitialization(e.ProcessFailedKind))
        {
            _initialization = null;
        }
    }

    // Markdig's default pipeline is CommonMark only: no pipe tables (they render as literal "| a | b |"
    // paragraphs), no task lists, strikethrough, footnotes or autolinks. The advanced set is what
    // GitHub-flavoured README/doc files are written against.
    private static readonly Markdig.MarkdownPipeline Pipeline =
        Markdig.MarkdownExtensions.UseAdvancedExtensions(
            // GitHub's heading ids, so a document's own "#section" links land. Must come first to win.
            Markdig.MarkdownExtensions.UseAutoIdentifiers(
                new Markdig.MarkdownPipelineBuilder(),
                Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions.GitHub)).Build();

    /// <summary>Renders markdown source to the body HTML <see cref="RenderAsync"/> expects.</summary>
    public static string RenderMarkdown(string markdown) => Markdig.Markdown.ToHtml(markdown, Pipeline);

    /// <summary>
    /// Wraps <paramref name="bodyHtml"/> (Markdig's own rendered output - already valid HTML, never
    /// escaped further here) in a small inline-styled document matching <c>Theme.xaml</c>'s dark
    /// palette, and navigates the preview to it. Awaits <see cref="Initialization"/> first, same
    /// posture as <see cref="TerminalView.AttachPtyAsync"/>.
    /// </summary>
    public async Task RenderAsync(string bodyHtml, string? documentPath = null, string? projectPath = null)
    {
        ArgumentNullException.ThrowIfNull(bodyHtml);
        await Initialization;
        _baseUrl = MapDocumentFolder(documentPath, projectPath);
        Browser.CoreWebView2.NavigateToString(BuildHtmlDocument(bodyHtml, _baseUrl));
    }

    /// <summary>Blanks the page, so the previous document is never shown under another one's tab while this
    /// one loads, or if it fails to. Nothing to do before the browser exists.</summary>
    public void Clear()
    {
        if (_initialization is { IsCompletedSuccessfully: true })
        {
            Browser.CoreWebView2.NavigateToString(BuildHtmlDocument(string.Empty));
        }
    }

    /// <summary>
    /// Maps the folder the document may load images from - its project when it is inside one, so that
    /// <c>../images/x.png</c> works, else its own folder - and returns the URL relative paths resolve against.
    /// </summary>
    private string? MapDocumentFolder(string? documentPath, string? projectPath)
    {
        var folder = Path.GetDirectoryName(documentPath);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        var (root, relative) = SplitForHost(folder, projectPath);
        if (!_mappedHosts.TryGetValue(root, out var host))
        {
            host = HostPrefix + (_mappedHosts.Count + 1);
            // DenyCors: images load, but nothing can read a file's content from the page.
            Browser.CoreWebView2.SetVirtualHostNameToFolderMapping(host, root, CoreWebView2HostResourceAccessKind.DenyCors);
            _mappedHosts[root] = host;
        }

        return $"https://{host}/{relative}";
    }

    /// <summary>The folder to map and the document folder's URL path below it (empty, or ending in "/").</summary>
    internal static (string Root, string Relative) SplitForHost(string folder, string? projectPath)
    {
        if (!string.IsNullOrEmpty(projectPath) && Directory.Exists(projectPath))
        {
            var relative = Path.GetRelativePath(projectPath, folder);
            if (relative == ".")
            {
                return (projectPath, string.Empty);
            }

            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar))
            {
                var segments = relative.Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString);
                return (projectPath, string.Join('/', segments) + "/");
            }
        }

        return (folder, string.Empty);
    }

    /// <summary>With a base URL, "#section" and relative links point at the virtual host: scroll for the first,
    /// stay on the page for the others (there is nothing to render them with).</summary>
    private async void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || !uri.Host.StartsWith(HostPrefix, StringComparison.Ordinal))
        {
            return;
        }

        e.Cancel = true;
        if (uri.Fragment.Length > 1 && _baseUrl is not null && uri.GetLeftPart(UriPartial.Path) == new Uri(_baseUrl).GetLeftPart(UriPartial.Path))
        {
            var id = System.Text.Json.JsonSerializer.Serialize(Uri.UnescapeDataString(uri.Fragment[1..]));
            await Browser.CoreWebView2.ExecuteScriptAsync($"document.getElementById({id})?.scrollIntoView()");
        }
    }

    /// <summary>
    /// The inline-styled HTML shell - colours copied from <c>Theme.xaml</c>'s own dark palette
    /// (<c>BackgroundBaseColor</c>, <c>TextPrimaryColor</c>, <c>TealColor</c> for links,
    /// <c>SurfaceElevatedColor</c> for code blocks, <c>StrokeColor</c> for borders/rules) so a
    /// rendered preview reads as part of the same app rather than a plain browser page. Kept as one
    /// literal string (not a separate vendored asset) since there is nothing here worth vendoring -
    /// nowhere near the size/complexity of xterm.js.
    /// </summary>
    internal static string BuildHtmlDocument(string bodyHtml, string? baseUrl = null)
    {
        // A plain (non-interpolated) raw string literal: the CSS below is dense with brace pairs,
        // which a $"""...""" interpolated raw string would force escaping to disambiguate from
        // interpolation syntax. A placeholder token substituted via Replace instead is simpler than
        // fighting that escaping.
        const string shell = """
            <!DOCTYPE html>
            <html>
            <head>
            <meta charset="utf-8" />
            __ACCEL_BASE__
            <style>
                body {
                    background: #000000;
                    color: #EFF2F8;
                    font-family: "Segoe UI Variable Text", "Segoe UI", sans-serif;
                    font-size: 14px;
                    line-height: 1.6;
                    padding: 16px 24px;
                    margin: 0;
                }
                h1, h2, h3, h4, h5, h6 { color: #EFF2F8; border-bottom: 1px solid #25304A; padding-bottom: 4px; }
                a { color: #7FC4F0; }
                code { background: #151D2F; padding: 2px 5px; border-radius: 4px; font-family: Consolas, monospace; }
                pre { background: #151D2F; padding: 12px; border-radius: 6px; overflow-x: auto; }
                pre code { background: none; padding: 0; }
                blockquote { border-left: 3px solid #25304A; margin-left: 0; padding-left: 12px; color: #BCC6DA; }
                table { border-collapse: collapse; display: block; max-width: 100%; overflow-x: auto; margin: 12px 0; }
                th, td { border: 1px solid #3A4767; padding: 6px 10px; vertical-align: top; }
                th { background: #151D2F; font-weight: 600; text-align: left; }
                tbody tr:nth-child(even) { background: #0B101B; }
                input[type="checkbox"] { margin-right: 6px; }
                del { color: #BCC6DA; }
                hr { border: none; border-top: 1px solid #25304A; }
                img { max-width: 100%; }
                __ACCEL_SCROLLBARS__
            </style>
            </head>
            <body>
            __ACCEL_MARKDOWN_BODY__
            </body>
            </html>
            """;

        // The base first: the body is the document's own text and may contain the other placeholder.
        return shell
            .Replace("__ACCEL_SCROLLBARS__", WebScrollbars.Css).Replace("__ACCEL_BASE__", baseUrl is null ? string.Empty : $"<base href=\"{System.Net.WebUtility.HtmlEncode(baseUrl)}\" />")
            .Replace("__ACCEL_MARKDOWN_BODY__", bodyHtml);
    }

    /// <summary><c>%USERPROFILE%\.claude\accel-webview2-preview\</c> - see the class doc for why this
    /// is a separate folder from <see cref="TerminalView.WebView2UserDataFolder"/>.</summary>
    public static string WebView2UserDataFolder() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".claude",
            "accel-webview2-preview");

    /// <summary>Same reasoning/necessity as <see cref="TerminalView.Dispose"/> - a WPF window close
    /// alone does not reliably tear down the out-of-process WebView2 browser/renderer/GPU processes.</summary>
    public void Dispose()
    {
        Browser.Dispose();
    }
}
