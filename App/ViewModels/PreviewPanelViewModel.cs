namespace Accel.App.ViewModels;

using System;
using System.Collections.Generic;

public enum RightPanelMode
{
    /// <summary>The files and Git of the focused project.</summary>
    Project,

    /// <summary>What the focused session last showed.</summary>
    Preview,
}

/// <summary>
/// The right panel's PROJECT / PREVIEW switch and, per session tab, the files shown in the preview side of it.
/// One mode for the whole panel, so switching sessions does not resize the terminal. Kept in memory only.
/// </summary>
public sealed class PreviewPanelViewModel
{
    /// <summary>The narrowest the centre gets when the preview widens the panel: about 80 terminal columns.</summary>
    public const double MinimumCentreWidth = 660;

    private const double PreviewShare = 0.44;

    private sealed class Items
    {
        public List<string> Paths { get; } = [];

        public int Index { get; set; }

        public bool Unseen { get; set; }
    }

    private readonly Dictionary<string, Items> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private bool _isShown = true;

    public RightPanelMode Mode { get; private set; }

    /// <summary>The session tab being looked at, or null.</summary>
    public string? SessionId { get; private set; }

    /// <summary>False while the panel is collapsed to its rail. Opening it goes to what has not been seen.</summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown == value)
            {
                return;
            }

            _isShown = value;
            if (value && HasUnseen)
            {
                Mode = RightPanelMode.Preview;
            }

            Refresh();
        }
    }

    public string? CurrentPath => Current is { } items ? items.Paths[items.Index] : null;

    /// <summary>1-based; 0 with nothing to show.</summary>
    public int Position => Current is { } items ? items.Index + 1 : 0;

    public int Count => Current?.Paths.Count ?? 0;

    /// <summary>Whether the focused session has something not looked at yet.</summary>
    public bool HasUnseen => Current?.Unseen == true;

    public event Action? Changed;

    /// <summary>A session tab gained or lost its unseen mark.</summary>
    public event Action<string, bool>? UnseenChanged;

    private Items? Current => SessionId is { } id && _sessions.TryGetValue(id, out var items) ? items : null;

    /// <summary>
    /// A session showed a file. It becomes that session's current item; a file shown before moves to the end
    /// rather than being listed twice. The panel switches to it only for the focused session, if
    /// <paramref name="maySwitch"/> and the panel is open; otherwise the session is marked.
    /// </summary>
    public void Add(string sessionId, string path, bool maySwitch)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        ArgumentException.ThrowIfNullOrEmpty(path);

        if (!_sessions.TryGetValue(sessionId, out var items))
        {
            _sessions[sessionId] = items = new Items();
        }

        items.Paths.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        items.Paths.Add(path);
        items.Index = items.Paths.Count - 1;

        var focused = string.Equals(sessionId, SessionId, StringComparison.OrdinalIgnoreCase);
        if (focused && maySwitch && IsShown)
        {
            Mode = RightPanelMode.Preview;
        }

        if (!(focused && IsShown && Mode == RightPanelMode.Preview))
        {
            SetUnseen(sessionId, items, true);
        }

        Refresh();
    }

    /// <summary>The user asked for this file here: the panel goes to it.</summary>
    public void Show(string sessionId, string path)
    {
        SessionId = sessionId;
        Mode = RightPanelMode.Preview;
        Add(sessionId, path, maySwitch: true);
    }

    public void SetSession(string? sessionId)
    {
        if (string.Equals(SessionId, sessionId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        SessionId = sessionId;
        Refresh();
    }

    public void SetMode(RightPanelMode mode)
    {
        if (Mode == mode)
        {
            return;
        }

        Mode = mode;
        Refresh();
    }

    /// <summary>Moves to an earlier (negative) or later item of the focused session.</summary>
    public void Step(int delta)
    {
        if (Current is not { } items)
        {
            return;
        }

        var index = Math.Clamp(items.Index + delta, 0, items.Paths.Count - 1);
        if (index != items.Index)
        {
            items.Index = index;
            Refresh();
        }
    }

    /// <summary>Drops a session's list, once its tab is closed.</summary>
    public void Forget(string sessionId)
    {
        if (_sessions.Remove(sessionId))
        {
            Refresh();
        }
    }

    private void SetUnseen(string sessionId, Items items, bool unseen)
    {
        if (items.Unseen != unseen)
        {
            items.Unseen = unseen;
            UnseenChanged?.Invoke(sessionId, unseen);
        }
    }

    private void Refresh()
    {
        if (IsShown && Mode == RightPanelMode.Preview && SessionId is { } id && Current is { } items)
        {
            SetUnseen(id, items, false);
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// The panel's width in PREVIEW: the remembered one, or a share of the window, never leaving the centre
    /// under <see cref="MinimumCentreWidth"/> and never narrower than in PROJECT.
    /// </summary>
    public static double PreviewWidth(double window, double sessionsColumn, double remembered, double projectWidth)
    {
        var wanted = remembered > 0 ? remembered : window * PreviewShare;
        var room = window - sessionsColumn - MinimumCentreWidth - 8; // the two splitters
        return Math.Round(Math.Max(projectWidth, Math.Min(wanted, room)));
    }
}
