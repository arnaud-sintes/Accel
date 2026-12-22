namespace Accel.Metrics;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

/// <summary>How a reply from Claude Code's control protocol was understood.</summary>
public enum ClaudeModelListStatus
{
    /// <summary>A usable list of models.</summary>
    Listed,

    /// <summary>Claude Code answered, but nobody is logged in: it then offers a generic alias list, which
    /// must not replace a list read from the user's own account.</summary>
    SignedOut,

    /// <summary>No successful <c>initialize</c> reply with at least one usable model in it.</summary>
    Unrecognized,
}

/// <summary>What <see cref="ClaudeModelListParser.Parse"/> made of one reply.</summary>
public sealed record ClaudeModelList(ClaudeModelListStatus Status, ModelCatalog? Catalog, string? Detail);

/// <summary>What Claude Code says a launch would actually run with (<c>get_settings</c>'s
/// <c>applied</c> block).</summary>
public sealed record ClaudeAppliedSettings(string? Model, string? Effort);

/// <summary>
/// Turns the JSON lines Claude Code writes in answer to the <c>initialize</c> and <c>get_settings</c>
/// control requests into a <see cref="ModelCatalog"/>. This is the same exchange the Agent SDK's
/// <c>supportedModels()</c> is built on.
///
/// <para><b>Rules that keep a new lineup from breaking Accel:</b></para>
/// <list type="bullet">
/// <item>Unknown fields and messages are ignored.</item>
/// <item>No model name, version scheme or effort vocabulary is assumed: names and tiers are shown as
/// given, in the order given.</item>
/// <item>One unusable row is skipped; it never discards the others.</item>
/// <item>A row launches the concrete model its label names (<see cref="LaunchValue"/>), so "Sonnet 5.6"
/// cannot start something else once the <c>sonnet</c> alias moves on.</item>
/// </list>
///
/// <para>The reply also carries account details and, for <c>get_settings</c>, the user's whole merged
/// settings. Only the fields named here are read, and nothing else leaves this class.</para>
/// </summary>
public static class ClaudeModelListParser
{
    /// <summary>Request id Accel tags its <c>initialize</c> request with.</summary>
    public const string InitializeRequestId = "accel-initialize";

    /// <summary>Request id Accel tags its <c>get_settings</c> request with.</summary>
    public const string SettingsRequestId = "accel-settings";

    private const string DefaultRowValue = "default";

    public static ClaudeModelList Parse(IReadOnlyList<string> lines, DateTimeOffset readAtUtc)
    {
        ArgumentNullException.ThrowIfNull(lines);

        if (FindResponse(lines, InitializeRequestId) is not { } response)
        {
            return Unrecognized("Claude Code sent no answer to the model list request");
        }

        if (IsSignedOut(response))
        {
            return new ClaudeModelList(ClaudeModelListStatus.SignedOut, null, "Claude Code is not logged in");
        }

        if (!response.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
        {
            return Unrecognized("Claude Code's answer carries no model list");
        }

        var entries = new List<ModelCatalogEntry>();
        ModelCatalogEntry? defaultRow = null;
        foreach (var row in models.EnumerateArray())
        {
            if (ToEntry(row) is not { } entry)
            {
                continue;
            }

            if (entry.Alias == DefaultRowValue)
            {
                defaultRow = entry;
            }
            else if (!entries.Exists(existing => string.Equals(existing.CliValue, entry.CliValue, StringComparison.OrdinalIgnoreCase)))
            {
                entries.Add(entry);
            }
        }

        // "Default (recommended)" only points at a model. It gets a row of its own when no other row offers
        // that model, so that whatever the account defaults to can always be picked.
        if (defaultRow is not null &&
            !entries.Exists(existing => string.Equals(existing.CliValue, defaultRow.CliValue, StringComparison.OrdinalIgnoreCase)))
        {
            entries.Insert(0, defaultRow);
        }

        if (entries.Count == 0)
        {
            return Unrecognized("Claude Code's model list has no usable entry");
        }

        var applied = ParseApplied(lines);
        var catalog = new ModelCatalog(
            entries,
            ModelCatalogSource.Discovered,
            GetString(response, "claude_code_version"),
            readAtUtc,
            applied?.Model ?? defaultRow?.CliValue,
            applied?.Effort);

        return new ClaudeModelList(ClaudeModelListStatus.Listed, catalog, null);
    }

    /// <summary>The <c>get_settings</c> answer's <c>applied</c> block, or null when there is none.</summary>
    public static ClaudeAppliedSettings? ParseApplied(IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        return FindResponse(lines, SettingsRequestId) is { } response &&
               response.TryGetProperty("applied", out var applied) &&
               applied.ValueKind == JsonValueKind.Object
            ? new ClaudeAppliedSettings(GetString(applied, "model"), GetString(applied, "effort"))
            : null;
    }

    /// <summary>
    /// What to pass after <c>--model</c> for a row. Claude Code gives both the row's own <paramref name="value"/>
    /// (which may be a moving alias such as <c>sonnet</c>) and the <paramref name="resolvedModel"/> it stands for
    /// today. The concrete id is used when it is the same model the value names; a value that is something else
    /// (<c>opusplan</c> resolves to a Sonnet id but also plans with Opus) is passed as it is.
    /// </summary>
    public static string LaunchValue(string value, string? resolvedModel)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (string.IsNullOrWhiteSpace(resolvedModel))
        {
            return value;
        }

        var bracket = value.IndexOf('[');
        var name = bracket < 0 ? value : value[..bracket];
        var suffix = bracket < 0 ? string.Empty : value[bracket..];

        if (value != DefaultRowValue && !resolvedModel.Contains(name, StringComparison.OrdinalIgnoreCase))
        {
            return value;
        }

        return resolvedModel.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? resolvedModel : resolvedModel + suffix;
    }

    private static ModelCatalogEntry? ToEntry(JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object ||
            GetString(row, "value") is not { } value ||
            (row.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True))
        {
            return null;
        }

        var launch = LaunchValue(value, GetString(row, "resolvedModel"));
        if (!ModelLaunchValue.IsPlausible(launch))
        {
            return null;
        }

        var description = GetString(row, "description");
        var name = GetString(row, "displayName") ?? launch;

        // Some logins label a row with the bare family ("Opus") and put the version at the start of the
        // description ("Opus 5.6 · ..."). The longer name is the one that tells versions apart.
        if (!name.Any(char.IsDigit) &&
            description?.Split('·')[0].Trim() is { } lead &&
            lead.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase))
        {
            name = lead;
        }

        var tiers = new List<string>();
        if (row.TryGetProperty("supportsEffort", out var supports) && supports.ValueKind == JsonValueKind.True &&
            row.TryGetProperty("supportedEffortLevels", out var levels) && levels.ValueKind == JsonValueKind.Array)
        {
            foreach (var level in levels.EnumerateArray())
            {
                if (level.ValueKind == JsonValueKind.String && level.GetString() is { } tier &&
                    ModelLaunchValue.IsPlausible(tier) && !tiers.Contains(tier))
                {
                    tiers.Add(tier);
                }
            }
        }

        var alias = string.Equals(value, launch, StringComparison.OrdinalIgnoreCase) ? null : value;
        return new ModelCatalogEntry(launch, name, description, tiers, alias);
    }

    private static bool IsSignedOut(JsonElement response) =>
        response.TryGetProperty("account", out var account) &&
        account.ValueKind == JsonValueKind.Object &&
        GetString(account, "tokenSource") == "none" &&
        GetString(account, "apiKeySource") is null or "none" &&
        GetString(account, "apiProvider") is null or "firstParty";

    /// <summary>The payload of the successful control response tagged <paramref name="requestId"/>.</summary>
    private static JsonElement? FindResponse(IReadOnlyList<string> lines, string requestId)
    {
        foreach (var line in lines)
        {
            if (!line.Contains(requestId, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    GetString(root, "type") == "control_response" &&
                    root.TryGetProperty("response", out var envelope) &&
                    envelope.ValueKind == JsonValueKind.Object &&
                    GetString(envelope, "request_id") == requestId &&
                    GetString(envelope, "subtype") == "success" &&
                    envelope.TryGetProperty("response", out var payload) &&
                    payload.ValueKind == JsonValueKind.Object)
                {
                    return payload.Clone();
                }
            }
            catch (JsonException)
            {
                // Not a JSON line (a stray warning) - the answer, if any, is on another one.
            }
        }

        return null;
    }

    private static string? GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()!.Trim()
            : null;

    private static ClaudeModelList Unrecognized(string detail) =>
        new(ClaudeModelListStatus.Unrecognized, null, detail);
}
