namespace Accel.App.ViewModels;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Accel.App.Services;
using Accel.Orchestration;

// AccelDialogChoice (Accel.App) - the three-way Primary/Secondary/Cancel result T9's
// external-change conflict prompt already defined; reused here (Primary = Save, Secondary =
// Discard, Cancel = Cancel) rather than adding a second near-identical enum. It is a plain enum
// with no WPF/dialog code behind it, so referencing it does not make this class dialog-aware.
using Accel.App;

/// <summary>What a tab in panel C actually represents - see <see cref="TabViewModel.Kind"/>.</summary>
public enum TabKind
{
    /// <summary>A projection of one live <c>PtyRegistry</c> registration running `claude` (the
    /// original, and still overwhelmingly common, kind of tab).</summary>
    Session,

    /// <summary>A view of a file's contents - panel B's FILES tree double-click gesture
    /// (see <see cref="TabsViewModel.AddFileTab"/>) - editable in panel D's editor when the file
    /// reads as text (see <see cref="TabViewModel.IsEditable"/>). Has no <c>PtySession</c> behind it
    /// at all.</summary>
    File,

    /// <summary>A view of a new/removed file from panel B's GIT section (see
    /// <see cref="TabsViewModel.AddGitChangeTab"/>) - visually distinct from <see cref="File"/> so
    /// the two entry points never look the same, even though both end up showing the same file
    /// viewer in panel D. Has no <c>PtySession</c> behind it either.</summary>
    GitChange,

    /// <summary>
    /// A projection of one live <c>PtyRegistry</c> registration too - same as <see cref="Session"/>
    /// mechanically (a real <c>PtySession</c>, attached/detached/closed exactly the same way) - but
    /// running a plain interactive shell (<c>cmd.exe</c>, via <see cref="PtySession.CreateShellSpec"/>)
    /// instead of `claude`. Panel A's root-folder "Open terminal here" context menu item (see
    /// <c>MainWindow.OpenTerminalAtRoot_Click</c>) is the only way to get one. Never has a
    /// <c>--session-id</c>, never shows up as a panel A row (there is no transcript to scan for), and
    /// its own leading glyph/colour is deliberately distinct from <see cref="Session"/>'s so the two
    /// never look the same at a glance.
    /// </summary>
    Shell,

    /// <summary>A rendered view of a file - a page, image or PDF - in panel D's <c>PreviewView</c>. Has no
    /// <c>PtySession</c> behind it and no edit state.</summary>
    Preview,
}

/// <summary>
/// One side of a <see cref="TabKind.GitChange"/> diff tab's comparison (see
/// <see cref="TabViewModel.ForGitDiff"/>) - which git object <c>MainWindow.ShowGitDiffTabAsync</c>
/// reads content from for that side.
/// </summary>
public enum GitDiffSide
{
    /// <summary>The last commit's blob - <c>git show HEAD:&lt;path&gt;</c>.</summary>
    Head,

    /// <summary>The index/staged blob - <c>git show :&lt;path&gt;</c>.</summary>
    Index,

    /// <summary>The current working-tree file, read straight off disk.</summary>
    WorkingTree,

    /// <summary>A conflicted path's merge base - index stage 1, <c>git show :1:&lt;path&gt;</c>. The
    /// common ancestor both sides diverged from.</summary>
    ConflictBase,

    /// <summary>A conflicted path's "our" side - index stage 2, <c>git show :2:&lt;path&gt;</c>
    /// (the branch being merged into, i.e. HEAD).</summary>
    ConflictOurs,

    /// <summary>A conflicted path's "their" side - index stage 3, <c>git show :3:&lt;path&gt;</c>
    /// (the incoming branch/commit).</summary>
    ConflictTheirs,
}

/// <summary>
/// One tab in panel C. A <see cref="TabKind.Session"/> tab is a projection of one <c>PtyRegistry</c>
/// registration, never a second copy of its state, and holds no <see cref="PtySession"/> reference at
/// all (see <see cref="IPtySessionHost"/> for why), so nothing here can dispose a session. A
/// <see cref="TabKind.File"/> tab has no session behind it whatsoever - see <see cref="ForFile"/>.
/// </summary>
public sealed partial class TabViewModel : ObservableObject
{
    public TabViewModel(string tabId, string title)
        : this(tabId, title, TabKind.Session)
    {
    }

    /// <summary>
    /// A plain-shell tab - panel A's root-folder "Open terminal here" context menu item (see
    /// <see cref="TabsViewModel.AddShellTab"/>). Mechanically identical to a <see cref="TabKind.Session"/>
    /// tab (a real <c>PtySession</c>, registered the same way, attached/closed the same way) - only the
    /// child process (a plain shell instead of `claude`) and the leading glyph/colour differ.
    /// </summary>
    public static TabViewModel ForShell(string tabId, string title)
    {
        ArgumentException.ThrowIfNullOrEmpty(tabId);
        return new TabViewModel(tabId, title, TabKind.Shell);
    }

    private bool _hasUnseenPreview;

    /// <summary>The session in this tab showed something in the preview panel that has not been looked at.</summary>
    public bool HasUnseenPreview
    {
        get => _hasUnseenPreview;
        set => SetProperty(ref _hasUnseenPreview, value);
    }

    /// <summary>A preview of <paramref name="filePath"/>. Its <see cref="TabId"/> is prefixed so that the same
    /// file can also be open as text in a file tab.</summary>
    public static TabViewModel ForPreview(string filePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);
        return new TabViewModel(PreviewTabId(filePath), System.IO.Path.GetFileName(filePath), TabKind.Preview)
        {
            PreviewPath = filePath,
        };
    }

    internal static string PreviewTabId(string filePath) => "preview:" + filePath;

    /// <summary>The file a <see cref="TabKind.Preview"/> tab shows; null for every other kind.</summary>
    public string? PreviewPath { get; private init; }

    /// <summary>See <see cref="IsFileTab"/>'s remarks.</summary>
    public bool IsPreviewTab => Kind == TabKind.Preview;

    private TabViewModel(string tabId, string title, TabKind kind)
    {
        ArgumentException.ThrowIfNullOrEmpty(tabId);
        TabId = tabId;
        Kind = kind;
        _title = string.IsNullOrWhiteSpace(title) ? ShortId(tabId) : title;
    }

    /// <summary>
    /// A file tab (editable in panel D when the file reads as text - see <see cref="IsEditable"/>) -
    /// panel B's FILES tree double-click gesture (see
    /// <see cref="TabsViewModel.AddFileTab"/>). <see cref="TabId"/> is the file's own full path: files
    /// have no registry registration to key identity on, and re-opening the same path must resolve to
    /// the same tab rather than duplicating it.
    /// </summary>
    public static TabViewModel ForFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);
        return new TabViewModel(filePath, System.IO.Path.GetFileName(filePath), TabKind.File);
    }

    /// <summary>
    /// A tab for a new/removed file from panel B's GIT section (editable when a working-tree copy
    /// exists and reads as text; a Deleted entry's <c>git show</c> fallback stays read-only - see
    /// <see cref="IsEditable"/>). See
    /// <see cref="TabsViewModel.AddGitChangeTab"/>. <paramref name="filePath"/> is the on-disk path
    /// (may not exist - a Deleted entry's working-tree copy is gone); <paramref name="gitRepoRootPath"/>/
    /// <paramref name="gitRelativePath"/> are the repo root and the entry's repo-relative path, kept
    /// around purely so <c>MainWindow.ShowFileTabAsync</c> can fall back to
    /// <c>GitStatusBuilder.ReadCommittedContent</c> when a plain disk read finds nothing there.
    /// </summary>
    public static TabViewModel ForGitChange(string filePath, string title, string gitRepoRootPath, string gitRelativePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);
        var tab = new TabViewModel(filePath, title, TabKind.GitChange)
        {
            GitRepoRootPath = gitRepoRootPath,
            GitRelativePath = gitRelativePath,
        };
        return tab;
    }

    /// <summary>
    /// A read-only side-by-side diff tab for a Modified file from panel B's GIT section (see
    /// <see cref="TabsViewModel.AddGitDiffTab"/>) - still <see cref="TabKind.GitChange"/> (same look
    /// as <see cref="ForGitChange"/>'s single-pane tab), just with <paramref name="oldSide"/>/
    /// <paramref name="newSide"/> set so <c>MainWindow.ShowFileTabAsync</c> knows to render two panes
    /// instead of one.
    /// </summary>
    public static TabViewModel ForGitDiff(
        string filePath, string title, string gitRepoRootPath, string gitRelativePath, GitDiffSide oldSide, GitDiffSide newSide)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);
        var tab = new TabViewModel(filePath, title, TabKind.GitChange)
        {
            GitRepoRootPath = gitRepoRootPath,
            GitRelativePath = gitRelativePath,
            GitDiffOldSide = oldSide,
            GitDiffNewSide = newSide,
        };
        return tab;
    }

    /// <summary>Session vs. file vs. git-change - see <see cref="TabKind"/>. Drives panel C's
    /// "different look" per kind (icon/colour, no close-session semantics) and panel D's choice of
    /// terminal vs. file viewer.</summary>
    public TabKind Kind { get; }

    /// <summary>The folder a session/terminal tab was launched in (what "restore my tabs" relaunches it
    /// in). Null for file/git tabs, which are identified by their own path.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>The configured project root that hosts this tab's <see cref="WorkingDirectory"/> (or the
    /// directory itself when no root contains it). What a new terminal uses to find the tabs of "its"
    /// project, so it can sit right next to them in the strip.</summary>
    public string? ProjectPath { get; set; }

    /// <summary>For a tab with no process behind it (file, diff, preview): the session or terminal tab it was
    /// last opened from, which gets the focus back when this one closes.</summary>
    public string? OriginTabId { get; set; }

    /// <summary>Only set for <see cref="TabKind.GitChange"/> - see <see cref="ForGitChange"/>.</summary>
    public string? GitRepoRootPath { get; private init; }

    /// <summary>Only set for <see cref="TabKind.GitChange"/> - see <see cref="ForGitChange"/>.</summary>
    public string? GitRelativePath { get; private init; }

    /// <summary>Only set for a diff tab - see <see cref="ForGitDiff"/>. <see langword="null"/> means
    /// this <see cref="TabKind.GitChange"/> tab is a single-pane view (<see cref="ForGitChange"/>),
    /// not a diff.</summary>
    public GitDiffSide? GitDiffOldSide { get; private init; }

    /// <summary>See <see cref="GitDiffOldSide"/>.</summary>
    public GitDiffSide? GitDiffNewSide { get; private init; }

    /// <summary>Binding-friendly form of <see cref="Kind"/> for XAML's <c>BoolToVis</c>/style triggers,
    /// which have no enum-comparison converter in this codebase.</summary>
    public bool IsFileTab => Kind == TabKind.File;

    /// <summary>See <see cref="IsFileTab"/>'s remarks.</summary>
    public bool IsGitChangeTab => Kind == TabKind.GitChange;

    /// <summary>Whether this <see cref="TabKind.GitChange"/> tab is a side-by-side diff
    /// (<see cref="ForGitDiff"/>) rather than a single-pane view (<see cref="ForGitChange"/>) - what
    /// <c>MainWindow.ShowFileTabAsync</c> branches on.</summary>
    public bool IsGitDiffTab => GitDiffOldSide is not null;

    /// <summary>See <see cref="IsFileTab"/>'s remarks.</summary>
    public bool IsShellTab => Kind == TabKind.Shell;

    /// <summary>
    /// Whether this tab's markdown-preview toggle button should show at all - a single-pane file
    /// or git-change tab (never a diff, see <see cref="IsGitDiffTab"/> - out of scope per the
    /// feature's own scoping decision) whose extension resolves to
    /// <see cref="SourceLanguage.Markdown"/>. <see cref="TabId"/> doubles as the file path for both
    /// <see cref="IsFileTab"/> and <see cref="IsGitChangeTab"/> kinds (see <see cref="ForFile"/>/
    /// <see cref="ForGitChange"/>), so it is resolvable the same way <c>MainWindow.ShowFileTabAsync</c>
    /// resolves the syntax-highlighting language.
    /// </summary>
    public bool IsMarkdown =>
        (IsFileTab || IsGitChangeTab) && !IsGitDiffTab
        && SourceLanguageResolver.Resolve(TabId) == SourceLanguage.Markdown;

    /// <summary>
    /// Whether panel D should render this tab as a rendered-HTML preview (<see cref="MarkdownPreviewView"/>)
    /// instead of the highlighted-text view - toggled by <see cref="TabsViewModel.ToggleMarkdownPreviewCommand"/>,
    /// consumed by <c>MainWindow.ShowFileTabAsync</c>. Meaningless (never read) unless
    /// <see cref="IsMarkdown"/> is true. Defaults false: opening a file always shows text first.
    /// </summary>
    [ObservableProperty]
    private bool _isPreviewMode;

    /// <summary>
    /// Whether panel D's editor accepts typing for this tab - i.e. whether there is a working-tree
    /// file this tab's text can actually be written back to.
    ///
    /// <para><b>Why this is a settable flag rather than a computed predicate.</b> The kind/path test
    /// (<see cref="IsFileTab"/>, or <see cref="IsGitChangeTab"/> that is not an
    /// <see cref="IsGitDiffTab"/>) is necessary but not sufficient: a <b>Deleted</b> GIT-section entry
    /// has no working-tree copy left, so <c>MainWindow.ReadTabContentAsync</c> falls back to
    /// <c>git show HEAD:&lt;path&gt;</c> - content with no file behind it, which must stay read-only.
    /// The same is true of a file that turns out not to be text at all
    /// (<see cref="Accel.App.Services.FileTextSnapshot.IsTextEditable"/>) or that fails to read. Only
    /// the load path knows which of those happened, so it is the writer: this defaults to
    /// <see langword="false"/> and is raised by <c>MainWindow.ShowFileTabAsync</c> once a real
    /// editable buffer exists.</para>
    /// </summary>
    [ObservableProperty]
    private bool _isEditable;

    /// <summary>
    /// Whether this tab's edit buffer has unsaved changes. Pushed here by
    /// <c>MainWindow.ShowFileTabAsync</c> from the buffer's own
    /// <c>TextDocument.UndoStack.IsOriginalFile</c> (inverted) - AvalonEdit's undo stack already
    /// tracks "is this document back at the state it was loaded/saved in", including after undoing
    /// back past every edit, so nothing here diffs text against a baseline. Drives the tab header's
    /// dirty marker and the Save/Discard buttons' enabled state; meaningless (and never set) unless
    /// <see cref="IsEditable"/>.
    /// </summary>
    [ObservableProperty]
    private bool _isDirty;

    /// <summary>
    /// Whether a real <c>PtySession</c> sits behind this tab (<see cref="TabKind.Session"/> and
    /// <see cref="TabKind.Shell"/> both do - the only difference between them is which child process
    /// was launched; <see cref="TabKind.File"/>/<see cref="TabKind.GitChange"/> never do). This is the
    /// single predicate <see cref="TabsViewModel"/> branches every host-registry interaction on
    /// (attach/detach the terminal, route a close through <c>IPtySessionHost</c>, reconcile against
    /// <c>IPtySessionHost.TabIds</c>) - they are mechanically identical there, and only differ in panel
    /// C's presentation (<see cref="IconGlyph"/>/<see cref="IconColorHex"/>) and in what got launched.
    /// </summary>
    public bool HasPtySession => Kind is TabKind.Session or TabKind.Shell;

    /// <summary>
    /// Panel C's leading per-tab glyph (Segoe MDL2 Assets codepoint, except the git-diff case - see
    /// below): a distinct icon for each of the five kinds a tab can be - a Claude Code Session, a
    /// plain Shell, a FILES-tree file, a single-pane GIT-section entry, and a side-by-side GIT-section
    /// diff - so all five read as visually distinct at a glance, never colour-only (paired with
    /// <see cref="IconColorHex"/>, and each kind's <c>Title</c> foreground already differs too - see
    /// <c>MainWindow.xaml</c>'s tab template). Kept as a plain string, not a WPF glyph/Brush object,
    /// same "stay WPF-free" rule <see cref="Accel.App.ViewModels.FileTypeIconResolver"/>'s own icon
    /// table follows.
    ///
    /// <para>The git-diff glyph (<c>U+21C4</c>, a plain compare-arrows character) is deliberately not
    /// a Segoe MDL2 Assets PUA codepoint like the other four - WPF/DirectWrite's per-glyph font
    /// fallback renders it from another installed font even though the <c>TextBlock</c> requests
    /// Segoe MDL2 Assets, so there was no need to find (and risk mis-citing) an MDL2 "compare" icon
    /// for a concept that font's classic PUA range does not clearly cover.</para>
    /// </summary>
    public string IconGlyph => Kind switch
    {
        TabKind.Shell => "", // CommandPrompt - literally what this tab is
        TabKind.Session => "", // People
        TabKind.File => "", // Page
        TabKind.Preview => "\uE890", // View
        TabKind.GitChange => IsGitDiffTab ? "⇄" : "", // compare-arrows, or OpenFile
        _ => string.Empty,
    };

    /// <summary>Hex colour paired with <see cref="IconGlyph"/> - Session gets a neutral blue-grey (matching
    /// the tab strip's own default, unselected text colour), File gets sky blue, and both GIT-section
    /// kinds (single-pane and diff) share the same Danger rose, since they are the same "family" of
    /// tab and only need to differ by glyph shape, not colour.</summary>
    public string IconColorHex => Kind switch
    {
        TabKind.Session => "#FFBCC6DA",
        TabKind.Shell => "#FFF6E08C",
        TabKind.File => "#FF7FC4F0",
        TabKind.GitChange => "#FFF5808F",
        TabKind.Preview => "#FF9BE3AF",
        _ => "#FFBCC6DA",
    };

    /// <summary>The registry tabId, which is also the <c>--session-id</c> GUID and therefore the id panel
    /// A keys its session rows on - see <c>MainWindow.CreateSession_Click</c>. For a <see cref="TabKind.File"/>
    /// tab, this is the file's full path instead (see <see cref="ForFile"/>).</summary>
    public string TabId { get; }

    /// <summary>First 8 characters of the tabId, as a fallback label / a stable short identifier.</summary>
    public string ShortTabId => ShortId(TabId);

    [ObservableProperty]
    private string _title;

    /// <summary>
    /// True once the session behind this tab has ended. Set from <c>PtyRegistry.SessionEnded</c> with
    /// <see cref="PtySessionExitReason.ChildExited"/> - i.e. `claude` finished, the user typed
    /// <c>exit</c>, or it crashed. The tab deliberately <b>stays</b> in the strip in that case (with
    /// frozen scrollback) instead of vanishing: a session disappearing with no explanation is the failure
    /// mode P3-T2's own notes call out, and P4-T5 will build the real exit banner on top of this flag.
    /// A tab closed by the user is removed outright, so this flag is never seen for that path.
    /// </summary>
    [ObservableProperty]
    private bool _hasEnded;

    /// <summary>The child's exit code, if it was observed.</summary>
    [ObservableProperty]
    private int? _exitCode;

    /// <summary>What the tab strip shows next to the title: nothing while running, "(ended)"/"(exited N)"
    /// afterwards. Kept as text rather than a colour so the state is not colour-only (panel A's P1-T4
    /// accessibility rule applies here too), but the real styling is out of scope for P3-T1.</summary>
    public string StatusSuffix => HasEnded ? (ExitCode is { } code ? $"(exited {code})" : "(ended)") : string.Empty;

    /// <summary>
    /// Plain-text rendering of a file/git-change tab's edit state, so the header's dirty marker is
    /// never the only carrier of it (panel A's "state is never colour-only, and never glyph-only
    /// either" accessibility rule - see <c>CLAUDE_DESIGN.md</c>). Folded into
    /// <see cref="AutomationDescription"/>; empty for the kinds that have no edit state at all.
    /// </summary>
    public string EditStateSuffix => (IsFileTab || IsGitChangeTab) switch
    {
        false => string.Empty,
        true when !IsEditable => "Read-only.",
        true when IsDirty => "Editable, unsaved changes.",
        _ => "Editable, saved.",
    };

    /// <summary>
    /// Whether the session behind this tab is working (the main agent or a sub-agent is busy) or idle (waiting for
    /// the next prompt). Pushed in by <c>MainWindow</c> from panel A's tree, which is where Accel knows it; only a
    /// <see cref="TabKind.Session"/> tab whose process is still running ever shows one.
    /// </summary>
    [ObservableProperty]
    private Accel.Metrics.SessionActivity _activity;

    /// <summary>Why the session behind this tab needs the user, pushed in like <see cref="Activity"/>.</summary>
    [ObservableProperty]
    private Accel.Metrics.AttentionKind _need;

    /// <summary>The need the tab draws: only a running session tab draws one.</summary>
    public Accel.Metrics.AttentionKind ShownNeed =>
        Kind == TabKind.Session && !HasEnded ? Need : Accel.Metrics.AttentionKind.None;

    partial void OnNeedChanged(Accel.Metrics.AttentionKind value) => NotifyActivityChanged();

    /// <summary>Whether the tab shows an activity indicator at all.</summary>
    public bool ShowsActivity => Kind == TabKind.Session && !HasEnded && Activity != Accel.Metrics.SessionActivity.None;

    /// <summary>What the tab's indicator shows, for a running session tab: working, or a command still running.
    /// An idle session has no tab icon (panel A keeps the idle ring).</summary>
    public Accel.Metrics.SessionActivity ShownActivity =>
        IsWorking ? Accel.Metrics.SessionActivity.Working
        : IsRunningShell ? Accel.Metrics.SessionActivity.Shell
        : Accel.Metrics.SessionActivity.None;

    /// <summary>Shown as running a background command only.</summary>
    public bool IsRunningShell => ShowsActivity && Activity == Accel.Metrics.SessionActivity.Shell;

    /// <summary>For XAML triggers: shown as working.</summary>
    public bool IsWorking => ShowsActivity && Activity == Accel.Metrics.SessionActivity.Working;

    /// <summary>For XAML triggers: shown as idle.</summary>
    public bool IsIdle => ShowsActivity && Activity == Accel.Metrics.SessionActivity.Idle;

    private string ActivitySuffix => ShownNeed switch
    {
        Accel.Metrics.AttentionKind.Blocked => " Waiting for your answer.",
        Accel.Metrics.AttentionKind.Failed => " Stopped on an error.",
        Accel.Metrics.AttentionKind.Finished => " Finished, not yet viewed.",
        _ => IsWorking ? " Working." : IsRunningShell ? " Running a command." : IsIdle ? " Idle." : string.Empty,
    };

    /// <summary>Accessible description of the whole tab, for <c>AutomationProperties.Name</c>.</summary>
    public string AutomationDescription => Kind switch
    {
        TabKind.File => $"File tab: {Title}. {EditStateSuffix}",
        TabKind.Preview => $"Preview tab: {Title}.",
        TabKind.GitChange => $"Git change tab: {Title}. {EditStateSuffix}",
        TabKind.Shell => HasEnded ? $"Terminal tab: {Title}. Ended {StatusSuffix}." : $"Terminal tab: {Title}. Running.",
        _ => HasEnded ? $"Session tab: {Title}. Ended {StatusSuffix}." : $"Session tab: {Title}. Running.{ActivitySuffix}",
    };

    partial void OnActivityChanged(Accel.Metrics.SessionActivity value) => NotifyActivityChanged();

    private void NotifyActivityChanged()
    {
        OnPropertyChanged(nameof(ShowsActivity));
        OnPropertyChanged(nameof(ShownActivity));
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(IsRunningShell));
        OnPropertyChanged(nameof(ShownNeed));
        OnPropertyChanged(nameof(AutomationDescription));
    }

    partial void OnHasEndedChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusSuffix));
        NotifyActivityChanged(); // an ended tab shows no indicator
    }

    partial void OnExitCodeChanged(int? value)
    {
        OnPropertyChanged(nameof(StatusSuffix));
        OnPropertyChanged(nameof(AutomationDescription));
    }

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(AutomationDescription));

    partial void OnIsEditableChanged(bool value)
    {
        OnPropertyChanged(nameof(EditStateSuffix));
        OnPropertyChanged(nameof(AutomationDescription));
    }

    partial void OnIsDirtyChanged(bool value)
    {
        OnPropertyChanged(nameof(EditStateSuffix));
        OnPropertyChanged(nameof(AutomationDescription));
    }

    private static string ShortId(string tabId) => tabId.Length <= 8 ? tabId : tabId[..8];

    public override string ToString() => $"{Title} {StatusSuffix}".TrimEnd();
}

/// <summary>
/// P3-T1: panel C's ViewModel - the tab strip above panel D, one tab per open <c>PtySession</c>.
///
/// <para><b>It is the only writer of the focused session id</b> (locked-in decision 8). It holds an
/// <see cref="ISessionSelectionWriter"/>, which <see cref="SessionSelectionService.AcquireWriter"/> yields
/// exactly once per service, and every other panel gets the read-only
/// <see cref="ISessionSelectionService"/>. Selecting a tab (from the UI or via
/// <see cref="SelectTab(string)"/>) writes through that writer; nothing else in the app can.</para>
///
/// <para><b>It never owns a session.</b> Tabs are a projection of <see cref="IPtySessionHost"/> (i.e.
/// <c>PtyRegistry</c>): <see cref="CloseTabAsync"/> calls <see cref="IPtySessionHost.CloseAsync"/> and
/// <b>never</b> <see cref="PtySession.Dispose"/> - which is not merely a rule followed here but one that
/// cannot be broken, since the host interface hands out no session references in the first place. Session
/// state is not duplicated either: this class holds tabIds plus per-tab presentation flags, and re-reads
/// <see cref="IPtySessionHost.TabIds"/> whenever it needs the truth (see
/// <see cref="SyncFromHost"/>).</para>
///
/// <para><b>Panel D hosts ONE <c>TerminalView</c> that is reattached per selection</b>, rather than one
/// per tab with visibility toggling. Reasons, in order of weight: (1) each <c>TerminalView</c> is a
/// WebView2 instance, i.e. its own browser/renderer/GPU process trio plus a shared user-data folder -
/// N tabs would mean 3N extra processes and N copies of xterm.js, for panels that are invisible; (2)
/// P2-T5b's <c>accelAttachPty</c> was already written to be re-callable (it closes the previous socket,
/// resets its accumulator, and identity-checks the old socket's late <c>onclose</c> against the new one -
/// a bug it was fixed for precisely because <c>terminal-e2e-smoke-test</c> reattaches the same control to
/// a second tabId), so reattaching is the already-proven path; (3) the WebSocket route is keyed by tabId,
/// so one control can serve any tab with no extra server state beyond the per-session
/// <c>PtyOutputHub</c>. The known cost is that scrollback is not preserved across a tab switch: every attach
/// opens with a full terminal reset, then a replay of the DEC modes the session has switched on (alternate
/// screen, mouse reporting, ...) and a forced redraw, so the reattached xterm shows the session's current
/// screen and modes but not its earlier history. Per-tab scrollback is presentation polish and is
/// deliberately out of scope here.</para>
///
/// <para><b>Threading.</b> Every mutation happens on the UI thread: <see cref="IPtySessionHost.SessionEnded"/>
/// arrives on a thread-pool thread and is marshalled through <see cref="IUiThreadDispatcher"/>, the same
/// discipline <c>RootsPanelViewModel</c> uses for telemetry snapshots.</para>
/// </summary>
public sealed partial class TabsViewModel : ObservableObject, IDisposable
{
    private readonly IPtySessionHost _host;
    private readonly ISessionSelectionWriter _selection;
    private readonly IUiThreadDispatcher _dispatcher;
    private readonly Func<int, ClaudeSessionStatusSnapshot?> _statusReader;
    private readonly System.Threading.Timer? _statusPollTimer;
    private bool _disposed;

    /// <summary>
    /// TabIds currently being torn down via <see cref="StopTabAsync"/> rather than
    /// <see cref="CloseTabAsync(TabViewModel?)"/> - both routes end up producing the exact same
    /// <see cref="PtySessionExitReason.TornDown"/> notification from <see cref="_host"/>, so this is the
    /// only way <see cref="OnSessionEnded"/> can tell "the user asked to stop this (keep the tab, show an
    /// exit banner)" apart from "the user closed this (remove the tab)" once that notification arrives.
    /// A tabId is only ever removed by <see cref="OnSessionEnded"/> itself (never proactively after the
    /// awaited close, which would race the event's own independently-dispatched delivery) - except for
    /// the one case where no such event will ever come: <see cref="StopTabAsync"/> removes it itself when
    /// <see cref="_host"/> reports <see cref="PtyCloseOutcome.NotFound"/>, since a no-op close raises
    /// nothing for <see cref="OnSessionEnded"/> to consume.
    /// </summary>
    private readonly HashSet<string> _stopping = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="host">The registry projection (add/remove/close/pid lookup).</param>
    /// <param name="selection">This class's single write capability over the focused session id.</param>
    /// <param name="dispatcher">UI-thread marshalling for signals that arrive on a thread-pool thread.</param>
    /// <param name="statusReader">Test seam: overrides how a pid's Claude Code status snapshot is read
    /// (see <see cref="PollFocusedSessionId"/>). Production callers leave this null, which reads the
    /// real <c>~/.claude/sessions/&lt;pid&gt;.json</c> via <see cref="ClaudeSessionStatusFile.TryRead"/>.</param>
    /// <param name="statusPollInterval">How often the selected tab's status file is re-checked for a
    /// drifted session id (see <see cref="PollFocusedSessionId"/>'s remarks for why this is needed at
    /// all). Null (the default) disables the timer entirely - tests call
    /// <see cref="PollFocusedSessionId"/> directly instead of waiting on a real clock; production
    /// callers pass a real interval.</param>
    public TabsViewModel(
        IPtySessionHost host,
        ISessionSelectionWriter selection,
        IUiThreadDispatcher dispatcher,
        Func<int, ClaudeSessionStatusSnapshot?>? statusReader = null,
        TimeSpan? statusPollInterval = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _selection = selection ?? throw new ArgumentNullException(nameof(selection));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _statusReader = statusReader ?? (pid => ClaudeSessionStatusFile.TryRead(pid));

        _host.SessionEnded += OnSessionEnded;
        SyncFromHost();

        // Add/remove/drag-reorder all land here, which is what lets the window remember the tab set
        // without every one of those code paths knowing about persistence.
        Tabs.CollectionChanged += (_, _) => TabSetChanged?.Invoke();

        if (statusPollInterval is { } interval && interval > TimeSpan.Zero)
        {
            _statusPollTimer = new System.Threading.Timer(_ => PollFocusedSessionId(), null, interval, interval);
        }
    }

    /// <summary>The tabs, in strip order (new session tabs append; a new terminal is placed beside its
    /// project's tabs, see <see cref="AddShellTab"/>; the user can drag them around).</summary>
    public ObservableCollection<TabViewModel> Tabs { get; } = new();

    /// <summary>Raised after the set or order of tabs changed, or the selection moved. The window uses it
    /// to keep the "tabs to restore next launch" file current.</summary>
    public event Action? TabSetChanged;

    /// <summary>
    /// Raised with the file's full path when a file/git tab becomes the selected one. Such a tab
    /// deliberately does not change the focused session (see <see cref="OnSelectedTabChanged"/>), so
    /// this is how panel A learns which project the file belongs to and can show it.
    /// </summary>
    public event Action<string>? FileTabActivated;

    /// <summary>
    /// Raised whenever a tab becomes the selected one, whatever its kind (session, terminal, file, git).
    /// Panel A uses it to scroll to the related project folder. It fires for every selection - a click, a new
    /// or restored tab, the neighbour chosen when a tab closes - which is intended: wherever the highlight
    /// goes, the project it belongs to is brought into view. (Re-clicking the already-selected tab raises no
    /// selection change; the strip's mouse-down handler covers that.)
    /// </summary>
    public event Action<TabViewModel>? TabActivated;

    /// <summary>
    /// What to bring back next launch: every live session, terminal and plain file tab, in strip order,
    /// plus the selected one. Ended tabs (their process is gone) and git change/diff tabs are left out.
    /// </summary>
    public SavedTabSet CreateRestoreSnapshot()
    {
        var saved = new List<SavedTab>();
        int? selectedIndex = null;

        foreach (var tab in Tabs)
        {
            SavedTab? entry = tab.Kind switch
            {
                TabKind.Session when !tab.HasEnded => new SavedTab(SavedTabKind.Session, tab.TabId, tab.Title, tab.WorkingDirectory),
                TabKind.Shell when !tab.HasEnded => new SavedTab(SavedTabKind.Shell, tab.TabId, tab.Title, tab.WorkingDirectory),
                TabKind.File => new SavedTab(SavedTabKind.File, tab.TabId, tab.Title, null),
                TabKind.Preview => new SavedTab(SavedTabKind.Preview, tab.PreviewPath!, tab.Title, null),
                _ => null,
            };

            if (entry is null)
            {
                continue;
            }

            if (ReferenceEquals(tab, SelectedTab))
            {
                selectedIndex = saved.Count;
            }

            saved.Add(entry);
        }

        return new SavedTabSet(saved, selectedIndex);
    }

    /// <summary>
    /// Panel D's attach hook: <c>tabId =&gt; TerminalView.AttachPtyAsync(tabId, port)</c>, set by the
    /// window that owns the single <c>TerminalView</c> (see this class's remarks). Left null in tests and
    /// in the pure-scaffolding construction path, in which case selection still updates
    /// <see cref="ISessionSelectionService.FocusedSessionId"/> and simply does not touch a terminal.
    /// A failing attach is swallowed (logged nowhere yet, as P2-T5b's own attach call site already does):
    /// it must not leave the selection half-applied or crash the UI thread.
    /// </summary>
    public Func<string, Task>? AttachTerminalAsync { get; set; }

    /// <summary>
    /// Panel D's detach hook: <c>() =&gt; TerminalView.DetachPtyAsync()</c>, set alongside
    /// <see cref="AttachTerminalAsync"/> by the same window. Called instead of an attach when
    /// <see cref="SelectedTab"/> becomes null (the tab that just closed had no neighbour to fall back
    /// to) - without it, panel D kept showing the closed session's last rendered frame forever, since
    /// nothing ever told the WebView2 control its live socket was gone. Left null in tests and the
    /// pure-scaffolding construction path, same as <see cref="AttachTerminalAsync"/>.
    /// </summary>
    public Func<Task>? DetachTerminalAsync { get; set; }

    /// <summary>
    /// Panel D's file-viewer show hook: renders the selected <see cref="TabKind.File"/>/
    /// <see cref="TabKind.GitChange"/> tab's content (editable when the file reads as text, read-only
    /// otherwise - see <see cref="TabViewModel.IsEditable"/>) and swaps panel D over to it, set
    /// alongside <see cref="AttachTerminalAsync"/> by the same window. Left null in tests and the
    /// pure-scaffolding construction path, same as <see cref="AttachTerminalAsync"/>.
    /// </summary>
    public Func<TabViewModel, Task>? ShowFileAsync { get; set; }

    /// <summary>
    /// Panel D's file-viewer hide hook: swaps panel D back to the terminal - called before attaching a
    /// selected <see cref="TabKind.Session"/> tab, so a file tab's content never lingers on top of
    /// the terminal it is about to reattach.
    /// </summary>
    public Action? HideFileViewer { get; set; }

    /// <summary>
    /// Panel D's save hook: <c>tab =&gt; MainWindow.SaveFileTabAsync(tab)</c>, set alongside
    /// <see cref="ShowFileAsync"/> by the same window. Writes the tab's edit buffer back to disk
    /// (preserving its on-disk encoding/BOM/EOL shape - see <see cref="Accel.App.Services.FileTextCodec"/>),
    /// updates the buffer's tracked snapshot to the just-written file's identity, and marks the
    /// buffer's undo stack as the new "original file" baseline. Returns whether the save succeeded -
    /// <see cref="SaveTabAsync"/> itself does not need it, but a future caller (a tab-header Save
    /// button, T7) will. Left null in tests and the pure-scaffolding construction path, same as
    /// <see cref="ShowFileAsync"/>.
    /// </summary>
    public Func<TabViewModel, Task<bool>>? SaveFileAsync { get; set; }

    /// <summary>
    /// Panel D's discard hook: <c>tab =&gt; MainWindow.DiscardFileTabChangesAsync(tab)</c>, set
    /// alongside <see cref="ShowFileAsync"/> by the same window. Re-reads the tab's file from disk and
    /// replaces the edit buffer's document text with it inside a single AvalonEdit undo group, so
    /// discarding is itself one more undoable action rather than wiping the undo stack outright, then
    /// marks the buffer's undo stack as the new "original file" baseline. Left null in tests and the
    /// pure-scaffolding construction path, same as <see cref="ShowFileAsync"/>.
    /// </summary>
    public Func<TabViewModel, Task>? DiscardFileAsync { get; set; }

    /// <summary>
    /// Panel D's per-tab-buffer release hook: <c>tab =&gt; MainWindow.EvictFileEditBuffer(tab)</c>, set
    /// alongside <see cref="ShowFileAsync"/> by the same window. Called from
    /// <see cref="CloseTabAsync(TabViewModel?)"/> for <b>every</b> closed tab, so the window can drop
    /// the closed tab's edit buffer (its <c>TextDocument</c>, undo stack and unsaved text) instead of
    /// keeping it alive for a tab that no longer exists - and so re-opening the same path reads the
    /// file from disk again rather than resurrecting a stale buffer.
    ///
    /// <para>Deliberately a hook rather than a second consumer of <see cref="TabClosed"/>: that event
    /// is raised only for tabs that have a session behind them (see
    /// <see cref="CloseTabAsync(TabViewModel?)"/>'s early return), which is exactly the set of tabs
    /// that never have an edit buffer. Left null in tests and the pure-scaffolding construction path,
    /// same as <see cref="ShowFileAsync"/>.</para>
    /// </summary>
    public Action<TabViewModel>? ReleaseFileTab { get; set; }

    /// <summary>
    /// T8's close guard: <c>tab =&gt; MainWindow.ConfirmCloseDirtyTabAsync(tab)</c>, set alongside
    /// <see cref="ShowFileAsync"/> by the same window. Asked by <see cref="CloseTabAsync(TabViewModel?)"/>
    /// before it removes a tab that is both <see cref="TabViewModel.IsEditable"/> and
    /// <see cref="TabViewModel.IsDirty"/>, so an editor's worth of unsaved text is never dropped by
    /// closing its tab. Returns <see cref="AccelDialogChoice.Primary"/> for "Save",
    /// <see cref="AccelDialogChoice.Secondary"/> for "Discard", or <see cref="AccelDialogChoice.Cancel"/>
    /// to abort the close entirely - reusing T9's three-way result rather than a new enum, since the
    /// shape (two real actions plus a safe do-nothing default) is identical. Left null in tests and the
    /// pure-scaffolding construction path, same as <see cref="ShowFileAsync"/> - a null hook means a
    /// dirty tab closes unprompted, which is why every real window wires this up.
    /// </summary>
    public Func<TabViewModel, Task<AccelDialogChoice>>? ConfirmCloseDirtyTabAsync { get; set; }

    /// <summary>Awaitable form of the most recent attach, for the smoke-test/verification paths that need
    /// to know when panel D has finished reattaching. Null before the first selection.</summary>
    public Task? LastAttach { get; private set; }

    /// <summary>The selected tab. Two-way bound to panel C's <c>ListBox.SelectedItem</c>; assigning it is
    /// what writes the focused session id.</summary>
    [ObservableProperty]
    private TabViewModel? _selectedTab;

    /// <summary>Convenience for the view/tests: the selected tabId, or null.</summary>
    public string? SelectedTabId => SelectedTab?.TabId;

    /// <summary>Whether there are no tabs at all - lets panel C show an empty-state hint instead of a bare
    /// strip.</summary>
    public bool IsEmpty => Tabs.Count == 0;

    partial void OnSelectedTabChanged(TabViewModel? value)
    {
        // Everything the other panels do synchronously in response to a tab switch (the focus message is
        // delivered inline) lands inside this scope.
        using (UiPerf.Measure("tab switch: selection-changed handlers (synchronous)", thresholdMs: 40))
        {
            OnSelectedTabChangedCore(value);
        }
    }

    private void OnSelectedTabChangedCore(TabViewModel? value)
    {
        OnPropertyChanged(nameof(SelectedTabId));
        TabSetChanged?.Invoke();

        if (value is null)
        {
            // The single write path for the whole app.
            _selection.SetFocused(null);
            HideFileViewer?.Invoke();

            if (DetachTerminalAsync is not null)
            {
                LastAttach = DetachSafelyAsync();
            }

            return;
        }

        if (!value.HasPtySession)
        {
            // Deliberately does NOT call _selection.SetFocused: neither a File nor a GitChange tab
            // has a session behind it, and TabId here is a filesystem path, not a session id -
            // broadcasting it would corrupt every other panel's resolution (files/git/agent graph,
            // panel A's highlight), which all key off FocusedSessionId. Whatever session was last
            // focused stays focused. Panel A is told which file instead, so it can show the project
            // that hosts it.
            FileTabActivated?.Invoke(value.PreviewPath ?? value.TabId);
            TabActivated?.Invoke(value);
            LastAttach = ShowFileSafelyAsync(value);
            return;
        }

        // A Shell tab's tabId is a fresh GUID with no matching transcript, so this "focuses" a
        // session id that FocusedRootResolver will not find in the telemetry snapshot - which is
        // fine: that resolver already falls back to panel A's own tree selection when the id does
        // not match anything, exactly the same graceful degradation an unmatched Session tabId
        // would hit if its transcript had not been scanned yet.
        Focus(value.TabId);
        HideFileViewer?.Invoke();
        TabActivated?.Invoke(value);

        if (AttachTerminalAsync is null)
        {
            return;
        }

        LastAttach = AttachSafelyAsync(value.TabId);
    }

    private void Focus(string sessionId)
    {
        _focusedSessionId = sessionId;
        _selection.SetFocused(sessionId);
    }

    /// <summary>The session last focused through a tab; a file or preview tab leaves it as it was.</summary>
    private string? _focusedSessionId;

    /// <summary>
    /// Opens a preview tab for <paramref name="filePath"/>, or finds the open one. The tab is brought to the
    /// front only when that does not take the user away from something else: the request has no session (typed
    /// by hand), or comes from the session being looked at - on its own tab or on one of the previews. Otherwise
    /// it just appears in the strip.
    /// </summary>
    public TabViewModel OpenPreview(
        string filePath, string? requestingSessionId = null, string? projectPath = null, bool placeNextToProject = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);

        bool bringForward = string.IsNullOrEmpty(requestingSessionId)
            || SelectedTab is null
            || (SelectedTab.Kind is TabKind.Session or TabKind.Preview
                && string.Equals(_focusedSessionId, requestingSessionId, StringComparison.OrdinalIgnoreCase));

        var tab = Find(TabViewModel.PreviewTabId(filePath));
        if (tab is null)
        {
            // Beside the tabs of the session that asked, else of the project holding the file.
            var owner = requestingSessionId is null ? null : Find(requestingSessionId);
            var project = owner?.ProjectPath ?? projectPath;
            tab = TabViewModel.ForPreview(filePath);
            tab.ProjectPath = project;
            Tabs.Insert(placeNextToProject ? IndexAfterRelatedTabs(project) : Tabs.Count, tab);
            OnPropertyChanged(nameof(IsEmpty));
        }

        var origin = string.IsNullOrEmpty(requestingSessionId) ? null : Find(requestingSessionId);
        tab.OriginTabId = origin?.TabId ?? SelectedContextTabId() ?? tab.OriginTabId;

        if (bringForward)
        {
            SelectedTab = tab;
        }

        return tab;
    }

    /// <summary>
    /// Adds a tab for a session that has just been registered under <paramref name="tabId"/> in the
    /// registry, and selects it (a newly created session is what the user wants to look at). Idempotent
    /// for a tabId that already has a tab - it is selected instead of duplicated.
    /// </summary>
    public TabViewModel AddTab(string tabId, string? title = null, string? workingDirectory = null, string? projectPath = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(tabId);

        var existing = Find(tabId);
        if (existing is not null)
        {
            SelectedTab = existing;
            return existing;
        }

        var tab = new TabViewModel(tabId, title ?? string.Empty)
        {
            WorkingDirectory = workingDirectory,
            ProjectPath = projectPath,
        };
        Tabs.Add(tab);
        OnPropertyChanged(nameof(IsEmpty));
        SelectedTab = tab;
        return tab;
    }

    /// <summary>
    /// Adds a tab for a plain-shell <c>PtySession</c> that has just been registered under
    /// <paramref name="tabId"/> in the registry, and selects it - panel A's root-folder "Open terminal
    /// here" context menu item (see <c>MainWindow.OpenTerminalAtRoot_Click</c>). Mechanically identical
    /// to <see cref="AddTab"/> (same idempotent-per-tabId behaviour, same registry projection) - the
    /// only difference is the tab this constructs is <see cref="TabKind.Shell"/>, not
    /// <see cref="TabKind.Session"/>, so panel C renders it with its own distinct glyph/colour.
    /// </summary>
    public TabViewModel AddShellTab(
        string tabId,
        string? title = null,
        string? workingDirectory = null,
        string? projectPath = null,
        bool placeNextToProject = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(tabId);

        var existing = Find(tabId);
        if (existing is not null)
        {
            SelectedTab = existing;
            return existing;
        }

        var tab = TabViewModel.ForShell(tabId, title ?? string.Empty);
        tab.WorkingDirectory = workingDirectory;
        tab.ProjectPath = projectPath;

        // Right after the rightmost session/terminal tab of the same project, so a terminal opened for a
        // project sits beside that project's sessions rather than at the far end of the strip. With no
        // such tab (or when restoring a saved order verbatim) it appends like any other tab.
        int index = placeNextToProject ? IndexAfterProjectTabs(projectPath) : Tabs.Count;
        Tabs.Insert(index, tab);
        OnPropertyChanged(nameof(IsEmpty));
        SelectedTab = tab;
        return tab;
    }

    /// <summary>The strip index just right of the rightmost session/terminal tab whose project is
    /// <paramref name="projectPath"/>; the end of the strip when there is none.</summary>
    private int IndexAfterProjectTabs(string? projectPath)
    {
        if (string.IsNullOrEmpty(projectPath))
        {
            return Tabs.Count;
        }

        int last = -1;
        for (int i = 0; i < Tabs.Count; i++)
        {
            if (Tabs[i].HasPtySession && ProjectPaths.AreSame(Tabs[i].ProjectPath, projectPath))
            {
                last = i;
            }
        }

        return last < 0 ? Tabs.Count : last + 1;
    }

    /// <summary>
    /// Opens (or, if already open, selects) a tab for a file (editable in panel D when it reads as
    /// text) - panel B's FILES tree
    /// double-click gesture (see <c>MainWindow.FilesTreeViewItem_MouseDoubleClick</c>). Idempotent for a
    /// path that already has a tab, exactly like <see cref="AddTab"/> is for a tabId - re-opening the
    /// same file selects its existing tab instead of duplicating it.
    /// </summary>
    /// <param name="projectPath">The project (configured root) the file belongs to, when known. A new file tab
    /// is inserted right after the rightmost tab of that project - its session/terminal tabs and the file tabs
    /// opened before it - so a file opens beside the work it belongs to instead of at the far end of the strip.
    /// With no project, or none of its tabs open, it appends.</param>
    /// <param name="placeNextToProject">False when restoring a saved tab set, so the saved order comes back
    /// verbatim.</param>
    public TabViewModel AddFileTab(string filePath, string? projectPath = null, bool placeNextToProject = true) =>
        AddOrSelectReadOnlyTab(
            filePath,
            () =>
            {
                var tab = TabViewModel.ForFile(filePath);
                tab.ProjectPath = projectPath;
                return tab;
            },
            placeNextToProject ? () => IndexAfterRelatedTabs(projectPath) : null);

    /// <summary>The strip index just right of the rightmost tab of <paramref name="projectPath"/> of any kind
    /// that carries one (session, terminal, file); the end of the strip when there is none.</summary>
    private int IndexAfterRelatedTabs(string? projectPath)
    {
        if (string.IsNullOrEmpty(projectPath))
        {
            return Tabs.Count;
        }

        int last = -1;
        for (int i = 0; i < Tabs.Count; i++)
        {
            if (ProjectPaths.AreSame(Tabs[i].ProjectPath, projectPath))
            {
                last = i;
            }
        }

        return last < 0 ? Tabs.Count : last + 1;
    }

    /// <summary>
    /// Opens (or, if already open, selects) a tab for a new/removed file from panel B's GIT section
    /// (editable when a working-tree copy exists and reads as text; a Deleted entry stays read-only) -
    /// see <c>MainWindow.GitChangeRow_MouseLeftButtonDown</c>. Keyed on
    /// <paramref name="filePath"/>, the same tabId space <see cref="AddFileTab"/> uses: opening the
    /// same path from either entry point resolves to one tab, not two.
    /// </summary>
    public TabViewModel AddGitChangeTab(string filePath, string title, string gitRepoRootPath, string gitRelativePath) =>
        AddOrSelectReadOnlyTab(filePath, () => TabViewModel.ForGitChange(filePath, title, gitRepoRootPath, gitRelativePath));

    /// <summary>
    /// Opens (or, if already open, selects) a side-by-side read-only diff tab for a Modified file from
    /// panel B's GIT section - see <c>MainWindow.GitChangeRow_MouseLeftButtonDown</c>. Keyed on
    /// <paramref name="filePath"/>, the same tabId space <see cref="AddFileTab"/>/
    /// <see cref="AddGitChangeTab"/> use.
    /// </summary>
    public TabViewModel AddGitDiffTab(
        string filePath, string title, string gitRepoRootPath, string gitRelativePath, GitDiffSide oldSide, GitDiffSide newSide) =>
        AddOrSelectReadOnlyTab(filePath, () => TabViewModel.ForGitDiff(filePath, title, gitRepoRootPath, gitRelativePath, oldSide, newSide));

    private TabViewModel AddOrSelectReadOnlyTab(string tabId, Func<TabViewModel> factory, Func<int>? insertionIndex = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(tabId);

        var originTabId = SelectedContextTabId();

        var existing = Find(tabId);
        if (existing is not null)
        {
            existing.OriginTabId = originTabId ?? existing.OriginTabId;
            SelectedTab = existing;
            return existing;
        }

        var tab = factory();
        tab.OriginTabId = originTabId;
        Tabs.Insert(insertionIndex?.Invoke() ?? Tabs.Count, tab);
        OnPropertyChanged(nameof(IsEmpty));
        SelectedTab = tab;
        return tab;
    }

    /// <summary>
    /// Ctrl+Tab / Ctrl+Shift+Tab: selects the next (or previous) tab in strip order, wrapping around at the ends -
    /// every kind of tab, as the strip shows them. With nothing selected it starts at the first (or last) tab; with
    /// zero or one tab there is nothing to switch to.
    /// </summary>
    public void CycleTab(bool forward)
    {
        int count = Tabs.Count;
        if (count < 2)
        {
            return;
        }

        int current = SelectedTab is null ? -1 : Tabs.IndexOf(SelectedTab);
        int next = current < 0
            ? (forward ? 0 : count - 1)
            : (current + (forward ? 1 : -1) + count) % count;

        SelectedTab = Tabs[next];
    }

    /// <summary>Selects the tab for <paramref name="tabId"/> if there is one; a no-op otherwise (a stale
    /// UI command for a tab that has since been closed must not throw).</summary>
    public void SelectTab(string? tabId)
    {
        if (string.IsNullOrEmpty(tabId))
        {
            SelectedTab = null;
            return;
        }

        var tab = Find(tabId);
        if (tab is not null)
        {
            SelectedTab = tab;
        }
    }

    /// <summary>
    /// Closes a tab <b>through the registry</b> - <see cref="IPtySessionHost.CloseAsync"/>, i.e.
    /// <c>PtyRegistry.CloseAsync</c>, which is the single owner of <see cref="PtySession.Dispose"/>. The
    /// tab is removed here rather than waiting for <c>SessionEnded</c>, so the strip reacts immediately;
    /// the event still arrives (with <see cref="PtySessionExitReason.TornDown"/>) and finds nothing to do.
    /// </summary>
    [RelayCommand]
    public async Task CloseTabAsync(TabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        // T8's close guard: a dirty, editable tab must never lose its unsaved text just because the
        // user clicked the tab's close glyph. Read-only tabs and clean tabs skip straight past this -
        // there is nothing of the user's to lose for either.
        if (tab.IsEditable && tab.IsDirty)
        {
            var confirm = ConfirmCloseDirtyTabAsync;
            if (confirm is not null)
            {
                var choice = await confirm(tab).ConfigureAwait(true);
                switch (choice)
                {
                    case AccelDialogChoice.Cancel:
                        // Abort the close entirely - the tab stays exactly as it was, still open and
                        // still dirty. No RemoveTab, no ReleaseFileTab, nothing torn down.
                        return;

                    case AccelDialogChoice.Primary:
                        // "Save": go through the exact same write path SaveTabAsync uses. A failed save
                        // (permission denied, disk full, ...) must not close the tab - same
                        // never-silently-swallow rule as T6's own save path - so the close aborts here
                        // too, leaving the tab open and dirty for the user to retry or copy their text out.
                        var save = SaveFileAsync;
                        if (save is null || !await save(tab).ConfigureAwait(true))
                        {
                            return;
                        }

                        break;

                    case AccelDialogChoice.Secondary:
                        // "Discard": nothing to write. Falling through to the removal below IS the
                        // discard - the buffer (and its unsaved text) dies with the tab via
                        // ReleaseFileTab, exactly as it always has for a clean tab.
                        break;
                }
            }
        }

        RemoveTab(tab);

        // Panel D's edit buffer for this tab (if it had one) dies with the tab - see ReleaseFileTab.
        // Runs for every kind so the hook has exactly one call site; the window's own lookup is what
        // decides whether there is anything to release.
        ReleaseFileTab?.Invoke(tab);

        // A File/GitChange tab has no PtySession/registry registration behind it at all - nothing
        // for the host to close, and panel A's refresh (TabClosed) has no row keyed on a filesystem
        // path anyway. A Shell tab DOES have one (see TabViewModel.HasPtySession) and closes through
        // the host exactly like a Session tab - the only difference is which child process dies.
        if (!tab.HasPtySession)
        {
            return;
        }

        TabClosed?.Invoke(this, tab.TabId);

        // CloseAsync never throws and reports failures as data (PtyCloseResult); there is nothing
        // actionable for the tab strip in the result today - the tab is gone either way, and a
        // force-kill/failed-kill is the registry's own concern (and its logging surface, P3-T4).
        await _host.CloseAsync(tab.TabId).ConfigureAwait(true);
    }

    /// <summary>
    /// Raised right after a tab is removed from the strip (before the underlying session is actually
    /// torn down). Panel A derives its rows purely from on-disk transcript files (never from whether
    /// a tab is open - see <see cref="RootsPanelViewModel"/>'s remarks), so closing a tab should never
    /// make its row vanish; this exists purely so Program.cs's composition root can force an
    /// immediate panel-A refresh instead of leaving the row's IsRunning state stale until the next
    /// telemetry tick - the same reasoning as MainWindow.RemoveSession_Click's own refresh call.
    /// </summary>
    public event EventHandler<string>? TabClosed;

    /// <summary>String overload for call sites that only have the id (e.g. a keyboard shortcut or a
    /// scripted verification), matching the task's <c>CloseTab(tabId)</c> shape.</summary>
    public Task CloseTabAsync(string tabId) => CloseTabAsync(Find(tabId));

    /// <summary>
    /// P4-T5: kills the tab's session (through <see cref="IPtySessionHost.CloseAsync"/>, exactly the same
    /// graceful-then-forced teardown <see cref="CloseTabAsync(TabViewModel?)"/> uses - P3-T2/P3-T4's
    /// mechanism is reused verbatim, nothing about it is reimplemented here) but, unlike
    /// <see cref="CloseTabAsync(TabViewModel?)"/>, deliberately does <b>not</b> remove the tab: it stays in
    /// the strip with its scrollback frozen and an exit banner, indistinguishable from a session that
    /// happened to end on its own (see <see cref="MarkEnded"/>) - "stopped by the user" and "ended by
    /// itself" are the same state as far as the rest of this app is concerned. A no-op for a tab that has
    /// already ended, or whose session is not (or no longer) registered.
    /// </summary>
    [RelayCommand]
    public async Task StopTabAsync(TabViewModel? tab)
    {
        if (tab is null || tab.HasEnded || !tab.HasPtySession)
        {
            return;
        }

        _stopping.Add(tab.TabId);
        var result = await _host.CloseAsync(tab.TabId).ConfigureAwait(true);
        if (result.Outcome == PtyCloseOutcome.NotFound)
        {
            // Nothing was actually closed, so no SessionEnded notification will ever arrive to consume
            // this flag - leaving it would leak it forever (harmlessly, but pointlessly).
            _stopping.Remove(tab.TabId);
        }
    }

    /// <summary>
    /// Flips <paramref name="tab"/>'s <see cref="TabViewModel.IsPreviewMode"/> - the FILE/GIT tab
    /// header's markdown-preview toggle button (only visible when
    /// <see cref="TabViewModel.IsMarkdown"/>). The tab whose button was clicked is the one shown: the
    /// selected tab is re-rendered through <see cref="ShowFileAsync"/>, any other one is selected, which
    /// renders it the same way. A button inside a tab header does not select the tab by itself.
    /// </summary>
    [RelayCommand]
    public void ToggleMarkdownPreview(TabViewModel? tab)
    {
        if (tab is null)
        {
            return;
        }

        tab.IsPreviewMode = !tab.IsPreviewMode;

        if (ReferenceEquals(SelectedTab, tab))
        {
            LastAttach = ShowFileSafelyAsync(tab);
        }
        else
        {
            SelectedTab = tab;
        }
    }

    /// <summary>
    /// Writes <paramref name="tab"/>'s unsaved edits back to disk - the FILE/GIT tab header's Save
    /// button (T7) and Ctrl+S (wired in <c>MainWindow.xaml</c>'s <c>Window.InputBindings</c>). A no-op
    /// unless <paramref name="tab"/> is both editable and actually dirty: nothing to write for a
    /// read-only tab, and re-writing a clean file would be a pointless disk hit (and, if something else
    /// changed it underneath, a needless conflict). Stays UI-framework-agnostic - the actual write goes
    /// through <see cref="SaveFileAsync"/>, exactly the delegate-hook pattern <see cref="ShowFileAsync"/>
    /// already establishes, so this class never touches AvalonEdit or the filesystem directly.
    /// </summary>
    [RelayCommand]
    public async Task SaveTabAsync(TabViewModel? tab)
    {
        if (tab is null || !tab.IsEditable || !tab.IsDirty)
        {
            return;
        }

        var save = SaveFileAsync;
        if (save is null)
        {
            return;
        }

        await save(tab).ConfigureAwait(true);
    }

    /// <summary>
    /// Reverts <paramref name="tab"/>'s edit buffer to what is on disk - the FILE/GIT tab header's
    /// Discard button (T7). Same guard, and the same delegate-hook posture, as
    /// <see cref="SaveTabAsync"/> - the actual re-read/replace happens through
    /// <see cref="DiscardFileAsync"/>.
    /// </summary>
    [RelayCommand]
    public async Task DiscardTabChangesAsync(TabViewModel? tab)
    {
        if (tab is null || !tab.IsEditable || !tab.IsDirty)
        {
            return;
        }

        var discard = DiscardFileAsync;
        if (discard is null)
        {
            return;
        }

        await discard(tab).ConfigureAwait(true);
    }

    /// <summary>
    /// Reconciles the strip against the registry: adds a tab for any registered tabId that has none (e.g.
    /// a session registered by another code path, or one that existed before this ViewModel was built),
    /// and marks as ended any running tab whose session is no longer registered. Never invents registry
    /// state - the registry is always the source of truth, this is a projection of it.
    /// </summary>
    public void SyncFromHost()
    {
        var live = new HashSet<string>(_host.TabIds(), StringComparer.OrdinalIgnoreCase);

        foreach (var tabId in live.Where(id => Find(id) is null).ToArray())
        {
            var tab = new TabViewModel(tabId, string.Empty);
            Tabs.Add(tab);
        }

        // File/GitChange tabs are never in the registry's own live set (they have no PtySession
        // behind them at all - see TabViewModel.HasPtySession) - without this guard, every open one
        // would be marked "ended" on the very next reconciliation. Shell tabs DO have one and are
        // reconciled exactly like Session tabs.
        foreach (var tab in Tabs.Where(t => t.HasPtySession && !t.HasEnded && !live.Contains(t.TabId)).ToArray())
        {
            MarkEnded(tab, null);
        }

        OnPropertyChanged(nameof(IsEmpty));
        SelectedTab ??= Tabs.FirstOrDefault(t => !t.HasEnded);
    }

    /// <summary>
    /// Re-derives the focused session id for the currently selected tab from Claude Code's own
    /// per-pid status file, and re-broadcasts it if it has drifted away from the tabId this class
    /// broadcast at selection time.
    ///
    /// <para><b>Why this exists.</b> <see cref="ISessionSelectionService.FocusedSessionId"/> - and
    /// therefore panel A's highlight - is written as <c>tabId</c> on every selection change (see
    /// <see cref="OnSelectedTabChanged"/>), because a tabId <i>is</i> the <c>--session-id</c> Claude Code
    /// was launched or resumed with. That equivalence holds only until the user types <c>/clear</c> (or
    /// <c>/compact</c>) in that terminal: Claude Code itself starts a brand-new transcript under a new
    /// session id on the very same pid, and nothing about the pty (tabId, pid, registration) changes to
    /// tell Accel this happened - the old tabId keeps being broadcast as focused, panel A's live-scanned
    /// tree shows the new session id as a wholly separate, never-focused row, and the resumed tab looks
    /// permanently disconnected from whatever the terminal is now actually running.
    /// <c>~/.claude/sessions/&lt;pid&gt;.json</c> is Claude Code's own live status file for that pid, and
    /// its <c>sessionId</c> field is exactly what changes the instant <c>/clear</c> takes effect - the
    /// same file <see cref="Orchestration.SlashCommandDriver"/> already polls to gate slash-command
    /// injection. Polling it here for the selected tab only (not every tab) keeps the cost to at most
    /// one file read per tick, matching this codebase's existing per-pid status-file read pattern.</para>
    /// </summary>
    internal void PollFocusedSessionId()
    {
        if (_disposed)
        {
            return;
        }

        var tab = SelectedTab;
        if (tab is null || tab.HasEnded || !tab.HasPtySession)
        {
            return;
        }

        int? pid = _host.TryGetProcessId(tab.TabId);
        if (pid is not { } processId)
        {
            return;
        }

        var snapshot = _statusReader(processId);
        string? currentSessionId = snapshot?.SessionId;
        if (string.IsNullOrEmpty(currentSessionId))
        {
            return;
        }

        _dispatcher.Post(() =>
        {
            if (_disposed || !ReferenceEquals(SelectedTab, tab))
            {
                // The tab was closed, or selection moved on, while this hopped threads - applying a
                // stale resolution now would clobber whatever OnSelectedTabChanged has since written.
                return;
            }

            Focus(currentSessionId);
        });
    }

    private async Task AttachSafelyAsync(string tabId)
    {
        try
        {
            var attach = AttachTerminalAsync;
            if (attach is not null)
            {
                // Awaited, so this measures the round trip to the page (not time the UI thread was held).
                using (UiPerf.Measure("tab attach round trip (ExecuteScript)", thresholdMs: 150))
                {
                    await attach(tabId).ConfigureAwait(true);
                }
            }
        }
        catch
        {
            // Same posture as P2-T5b's original attach call site: a failed attach (WebView2 not ready,
            // the route gone) must not corrupt selection state or crash the UI thread. The session stays
            // registered and the user can reselect the tab to retry.
        }
    }

    private async Task ShowFileSafelyAsync(TabViewModel tab)
    {
        try
        {
            var show = ShowFileAsync;
            if (show is not null)
            {
                await show(tab).ConfigureAwait(true);
            }
        }
        catch
        {
            // Same posture as AttachSafelyAsync/DetachSafelyAsync: a failed read/render (file deleted,
            // permission denied) must not corrupt selection state or crash the UI thread. The tab stays
            // open and the user can reselect it to retry.
        }
    }

    private async Task DetachSafelyAsync()
    {
        try
        {
            var detach = DetachTerminalAsync;
            if (detach is not null)
            {
                await detach().ConfigureAwait(true);
            }
        }
        catch
        {
            // Same posture as AttachSafelyAsync: a failed detach (WebView2 not ready, already
            // disposed) must not crash the UI thread - panel D is left showing whatever it last did,
            // which is no worse than before this hook existed.
        }
    }

    /// <summary>
    /// The registry's self-exit/teardown notification. <see cref="PtySessionExitReason.ChildExited"/>
    /// means the session ended by itself, so the tab is kept and flagged (never silently removed - the
    /// user needs to see that it ended and why). <see cref="PtySessionExitReason.TornDown"/> means Accel
    /// closed it, in which case <see cref="CloseTabAsync"/> already removed the tab and this is a no-op.
    /// </summary>
    private void OnSessionEnded(object? sender, PtySessionEndedEventArgs e) => _dispatcher.Post(() =>
    {
        if (_disposed)
        {
            return;
        }

        var tab = Find(e.TabId);
        if (tab is null)
        {
            return;
        }

        if (e.Reason == PtySessionExitReason.TornDown)
        {
            // Both CloseTabAsync and StopTabAsync produce this same reason - _stopping is the only signal
            // that distinguishes "the user asked to stop this one (keep it, mark it ended)" from "the
            // user closed this one (remove it)"; see _stopping's own remarks.
            if (_stopping.Remove(e.TabId))
            {
                MarkEnded(tab, e.ExitCode);
            }
            else
            {
                RemoveTab(tab);
            }

            return;
        }

        MarkEnded(tab, e.ExitCode);
    });

    private void MarkEnded(TabViewModel tab, int? exitCode)
    {
        tab.ExitCode = exitCode;
        tab.HasEnded = true;

        // An ended tab keeps its scrollback but must not keep the focus: panels B/E (and panel A's
        // highlight) would otherwise stay pointed at a session that no longer exists. Move to another
        // live tab if there is one, else clear the focus.
        if (ReferenceEquals(SelectedTab, tab))
        {
            SelectedTab = Tabs.FirstOrDefault(t => !t.HasEnded && !ReferenceEquals(t, tab));
        }
    }

    /// <summary>
    /// Drag-reorder of panel C's strip: moves <paramref name="tab"/> to the slot currently held by
    /// <paramref name="target"/>. Order is presentation only - selection is untouched (the same
    /// <see cref="TabViewModel"/> instance stays selected) and so is every PTY session.
    /// </summary>
    public void MoveTab(TabViewModel tab, TabViewModel target)
    {
        int from = Tabs.IndexOf(tab);
        int to = Tabs.IndexOf(target);
        if (from < 0 || to < 0 || from == to)
        {
            return;
        }

        Tabs.Move(from, to);
    }

    private void RemoveTab(TabViewModel tab)
    {
        int index = Tabs.IndexOf(tab);
        if (index < 0)
        {
            return;
        }

        bool wasSelected = ReferenceEquals(SelectedTab, tab);
        Tabs.RemoveAt(index);
        OnPropertyChanged(nameof(IsEmpty));

        if (!wasSelected)
        {
            return;
        }

        // A file, diff or preview goes back to the session it belongs to. Otherwise the neighbour (the usual
        // tab-strip behaviour).
        SelectedTab = Tabs.Count == 0
            ? null
            : (tab.HasPtySession ? null : FindContextTab(tab, index)) ?? Tabs[Math.Min(index, Tabs.Count - 1)];
    }

    /// <summary>The session or terminal the user is working in: the selected tab, or the one the selected file,
    /// diff or preview was opened from.</summary>
    private string? SelectedContextTabId() =>
        SelectedTab is null ? null : SelectedTab.HasPtySession ? SelectedTab.TabId : SelectedTab.OriginTabId;

    /// <summary>
    /// The live session or terminal tab a closed file tab belongs to: the one it was opened from when that is in
    /// the same project, else the project's nearest one (sessions first), else the one it was opened from.
    /// </summary>
    private TabViewModel? FindContextTab(TabViewModel closed, int closedIndex)
    {
        var origin = closed.OriginTabId is null ? null : Find(closed.OriginTabId);
        if (origin is { HasEnded: true })
        {
            origin = null;
        }

        if (string.IsNullOrEmpty(closed.ProjectPath)
            || (origin is not null && ProjectPaths.AreSame(origin.ProjectPath, closed.ProjectPath)))
        {
            return origin;
        }

        var nearest = Tabs
            .Select((t, i) => (Tab: t, Index: i))
            .Where(x => x.Tab.HasPtySession && !x.Tab.HasEnded && ProjectPaths.AreSame(x.Tab.ProjectPath, closed.ProjectPath))
            .OrderBy(x => x.Tab.Kind == TabKind.Session ? 0 : 1)
            .ThenBy(x => x.Index < closedIndex ? closedIndex - x.Index : Tabs.Count + x.Index)
            .Select(x => x.Tab)
            .FirstOrDefault();

        return nearest ?? origin;
    }

    private TabViewModel? Find(string tabId) =>
        Tabs.FirstOrDefault(t => string.Equals(t.TabId, tabId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Updates an already-open tab's title in place - used after a successful <c>/rename</c>
    /// (see MainWindow's <c>RenameSession_Click</c>) so the tab strip picks up the new name immediately
    /// rather than waiting for panel A's next telemetry tick. A no-op if <paramref name="tabId"/> isn't
    /// currently open.</summary>
    public void RenameTab(string tabId, string newTitle)
    {
        if (Find(tabId) is { } tab)
        {
            tab.Title = newTitle;
        }
    }

    /// <summary>Unsubscribes from the registry. Deliberately does <b>not</b> close any session: the
    /// registry owns those, and app-exit teardown is P3-T4's <c>CloseAllAsync</c>/<c>Dispose</c>.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _host.SessionEnded -= OnSessionEnded;
        _statusPollTimer?.Dispose();
    }
}
