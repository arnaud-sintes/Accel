namespace Accel.App.Services;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Accel.Metrics;
using Accel.Orchestration;
using Accel.Settings;

/// <summary>
/// Owns the model/effort catalog for the running app.
///
/// <para><see cref="Current"/> is always usable: the last list Claude Code gave (from disk), or
/// <see cref="ModelCatalog.BuiltIn"/> before there has ever been one. It is re-read in the background at
/// startup, and again when the "Create session" dialog opens (<see cref="EnsureFreshAsync"/>), because
/// the lineup changes with what Anthropic serves and not only when Claude Code is updated.</para>
///
/// <para>A failed read never discards a list: <see cref="Current"/> stays, <see cref="FailureNote"/> says
/// why, and the next opening of the dialog tries again. Nothing is remembered across runs.</para>
/// </summary>
public sealed class ModelCatalogService : IDisposable
{
    /// <summary>How old a successful read may be before the dialog asks again.</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(5);

    private readonly Func<CancellationToken, Task<ModelCatalogReadResult>> _read;
    private readonly string? _cachePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly object _gate = new();

    private ModelCatalog _current;
    private DateTimeOffset? _readAt;
    private string? _failure;
    private Task<ModelCatalogReadResult>? _inFlight;

    /// <param name="read">Test seam: replaces the real <see cref="ModelCatalogReader"/> run.</param>
    /// <param name="cachePath">Test seam: an alternate cache file.</param>
    /// <param name="settingsPath">Test seam: an alternate <c>settings.json</c>.</param>
    /// <param name="clock">Test seam: the current time.</param>
    public ModelCatalogService(
        Func<CancellationToken, Task<ModelCatalogReadResult>>? read = null,
        string? cachePath = null,
        string? settingsPath = null,
        Func<DateTimeOffset>? clock = null)
    {
        _read = read ?? (token => new ModelCatalogReader().ReadAsync(token));
        _cachePath = cachePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        UserDefaults = UserModelDefaults.Read(settingsPath);
        _current = ModelCatalogCache.TryLoad(_cachePath) ?? ModelCatalog.BuiltIn;
    }

    /// <summary>The catalog to use right now. Never null; replaced wholesale by a successful read.</summary>
    public ModelCatalog Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>The user's configured model/effort defaults - see <see cref="UserModelDefaults"/>.</summary>
    public UserModelDefaults UserDefaults { get; }

    /// <summary>A sentence about the last read if it failed, for the model picker's tooltip; else null.</summary>
    public string? FailureNote
    {
        get
        {
            lock (_gate)
            {
                return _failure is null ? null : $"The last attempt to read Claude Code's list failed: {_failure}.";
            }
        }
    }

    /// <summary>Reads the list from Claude Code, or joins the read already running.</summary>
    public Task<ModelCatalogReadResult> RefreshAsync()
    {
        lock (_gate)
        {
            if (_inFlight is { IsCompleted: false })
            {
                return _inFlight;
            }

            var token = _shutdown.Token;
            return _inFlight = Task.Run(() => ReadAndPublishAsync(token));
        }
    }

    /// <summary>
    /// Reads again unless the last successful read is recent, waiting at most <paramref name="maxWait"/>.
    /// A read that takes longer carries on and is picked up the next time.
    /// </summary>
    public async Task EnsureFreshAsync(TimeSpan maxWait)
    {
        lock (_gate)
        {
            if (_readAt is { } readAt && _clock() - readAt < FreshFor)
            {
                return;
            }
        }

        await Task.WhenAny(RefreshAsync(), Task.Delay(maxWait)).ConfigureAwait(false);
    }

    private async Task<ModelCatalogReadResult> ReadAndPublishAsync(CancellationToken cancellationToken)
    {
        ModelCatalogReadResult result;
        try
        {
            result = await _read(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // A read that throws is a bug in the reader, not a reason to take the app down.
            result = new ModelCatalogReadResult(ModelCatalogReadOutcome.Failed, null, ex.Message);
        }

        if (result.Outcome != ModelCatalogReadOutcome.Read || result.Catalog is null)
        {
            if (result.Outcome != ModelCatalogReadOutcome.Cancelled)
            {
                lock (_gate)
                {
                    _failure = result.Detail;
                }
            }

            return result;
        }

        lock (_gate)
        {
            _current = result.Catalog;
            _readAt = _clock();
            _failure = null;
        }

        if (ModelCatalogCache.TrySave(result.Catalog, _cachePath))
        {
            DeleteObsoleteFiles();
        }

        return result;
    }

    /// <summary>Removes the two files the screen-reading discovery used to keep beside the cache.</summary>
    private void DeleteObsoleteFiles()
    {
        try
        {
            var cache = Path.GetFullPath(_cachePath ?? ModelCatalogCache.DefaultPath());
            var stem = Path.Combine(Path.GetDirectoryName(cache) ?? ".", Path.GetFileNameWithoutExtension(cache));
            File.Delete(stem + ".failed.json");
            File.Delete(stem + ".rejected.txt");
        }
        catch (Exception)
        {
            // Leftover files are harmless.
        }
    }

    public void Dispose() => _shutdown.Cancel();
}
