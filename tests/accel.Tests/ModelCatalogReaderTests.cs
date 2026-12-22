namespace Accel.Tests;

using System;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Accel.Orchestration;
using Xunit;

/// <summary><see cref="ModelCatalogReader"/> with the `claude` process replaced: what is sent to it, how
/// it is started, and how each way of failing is reported.</summary>
public class ModelCatalogReaderTests
{
    private static readonly ClaudeCliResolution NativeCli = new(ClaudeCliResolutionKind.NativeExe, @"C:\bin\claude.exe");

    private static ModelCatalogReader Reader(Func<ProcessStartInfo, string, ClaudeExchangeResult> exchange) =>
        new(() => NativeCli, (start, input, _) => Task.FromResult(exchange(start, input)));

    private static ClaudeExchangeResult Output(params string[] lines) => new(0, lines, string.Empty, false);

    /// <summary>The guarantee that reading the list never bills anything.</summary>
    [Fact]
    public async Task OnlyControlRequestsAreWritten_NeverAUserMessage()
    {
        var sent = string.Empty;
        await Reader((_, input) => { sent = input; return Output(); }).ReadAsync();

        var lines = sent.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(
            new[] { "initialize", "get_settings" },
            lines.Select(line => JsonDocument.Parse(line).RootElement.GetProperty("request").GetProperty("subtype").GetString()));
        Assert.All(lines, line => Assert.Equal("control_request", JsonDocument.Parse(line).RootElement.GetProperty("type").GetString()));
    }

    [Fact]
    public void Process_RunsInSafeMode_LeavesNoTranscript_AndInheritsNoSessionMarkers()
    {
        var start = ModelCatalogReader.CreateStartInfo(NativeCli.Path!);

        Assert.Contains("--safe-mode", start.ArgumentList);
        Assert.Contains("--no-session-persistence", start.ArgumentList);
        Assert.False(start.Environment.ContainsKey("CLAUDECODE"));
        Assert.False(start.Environment.ContainsKey("CLAUDE_CODE_SESSION_ID"));
        Assert.False(start.Environment.ContainsKey("CLAUDE_CODE_CHILD_SESSION"));
        Assert.Empty(start.StandardInputEncoding!.GetPreamble());
        Assert.EndsWith("model-query", start.WorkingDirectory);
    }

    [Fact]
    public async Task AListedReply_IsRead()
    {
        var result = await Reader((_, _) => Output(ClaudeModelListParserTests.Initialize(
            """[{"value":"claude-opus-5-6","displayName":"Opus 5.6"}]"""))).ReadAsync();

        Assert.Equal(ModelCatalogReadOutcome.Read, result.Outcome);
        Assert.Equal("claude-opus-5-6", Assert.Single(result.Catalog!.Entries).CliValue);
    }

    [Fact]
    public async Task AFailedRun_SaysWhy()
    {
        var result = await Reader((_, _) => new ClaudeExchangeResult(1, Array.Empty<string>(), "error: unknown option\n", false))
            .ReadAsync();

        Assert.Equal(ModelCatalogReadOutcome.Failed, result.Outcome);
        Assert.Contains("unknown option", result.Detail);
    }

    [Fact]
    public async Task ATimeOut_IsAFailure()
    {
        var result = await Reader((_, _) => new ClaudeExchangeResult(null, Array.Empty<string>(), string.Empty, true)).ReadAsync();

        Assert.Equal(ModelCatalogReadOutcome.Failed, result.Outcome);
        Assert.Contains("did not answer", result.Detail);
    }

    [Theory]
    [InlineData(ClaudeCliResolutionKind.Missing)]
    [InlineData(ClaudeCliResolutionKind.Shim)]
    public async Task WithoutANativeClaude_NothingIsStarted(ClaudeCliResolutionKind kind)
    {
        var reader = new ModelCatalogReader(
            () => new ClaudeCliResolution(kind, null),
            (_, _, _) => throw new InvalidOperationException("must not run"));

        Assert.Equal(ModelCatalogReadOutcome.CliUnavailable, (await reader.ReadAsync()).Outcome);
    }

    [Fact]
    public async Task Cancellation_IsReportedAsCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var reader = new ModelCatalogReader(
            () => NativeCli, (_, _, token) => Task.FromCanceled<ClaudeExchangeResult>(token));

        Assert.Equal(ModelCatalogReadOutcome.Cancelled, (await reader.ReadAsync(cancellation.Token)).Outcome);
    }
}
