namespace Accel.Orchestration;

using System;
using System.IO;
using System.Linq;

/// <summary>
/// Dev verb <c>model-list-probe [--verify]</c>: asks the installed `claude` for its models and prints what
/// Accel would offer. With <c>--verify</c> it also checks, for every entry, that launching with its
/// <c>--model</c> value really runs that model. A smoke test rather than a unit test because the thing
/// exercised is the real `claude.exe` and account. Sends no prompt, so it bills nothing, and writes no
/// cache.
/// </summary>
public static class ModelListSmokeTest
{
    public static int Run(TextWriter output, bool verify)
    {
        ArgumentNullException.ThrowIfNull(output);

        var reader = new ModelCatalogReader();
        var result = reader.ReadAsync().GetAwaiter().GetResult();
        if (result.Catalog is not { } catalog)
        {
            output.WriteLine($"[FAIL] the model list could not be read: {result.Outcome} - {result.Detail}");
            output.WriteLine("model-list-probe: 1 CHECK(S) FAILED");
            return 1;
        }

        output.WriteLine($"[PASS] Claude Code {catalog.ClaudeCliVersion} listed {catalog.Entries.Count} models " +
                         $"(default: {catalog.DefaultModel ?? "none"}, effort {catalog.DefaultEffort ?? "none"})");
        foreach (var entry in catalog.Entries)
        {
            var tiers = entry.SupportsEffort ? string.Join(" < ", entry.EffortTiers) : "no effort control";
            output.WriteLine($"  {entry.DisplayName,-24} --model {entry.CliValue,-30} {tiers}");
        }

        var failures = 0;
        if (verify)
        {
            foreach (var entry in catalog.Entries)
            {
                var applied = reader.ReadAppliedAsync(entry.CliValue).GetAwaiter().GetResult();
                var same = string.Equals(applied?.Model, entry.CliValue, StringComparison.OrdinalIgnoreCase);

                // An alias that was deliberately not pinned (opusplan) reports the model it resolves to.
                var alias = !entry.CliValue.Contains('-', StringComparison.Ordinal);
                var passed = same || (alias && applied?.Model is not null);
                failures += passed ? 0 : 1;
                output.WriteLine($"[{(passed ? "PASS" : "FAIL")}] --model {entry.CliValue} runs {applied?.Model ?? "(unknown)"}");
            }
        }

        output.WriteLine(failures == 0
            ? "model-list-probe: ALL CHECKS PASSED"
            : $"model-list-probe: {failures} CHECK(S) FAILED");
        return failures == 0 ? 0 : 1;
    }
}
