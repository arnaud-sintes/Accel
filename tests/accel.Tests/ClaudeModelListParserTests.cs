namespace Accel.Tests;

using System;
using System.Linq;
using System.Text.Json;
using Accel.Metrics;
using Xunit;

/// <summary>
/// <see cref="ClaudeModelListParser"/> against the reply shapes of Claude Code's <c>initialize</c> and
/// <c>get_settings</c> control requests. <see cref="Lineup"/> is the list Claude Code 2.1.355 returned,
/// with the account block replaced.
/// </summary>
public class ClaudeModelListParserTests
{
    private const string Lineup = """
        [
          {"value":"default","resolvedModel":"claude-sonnet-5-5","displayName":"Default (recommended)","description":"Sonnet 5.5 · Org default","supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]},
          {"value":"opus","resolvedModel":"claude-opus-5-6","displayName":"Opus 5.6","supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]},
          {"value":"claude-opus-5-5","resolvedModel":"claude-opus-5-5","displayName":"Opus 5.5","supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]},
          {"value":"sonnet","resolvedModel":"claude-sonnet-5-6","displayName":"Sonnet 5.6","supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]},
          {"value":"claude-sonnet-5-5","resolvedModel":"claude-sonnet-5-5","displayName":"Sonnet 5.5","supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]},
          {"value":"claude-sonnet-5","resolvedModel":"claude-sonnet-5","displayName":"Sonnet 5","supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]},
          {"value":"fable","resolvedModel":"claude-fable-5-2","displayName":"Fable 5.2","supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]},
          {"value":"claude-fable-5-1","resolvedModel":"claude-fable-5-1","displayName":"Fable 5.1","supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]},
          {"value":"haiku","resolvedModel":"claude-haiku-5-5","displayName":"Haiku 5.5","supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]},
          {"value":"claude-haiku-4-5-20251001","resolvedModel":"claude-haiku-4-5-20251001","displayName":"Haiku 4.5","description":"Fastest for quick answers"},
          {"value":"claude-opus-4-8","resolvedModel":"claude-opus-4-8","displayName":"Opus 4.8","overflow":true,"supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]}
        ]
        """;

    private const string SignedInAccount = """{"apiProvider":"firstParty","subscriptionType":"enterprise"}""";

    internal static string Initialize(string models, string account = SignedInAccount) =>
        Response(ClaudeModelListParser.InitializeRequestId,
            $$"""{"claude_code_version":"2.1.355","account":{{account}},"models":{{models}}}""");

    internal static string Settings(string model, string effort) =>
        Response(ClaudeModelListParser.SettingsRequestId,
            $$$"""{"applied":{"model":"{{{model}}}","effort":"{{{effort}}}"}}""");

    private static string Response(string id, string payload) =>
        $$$"""{"type":"control_response","response":{"subtype":"success","request_id":"{{{id}}}","response":{{{Compact(payload)}}}}}""";

    private static string Compact(string json) => JsonSerializer.Serialize(JsonDocument.Parse(json).RootElement);

    private static ModelCatalog Catalog(params string[] lines)
    {
        var list = ClaudeModelListParser.Parse(lines, DateTimeOffset.UnixEpoch);
        Assert.Equal(ClaudeModelListStatus.Listed, list.Status);
        return list.Catalog!;
    }

    [Fact]
    public void RealLineup_ListsEveryVersionOnce_WithoutTheDefaultPointerRow()
    {
        var catalog = Catalog(Initialize(Lineup), Settings("claude-sonnet-5-5", "high"));

        Assert.Equal(
            new[]
            {
                "Opus 5.6", "Opus 5.5", "Sonnet 5.6", "Sonnet 5.5", "Sonnet 5", "Fable 5.2", "Fable 5.1",
                "Haiku 5.5", "Haiku 4.5", "Opus 4.8",
            },
            catalog.Entries.Select(e => e.DisplayName));
        Assert.Equal("2.1.355", catalog.ClaudeCliVersion);
        Assert.Equal("claude-sonnet-5-5", catalog.DefaultModel);
        Assert.Equal("high", catalog.DefaultEffort);
    }

    /// <summary>The reported bug: picking a version must launch that version, never a moving alias.</summary>
    [Fact]
    public void EveryVersionedLabel_LaunchesTheConcreteModelItNames()
    {
        var catalog = Catalog(Initialize(Lineup));

        foreach (var entry in catalog.Entries)
        {
            var version = entry.DisplayName.ToLowerInvariant().Replace(' ', '-').Replace('.', '-');
            Assert.StartsWith("claude-" + version, entry.CliValue);
        }

        Assert.Equal("claude-sonnet-5", catalog.Entries.Single(e => e.DisplayName == "Sonnet 5").CliValue);
        Assert.Equal("claude-sonnet-5-6", catalog.Find("sonnet")!.CliValue);
    }

    [Fact]
    public void EffortTiers_ComeFromEachRow_AndAreEmptyWithoutEffortSupport()
    {
        var catalog = Catalog(Initialize(Lineup));

        Assert.Empty(catalog.Find("claude-haiku-4-5-20251001")!.EffortTiers);
        Assert.Equal(5, catalog.Find("claude-haiku-5-5")!.EffortTiers.Count);
    }

    /// <summary>Nothing about names, version schemes, list length or effort levels is assumed.</summary>
    [Fact]
    public void AnUnforeseenLineup_IsListedAsGiven()
    {
        var rows = string.Join(",", Enumerable.Range(1, 60).Select(i => JsonSerializer.Serialize(new
        {
            value = $"claude-nimbus-{i}",
            resolvedModel = $"claude-nimbus-{i}",
            displayName = $"Nimbus {i}-turbo",
            supportsEffort = true,
            supportedEffortLevels = new[] { "low", "ludicrous" },
            somethingNew = new { a = 1 },
        })));
        var gateway = """{"value":"eu.vendor/model:v2[1m]","displayName":"my gateway"}""";

        var catalog = Catalog("warning: not json", Initialize($"[{rows},{gateway}]"));

        Assert.Equal(61, catalog.Entries.Count);
        Assert.Equal(new[] { "low", "ludicrous" }, catalog.Entries[0].EffortTiers);
        Assert.Equal("eu.vendor/model:v2[1m]", catalog.Entries[60].CliValue);
    }

    [Fact]
    public void AnUnusableRow_IsSkippedWithoutDiscardingTheOthers()
    {
        var catalog = Catalog(Initialize("""
            [
              {"value":"--dangerously-skip-permissions","displayName":"flag"},
              {"value":"has space","displayName":"spaces"},
              {"displayName":"no value"},
              {"value":"claude-old-1","displayName":"Old 1","disabled":true},
              42,
              {"value":"claude-opus-5-6","displayName":"Opus 5.6"}
            ]
            """));

        Assert.Equal("claude-opus-5-6", Assert.Single(catalog.Entries).CliValue);
    }

    [Theory]
    [InlineData("sonnet", "claude-sonnet-5-6", "claude-sonnet-5-6")]
    [InlineData("opus[1m]", "claude-opus-5-6", "claude-opus-5-6[1m]")]
    [InlineData("opus[1m]", "claude-opus-5-6[1m]", "claude-opus-5-6[1m]")]
    [InlineData("opusplan", "claude-sonnet-5-6", "opusplan")]
    [InlineData("claude-sonnet-5", null, "claude-sonnet-5")]
    [InlineData("default", "claude-sonnet-5-5", "claude-sonnet-5-5")]
    public void LaunchValue_PinsAnAliasOnlyWhenTheResolvedIdIsTheSameModel(string value, string? resolved, string expected) =>
        Assert.Equal(expected, ClaudeModelListParser.LaunchValue(value, resolved));

    [Fact]
    public void ADefaultModelNoOtherRowOffers_KeepsItsOwnRow()
    {
        var catalog = Catalog(Initialize("""
            [
              {"value":"default","resolvedModel":"claude-mythos-1","displayName":"Default (recommended)"},
              {"value":"claude-opus-5-6","displayName":"Opus 5.6"}
            ]
            """));

        Assert.Equal("claude-mythos-1", catalog.Entries[0].CliValue);
        Assert.Equal("claude-mythos-1", catalog.ResolveDefaultModel());
    }

    [Fact]
    public void ABareFamilyName_TakesTheVersionedNameFromItsDescription()
    {
        var catalog = Catalog(Initialize(
            """[{"value":"opus","resolvedModel":"claude-opus-5-6","displayName":"Opus","description":"Opus 5.6 · For complex work"}]"""));

        Assert.Equal("Opus 5.6", catalog.Entries[0].DisplayName);
    }

    [Fact]
    public void SignedOut_IsReportedRatherThanListed()
    {
        var list = ClaudeModelListParser.Parse(
            new[] { Initialize(Lineup, """{"tokenSource":"none","apiProvider":"firstParty"}""") }, DateTimeOffset.UnixEpoch);

        Assert.Equal(ClaudeModelListStatus.SignedOut, list.Status);
        Assert.Null(list.Catalog);
    }

    [Theory]
    [InlineData("")]
    [InlineData("error: unknown option '--safe-mode'")]
    [InlineData("""{"type":"control_response","response":{"subtype":"error","request_id":"accel-initialize","error":"Unsupported"}}""")]
    [InlineData("""{"type":"control_response","response":{"subtype":"success","request_id":"accel-initialize","response":{"models":[]}}}""")]
    public void NoUsableAnswer_IsUnrecognized(string line) =>
        Assert.Equal(
            ClaudeModelListStatus.Unrecognized,
            ClaudeModelListParser.Parse(new[] { line }, DateTimeOffset.UnixEpoch).Status);
}
