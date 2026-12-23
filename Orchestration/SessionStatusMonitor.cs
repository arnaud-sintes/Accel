namespace Accel.Orchestration;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

/// <summary>What Claude Code says a session is doing. <see cref="Unknown"/> covers a missing or unrecognized
/// status, and is never to be read as idle.</summary>
public enum SessionStatusKind
{
    Unknown,
    Busy,
    Idle,
    Shell,
    Waiting,
}

/// <param name="WaitingFor">What a <see cref="SessionStatusKind.Waiting"/> session waits for, as Claude Code words it.</param>
public sealed record SessionStatus(string SessionId, SessionStatusKind Kind, string? WaitingFor);

/// <summary>
/// Follows <c>~/.claude/sessions/&lt;pid&gt;.json</c>: a file watcher for speed, and a poll for what a watcher
/// misses (a killed process changes no file). <see cref="Changed"/> fires only when a status really changed.
/// The file is not a documented interface, so anything unexpected in it reads as <see cref="SessionStatusKind.Unknown"/>.
/// </summary>
public sealed class SessionStatusMonitor : IDisposable
{
    private readonly string _directory;
    private readonly string? _homeDirOverride;
    private readonly Func<int, bool> _isRunning;
    private readonly object _gate = new();

    // The last good read of each process, kept over a file caught half written.
    private Dictionary<int, ClaudeSessionStatusSnapshot> _byPid = new();
    private Dictionary<string, SessionStatus> _current = new(StringComparer.Ordinal);
    private FileSystemWatcher? _watcher;
    private Timer? _poll;
    private bool _disposed;

    public SessionStatusMonitor(string? homeDirOverride = null, Func<int, bool>? isRunning = null)
    {
        _homeDirOverride = homeDirOverride;
        _isRunning = isRunning ?? ClaudeSessionStatusFile.IsProcessRunning;
        _directory = Path.GetDirectoryName(ClaudeSessionStatusFile.DefaultPath(0, homeDirOverride))!;
    }

    /// <summary>Raised on a background thread.</summary>
    public event Action? Changed;

    /// <summary>The live sessions, by session id.</summary>
    public IReadOnlyDictionary<string, SessionStatus> Current
    {
        get { lock (_gate) { return _current; } }
    }

    /// <summary>Reads the present state, which raises nothing, then follows it.</summary>
    public void Start(TimeSpan? pollInterval = null)
    {
        var interval = pollInterval ?? TimeSpan.FromSeconds(2);
        Refresh(raise: false);
        lock (_gate)
        {
            if (_disposed || _poll is not null)
            {
                return;
            }

            _poll = new Timer(_ => Refresh(raise: true), null, interval, interval);
        }
    }

    public void Refresh() => Refresh(raise: true);

    private void Refresh(bool raise)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            EnsureWatcher();
            var byPid = new Dictionary<int, ClaudeSessionStatusSnapshot>();
            try
            {
                if (Directory.Exists(_directory))
                {
                    foreach (string file in Directory.EnumerateFiles(_directory, "*.json"))
                    {
                        if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out int pid) || !_isRunning(pid))
                        {
                            continue;
                        }

                        if (ClaudeSessionStatusFile.TryRead(pid, _homeDirOverride) is { } read)
                        {
                            byPid[pid] = read;
                        }
                        else if (_byPid.TryGetValue(pid, out var previous))
                        {
                            byPid[pid] = previous;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return; // Unreadable for now: keep what is known.
            }

            _byPid = byPid;
            var current = byPid.Values
                .Where(s => !string.IsNullOrEmpty(s.SessionId))
                .GroupBy(s => s.SessionId!, StringComparer.Ordinal)
                .Select(g => g.OrderByDescending(s => s.UpdatedAt ?? 0).First())
                .ToDictionary(s => s.SessionId!, s => new SessionStatus(s.SessionId!, KindOf(s.Status), s.WaitingFor), StringComparer.Ordinal);

            bool same = current.Count == _current.Count
                && current.All(pair => _current.TryGetValue(pair.Key, out var old) && old == pair.Value);
            _current = current;
            if (same)
            {
                return;
            }
        }

        if (raise)
        {
            Changed?.Invoke();
        }
    }

    private static SessionStatusKind KindOf(string? status) => status switch
    {
        ClaudeSessionStatusFile.StatusBusy => SessionStatusKind.Busy,
        ClaudeSessionStatusFile.StatusIdle => SessionStatusKind.Idle,
        ClaudeSessionStatusFile.StatusShell => SessionStatusKind.Shell,
        ClaudeSessionStatusFile.StatusWaiting => SessionStatusKind.Waiting,
        _ => SessionStatusKind.Unknown,
    };

    // The folder only appears with Claude Code's first session, so this is tried again on every poll.
    private void EnsureWatcher()
    {
        if (_watcher is not null || !Directory.Exists(_directory))
        {
            return;
        }

        try
        {
            var watcher = new FileSystemWatcher(_directory, "*.json") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            FileSystemEventHandler onChange = (_, _) => Refresh(raise: true);
            watcher.Changed += onChange;
            watcher.Created += onChange;
            watcher.Deleted += onChange;
            watcher.Renamed += (_, _) => Refresh(raise: true);
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // The poll alone will do.
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _watcher?.Dispose();
            _poll?.Dispose();
        }
    }
}
