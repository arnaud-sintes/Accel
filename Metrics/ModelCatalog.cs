namespace Accel.Metrics;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>Where a <see cref="ModelCatalog"/>'s contents came from. Surfaced in the UI (as a
/// tooltip on the model picker) rather than kept internal, because "these are the models your account
/// offers" and "these are the aliases Accel knows" are very different claims.</summary>
public enum ModelCatalogSource
{
    /// <summary>Accel's own fallback: Claude Code's family aliases, naming no version.</summary>
    BuiltIn,

    /// <summary>Listed by Claude Code itself - see <see cref="Accel.Orchestration.ModelCatalogReader"/>.</summary>
    Discovered,
}

/// <summary>
/// One selectable model. <see cref="CliValue"/> is what goes after <c>--model</c>;
/// <see cref="DisplayName"/> is what the user sees; <see cref="EffortTiers"/> is that model's own
/// effort ladder, ascending, and <b>empty means the model has no effort control at all</b>.
/// <see cref="Alias"/> is the other name Claude Code knows the row by (<c>sonnet</c>), kept so a
/// <c>settings.json</c> that says <c>"model": "sonnet"</c> still finds it.
/// </summary>
public sealed record ModelCatalogEntry(
    string CliValue,
    string DisplayName,
    string? Description,
    IReadOnlyList<string> EffortTiers,
    string? Alias = null)
{
    /// <summary>Whether this model takes <c>--effort</c> at all.</summary>
    public bool SupportsEffort => EffortTiers.Count > 0;

    /// <summary>The tier to preselect for this model: the middle of its own ladder.</summary>
    public string? DefaultEffortTier => EffortTiers.Count == 0 ? null : EffortTiers[EffortTiers.Count / 2];
}

/// <summary>
/// Whether a string can be handed to <c>--model</c> at all. This guards against a value that would be
/// read as something else on a command line (empty, containing spaces or control characters, or looking
/// like a flag). It deliberately says nothing about the shape of model names, which change.
/// </summary>
public static class ModelLaunchValue
{
    private const int MaxLength = 200;

    public static bool IsPlausible(string? value) =>
        !string.IsNullOrEmpty(value) &&
        value.Length <= MaxLength &&
        value[0] != '-' &&
        !value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '"');
}

/// <summary>
/// The set of models Accel offers, and each one's effort ladder - what the "Create session" dialog reads.
///
/// <para>The real one is listed by Claude Code (<see cref="Accel.Orchestration.ModelCatalogReader"/>):
/// the lineup depends on the Claude Code version, the account's entitlements and what Anthropic serves
/// that day, so no compiled-in list can be right. <see cref="BuiltIn"/> remains for when Claude Code has
/// never been asked successfully, and names no version so it cannot claim one it will not launch.</para>
///
/// <para>Immutable and free of any I/O.</para>
/// </summary>
public sealed record ModelCatalog(
    IReadOnlyList<ModelCatalogEntry> Entries,
    ModelCatalogSource Source,
    string? ClaudeCliVersion = null,
    DateTimeOffset? DiscoveredAtUtc = null,
    string? DefaultModel = null,
    string? DefaultEffort = null)
{
    /// <summary>Preselected when nothing else identifies a default.</summary>
    private const string FallbackDefaultModel = "sonnet";

    /// <summary>The effort levels offered for a model Accel has no list for.</summary>
    public static readonly IReadOnlyList<string> FallbackEffortTiers = new[] { "low", "medium", "high", "xhigh", "max" };

    /// <summary>Claude Code's family aliases, each meaning "whatever is latest".</summary>
    public static readonly ModelCatalog BuiltIn = new(
        new[] { "Haiku", "Sonnet", "Opus", "Fable" }
            .Select(family => new ModelCatalogEntry(
                family.ToLowerInvariant(), $"{family} (latest)", null, FallbackEffortTiers))
            .ToArray(),
        ModelCatalogSource.BuiltIn);

    /// <summary>Families from the most to the least capable.</summary>
    private static readonly string[] FamiliesByQuality = { "fable", "opus", "sonnet", "haiku" };

    /// <summary>
    /// The entries as the model picker shows them: by family (<see cref="FamiliesByQuality"/>), then from the
    /// newest version to the oldest. A family not listed there comes last, and entries that tie keep the order
    /// Claude Code gave them.
    /// </summary>
    public IReadOnlyList<ModelCatalogEntry> EntriesInDisplayOrder() =>
        Entries.OrderBy(FamilyRank).ThenByDescending(VersionOf).ToArray();

    private static int FamilyRank(ModelCatalogEntry entry)
    {
        var rank = Array.FindIndex(
            FamiliesByQuality, family => entry.CliValue.Contains(family, StringComparison.OrdinalIgnoreCase));
        return rank < 0 ? FamiliesByQuality.Length : rank;
    }

    /// <summary>The version in the display name ("Opus 4.8" is 4.8, "Sonnet 5" is 5.0). A name without one
    /// stands for the latest, so it sorts first in its family.</summary>
    private static Version VersionOf(ModelCatalogEntry entry)
    {
        var match = System.Text.RegularExpressions.Regex.Match(entry.DisplayName, @"(\d+)(?:\.(\d+))?");
        return match.Success && int.TryParse(match.Groups[1].Value, out var major)
            ? new Version(major, int.TryParse(match.Groups[2].Value, out var minor) ? minor : 0)
            : new Version(int.MaxValue, 0);
    }

    /// <summary>True when this catalog came from Claude Code rather than from <see cref="BuiltIn"/>.</summary>
    public bool IsDiscovered => Source == ModelCatalogSource.Discovered;

    /// <summary>
    /// The <c>--model</c> value to preselect: the model Claude Code would run with no flag
    /// (<see cref="DefaultModel"/>), then <see cref="FallbackDefaultModel"/>, then the first entry. Null
    /// only for an empty catalog.
    /// </summary>
    public string? ResolveDefaultModel() =>
        (Find(DefaultModel) ?? Find(FallbackDefaultModel) ?? Entries.FirstOrDefault())?.CliValue;

    /// <summary>
    /// The entry matching <paramref name="value"/> by <see cref="ModelCatalogEntry.CliValue"/>, else by
    /// <see cref="ModelCatalogEntry.Alias"/>, ignoring case; null when neither does.
    /// </summary>
    public ModelCatalogEntry? Find(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var wanted = value.Trim();
        return Entries.FirstOrDefault(entry => string.Equals(entry.CliValue, wanted, StringComparison.OrdinalIgnoreCase))
               ?? Entries.FirstOrDefault(entry => string.Equals(entry.Alias, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// <paramref name="value"/>'s effort ladder; <see cref="FallbackEffortTiers"/> for a model this catalog
    /// does not list, since offering a tier Claude Code then ignores is a smaller harm than hiding one.
    /// </summary>
    public IReadOnlyList<string> EffortTiersFor(string? value) => Find(value)?.EffortTiers ?? FallbackEffortTiers;

    /// <summary>A short provenance description for the model picker's tooltip.</summary>
    /// <param name="failureNote">A sentence about the last failed attempt to ask Claude Code, if any.</param>
    public string DescribeSource(string? failureNote = null)
    {
        var text = IsDiscovered
            ? $"Listed by Claude Code{(ClaudeCliVersion is null ? string.Empty : " " + ClaudeCliVersion)}" +
              $"{(DiscoveredAtUtc is null ? string.Empty : $" on {DiscoveredAtUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm}")}."
            : "Claude Code's model aliases - its own list has not been read, so this may not match what your account offers.";

        return string.IsNullOrWhiteSpace(failureNote) ? text : $"{text} {failureNote}";
    }
}
