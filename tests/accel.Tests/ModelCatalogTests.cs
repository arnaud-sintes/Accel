namespace Accel.Tests;

using System;
using System.IO;
using System.Linq;
using Accel.Metrics;
using Accel.Settings;
using Xunit;

/// <summary>Unit tests for <see cref="ModelCatalog"/> and <see cref="ModelCatalogCache"/>.</summary>
public sealed class ModelCatalogTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("accel-catalog-").FullName;

    private string CachePath => Path.Combine(_directory, "accel-model-catalog.json");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>The fallback must never claim a version it will not launch.</summary>
    [Fact]
    public void BuiltIn_OffersOnlyAliases_AndNamesNoVersion()
    {
        Assert.Equal(new[] { "haiku", "sonnet", "opus", "fable" }, ModelCatalog.BuiltIn.Entries.Select(e => e.CliValue));
        Assert.All(ModelCatalog.BuiltIn.Entries, entry => Assert.DoesNotContain(entry.DisplayName, char.IsDigit));
        Assert.Equal("sonnet", ModelCatalog.BuiltIn.ResolveDefaultModel());
        Assert.False(ModelCatalog.BuiltIn.IsDiscovered);
    }

    [Theory]
    [InlineData("claude-sonnet-5-6")]
    [InlineData("  CLAUDE-SONNET-5-6 ")]
    [InlineData("Sonnet")]
    public void Find_MatchesTheValueOrTheAlias_IgnoringCase(string query)
    {
        var catalog = new ModelCatalog(
            new[] { new ModelCatalogEntry("claude-sonnet-5-6", "Sonnet 5.6", null, Array.Empty<string>(), "sonnet") },
            ModelCatalogSource.Discovered);

        Assert.NotNull(catalog.Find(query));
    }

    [Fact]
    public void DisplayOrder_IsByFamilyQuality_ThenNewestVersionFirst()
    {
        var listed = new[]
        {
            "Opus 5.6", "Opus 5.5", "Sonnet 5.6", "Sonnet 5.5", "Sonnet 5", "Fable 5.2", "Fable 5.1",
            "Haiku 5.5", "Haiku 4.5", "Opus 4.8",
        };
        var catalog = new ModelCatalog(
            listed.Select(name => new ModelCatalogEntry(
                "claude-" + name.ToLowerInvariant().Replace(' ', '-').Replace('.', '-'), name, null, Array.Empty<string>()))
                .ToArray(),
            ModelCatalogSource.Discovered);

        Assert.Equal(
            new[]
            {
                "Fable 5.2", "Fable 5.1", "Opus 5.6", "Opus 5.5", "Opus 4.8", "Sonnet 5.6", "Sonnet 5.5", "Sonnet 5",
                "Haiku 5.5", "Haiku 4.5",
            },
            catalog.EntriesInDisplayOrder().Select(e => e.DisplayName));
    }

    [Fact]
    public void Cache_RoundTripsEverything()
    {
        var saved = new ModelCatalog(
            new[] { new ModelCatalogEntry("claude-sonnet-5-6", "Sonnet 5.6", "Fast · cheap", new[] { "low", "max" }, "sonnet") },
            ModelCatalogSource.Discovered, "2.1.355", DateTimeOffset.UnixEpoch, "claude-sonnet-5-6", "max");

        Assert.True(ModelCatalogCache.TrySave(saved, CachePath));
        var loaded = ModelCatalogCache.TryLoad(CachePath)!;

        Assert.Equal(saved.ClaudeCliVersion, loaded.ClaudeCliVersion);
        Assert.Equal(saved.DiscoveredAtUtc, loaded.DiscoveredAtUtc);
        Assert.Equal(saved.DefaultModel, loaded.DefaultModel);
        Assert.Equal(saved.DefaultEffort, loaded.DefaultEffort);
        var entry = Assert.Single(loaded.Entries);
        Assert.Equal("claude-sonnet-5-6", entry.CliValue);
        Assert.Equal("sonnet", entry.Alias);
        Assert.Equal("Fast · cheap", entry.Description);
        Assert.Equal(new[] { "low", "max" }, entry.EffortTiers);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"SchemaVersion":4,"Models":[{"CliValue":"claude-sonnet-5-5"}]}""")]
    [InlineData("""{"SchemaVersion":5,"Models":[]}""")]
    [InlineData("""{"SchemaVersion":5,"Models":[{"CliValue":"--print"}]}""")]
    public void Cache_UnusableFile_IsTheSameAsNone(string content)
    {
        File.WriteAllText(CachePath, content);

        Assert.Null(ModelCatalogCache.TryLoad(CachePath));
    }
}
