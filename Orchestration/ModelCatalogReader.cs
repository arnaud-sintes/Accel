namespace Accel.Orchestration;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Accel.Metrics;

/// <summary>How one attempt to read the model list ended. Reported as data rather than thrown: a failed
/// read is an ordinary outcome (logged out, Claude Code missing or too old).</summary>
public enum ModelCatalogReadOutcome
{
    /// <summary>Claude Code listed its models.</summary>
    Read,

    /// <summary>`claude` is missing, resolved to a shim, or could not be started.</summary>
    CliUnavailable,

    /// <summary>Claude Code answered that nobody is logged in.</summary>
    SignedOut,

    /// <summary>No usable answer: an error, a time-out, or a Claude Code that does not speak this.</summary>
    Failed,

    /// <summary>The run was cancelled (app shutting down).</summary>
    Cancelled,
}

/// <summary>The result of one read.</summary>
public sealed record ModelCatalogReadResult(ModelCatalogReadOutcome Outcome, ModelCatalog? Catalog, string? Detail);

/// <summary>What one run of `claude` produced.</summary>
public sealed record ClaudeExchangeResult(int? ExitCode, IReadOnlyList<string> Output, string Error, bool TimedOut);

/// <summary>
/// Asks Claude Code which models it offers, over its headless control protocol: one short-lived
/// <c>claude -p</c> process is sent the <c>initialize</c> and <c>get_settings</c> control requests, the
/// same exchange the Agent SDK's <c>supportedModels()</c> uses, and
/// <see cref="ClaudeModelListParser"/> reads the answer. It takes about a second.
///
/// <para><b>Guarantees.</b> No user message is ever written, so no prompt is sent to a model and nothing
/// is billed. <c>--safe-mode</c> keeps the user's hooks (Accel's own included), plugins and MCP servers
/// from starting, <c>--no-session-persistence</c> leaves no transcript, and the process runs in an empty
/// folder of Accel's own, so no project settings apply.</para>
///
/// <para>This replaced reading the interactive <c>/model</c> picker off the screen, which broke whenever
/// the picker's layout or the lineup changed.</para>
/// </summary>
public sealed class ModelCatalogReader
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly Func<ClaudeCliResolution> _resolveCli;
    private readonly Func<ProcessStartInfo, string, CancellationToken, Task<ClaudeExchangeResult>> _exchange;

    /// <param name="resolveCli">Test seam: replaces PATH resolution of `claude`.</param>
    /// <param name="exchange">Test seam: replaces running the process.</param>
    public ModelCatalogReader(
        Func<ClaudeCliResolution>? resolveCli = null,
        Func<ProcessStartInfo, string, CancellationToken, Task<ClaudeExchangeResult>>? exchange = null)
    {
        _resolveCli = resolveCli ?? ClaudeCliLocator.Resolve;
        _exchange = exchange ?? RunAsync;
    }

    /// <summary>Lists the models. Never throws for a failed read.</summary>
    public async Task<ModelCatalogReadResult> ReadAsync(CancellationToken cancellationToken = default)
    {
        var input = Request(ClaudeModelListParser.InitializeRequestId, "initialize") +
                    Request(ClaudeModelListParser.SettingsRequestId, "get_settings");

        var (exchange, failure) = await ExchangeAsync(input, null, cancellationToken).ConfigureAwait(false);
        if (exchange is null)
        {
            return failure!;
        }

        var list = ClaudeModelListParser.Parse(exchange.Output, DateTimeOffset.UtcNow);
        return list.Status switch
        {
            ClaudeModelListStatus.Listed => new(ModelCatalogReadOutcome.Read, list.Catalog, null),
            ClaudeModelListStatus.SignedOut => new(ModelCatalogReadOutcome.SignedOut, null, list.Detail),
            _ => new(ModelCatalogReadOutcome.Failed, null, Describe(list.Detail, exchange)),
        };
    }

    /// <summary>What a launch with <c>--model <paramref name="model"/></c> would actually run, or null when
    /// Claude Code does not say. Claude Code silently substitutes a model it will not serve, so this is the
    /// check that a listed value launches itself.</summary>
    public async Task<ClaudeAppliedSettings?> ReadAppliedAsync(string model, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        var (exchange, _) = await ExchangeAsync(
            Request(ClaudeModelListParser.SettingsRequestId, "get_settings"), model, cancellationToken).ConfigureAwait(false);
        return exchange is null ? null : ClaudeModelListParser.ParseApplied(exchange.Output);
    }

    private async Task<(ClaudeExchangeResult? Exchange, ModelCatalogReadResult? Failure)> ExchangeAsync(
        string input, string? model, CancellationToken cancellationToken)
    {
        var cli = _resolveCli();
        if (cli.Kind != ClaudeCliResolutionKind.NativeExe)
        {
            return (null, new(ModelCatalogReadOutcome.CliUnavailable, null, "the native claude.exe was not found on PATH"));
        }

        try
        {
            return (await _exchange(CreateStartInfo(cli.Path!, model), input, cancellationToken).ConfigureAwait(false), null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (null, new(ModelCatalogReadOutcome.Cancelled, null, null));
        }
        catch (Exception ex)
        {
            return (null, new(ModelCatalogReadOutcome.CliUnavailable, null, ex.Message));
        }
    }

    /// <summary>The command line, environment and folder of the process asked for the list.</summary>
    public static ProcessStartInfo CreateStartInfo(string claudeExePath, string? model = null)
    {
        var start = new ProcessStartInfo
        {
            FileName = claudeExePath,
            WorkingDirectory = QueryDirectory(),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // No byte-order mark: it would make the first request line unreadable JSON.
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in new[]
                 {
                     "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
                     "--no-session-persistence", "--safe-mode",
                 })
        {
            start.ArgumentList.Add(argument);
        }

        if (model is not null)
        {
            start.ArgumentList.Add("--model");
            start.ArgumentList.Add(model);
        }

        // See PtySession.MergeWithChildSessionMarkersStripped: the same inherited markers must not leak here.
        foreach (var marker in PtySession.ChildSessionMarkers)
        {
            start.Environment.Remove(marker);
        }

        start.Environment["DISABLE_AUTOUPDATER"] = "1";
        return start;
    }

    private static string QueryDirectory()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Accel", "model-query");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string Request(string id, string subtype) =>
        JsonSerializer.Serialize(new { type = "control_request", request_id = id, request = new { subtype } }) + "\n";

    private static string Describe(string? detail, ClaudeExchangeResult exchange)
    {
        if (exchange.TimedOut)
        {
            return $"Claude Code did not answer within {Timeout.TotalSeconds:0} seconds";
        }

        var error = exchange.Error.Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0);
        return $"{detail} (exit code {exchange.ExitCode}{(error is null ? string.Empty : ": " + error)})";
    }

    private static async Task<ClaudeExchangeResult> RunAsync(
        ProcessStartInfo start, string input, CancellationToken cancellationToken)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException("claude did not start");
        try
        {
            AccelJobObject.Shared.AssignProcess(process.SafeHandle);
        }
        catch (Exception)
        {
            // Only the kill-on-crash net; the process is short-lived and killed below if it lingers.
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), timeout.Token).ConfigureAwait(false);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // The child already exited (an unknown flag, say); its stderr says why.
            }

            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var text = await output.WaitAsync(timeout.Token).ConfigureAwait(false);
            return new ClaudeExchangeResult(
                process.ExitCode,
                text.Split('\n', StringSplitOptions.RemoveEmptyEntries),
                await error.WaitAsync(timeout.Token).ConfigureAwait(false),
                TimedOut: false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ClaudeExchangeResult(null, Array.Empty<string>(), string.Empty, TimedOut: true);
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception)
            {
                // Exited between the check and the kill.
            }
        }
    }
}
