namespace Accel.Tests;

using System;
using System.IO;
using System.Threading.Tasks;
using Accel.App.Services;
using Accel.Metrics;
using Accel.Orchestration;
using Accel.Settings;
using Xunit;

/// <summary><see cref="ModelCatalogService"/>: what is on offer before, after and between reads.</summary>
public sealed class ModelCatalogServiceTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("accel-catalog-").FullName;

    private string CachePath => Path.Combine(_directory, "accel-model-catalog.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static ModelCatalog Listed(string id) => new(
        new[] { new ModelCatalogEntry(id, id, null, Array.Empty<string>()) },
        ModelCatalogSource.Discovered,
        DiscoveredAtUtc: DateTimeOffset.UtcNow);

    private static ModelCatalogReadResult Read(string id) => new(ModelCatalogReadOutcome.Read, Listed(id), null);

    private static readonly ModelCatalogReadResult Failed = new(ModelCatalogReadOutcome.Failed, null, "no answer");

    private ModelCatalogService Service(Func<ModelCatalogReadResult> read, Func<DateTimeOffset>? clock = null) =>
        new(_ => Task.FromResult(read()), CachePath, Path.Combine(_directory, "settings.json"), clock);

    [Fact]
    public async Task ASuccessfulRead_IsOfferedAndKeptForTheNextRun()
    {
        using var service = Service(() => Read("claude-opus-5-6"));
        Assert.False(service.Current.IsDiscovered);

        await service.RefreshAsync();

        Assert.Equal("claude-opus-5-6", service.Current.Entries[0].CliValue);
        using var next = Service(() => Failed);
        Assert.Equal("claude-opus-5-6", next.Current.Entries[0].CliValue);
    }

    [Theory]
    [InlineData(ModelCatalogReadOutcome.Failed)]
    [InlineData(ModelCatalogReadOutcome.SignedOut)]
    [InlineData(ModelCatalogReadOutcome.CliUnavailable)]
    public async Task AFailedRead_KeepsTheLastList_AndSaysWhy(ModelCatalogReadOutcome outcome)
    {
        ModelCatalogCache.TrySave(Listed("claude-opus-5-6"), CachePath);
        using var service = Service(() => new ModelCatalogReadResult(outcome, null, "because"));

        await service.RefreshAsync();

        Assert.Equal("claude-opus-5-6", service.Current.Entries[0].CliValue);
        Assert.Contains("because", service.FailureNote);
    }

    [Fact]
    public async Task AReaderThatThrows_IsAFailedRead()
    {
        using var service = Service(() => throw new InvalidOperationException("boom"));

        Assert.Equal(ModelCatalogReadOutcome.Failed, (await service.RefreshAsync()).Outcome);
        Assert.Same(ModelCatalog.BuiltIn, service.Current);
    }

    [Fact]
    public async Task EnsureFresh_ReadsAgainOnlyOnceTheLastReadIsOld()
    {
        var reads = 0;
        var now = DateTimeOffset.UnixEpoch;
        using var service = Service(() => { reads++; return Read("claude-opus-5-6"); }, () => now);

        await service.EnsureFreshAsync(TimeSpan.FromSeconds(10));
        await service.EnsureFreshAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, reads);

        now += ModelCatalogService.FreshFor;
        await service.EnsureFreshAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task EnsureFresh_TriesAgainAfterAFailure()
    {
        var reads = 0;
        using var service = Service(() => ++reads == 1 ? Failed : Read("claude-opus-5-6"));

        await service.EnsureFreshAsync(TimeSpan.FromSeconds(10));
        await service.EnsureFreshAsync(TimeSpan.FromSeconds(10));

        Assert.True(service.Current.IsDiscovered);
        Assert.Null(service.FailureNote);
    }

    [Fact]
    public async Task ASlowRead_IsNotWaitedForBeyondTheLimit_AndIsNotStartedTwice()
    {
        var reads = 0;
        var answer = new TaskCompletionSource<ModelCatalogReadResult>();
        using var service = new ModelCatalogService(
            _ => { reads++; return answer.Task; }, CachePath, Path.Combine(_directory, "settings.json"));

        await service.EnsureFreshAsync(TimeSpan.FromMilliseconds(50));
        var joined = service.RefreshAsync();
        answer.SetResult(Read("claude-opus-5-6"));
        await joined;

        Assert.Equal(1, reads);
        Assert.True(service.Current.IsDiscovered);
    }

    [Fact]
    public async Task TheFilesOfTheOldDiscovery_AreRemovedByTheFirstSuccessfulRead()
    {
        var failed = Path.Combine(_directory, "accel-model-catalog.failed.json");
        var rejected = Path.Combine(_directory, "accel-model-catalog.rejected.txt");
        File.WriteAllText(failed, "{}");
        File.WriteAllText(rejected, "x");
        using var service = Service(() => Read("claude-opus-5-6"));

        await service.RefreshAsync();

        Assert.False(File.Exists(failed));
        Assert.False(File.Exists(rejected));
    }
}
