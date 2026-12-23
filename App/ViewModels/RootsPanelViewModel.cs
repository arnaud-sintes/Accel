namespace Accel.App.ViewModels;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Accel.App.Services;
using Accel.Cli;
using Accel.Metrics;

/// <summary>What a <see cref="RootsPanelNodeViewModel"/> represents - the WPF equivalent of the
/// three <c>Build*TreeNode</c> helpers in <c>MonitorForm</c>, plus the "(no sessions)" placeholder
/// row it synthesizes for an empty root.</summary>
public enum RootsPanelNodeKind
{
    Root,
    Session,
    Placeholder,

    /// <summary>A parent folder that is not a root itself, only there to group the roots below it.</summary>
    Folder,
}

/// <summary>
/// One row in panel A's tree. Shape and content come straight from the pure
/// <see cref="MonitorTreeBuilder"/> DTOs (which in turn come from
/// <see cref="RootsTreeBuilder"/>'s <see cref="RootsTreeDto"/>), so the WPF panel and the WinForms
/// window render the same data with the same formatting until CX-T1 retires the latter.
///
/// <para><see cref="Key"/> is the <b>stable</b> identity used to preserve expansion and selection
/// across the full rebuild each telemetry tick performs: root path / session id / agent id, exactly
/// the keys <c>MonitorForm</c> stores in <c>TreeNode.Tag</c> and
/// <see cref="MonitorTreeExpansion"/> matches on. Placeholder rows have an empty key and are
/// therefore never matched - the same rule <see cref="MonitorTreeExpansion"/> applies to degraded
/// nodes.</para>
/// </summary>
public sealed partial class RootsPanelNodeViewModel : ObservableObject
{
    private readonly RootsPanelViewModel? _owner;
    private SessionVisualState _visualState;
    private string _automationDescription = string.Empty;

    public RootsPanelNodeViewModel(
        string key,
        string text,
        RootsPanelNodeKind kind,
        MonitorNodeState state,
        MonitorRowColumns columns,
        RootsPanelViewModel? owner = null,
        bool isFocused = false,
        string projectDir = "",
        long? durationMs = null,
        long? consumedTokens = null,
        DateTime? waitingSinceUtc = null,
        bool isWaiting = false,
        string cwd = "",
        SessionActivity activity = SessionActivity.None,
        Attention? attention = null)
    {
        _attention = attention ?? Attention.None;
        Key = key ?? string.Empty;
        Text = text ?? string.Empty;
        Kind = kind;
        State = state;

        // A running sub-agent is working by definition (a live agent row exists only while it is); a session's
        // activity comes from the tree. Anything else has nothing to indicate.
        Activity = kind switch
        {
            RootsPanelNodeKind.Session => state == MonitorNodeState.Live ? activity : SessionActivity.None,
            _ => SessionActivity.None,
        };
        Columns = columns ?? MonitorRowColumns.Empty;
        ProjectDir = projectDir ?? string.Empty;
        Cwd = cwd ?? string.Empty;
        DurationMs = durationMs;
        ConsumedTokens = consumedTokens;
        _owner = owner;
        _isFocused = isFocused;
        WaitingSinceUtc = waitingSinceUtc;
        _isWaiting = isWaiting;

        _visualState = SessionVisualStateResolver.Resolve(IsRunning, IsFocused);

        ModelBadge = Kind == RootsPanelNodeKind.Session && !string.IsNullOrEmpty(Columns.Model)
            ? ModelBadgeTable.Resolve(Columns.Model)
            : ModelBadge.Unmatched;
        ShowModelBadge = Kind == RootsPanelNodeKind.Session;
        ModelVersion = ShowModelBadge ? ModelVersionLabel.From(Columns.Model) : string.Empty;

        EffortLevel = ShowModelBadge ? EffortBarLevel.Resolve(Columns.Effort) : 0;
        ShowEffortBars = ShowModelBadge && ModelEffortTable.SupportsEffort(ModelBadge, Columns.Effort);

        _automationDescription = BuildAutomationDescription();
        TooltipText = BuildTooltipText();
    }

    private readonly Attention _attention;

    /// <summary>Why this session needs the user now. A finished or failed turn stops counting once viewed
    /// (<see cref="IsWaiting"/>); a pending prompt counts until it is answered.</summary>
    public AttentionKind Need =>
        Kind != RootsPanelNodeKind.Session ? AttentionKind.None
        : _attention.Kind == AttentionKind.Blocked ? AttentionKind.Blocked
        : !IsWaiting ? AttentionKind.None
        : _attention.Kind == AttentionKind.Failed ? AttentionKind.Failed
        : AttentionKind.Finished;

    /// <summary>What the "needs you" list says about this session.</summary>
    public Attention NeedDetail => _attention;

    public bool IsBlocked => Need == AttentionKind.Blocked;

    /// <summary>The amber outline of a finished turn.</summary>
    public bool IsFinishedUnseen => Need == AttentionKind.Finished;

    /// <summary>Stable id (root path / session id / agent id); empty for placeholder rows.</summary>
    public string Key { get; }

    /// <summary>The single-line label, identical to the WinForms row text (id/model/effort/context
    /// baked in for session/agent rows, "(N sessions, M running)" baked in for a root). Kept only for
    /// the WinForms/CLI parity tests and as <see cref="DisplayText"/>'s fallback - the tree itself
    /// renders <see cref="DisplayText"/>.</summary>
    public string Text { get; }

    /// <summary>What the tree actually shows for this row: just the plain name (
    /// <see cref="Columns"/>'s Name column) for a root's directory path or a session's display name -
    /// none of <see cref="Text"/>'s baked-in id/model/effort/context/session-count decoration, which
    /// now lives in <see cref="TooltipText"/> instead. Agent/placeholder rows keep rendering the full
    /// <see cref="Text"/> unchanged: an agent's <see cref="MonitorRowColumns.Name"/> can be empty (an
    /// unnamed agent), where falling back to the plain name would render a blank row.</summary>
    public string DisplayText => NestedLabel ?? Kind switch
    {
        RootsPanelNodeKind.Root or RootsPanelNodeKind.Session when !string.IsNullOrEmpty(Columns.Name) => Columns.Name,
        _ => Text,
    };

    /// <summary>What a folder row nested under another one shows: its path below that row (see
    /// <see cref="FolderTree"/>). Null for a top-level row. Set while the tree is built, before the row is shown.</summary>
    internal string? NestedLabel { get; set; }

    /// <summary>A root or grouping folder: a row that can hold other folders.</summary>
    internal bool IsFolderRow => Kind is RootsPanelNodeKind.Root or RootsPanelNodeKind.Folder;

    /// <summary>Every session row of this folder and of every folder below it.</summary>
    private IEnumerable<RootsPanelNodeViewModel> SessionsInTree =>
        Children.SelectMany(c => c.IsFolderRow ? c.SessionsInTree : c.Kind == RootsPanelNodeKind.Session ? [c] : []);

    /// <summary>A name drawn faded: a closed session, or a folder with no open session at any depth.</summary>
    public bool IsDimmed => Kind == RootsPanelNodeKind.Session ? !IsRunning
        : IsFolderRow && !SessionsInTree.Any(n => n.IsRunning);

    /// <summary>The most urgent need a collapsed folder hides.</summary>
    public AttentionKind FolderNeed => IsFolderRow && !IsExpanded
        ? SessionsInTree.Select(n => n.Need).DefaultIfEmpty(AttentionKind.None).Max()
        : AttentionKind.None;

    /// <summary>Whether a collapsed folder hides a session that needs the user.</summary>
    public bool FolderNeedsYou => FolderNeed != AttentionKind.None;

    /// <summary>
    /// What a collapsed folder says about the sessions it hides: idle (amber) when one is waiting for the user,
    /// else working when one is busy, else a command still running, else idle when one is waiting for its next prompt, else nothing. An
    /// expanded folder shows nothing, its rows speak for themselves.
    /// </summary>
    public SessionActivity FolderActivity
    {
        get
        {
            if (!IsFolderRow || IsExpanded)
            {
                return SessionActivity.None;
            }

            if (FolderNeedsYou)
            {
                return SessionActivity.Idle;
            }

            var sessions = SessionsInTree.ToList();
            return sessions.Any(n => n.Activity == SessionActivity.Working) ? SessionActivity.Working
                : sessions.Any(n => n.Activity == SessionActivity.Shell) ? SessionActivity.Shell
                : sessions.Any(n => n.Activity == SessionActivity.Idle) ? SessionActivity.Idle
                : SessionActivity.None;
        }
    }

    internal void NotifyFolderStateChanged()
    {
        OnPropertyChanged(nameof(IsDimmed));
        OnPropertyChanged(nameof(FolderNeedsYou));
        OnPropertyChanged(nameof(FolderNeed));
        OnPropertyChanged(nameof(FolderActivity));
    }

    public RootsPanelNodeKind Kind { get; }

    /// <summary>Live/Historical/Stale - P1-T4 turns this into glyphs/weights; P1-T2 only carries it.</summary>
    public MonitorNodeState State { get; }

    /// <summary>The six-column projection (ID | Name | Type | Model | Effort | Context) plus the duration and
    /// token figures. Only the last two ever change in place (<see cref="UpdateVolatileFigures"/>).</summary>
    public MonitorRowColumns Columns { get; private set; }

    /// <summary>Working / idle for a running session; working for a running sub-agent; none otherwise. Part of the
    /// panel's content signature, so a change rebuilds the rows.</summary>
    public SessionActivity Activity { get; }

    /// <summary>For <c>MainWindow.xaml</c>'s triggers: the session or agent is busy.</summary>
    public bool IsWorking => Activity == SessionActivity.Working;

    /// <summary>For <c>MainWindow.xaml</c>'s triggers: the session is waiting for its next prompt.</summary>
    public bool IsIdle => Activity == SessionActivity.Idle;

    /// <summary>Whether this row shows an activity indicator at all.</summary>
    public bool HasActivity => Activity != SessionActivity.None;

    /// <summary>
    /// Refreshes the figures that change every tick of a running session - duration and consumed tokens - on an
    /// existing row, without rebuilding it (see <see cref="RootsPanelViewModel.Rebuild"/>). They appear only in the
    /// tooltip, which is why they can be patched in place while everything the row actually draws is compared by
    /// signature.
    /// </summary>
    internal void UpdateVolatileFigures(MonitorRowColumns columns, long? durationMs, long? consumedTokens)
    {
        if (Columns == columns && DurationMs == durationMs && ConsumedTokens == consumedTokens)
        {
            return;
        }

        Columns = columns;
        DurationMs = durationMs;
        ConsumedTokens = consumedTokens;
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(TokensText));

        string tooltip = BuildTooltipText();
        if (!string.Equals(tooltip, TooltipText, StringComparison.Ordinal))
        {
            TooltipText = tooltip;
            OnPropertyChanged(nameof(TooltipText));
        }
    }

    /// <summary>
    /// The transcript's project slug (empty for root/agent/placeholder rows) - carried through from
    /// <see cref="MonitorSessionNode.ProjectDir"/> purely so P4-T4's "Remove session" action can resolve
    /// <c>projects/&lt;slug&gt;/&lt;sessionId&gt;[.jsonl]</c> (<see cref="SessionRemover.Plan"/>'s
    /// <c>projectDir</c> parameter) without a second disk scan.
    /// </summary>
    public string ProjectDir { get; }

    /// <summary>
    /// The session's own recorded working directory (<see cref="MonitorSessionNode.Cwd"/> -> the
    /// transcript head's <c>cwd</c>), empty for root/agent/placeholder rows and for a session whose
    /// transcript never recorded one. <b>Not</b> the same thing as <see cref="ProjectDir"/>, which is
    /// a <c>~/.claude/projects</c> slug and is not a usable filesystem path.
    ///
    /// <para>This is what "Resume session" launches <c>claude</c> in
    /// (<see cref="RootsPanelViewModel.ResolveWorkingDirectoryFor"/>): the owning root row's key is
    /// the wrong answer for a session under the synthetic "(unattributed)" root, because that key is
    /// the literal label <c>"(unattributed)"</c>, not a directory. Unvalidated here - callers go
    /// through <see cref="RootsPanelViewModel.ResolveWorkingDirectoryFor"/>, which is the one place
    /// that checks the directory still exists.</para>
    /// </summary>
    public string Cwd { get; }

    /// <summary>Raw, unformatted duration/consumed-tokens values behind
    /// <see cref="DurationText"/>/<see cref="TokensText"/> - null for rows with no data (root/
    /// placeholder rows, or a session/agent whose start time couldn't be resolved), distinct
    /// from a real <c>0</c>, mirroring <see cref="MonitorSessionNode"/>/<see cref="MonitorAgentNode"/>.</summary>
    public long? DurationMs { get; private set; }

    /// <summary>See <see cref="DurationMs"/>.</summary>
    public long? ConsumedTokens { get; private set; }

    /// <summary>The already-formatted duration string (e.g. "7m 04s", or "—" when unknown) - binding
    /// symmetry with the existing <see cref="Columns"/>-derived surface.</summary>
    public string DurationText => Columns.Duration;

    /// <summary>The already-formatted consumed-tokens string (e.g. "148.2K", or "—" when unknown).</summary>
    public string TokensText => Columns.Tokens;

    /// <summary>Whether this row currently represents a live/running session or agent - the
    /// "IsRunning" half of P1-T4 / locked-in decision 9's IsRunning x IsFocused visual-state axis.
    /// Derived from <see cref="State"/>: both <see cref="MonitorNodeState.Historical"/> and
    /// <see cref="MonitorNodeState.Stale"/> collapse onto "not running" for this axis - only
    /// <see cref="MonitorNodeState.Live"/> counts as running.</summary>
    public bool IsRunning => State == MonitorNodeState.Live;

    /// <summary>
    /// The "IsFocused" half of the same axis - <b>wired for real as of P3-T1</b>: it is
    /// <c>Key == ISessionSelectionService.FocusedSessionId</c> (case-insensitive), pushed in by
    /// <see cref="RootsPanelViewModel"/> both at construction and whenever the selection service
    /// broadcasts a change. Only session rows can ever match, since the focused id is a session GUID.
    ///
    /// <para>Setting it re-derives <see cref="VisualState"/> and <see cref="AutomationDescription"/> and
    /// raises change notifications for both, so panel A's four-state style (and its screen-reader text)
    /// follow a selection change live, without a full tree rebuild. Panel C's <c>TabsViewModel</c> remains
    /// the only writer of the selection itself; this setter is a projection of it, not a second
    /// authority.</para>
    /// </summary>
    [ObservableProperty]
    private bool _isFocused;

    partial void OnIsFocusedChanged(bool value)
    {
        VisualState = SessionVisualStateResolver.Resolve(IsRunning, value);
        AutomationDescription = BuildAutomationDescription();
    }

    /// <summary>
    /// The most recent <c>Stop</c>-hook timestamp for this session (only ever set for
    /// <see cref="RootsPanelNodeViewModel.Kind"/> <see cref="RootsPanelNodeKind.Session"/>) - null
    /// when the session has never gone through a Stop event, or when this row isn't a session row
    /// at all. Purely a raw value carried through from <see cref="MonitorSessionNode.WaitingSinceUtc"/>
    /// so <see cref="RootsPanelViewModel"/>'s acknowledgment tracking can compare it against the
    /// last-focused timestamp without a second lookup back into the tree DTO.
    /// </summary>
    public DateTime? WaitingSinceUtc { get; }

    /// <summary>
    /// Set by <see cref="RootsPanelViewModel"/> at build time (unlike <see cref="IsFocused"/>, this is
    /// not itself re-derived on a focus change - see <see cref="RootsPanelViewModel.ApplyFocus"/>,
    /// which flips it straight to false the instant this row becomes focused, without waiting for the
    /// next full rebuild): true while this session has a <see cref="WaitingSinceUtc"/> timestamp the
    /// user has not yet acknowledged by focusing this row's tab - the TODO's "highlighted until the
    /// user focuses the tab" behaviour. Drives <c>MainWindow.xaml</c>'s row-highlight trigger.
    /// </summary>
    [ObservableProperty]
    private bool _isWaiting;

    partial void OnIsWaitingChanged(bool value)
    {
        OnPropertyChanged(nameof(Need));
        OnPropertyChanged(nameof(IsFinishedUnseen));
    }

    /// <summary>Glyph/weight/colour/automation-name for this row's current IsRunning x IsFocused
    /// combination - see <see cref="SessionVisualStateResolver"/>. Re-derived when
    /// <see cref="IsFocused"/> changes (<see cref="IsRunning"/> only ever changes via a rebuild, which
    /// creates fresh nodes).</summary>
    public SessionVisualState VisualState
    {
        get => _visualState;
        private set => SetProperty(ref _visualState, value);
    }

    /// <summary>The letter-in-chip model badge (O/S/H/F/?) for this row, per
    /// <see cref="ModelBadgeTable"/> - only meaningful for <see cref="RootsPanelNodeKind.Session"/>
    /// and <see cref="RootsPanelNodeKind.Agent"/> rows; see <see cref="ShowModelBadge"/>.</summary>
    public ModelBadge ModelBadge { get; }

    /// <summary>Whether a model badge should render for this row at all (root/placeholder rows
    /// never have a model).</summary>
    public bool ShowModelBadge { get; }

    /// <summary>1-4 stacked signal bars representing effort level (0 = unknown/unset), per
    /// <see cref="EffortBarLevel"/>.</summary>
    public int EffortLevel { get; }

    /// <summary>Whether the effort-bar badge should render for this row at all - false for a
    /// placeholder/root row (no model at all) or a Haiku row (a model family with no effort concept,
    /// per <see cref="ModelEffortTable"/>).</summary>
    public bool ShowEffortBars { get; }

    /// <summary>"5.6", shown right of the model badge; empty when the row's model names no version.</summary>
    public string ModelVersion { get; }

    /// <summary>Accessible text description of this row's state, for
    /// <c>AutomationProperties.Name</c> - never rely on colour alone for accessibility (P1-T4's
    /// hard requirement), so screen readers get the same running/focused information sighted
    /// users get from the glyph/weight/colour.</summary>
    public string AutomationDescription
    {
        get => _automationDescription;
        private set => SetProperty(ref _automationDescription, value);
    }

    /// <summary>Hover tooltip text: id, model, effort, and context-window size, all already
    /// available on <see cref="Columns"/> (e.g. "Session 5604b0d8… — Sonnet 5 — effort=high — 12.3%
    /// of 1M (assumed)") - the detail <see cref="DisplayText"/> deliberately no longer bakes into the
    /// row's own label.</summary>
    public string TooltipText { get; private set; }

    public ObservableCollection<RootsPanelNodeViewModel> Children { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderActivity))]
    [NotifyPropertyChangedFor(nameof(FolderNeedsYou))]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Whether the search box's current text matches this row or any descendant - see
    /// <see cref="RootsPanelViewModel.ApplyFilter"/>. Defaults to true (every row visible) so a
    /// panel with no search text active never needs to touch this at all.</summary>
    [ObservableProperty]
    private bool _isVisible = true;

    partial void OnIsSelectedChanged(bool value) => _owner?.OnNodeSelectionChanged(this, value);

    /// <summary>Whether this root row is one of the user's favorite folders (always false for other rows).</summary>
    [ObservableProperty]
    private bool _isFavorite;

    partial void OnIsFavoriteChanged(bool value) => AutomationDescription = BuildAutomationDescription();

    private string BuildAutomationDescription()
    {
        string kindLabel = Kind switch
        {
            RootsPanelNodeKind.Root => "Root",
            RootsPanelNodeKind.Session => "Session",
            RootsPanelNodeKind.Folder => "Folder",
            _ => "Row",
        };

        // The working/idle state is spoken, not only drawn (the indicator is colour + shape + motion; this is the text).
        string activity = Activity switch
        {
            SessionActivity.Working => " Working.",
            SessionActivity.Shell => " Running a command.",
            SessionActivity.Idle => " Idle.",
            _ => string.Empty,
        };

        return Kind == RootsPanelNodeKind.Session
            ? $"{kindLabel}: {Text}. {VisualState.AutomationName}.{activity}"
            : $"{kindLabel}: {Text}.{(IsFavorite ? " Favorite." : string.Empty)}";
    }

    private string BuildTooltipText()
    {
        if (!ShowModelBadge || string.IsNullOrEmpty(Columns.Id))
        {
            return Text;
        }

        string model = string.IsNullOrEmpty(Columns.Model) ? "unknown-model" : Columns.Model;
        string effort = string.IsNullOrEmpty(Columns.Effort) ? "?" : Columns.Effort;

        string tooltip = string.IsNullOrEmpty(Columns.Context)
            ? $"Session {Columns.Id} — {model} — effort={effort}"
            : $"Session {Columns.Id} — {model} — effort={effort} — {Columns.Context}";

        // Appended only when there is actual data - "" (root/placeholder rows built with the
        // legacy 6-arg MonitorRowColumns constructor) and the formatted "no data" em dash
        // (MonitorTreeBuilder.FormatDuration/FormatTokenCount's null -> "—") both mean "nothing
        // to show" here, so the tooltip string for a row without duration/tokens data is
        // byte-for-byte unchanged - a compatibility guarantee pinned by RootsPanelViewModelTests.
        const string noData = "—";
        if (!string.IsNullOrEmpty(Columns.Duration) && Columns.Duration != noData)
        {
            tooltip += $" — {Columns.Duration}";
        }

        if (!string.IsNullOrEmpty(Columns.Tokens) && Columns.Tokens != noData)
        {
            tooltip += $" — {Columns.Tokens}";
        }

        // Appended only for a row that has an activity, so every other row's tooltip is byte-for-byte unchanged.
        if (Activity == SessionActivity.Working)
        {
            tooltip += " — working";
        }
        else if (Activity == SessionActivity.Shell)
        {
            tooltip += " — running a command";
        }
        else if (Activity == SessionActivity.Idle)
        {
            tooltip += " — idle";
        }

        return tooltip;
    }

    public override string ToString() => Text;
}

/// <summary>
/// Panel A's ViewModel (P1-T2): a read-only tree of every configured root, the sessions found under
/// it, and each live session's live sub-agents - fed exclusively by <see cref="ITelemetryFeed"/>.
///
/// <para><b>No direct event wiring:</b> this class never touches <see cref="SessionState.Changed"/>,
/// a <c>FileSystemWatcher</c>, a timer, or <c>HttpClient</c>. It receives whole
/// <see cref="RootsTreeDto"/> snapshots from the feed (already debounced at 250 ms and already
/// marshalled onto the UI thread) and additionally posts its own handler through the same
/// <see cref="IUiThreadDispatcher"/> so that even a feed double that publishes off-thread cannot
/// mutate the <see cref="ObservableCollection{T}"/>s from the wrong thread.</para>
///
/// <para><b>Rebuild semantics are <c>MonitorForm.RenderTree</c>'s, not an approximation of them:</b>
/// each snapshot is turned into a <c>MonitorTree</c> by the same
/// <see cref="MonitorTreeBuilder.Build"/>; the currently-expanded stable keys and the selected
/// stable key are captured <i>before</i> the collections are cleared; the rebuilt tree's
/// re-expansion set is computed by the same pure
/// <see cref="MonitorTreeExpansion.ComputeKeysToExpand"/> unioned with
/// <see cref="MonitorTreeExpansion.ComputeDefaultExpansionForNewKeys"/> against the same
/// ever-seen-keys set (so a first-time-seen live node auto-expands exactly once, and a user's
/// deliberate collapse of a still-live session is never refought); and the previous selection is
/// re-applied by key lookup, silently dropped if that node no longer exists. Scroll position is the
/// one thing not restored: WPF's <c>TreeView</c> has no <c>TopNode</c> equivalent to key on, and
/// P1-T4 owns panel A's presentation.</para>
/// </summary>
public sealed partial class RootsPanelViewModel : ObservableObject, IDisposable
{
    private readonly ITelemetryFeed _feed;
    private readonly IUiThreadDispatcher _dispatcher;

    /// <summary>Every stable key this ViewModel instance has ever rendered - the exact role of
    /// <c>MonitorForm._everSeenKeys</c>, including its "only ever grows, one instance per window"
    /// lifetime.</summary>
    private readonly HashSet<string> _everSeenKeys = new(StringComparer.Ordinal);

    /// <summary>
    /// Per-session id, the <see cref="MonitorSessionNode.WaitingSinceUtc"/> value that was already
    /// "seen" by the user focusing that session's tab - the TODO's "highlighted until the user
    /// focuses the tab" acknowledgment. Persisted across rebuilds (every <see cref="Rebuild"/>
    /// creates brand-new node instances, so this cannot live on the node itself) the same way
    /// <see cref="_everSeenKeys"/> is. A session absent from this dictionary, or whose current
    /// <see cref="MonitorSessionNode.WaitingSinceUtc"/> is later than the recorded value, is still
    /// "waiting" - see <see cref="ApplyFocus"/> (which writes into it) and <see cref="BuildSessionNode"/>
    /// (which reads it).
    /// </summary>
    private readonly Dictionary<string, DateTime> _waitingAcknowledgedUtc = new(StringComparer.Ordinal);

    /// <summary>
    /// Every session id currently rendered as <see cref="RootsPanelNodeViewModel.IsWaiting"/> as of
    /// the last <see cref="Rebuild"/> - purely so that rebuild can edge-trigger
    /// <see cref="SessionWaitingForAttention"/> only for a session that just started waiting, rather
    /// than re-raising it every ~2s tick for as long as the session stays unacknowledged.
    /// </summary>
    private readonly HashSet<string> _lastKnownWaitingSessionIds = new(StringComparer.Ordinal);

    /// <summary>Set while <see cref="Rebuild"/> mutates the tree, so the node-driven selection
    /// tracking below doesn't mistake "the old node was thrown away" for "the user changed the
    /// selection" and lose the key we are about to restore.</summary>
    private bool _rebuilding;

    private bool _disposed;

    private readonly IFolderPickerService _folderPicker;
    private readonly IUserConfirmationService _confirmation;
    private readonly string _configPath;

    /// <summary>The favorite root paths, as stored in <c>accel-folders.json</c>.</summary>
    private readonly HashSet<string> _favorites;

    /// <summary>P3-T1's focus signal, read-only (panel C writes it). Null in the pure-scaffolding /
    /// pre-P3 construction paths, in which case every row's <c>IsFocused</c> simply stays false - the
    /// same behaviour this panel had while <c>IsFocused</c> was a stub.</summary>
    private readonly ISessionSelectionService? _selection;

    /// <summary>
    /// P1-T3b's root add/remove commands need a folder picker, a confirmation prompt, and the
    /// <c>accel-folders.json</c> path to mutate - all three are optional constructor parameters
    /// (defaulting to the real dialogs / the real durable-home config path) so every existing
    /// call site, including <c>RootsPanelViewModelTests</c>'s two-argument construction, keeps
    /// compiling unchanged.
    /// </summary>
    public RootsPanelViewModel(
        ITelemetryFeed feed,
        IUiThreadDispatcher dispatcher,
        IFolderPickerService? folderPicker = null,
        IUserConfirmationService? confirmation = null,
        string? configPath = null,
        ISessionSelectionService? selection = null)
    {
        _feed = feed ?? throw new ArgumentNullException(nameof(feed));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _folderPicker = folderPicker ?? new WinFormsFolderPickerService();
        _confirmation = confirmation ?? new MessageBoxConfirmationService();
        _configPath = configPath ?? Accel.Server.RootFoldersConfig.ResolveWritePath();
        _selection = selection;
        _favorites = new HashSet<string>(
            Accel.Server.RootFoldersConfig.LoadFull(new[] { _configPath }).Favorites, StringComparer.OrdinalIgnoreCase);

        _feed.SnapshotAvailable += OnSnapshotAvailable;
        _feed.SnapshotFailed += OnSnapshotFailed;

        // P3-T1: read-only consumer of the selection hub - panel C is the only writer. The
        // subscription is weak (see SessionSelectionService), so a panel that is dropped without
        // Dispose still cannot be resurrected by the service; Dispose unsubscribes anyway.
        _selection?.Subscribe(this, OnFocusedSessionChanged);

        // A feed that already has a snapshot (e.g. Start() was called before this panel was
        // constructed) must not leave the panel blank until the next change signal.
        if (_feed.Latest is { } latest)
        {
            Rebuild(latest);
        }
    }

    /// <summary>The top-level rows. The configured roots are arranged by parent folder (see
    /// <see cref="FolderTree"/>), so most of them sit below another row; the synthetic "(unattributed)" node comes
    /// last when it exists.</summary>
    public ObservableCollection<RootsPanelNodeViewModel> Roots { get; } = new();

    /// <summary>Human-readable feed status, mirroring <c>MonitorForm</c>'s status strip (including
    /// its "Refresh failed: …" text on a failed rebuild) plus the counts that make an
    /// empty-but-working tree distinguishable from a broken one.</summary>
    [ObservableProperty]
    private string _statusText = "Waiting for telemetry…";

    /// <summary>Stable key of the currently selected node (root path / session id / agent id), or
    /// null. Preserved across rebuilds. <see cref="ISessionSelectionService"/> (P3-T1, written only by
    /// panel C) is the authority for the <i>focused</i> session and drives each node's
    /// <see cref="RootsPanelNodeViewModel.IsFocused"/>; this property is only panel A's own tree
    /// selection, which is a different thing (clicking a row does not steal focus from panel C).</summary>
    [ObservableProperty]
    private string? _selectedKey;

    /// <summary>
    /// The filesystem path of the root that <see cref="SelectedKey"/> belongs to - the root's own
    /// path if a root row is selected, or the owning root's path if a session/agent row under it is
    /// selected - or null if nothing is selected or the selection has since disappeared. Root node
    /// keys are already the root's real path (see <see cref="BuildRootNode"/>), so no additional
    /// path resolution is needed.
    ///
    /// <para>Consumed by "Create session" (P2-T6/MainWindow) to default a new session's working
    /// directory to whichever root the user currently has selected in this panel, rather than
    /// making them re-pick a folder that's already visible on screen.</para>
    /// </summary>
    public string? SelectedRootPath => RootPathFor(SelectedKey);

    /// <summary>
    /// The filesystem path of the root that owns <paramref name="key"/> - the general form
    /// <see cref="SelectedRootPath"/> is built on, exposed separately so a caller acting on a specific
    /// row (e.g. P4-T4's "Resume" action, which needs a session row's cwd regardless of whether that
    /// row happens to be the panel's current tree selection) never has to first force a selection change
    /// just to reuse this resolution.
    /// </summary>
    public string? RootPathFor(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        // The nearest folder row at or above the node: roots can sit inside other roots.
        return FindChain(key)?.LastOrDefault(n => n.IsFolderRow)?.Key;
    }

    /// <summary>
    /// The configured root whose folder contains <paramref name="path"/> (the file/folder itself may be
    /// anywhere below it; the longest root wins when roots nest), or null. Matched on the path text, not
    /// the disk, so a path under a root that has since been deleted still resolves. The synthetic
    /// "(unattributed)" node is never a match - its key is a label, not a folder.
    /// </summary>
    public string? RootPathContaining(string? path) =>
        ProjectPaths.LongestContainingRoot(
            path,
            RootRows.Where(r => Path.IsPathRooted(r.Key)).Select(r => r.Key));

    /// <summary>Every configured root's row, wherever it sits in the tree, in display order.</summary>
    private IEnumerable<RootsPanelNodeViewModel> RootRows =>
        EnumerateAll(Roots).Where(n => n.Kind == RootsPanelNodeKind.Root);

    /// <summary>
    /// Selects (and so shows) the root row that hosts <paramref name="path"/> - what clicking a file tab
    /// does, since that tab has no session to focus. Selection only: it never changes the focused
    /// session, which panels B and E follow. Does nothing when no root contains the path, or while a
    /// search filter hides the row (surfacing it would mean clearing what the user typed).
    /// </summary>
    public void SelectRootContaining(string? path)
    {
        string? rootPath = RootPathContaining(path);
        if (rootPath is null)
        {
            return;
        }

        var chain = FindChain(rootPath);
        if (chain is null || !chain[^1].IsVisible)
        {
            return;
        }

        ExpandAncestors(chain);
        chain[^1].IsSelected = true;
    }

    /// <summary>
    /// The first configured root that actually exists on disk, or null if there are none (no roots
    /// configured at all, or every configured root has since been deleted/renamed). Filters out the
    /// synthetic "(unattributed)" root node the same way <see cref="Directory.Exists"/> naturally
    /// would - that placeholder key is never a real path.
    ///
    /// <para>Consumed by "Create session" (P2-T6/MainWindow) as the fallback default working
    /// directory when nothing is selected in this panel (see <see cref="SelectedRootPath"/>) - never
    /// leave a new session's working directory unset, since that has <c>claude</c> inherit Accel's
    /// own process directory (its build output folder) as the child's cwd, which is neither a
    /// meaningful project root nor a folder the user has ever seen or trusted, and Claude Code's
    /// first-run trust prompt then blocks the session indefinitely until someone notices and answers
    /// it in the terminal - which is exactly what made a freshly created session look like it never
    /// started at all.</para>
    /// </summary>
    public string? FirstAvailableRootPath =>
        RootRows.FirstOrDefault(r => Directory.Exists(r.Key))?.Key;

    /// <summary>
    /// The working directory a session row should be <i>launched</i> in ("Resume session" /
    /// "Resume as fork", <c>MainWindow.ResumeSessionCore</c>) - deliberately a different question
    /// from <see cref="RootPathFor"/>'s "which row owns this one", and the only one of the two whose
    /// result is safe to hand to <c>CreateProcessW</c>'s <c>lpCurrentDirectory</c>.
    ///
    /// <para><b>Invariant: every non-null value this returns is a directory that exists on disk.</b>
    /// <see cref="RootPathFor"/> guarantees no such thing, and two ways of violating it both ended in
    /// the same hard failure - <c>CreateProcessW</c> returning Win32 error 267 (<c>ERROR_DIRECTORY</c>,
    /// "the directory name is invalid") and the resume producing no session at all:
    /// <list type="number">
    /// <item>a session under the synthetic "(unattributed)" root, whose root key is the literal label
    /// <c>"(unattributed)"</c> (<c>MonitorTreeBuilder</c>'s <c>UnattributedLabel</c>, used as both
    /// <c>Path</c> and <c>Text</c>) rather than any path at all;</item>
    /// <item>a session under a perfectly real root folder that has since been deleted, renamed, or
    /// unmounted.</item>
    /// </list></para>
    ///
    /// <para>Precedence, first hit that exists on disk wins:
    /// <list type="number">
    /// <item><paramref name="node"/>'s own <see cref="RootsPanelNodeViewModel.Cwd"/> - the directory
    /// the session actually recorded in its transcript, so resuming lands the process back where it
    /// was. Preferred over the owning root even when that root is valid: the root is only the
    /// <i>ancestor</i> the session was attributed to, and it is the only meaningful answer at all for
    /// the "(unattributed)" case;</item>
    /// <item>the owning root (<see cref="RootPathFor"/>), for an older/degraded snapshot with no
    /// recorded cwd;</item>
    /// <item><see cref="FirstAvailableRootPath"/>, matching what "Create session" already falls back
    /// to;</item>
    /// <item><c>null</c> - last resort, letting <c>claude</c> inherit Accel's own process directory.
    /// That is a genuinely bad outcome (see <see cref="FirstAvailableRootPath"/>'s remarks: an
    /// untrusted cwd makes Claude Code's first-run trust prompt block the session until someone
    /// answers it in the terminal), but it is a <i>visible, recoverable</i> bad outcome inside a tab
    /// the user can see and act on, whereas passing the invalid path through produced no tab and no
    /// session whatsoever.</item>
    /// </list></para>
    /// </summary>
    public string? ResolveWorkingDirectoryFor(RootsPanelNodeViewModel? node)
    {
        if (node is not null && ExistingDirectoryOrNull(node.Cwd) is { } sessionCwd)
        {
            return sessionCwd;
        }

        if (ExistingDirectoryOrNull(RootPathFor(node?.Key)) is { } owningRoot)
        {
            return owningRoot;
        }

        return FirstAvailableRootPath;
    }

    /// <summary>The one gate every launch path's working directory goes through - null/empty/
    /// whitespace, the "(unattributed)" placeholder, and any path that is not a directory right now
    /// all collapse to <c>null</c> so the caller falls through to its next candidate.
    /// <see cref="Directory.Exists"/> never throws (it returns <c>false</c> for a malformed path, a
    /// permission failure, or a disconnected UNC share), so no guard around it is needed.</summary>
    private static string? ExistingDirectoryOrNull(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Directory.Exists(path) ? path : null;

    /// <summary>
    /// <see cref="ResolveWorkingDirectoryFor"/> applied to the panel's own current selection - the
    /// "Create session" dialog's pre-filled working directory (<c>MainWindow.CreateSessionCore</c>).
    /// Same existence invariant, for the same reason, one step earlier in the flow: the dialog's own
    /// <see cref="Directory.Exists"/> guard already stops an invalid path from reaching
    /// <c>CreateProcessW</c>, so this is not a second crash path - it just means a user who happens to
    /// have an "(unattributed)" row selected gets a usable folder pre-filled instead of a label they
    /// have to notice and replace before the dialog will let them confirm.
    /// </summary>
    public string? SelectedWorkingDirectory =>
        ResolveWorkingDirectoryFor(string.IsNullOrEmpty(SelectedKey) ? null : FindByKey(Roots, SelectedKey!));

    /// <summary>Number of configured roots in the last snapshot.</summary>
    [ObservableProperty]
    private int _rootCount;

    /// <summary>Total sessions across all roots (plus unattributed) in the last snapshot.</summary>
    [ObservableProperty]
    private int _sessionCount;

    /// <summary>How many of <see cref="SessionCount"/> are live.</summary>
    [ObservableProperty]
    private int _liveSessionCount;

    /// <summary>True once at least one snapshot has been rendered - lets the view distinguish
    /// "no data yet" from "data arrived and there genuinely are no sessions".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoSnapshot))]
    private bool _hasSnapshot;

    /// <summary>Inverse of <see cref="HasSnapshot"/> - lets the view swap between the plain
    /// "waiting"/"failed" caption and the icon-per-counter row purely in XAML.</summary>
    public bool NoSnapshot => !HasSnapshot;

    /// <summary>"Refreshed at h:mm tt" for the last rendered snapshot - split out from
    /// <see cref="StatusText"/> so the view can put its own icon in front of just this line.</summary>
    [ObservableProperty]
    private string _refreshedAtText = string.Empty;

    /// <summary>Just the "h:mm tt" portion of <see cref="RefreshedAtText"/> - split out so the view
    /// can bold only the time value, not the "Refreshed at" label.</summary>
    [ObservableProperty]
    private string _refreshedAtValueText = string.Empty;

    /// <summary>
    /// Raised from <see cref="Rebuild"/> whenever a session row transitions into
    /// <see cref="RootsPanelNodeViewModel.IsWaiting"/> that wasn't already in that state on the
    /// previous rebuild - <c>MainWindow</c>'s signal to flash the taskbar icon. Edge-triggered (see
    /// <see cref="_lastKnownWaitingSessionIds"/>), so it fires once per Stop event rather than every
    /// ~2s tick for as long as the row stays unacknowledged.
    /// </summary>
    public event Action? SessionWaitingForAttention;

    /// <summary>The search box's current text - filters <see cref="Roots"/> down to rows whose
    /// <see cref="RootsPanelNodeViewModel.DisplayText"/>/<see cref="RootsPanelNodeViewModel.Text"/>
    /// contains it (case-insensitive), plus any ancestor of a match (so a matching session still
    /// shows under its root). Re-applied on every <see cref="Rebuild"/> too, since telemetry ticks
    /// replace every node wholesale.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>Every node this VM auto-expanded purely to reveal a search match under a
    /// previously-collapsed row - collapsed back once <see cref="SearchText"/> is cleared, so
    /// clearing a search restores the tree to how the user actually left it rather than leaving
    /// everything the search happened to touch stuck open.</summary>
    private readonly HashSet<RootsPanelNodeViewModel> _autoExpandedForSearch = new();

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    /// <summary>The star button next to "Add root": only favorite root folders are listed. Deliberately not
    /// remembered across runs, so Accel never opens on an unexpectedly short list.</summary>
    [ObservableProperty]
    private bool _showFavoritesOnly;

    /// <summary>The favorites filter is on and no listed root is a favorite - the panel says what to do.</summary>
    public bool HasNoFavoriteToShow => ShowFavoritesOnly && !RootRows.Any(r => r.IsFavorite);

    /// <summary>The folders opened to show a favorite inside them, closed again when the filter goes off.</summary>
    private readonly HashSet<string> _expandedForFavorites = new(StringComparer.OrdinalIgnoreCase);

    partial void OnShowFavoritesOnlyChanged(bool value)
    {
        if (value)
        {
            foreach (var favorite in RootRows.Where(r => r.IsFavorite).ToList())
            {
                var chain = FindChain(favorite.Key)!;
                foreach (var parent in chain.Take(chain.Count - 1).Where(p => !p.IsExpanded))
                {
                    parent.IsExpanded = true;
                    _expandedForFavorites.Add(parent.Key);
                }
            }
        }
        else
        {
            foreach (var node in EnumerateAll(Roots).Where(n => _expandedForFavorites.Contains(n.Key)))
            {
                node.IsExpanded = false;
            }

            _expandedForFavorites.Clear();
        }

        ApplyFilter();
        OnPropertyChanged(nameof(HasNoFavoriteToShow));
    }

    /// <summary>A root row's "Add to favorites" / "Remove from favorites".</summary>
    [RelayCommand]
    private void ToggleFavorite(RootsPanelNodeViewModel? node)
    {
        if (node is null || node.Kind != RootsPanelNodeKind.Root || !Path.IsPathRooted(node.Key))
        {
            return; // only a real folder can be a favorite
        }

        bool favorite = !node.IsFavorite;
        RootFolderEditor.SetFavorite(_configPath, node.Key, favorite);
        if (favorite)
        {
            _favorites.Add(node.Key);
        }
        else
        {
            _favorites.Remove(node.Key);
        }

        // Set on the live row: nothing in the telemetry changed, so no rebuild would do it.
        node.IsFavorite = favorite;
        ApplyFilter();
        OnPropertyChanged(nameof(HasNoFavoriteToShow));
    }

    /// <summary>The search box's reset button.</summary>
    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    private void ApplyFilter()
    {
        string search = SearchText.Trim();

        if (search.Length == 0)
        {
            foreach (var node in _autoExpandedForSearch)
            {
                node.IsExpanded = false;
            }

            _autoExpandedForSearch.Clear();

            foreach (var node in EnumerateAll(Roots))
            {
                node.IsVisible = true;
            }
        }
        else
        {
            foreach (var root in Roots)
            {
                ApplyFilterRecursive(root, search);
            }
        }

        if (ShowFavoritesOnly)
        {
            foreach (var root in Roots)
            {
                ApplyFavoritesRecursive(root);
            }
        }
    }

    /// <summary>A folder stays listed when it is a favorite or holds one; only a favorite shows its own sessions.</summary>
    private static bool ApplyFavoritesRecursive(RootsPanelNodeViewModel folder)
    {
        bool holdsFavorite = false;
        foreach (var child in folder.Children)
        {
            if (child.IsFolderRow)
            {
                holdsFavorite |= ApplyFavoritesRecursive(child);
            }
            else if (!folder.IsFavorite)
            {
                child.IsVisible = false;
            }
        }

        folder.IsVisible &= folder.IsFavorite || holdsFavorite;
        return folder.IsVisible;
    }

    private bool ApplyFilterRecursive(RootsPanelNodeViewModel node, string search)
    {
        bool selfMatch = node.DisplayText.Contains(search, StringComparison.OrdinalIgnoreCase) ||
            node.Text.Contains(search, StringComparison.OrdinalIgnoreCase);

        bool anyChildVisible = false;
        foreach (var child in node.Children)
        {
            if (ApplyFilterRecursive(child, search))
            {
                anyChildVisible = true;
            }
        }

        if (anyChildVisible && !node.IsExpanded)
        {
            node.IsExpanded = true;
            _autoExpandedForSearch.Add(node);
        }

        node.IsVisible = selfMatch || anyChildVisible;
        return node.IsVisible;
    }

    /// <summary>Starts the feed (idempotent) - separate from the constructor so a host can build the
    /// whole panel graph before any telemetry starts flowing.</summary>
    public void Start() => _feed.Start();

    /// <summary>Manual refresh: goes through the feed's debounce window like any other signal, so
    /// there is still exactly one throttling mechanism.</summary>
    [RelayCommand]
    private void Refresh() => _feed.RequestRefresh();

    /// <summary>Collapses every node (a cheap user affordance that also exercises the
    /// expansion-preservation path: the collapsed state survives the next rebuild).</summary>
    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var node in EnumerateAll(Roots))
        {
            node.IsExpanded = false;
        }
    }

    /// <summary>
    /// P1-T3b: prompts for a folder, creates it on disk if it doesn't already exist, appends it
    /// to <c>accel-folders.json</c> (via <see cref="RootFolderEditor.AddRoot"/>), then triggers a
    /// refresh through the existing <see cref="ITelemetryFeed.RequestRefresh"/> path - the same
    /// single refresh mechanism <see cref="Refresh"/> uses, never a second one.
    /// </summary>
    [RelayCommand]
    private void AddRoot()
    {
        string? folder = _folderPicker.PickFolder("Select a folder to monitor");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return; // user cancelled
        }

        RootFolderEditor.AddRoot(_configPath, folder);
        // It may land inside a collapsed folder: the rebuild that lists it opens the way there.
        _pendingRevealKey = folder;
        // The new folder is not a favorite yet: keeping the filter on would hide what was just added.
        ShowFavoritesOnly = false;
        _feed.RequestRefresh();
    }

    /// <summary>
    /// P1-T3b: scoped to a selected root node (<paramref name="node"/> is the tree row the user
    /// right-clicked / the context menu was invoked on). Confirms with "stop monitoring" copy
    /// (never "delete" - nothing is being deleted), then dereferences the root from
    /// <c>accel-folders.json</c> ONLY. This must never touch the folder or its contents on disk -
    /// see <see cref="RootFolderEditor.RemoveRoot"/>'s doc comment for the invariant and
    /// <c>RootFolderEditorTests</c> for the test that pins it down.
    /// </summary>
    [RelayCommand]
    private void RemoveRoot(RootsPanelNodeViewModel? node)
    {
        if (node is null || node.Kind != RootsPanelNodeKind.Root || string.IsNullOrEmpty(node.Key))
        {
            return; // only meaningful for a root row
        }

        if (!_confirmation.Confirm(RootFolderEditor.StopMonitoringConfirmationText, RootFolderEditor.StopMonitoringConfirmationTitle))
        {
            return;
        }

        RootFolderEditor.RemoveRoot(_configPath, node.Key);
        _favorites.Remove(node.Key);
        _feed.RequestRefresh();
    }

    /// <summary>
    /// Persists <paramref name="displayName"/> as <paramref name="sessionId"/>'s <c>accel_override</c>
    /// name (see <see cref="RootFolderEditor.SetSessionDisplayName"/>) and refreshes, so a freshly
    /// created session's row picks up the same name its tab already shows on the next tick, rather
    /// than whatever the transcript-derived tiers of the name ladder happen to fall back to.
    /// </summary>
    public void SetSessionDisplayName(string sessionId, string displayName)
    {
        RootFolderEditor.SetSessionDisplayName(_configPath, sessionId, displayName);
        _feed.RequestRefresh();
    }

    private void OnSnapshotAvailable(RootsTreeDto snapshot) => _dispatcher.Post(() =>
    {
        if (!_disposed)
        {
            Rebuild(snapshot);
        }
    });

    /// <summary>
    /// P3-T1: the focused session changed in panel C. Re-applies <c>IsFocused</c> to every existing row
    /// in place - no rebuild, no telemetry round trip - so panel A's highlight follows a tab switch
    /// immediately. Marshalled through the dispatcher for the same reason snapshots are: the message is
    /// delivered on whichever thread wrote the selection.
    /// </summary>
    private void OnFocusedSessionChanged(FocusedSessionChangedMessage message) => _dispatcher.Post(() =>
    {
        if (!_disposed)
        {
            ApplyFocus();
            _selectFocusedPending = true;
            _selectFocusedAttempts = 0;
            SelectFocusedSession();
        }
    });

    /// <summary>
    /// Set when the focused session should be selected in the tree but its row is not there yet - a
    /// freshly created session's tab is focused before the next telemetry snapshot lists it. Cleared
    /// once the row is found (here or in <see cref="Rebuild"/>), after <see cref="MaxSelectFocusedAttempts"/>
    /// rebuilds without it, or when it cannot be selected for a reason that will not resolve itself (see
    /// <see cref="SelectFocusedSession"/>).
    /// </summary>
    private bool _selectFocusedPending;

    private int _selectFocusedAttempts;

    /// <summary>How many snapshots a not-yet-listed focused session is waited for. A new session appears within
    /// a snapshot or two; a plain-terminal tab's id never will (it has no transcript, so no row), and used to
    /// be retried on every rebuild for as long as that tab stayed focused.</summary>
    private const int MaxSelectFocusedAttempts = 40;

    /// <summary>
    /// Makes panel A's tree selection follow panel C's focused tab: selects the focused session's row.
    /// Runs on a focus <i>change</i> only, never on every rebuild - a rebuild restores the user's own
    /// selection, and re-forcing the focused row there would fight them while they click around this
    /// panel. Selection here never writes focus back (panel A only reads it), so there is no loop.
    /// Does nothing while a search filter hides the row: surfacing it would mean clearing the filter
    /// the user typed. It expands the row's folder when collapsed, so the focused row is actually shown.
    /// Scrolling is not done here - selecting a row does not scroll it into view unless the tree has
    /// keyboard focus, which a tab click never gives it - see <see cref="RevealSession"/>.
    /// </summary>
    private void SelectFocusedSession()
    {
        string? focusedId = _selection?.FocusedSessionId;
        if (string.IsNullOrEmpty(focusedId))
        {
            _selectFocusedPending = false;
            return;
        }

        var chain = FindAncestorChain(Roots, focusedId!);
        if (chain is null)
        {
            // Not in the tree (yet) - keep the request for the next rebuild, for a bounded number of them.
            if (++_selectFocusedAttempts >= MaxSelectFocusedAttempts)
            {
                _selectFocusedPending = false;
            }

            return;
        }

        _selectFocusedPending = false;

        var node = chain[^1];
        if (!node.IsVisible)
        {
            return;
        }

        ExpandAncestors(chain);
        node.IsSelected = true;
    }

    /// <summary>Opens every folder above the last row of <paramref name="chain"/> that is collapsed.</summary>
    private static void ExpandAncestors(IReadOnlyList<RootsPanelNodeViewModel> chain)
    {
        for (var i = 0; i < chain.Count - 1; i++)
        {
            if (!chain[i].IsExpanded)
            {
                chain[i].IsExpanded = true;
            }
        }
    }

    // --- revealing a row in the view -----------------------------------------------------------------------

    /// <summary>
    /// Raised with a node key when the view should scroll that row into view. A deliberate request from an
    /// explicit tab gesture - unlike the selection a rebuild re-applies, which must never scroll.
    /// </summary>
    public event Action<string>? RevealRequested;

    private string? _pendingRevealKey;

    /// <summary>
    /// Asks the view to scroll the session row <paramref name="sessionKey"/> into view (see
    /// <see cref="RevealRequested"/>). A session that is not in the tree yet is remembered and revealed by the
    /// rebuild that lists it; a row hidden by the search filter is left alone.
    /// </summary>
    public void RevealSession(string? sessionKey)
    {
        if (string.IsNullOrEmpty(sessionKey))
        {
            return;
        }

        var chain = FindChain(sessionKey);
        if (chain is null)
        {
            _pendingRevealKey = sessionKey;
            return;
        }

        _pendingRevealKey = null;
        if (chain[^1].IsVisible)
        {
            ExpandAncestors(chain);
            RevealRequested?.Invoke(chain[^1].Key);
        }
    }

    /// <summary>
    /// Asks the view to scroll the root row hosting <paramref name="path"/> into view: what a plain-terminal tab
    /// (its folder) and a file/git tab (the project the file is in) reveal. Nothing when no root contains the
    /// path or the row is hidden by the search filter.
    /// </summary>
    public void RevealRoot(string? path)
    {
        string? rootPath = RootPathContaining(path);
        var chain = FindChain(rootPath);
        if (chain is not null && chain[^1].IsVisible)
        {
            // The project is opened if collapsed: what the user asked for is to see the project, not just its header.
            ExpandAncestors(chain);
            chain[^1].IsExpanded = true;
            RevealRequested?.Invoke(chain[^1].Key);
        }
    }

    /// <summary>The activity panel A currently shows for the session <paramref name="sessionId"/> (case-insensitive),
    /// or <see cref="SessionActivity.None"/> when there is no such running session row. What panel C's tabs mirror.</summary>
    public SessionActivity ActivityOfSession(string? sessionId) =>
        FindChain(sessionId) is { Count: > 0 } chain && chain[^1].Kind == RootsPanelNodeKind.Session
            ? chain[^1].Activity
            : SessionActivity.None;

    /// <summary>The rows from a top-level row down to the node keyed <paramref name="key"/> (inclusive,
    /// case-insensitive, any kind), or null if there is no such node. The view walks it to find the realised
    /// containers.</summary>
    public IReadOnlyList<RootsPanelNodeViewModel>? FindChain(string? key) =>
        string.IsNullOrEmpty(key) ? null : FindChainByKey(Roots, key);

    private static List<RootsPanelNodeViewModel>? FindChainByKey(IEnumerable<RootsPanelNodeViewModel> nodes, string key)
    {
        foreach (var node in nodes)
        {
            if (string.Equals(node.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return new List<RootsPanelNodeViewModel> { node };
            }

            var below = FindChainByKey(node.Children, key);
            if (below is not null)
            {
                below.Insert(0, node);
                return below;
            }
        }

        return null;
    }

    /// <summary>The path from a top-level row down to the session row keyed <paramref name="key"/>
    /// (inclusive, case-insensitive like <see cref="ISessionSelectionService.IsFocused"/>), or null.</summary>
    private static List<RootsPanelNodeViewModel>? FindAncestorChain(IEnumerable<RootsPanelNodeViewModel> nodes, string key)
    {
        foreach (var node in nodes)
        {
            if (node.Kind == RootsPanelNodeKind.Session && string.Equals(node.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return new List<RootsPanelNodeViewModel> { node };
            }

            var below = FindAncestorChain(node.Children, key);
            if (below is not null)
            {
                below.Insert(0, node);
                return below;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the Accel window itself is currently the active (foreground) window - set by
    /// <c>MainWindow</c>; defaults to "always active" when nobody supplies it (tests, headless
    /// construction), which is the pre-gate behaviour.
    ///
    /// <para>This gates the waiting-acknowledgment in <see cref="ApplyFocus"/>, and it has to.
    /// "Focused session" is panel C's <i>tab selection</i>, and <c>TabsViewModel.PollFocusedSessionId</c>
    /// re-broadcasts the selected terminal tab's live session id on every tick - so the session the
    /// user is actually running inside Accel is permanently "focused" whether or not the user is
    /// looking at Accel at all. Without this gate its Stop event was acknowledged by the very same
    /// rebuild that discovered it: the row never highlighted and
    /// <see cref="SessionWaitingForAttention"/> never fired, which is exactly the "waiting" signal
    /// being silently dead for the most common case.</para>
    /// </summary>
    public Func<bool>? IsWindowActive { get; set; }

    /// <summary>
    /// Re-runs the focus/acknowledgment pass - <c>MainWindow</c> calls this when the window is
    /// activated, so returning to Accel with a waiting session's tab already selected clears that
    /// row's highlight immediately instead of leaving it lit until the next tab switch.
    /// </summary>
    public void RefreshWaitingAcknowledgment()
    {
        if (!_disposed)
        {
            ApplyFocus();
        }
    }

    /// <summary>Sets <c>IsFocused</c> on every row from the selection service (all false when there is no
    /// service). Called after every rebuild and on every focus change.</summary>
    private void ApplyFocus()
    {
        // See IsWindowActive: a selected tab only counts as "the user has seen it" while the user is
        // actually looking at the Accel window.
        bool windowActive = IsWindowActive?.Invoke() ?? true;

        foreach (var node in EnumerateAll(Roots))
        {
            bool isFocused = IsNodeFocused(node.Key);
            node.IsFocused = isFocused;

            // The TODO's acknowledgment: focusing a waiting session's tab clears its highlight
            // immediately, without waiting for the next rebuild - see WaitingSinceUtc/IsWaiting's
            // doc comments and _waitingAcknowledgedUtc's class remarks.
            if (windowActive && isFocused && node.Kind == RootsPanelNodeKind.Session && node.WaitingSinceUtc is { } waitingSinceUtc)
            {
                _waitingAcknowledgedUtc[node.Key] = waitingSinceUtc;
                node.IsWaiting = false;
                _lastKnownWaitingSessionIds.Remove(node.Key);
            }
        }

        foreach (var folder in EnumerateAll(Roots).Where(n => n.IsFolderRow))
        {
            folder.NotifyFolderStateChanged();
        }

        AttentionChanged?.Invoke();
    }

    /// <summary>Raised when which sessions need the user may have changed.</summary>
    public event Action? AttentionChanged;

    /// <summary>Every session that needs the user, whatever the search or favorites filter hides.</summary>
    public IReadOnlyList<RootsPanelNodeViewModel> SessionsNeedingYou() =>
        EnumerateAll(Roots).Where(n => n.Need != AttentionKind.None).ToList();

    public AttentionKind NeedOfSession(string? sessionId) =>
        FindChain(sessionId) is { Count: > 0 } chain ? chain[^1].Need : AttentionKind.None;

    /// <summary>Marks a finished or failed turn as seen, for a session that has no tab to focus.</summary>
    public void Acknowledge(string sessionId)
    {
        if (FindChain(sessionId) is { Count: > 0 } chain && chain[^1] is { WaitingSinceUtc: { } since } node)
        {
            _waitingAcknowledgedUtc[node.Key] = since;
            node.IsWaiting = false;
            _lastKnownWaitingSessionIds.Remove(node.Key);
            ApplyFocus();
        }
    }

    private static Attention ToAttention(MonitorSessionNode session)
    {
        AttentionKind kind = session.Attention switch
        {
            AttentionResolver.BlockedWire => AttentionKind.Blocked,
            AttentionResolver.FailedWire => AttentionKind.Failed,
            AttentionResolver.FinishedWire => AttentionKind.Finished,
            _ => AttentionKind.None,
        };
        return kind == AttentionKind.None
            ? Attention.None
            : new Attention(kind, session.AttentionLabel ?? string.Empty, session.AttentionDetail ?? string.Empty, session.AttentionSinceUtc);
    }

    /// <summary>
    /// Compares this rebuild's set of <see cref="RootsPanelNodeViewModel.IsWaiting"/> session ids
    /// against <see cref="_lastKnownWaitingSessionIds"/> and raises <see cref="SessionWaitingForAttention"/>
    /// once if any session newly entered that state - see that event's doc comment for why this is
    /// edge-triggered rather than firing on every tick a session stays unacknowledged.
    /// </summary>
    private void RaiseSessionWaitingForAttentionIfNewlyWaiting()
    {
        bool raise = false;
        var currentlyWaiting = new HashSet<string>(StringComparer.Ordinal);

        foreach (var node in EnumerateAll(Roots))
        {
            if (node.Need == AttentionKind.None)
            {
                continue;
            }

            currentlyWaiting.Add(node.Key);
            if (!_lastKnownWaitingSessionIds.Contains(node.Key))
            {
                raise = true;
            }
        }

        _lastKnownWaitingSessionIds.Clear();
        _lastKnownWaitingSessionIds.UnionWith(currentlyWaiting);

        if (raise)
        {
            SessionWaitingForAttention?.Invoke();
        }
    }

    private bool IsNodeFocused(string key) =>
        _selection is not null && !string.IsNullOrEmpty(key) && _selection.IsFocused(key);

    private void OnSnapshotFailed(string message) => _dispatcher.Post(() =>
    {
        if (!_disposed)
        {
            StatusText = $"Refresh failed: {message}";
        }
    });

    /// <summary>
    /// The full-tree rebuild. Public so tests can drive it directly with a fixture
    /// <see cref="RootsTreeDto"/>, exactly as <c>MonitorTreeBuilderTests</c> drives the pure
    /// builder.
    /// </summary>
    public void Rebuild(RootsTreeDto? snapshot)
    {
        var tree = MonitorTreeBuilder.BuildCached(snapshot);

        // Most ticks change nothing this panel shows: a live session's transcript grows (and its duration and
        // token counts with it) many times a second, but the rows only change when a name, state, model,
        // effort or context figure does. Clearing and recreating every row and its WPF container for such a tick
        // is the panel's whole recurring cost - and it throws away the very row a right-click is landing on.
        string signature = ContentSignature(tree);
        if (_haveAppliedSignature && string.Equals(signature, _lastAppliedSignature, StringComparison.Ordinal))
        {
            // The rows are right. What the tooltips quote (duration, tokens) is not part of the signature, so
            // those figures are patched into the existing rows instead.
            PatchVolatileFigures(tree);
            UpdateCounters(snapshot);
            return;
        }

        _lastAppliedSignature = signature;
        _haveAppliedSignature = true;

        TreeRebuilding?.Invoke();
        _rebuilding = true;
        try
        {
            // Capture BEFORE clearing - the old node objects are the only place the current
            // expand/selection state lives (MonitorForm.RenderTree captures in the same order).
            var expandedKeys = CaptureExpandedKeys();
            string? selectedKey = SelectedKey;

            // Every rebuild replaces every node - the old ones this set references are gone either
            // way, so there is nothing to collapse back.
            _autoExpandedForSearch.Clear();

            Roots.Clear();

            AddFolderRows(tree);

            // P3-T1: every rebuild creates fresh node instances, so the focus flag has to be re-applied
            // to them from the selection service (panel C's, the single authority) - exactly like
            // expansion and selection state below, and for the same reason.
            ApplyFocus();

            var keysToExpand = MonitorTreeExpansion.ComputeKeysToExpand(tree, expandedKeys);
            keysToExpand.UnionWith(MonitorTreeExpansion.ComputeDefaultExpansionForNewKeys(tree, _everSeenKeys));
            ApplyExpansion(Roots, keysToExpand);

            // A folder holding other folders starts open, or a first run would show one collapsed line; after
            // that it is as the user left it.
            foreach (var node in EnumerateAll(Roots).Where(n => n.Children.Any(c => c.IsFolderRow)).ToList())
            {
                if (_seenContainers.Add(node.Key) || expandedKeys.Contains(node.Key))
                {
                    node.IsExpanded = true;
                }
            }

            _everSeenKeys.UnionWith(MonitorTreeExpansion.CollectAllKeys(tree));

            if (!string.IsNullOrEmpty(selectedKey))
            {
                var selectedNode = FindByKey(Roots, selectedKey!);
                if (selectedNode is not null)
                {
                    selectedNode.IsSelected = true;
                }
                else
                {
                    // The previously selected node is gone from this snapshot (session filtered
                    // out, agent no longer live) - drop the selection rather than pointing at a
                    // node that no longer exists. MonitorForm's equivalent is simply not finding
                    // the key and leaving SelectedNode null.
                    SelectedKey = null;
                }
            }

            RaiseSessionWaitingForAttentionIfNewlyWaiting();

            OnPropertyChanged(nameof(HasNoFavoriteToShow));

            if (!string.IsNullOrWhiteSpace(SearchText) || ShowFavoritesOnly)
            {
                ApplyFilter();
            }

            // A focus change that arrived before its row existed (see _selectFocusedPending). After the
            // filter, so IsVisible is current.
            if (_selectFocusedPending)
            {
                SelectFocusedSession();
            }
        }
        finally
        {
            _rebuilding = false;
        }

        UpdateCounters(snapshot);

        // A reveal asked for before its row existed (a new session's tab) is delivered by the rebuild that
        // finally lists it, so the scroll lands on the real row rather than being lost.
        string? revealKey = null;
        if (_pendingRevealKey is { } pending && FindChain(pending) is { } chain)
        {
            _pendingRevealKey = null;
            if (chain[^1].IsVisible)
            {
                ExpandAncestors(chain);
                revealKey = chain[^1].Key;
            }
        }

        TreeRebuilt?.Invoke(revealKey);
    }

    private string? _lastAppliedSignature;
    private bool _haveAppliedSignature;

    /// <summary>Copies each session's and agent's current duration/token figures from <paramref name="tree"/> onto
    /// the existing rows with the same key. Only called when the tree has the same rows as the one on screen, so
    /// every key is expected to be there; a key that is not is simply left alone.</summary>
    private void PatchVolatileFigures(MonitorTree tree)
    {
        var figures = new Dictionary<string, (MonitorRowColumns Columns, long? DurationMs, long? ConsumedTokens)>(StringComparer.Ordinal);

        void Collect(MonitorRootNode root)
        {
            foreach (var session in root.Sessions)
            {
                figures[session.SessionId] = (session.Columns, session.DurationMs, session.ConsumedTokens);
            }
        }

        foreach (var root in tree.Roots)
        {
            Collect(root);
        }

        if (tree.Unattributed is not null)
        {
            Collect(tree.Unattributed);
        }

        foreach (var node in EnumerateAll(Roots))
        {
            if (node.Kind == RootsPanelNodeKind.Session
                && figures.TryGetValue(node.Key, out var f))
            {
                node.UpdateVolatileFigures(f.Columns, f.DurationMs, f.ConsumedTokens);
            }
        }
    }

    /// <summary>
    /// Everything about a tree that the panel renders or acts on, as one string: row identity and order, the
    /// label and tooltip text, the state glyph, the model/effort/context figures, and what "Remove" / "Resume" /
    /// the waiting highlight read (project dir, cwd, the waiting timestamp). Deliberately <b>not</b> the raw
    /// duration and token counts - nothing in this panel displays them, and they are what changes on every tick of
    /// a running session. Two trees with the same signature produce identical rows.
    /// </summary>
    private static string ContentSignature(MonitorTree tree)
    {
        var sb = new System.Text.StringBuilder(4096);

        static void Columns(System.Text.StringBuilder sb, MonitorRowColumns c) =>
            sb.Append(c.Id).Append('\u001f').Append(c.Name).Append('\u001f').Append(c.Type).Append('\u001f')
              .Append(c.Model).Append('\u001f').Append(c.Effort).Append('\u001f').Append(c.Context).Append('\u001f');

        static void Root(System.Text.StringBuilder sb, MonitorRootNode r)
        {
            sb.Append('r').Append('\u001f').Append(r.Path).Append('\u001f').Append(r.Text).Append('\u001f');
            Columns(sb, r.Columns);
            sb.Append('\u001e');
            foreach (var s in r.Sessions)
            {
                sb.Append('s').Append('\u001f').Append(s.SessionId).Append('\u001f').Append(s.Text).Append('\u001f').Append((int)s.State).Append('\u001f')
                  .Append(s.ProjectDir).Append('\u001f').Append(s.Cwd).Append('\u001f').Append(s.WaitingSinceUtc?.Ticks).Append('\u001f')
                  .Append(s.Attention).Append('\u001f').Append(s.AttentionLabel).Append('\u001f')
                  .Append(s.AttentionDetail).Append('\u001f').Append(s.AttentionSinceUtc?.Ticks).Append('\u001f')
                  .Append((int)s.Activity).Append('\u001f');
                Columns(sb, s.Columns);
                sb.Append('\u001e');
            }
        }

        foreach (var root in tree.Roots)
        {
            Root(sb, root);
        }

        if (tree.Unattributed is not null)
        {
            Root(sb, tree.Unattributed);
        }

        return sb.ToString();
    }

    /// <summary>
    /// Raised just before a snapshot replaces every node. A rebuild happens on every telemetry tick
    /// (several a second while a session is working) and re-creates every row, so the view uses this to
    /// note the scroll position it must not lose.
    /// </summary>
    public event Action? TreeRebuilding;

    /// <summary>
    /// Raised after a rebuild. The argument is the key of a row a pending <see cref="RevealSession"/> asked
    /// to be scrolled to now that it exists, or null. With null the new rows merely re-apply the old
    /// selection and the view must not scroll to it - that is what kept dragging the panel back to the open
    /// session while the user was scrolling it by hand.
    /// </summary>
    public event Action<string?>? TreeRebuilt;

    private void UpdateCounters(RootsTreeDto? snapshot)
    {
        var rootDtos = snapshot?.Roots ?? Array.Empty<RootTreeDto>();
        var unattributed = snapshot?.UnattributedSessions ?? Array.Empty<SessionTreeDto>();

        var allSessions = rootDtos.SelectMany(r => r.Sessions ?? Array.Empty<SessionTreeDto>()).Concat(unattributed).ToArray();

        RootCount = rootDtos.Length;
        SessionCount = allSessions.Length;
        LiveSessionCount = allSessions.Count(s => s.IsLive);
        HasSnapshot = snapshot is not null;

        if (snapshot is null)
        {
            StatusText = "Waiting for telemetry…";
            return;
        }

        string refreshedAt = snapshot.GeneratedAtUtc.ToLocalTime().ToString("h:mm tt", CultureInfo.InvariantCulture);
        RefreshedAtValueText = refreshedAt;
        RefreshedAtText = $"Refreshed at {refreshedAt}";
        StatusText = string.Create(
            CultureInfo.InvariantCulture,
            $"{RootCount} root(s), {SessionCount} session(s)\n{LiveSessionCount} running — {RefreshedAtText}");
    }

    /// <summary>Called by a node whose <c>IsSelected</c> changed (the WPF <c>TreeViewItem</c> is
    /// bound two-way to it), so <see cref="SelectedKey"/> tracks the user's selection without the
    /// ViewModel needing a reference to the <c>TreeView</c> control. Ignored during a rebuild,
    /// where selection is being restored rather than chosen.</summary>
    internal void OnNodeSelectionChanged(RootsPanelNodeViewModel node, bool isSelected)
    {
        if (_rebuilding)
        {
            if (isSelected)
            {
                SelectedKey = string.IsNullOrEmpty(node.Key) ? null : node.Key;
            }

            return;
        }

        if (isSelected)
        {
            SelectedKey = string.IsNullOrEmpty(node.Key) ? null : node.Key;
        }
        else if (SelectedKey == node.Key)
        {
            SelectedKey = null;
        }
    }

    private HashSet<string> CaptureExpandedKeys()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in EnumerateAll(Roots))
        {
            if (node.IsExpanded && !string.IsNullOrEmpty(node.Key))
            {
                result.Add(node.Key);
            }
        }

        return result;
    }

    private static void ApplyExpansion(IEnumerable<RootsPanelNodeViewModel> nodes, IReadOnlySet<string> keysToExpand)
    {
        foreach (var node in EnumerateAll(nodes))
        {
            if (!string.IsNullOrEmpty(node.Key) && keysToExpand.Contains(node.Key))
            {
                node.IsExpanded = true;
            }
        }
    }

    private static RootsPanelNodeViewModel? FindByKey(IEnumerable<RootsPanelNodeViewModel> nodes, string key) =>
        EnumerateAll(nodes).FirstOrDefault(n => n.Key == key);

    private static IEnumerable<RootsPanelNodeViewModel> EnumerateAll(IEnumerable<RootsPanelNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;

            foreach (var child in EnumerateAll(node.Children))
            {
                yield return child;
            }
        }
    }

    private readonly HashSet<string> _seenContainers = new(StringComparer.OrdinalIgnoreCase);

    private void AddFolderRows(MonitorTree tree)
    {
        var roots = tree.Roots.ToList();
        if (tree.Unattributed is not null)
        {
            roots.Add(tree.Unattributed);
        }

        var byPath = roots.ToLookup(r => r.Path, StringComparer.Ordinal);
        var used = new Dictionary<string, int>(StringComparer.Ordinal);

        RootsPanelNodeViewModel Build(FolderTreeNode folder, bool nested)
        {
            RootsPanelNodeViewModel node;
            if (folder.IsRoot)
            {
                int index = used.GetValueOrDefault(folder.Path);
                used[folder.Path] = index + 1;
                node = BuildRootNode(byPath[folder.Path].ElementAt(index));
            }
            else
            {
                var columns = new MonitorRowColumns(string.Empty, folder.Label, string.Empty, string.Empty, string.Empty, string.Empty);
                node = new RootsPanelNodeViewModel(folder.Path, folder.Path, RootsPanelNodeKind.Folder, MonitorNodeState.Historical, columns, this);
            }

            node.NestedLabel = nested || !folder.IsRoot ? folder.Label : null;

            // "(no sessions)" is only worth a line in a folder that would otherwise have nothing to open.
            if (folder.Children.Count > 0 && node.Children is [{ Kind: RootsPanelNodeKind.Placeholder }])
            {
                node.Children.Clear();
            }

            foreach (var child in folder.Children)
            {
                node.Children.Add(Build(child, nested: true));
            }

            return node;
        }

        foreach (var folder in FolderTree.Arrange(roots.Select(r => r.Path)))
        {
            Roots.Add(Build(folder, nested: false));
        }
    }

    private RootsPanelNodeViewModel BuildRootNode(MonitorRootNode root)
    {
        var node = new RootsPanelNodeViewModel(root.Path, root.Text, RootsPanelNodeKind.Root, MonitorNodeState.Historical, root.Columns, this);
        node.IsFavorite = _favorites.Contains(root.Path);

        if (root.Sessions.Length == 0)
        {
            // Same single placeholder child MonitorForm.BuildRootTreeNode adds for an empty root -
            // deliberately keyless so it never participates in expansion/selection matching.
            string placeholder = MonitorTreeBuilder.NoSessionsPlaceholder();
            var placeholderColumns = new MonitorRowColumns(string.Empty, placeholder, string.Empty, string.Empty, string.Empty, string.Empty);
            node.Children.Add(new RootsPanelNodeViewModel(string.Empty, placeholder, RootsPanelNodeKind.Placeholder, MonitorNodeState.Historical, placeholderColumns, this));
        }
        else
        {
            foreach (var session in root.Sessions)
            {
                node.Children.Add(BuildSessionNode(session));
            }
        }

        return node;
    }

    private RootsPanelNodeViewModel BuildSessionNode(MonitorSessionNode session)
    {
        bool isWaiting = session.WaitingSinceUtc is { } waitingSinceUtc &&
            (!_waitingAcknowledgedUtc.TryGetValue(session.SessionId, out var acknowledgedUtc) || waitingSinceUtc > acknowledgedUtc)
            && session.Activity != SessionActivity.Working;

        var node = new RootsPanelNodeViewModel(
            session.SessionId, session.Text, RootsPanelNodeKind.Session, session.State, session.Columns, this,
            projectDir: session.ProjectDir, durationMs: session.DurationMs, consumedTokens: session.ConsumedTokens,
            waitingSinceUtc: session.WaitingSinceUtc, isWaiting: isWaiting, cwd: session.Cwd, activity: session.Activity,
            attention: ToAttention(session));

        return node;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _feed.SnapshotAvailable -= OnSnapshotAvailable;
        _feed.SnapshotFailed -= OnSnapshotFailed;
        _selection?.Unsubscribe(this);
    }
}
