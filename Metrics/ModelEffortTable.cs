namespace Accel.Metrics;

using System;

/// <summary>
/// Whether panels A and E draw effort bars for a session or agent.
///
/// <para>Which levels a model offers when creating a session comes from Claude Code itself
/// (<see cref="ModelCatalog"/>). A running session only gives a resolved model id and, when it has one,
/// its effort: a reported effort is always shown. Without one, the bars are hidden for Haiku only, some
/// of whose versions have no effort control ("not applicable", as opposed to "unknown").</para>
/// </summary>
public static class ModelEffortTable
{
    public static bool SupportsEffort(ModelBadge badge, string? reportedEffort = null) =>
        EffortBarLevel.Resolve(reportedEffort) > 0 ||
        !badge.Matched ||
        !string.Equals(badge.Letter, "H", StringComparison.Ordinal);
}
