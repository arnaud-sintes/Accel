namespace Accel.Metrics;

/// <summary>
/// One resolved model badge: a single letter to render inside a small chip, plus the chip's
/// colour, plus whether anything in <see cref="ModelBadgeTable"/>'s table actually matched
/// <see cref="ModelBadgeTable.Resolve(string?)"/>'s input (vs. falling through to the
/// "unrecognized" default) - the same true/false "matched" shape <see cref="ModelWindowTable"/>
/// reports, for the same reason: callers that want to distinguish "we know this model family"
/// from "we have no idea" need it.
/// </summary>
public readonly record struct ModelBadge(string Letter, string ColorHex, bool Matched)
{
    /// <summary>Rendered for any model id that matches nothing in the table.</summary>
    public static readonly ModelBadge Unmatched = new("?", UnmatchedColorHex, false);

    public const string UnmatchedColorHex = "#FF6B7280"; // neutral gray - never the only signal (the letter differs too)
}

/// <summary>
/// Resolves an opaque model-id string (e.g. "claude-opus-4-8", "claude-haiku-4-5-20251001") to a
/// letter-in-chip badge for panel A (P1-T4, locked-in decision 9): <c>O</c>=Opus, <c>S</c>=Sonnet,
/// <c>H</c>=Haiku, <c>F</c>=Fable, <c>?</c>=unmatched. Colour differs per family, but colour is
/// never the only signal here either - the letter always differs alongside it, same principle as
/// <c>MonitorTreeBuilder.GlyphFor</c>'s state glyphs.
///
/// <para>Deliberately mirrors <see cref="ModelWindowTable.Resolve(string?,out bool)"/>'s exact
/// algorithm - exact match first, then longest-prefix match, then a fixed "unmatched" default -
/// so there is exactly one model-id matching strategy in this codebase, not two independently
/// maintained ones. The table here is keyed on the model *family* prefix (e.g.
/// <c>"claude-opus"</c>) rather than <see cref="ModelWindowTable"/>'s specific dated/tiered ids,
/// since every observed id for a family (dated or not, "-1m" or not) shares the same family
/// prefix and therefore the same badge.</para>
/// </summary>
public static class ModelBadgeTable
{
    private static readonly (string Prefix, string Letter, string ColorHex)[] Table =
    {
        // Green - Haiku family (least complex).
        ("claude-haiku", "H", "#FF10B981"),

        // Blue - Sonnet family.
        ("claude-sonnet", "S", "#FF3B82F6"),

        // Purple - Opus family.
        ("claude-opus", "O", "#FF9061F9"),

        // Amber - Fable family.
        ("claude-fable", "F", "#FFF59E0B"),
    };

    /// <summary>Case-insensitive keyword fallback for the rendered <c>ModelDisplayName</c> form
    /// (e.g. "Sonnet 5", "Opus 4.5") that <c>MonitorTreeBuilder.BuildSessionNode</c> prefers over
    /// the raw model id for live sessions - the raw id (<c>claude-sonnet-5</c>) the exact/prefix
    /// tier above matches is only what historical (transcript-derived) sessions actually carry in
    /// that same column. Same letter/colour per family either way; this is purely a second, more
    /// lenient tier for a different input shape, not a second matching strategy.</summary>
    private static readonly (string Keyword, string Letter, string ColorHex)[] DisplayNameKeywords =
    {
        ("opus", "O", "#FF9061F9"),
        ("sonnet", "S", "#FF3B82F6"),
        ("haiku", "H", "#FF10B981"),
        ("fable", "F", "#FFF59E0B"),
    };

    /// <summary>
    /// Resolves <paramref name="modelId"/> to a badge. Never throws on null/empty input - returns
    /// <see cref="ModelBadge.Unmatched"/> in that case, same as for any unrecognized string.
    /// </summary>
    public static ModelBadge Resolve(string? modelId)
    {
        if (string.IsNullOrEmpty(modelId))
        {
            return ModelBadge.Unmatched;
        }

        foreach (var (prefix, letter, colorHex) in Table)
        {
            if (string.Equals(prefix, modelId, StringComparison.Ordinal))
            {
                return new ModelBadge(letter, colorHex, true);
            }
        }

        int bestPrefixLength = -1;
        string bestLetter = ModelBadge.Unmatched.Letter;
        string bestColorHex = ModelBadge.Unmatched.ColorHex;

        foreach (var (prefix, letter, colorHex) in Table)
        {
            if (prefix.Length > bestPrefixLength && modelId.StartsWith(prefix, StringComparison.Ordinal))
            {
                bestPrefixLength = prefix.Length;
                bestLetter = letter;
                bestColorHex = colorHex;
            }
        }

        if (bestPrefixLength >= 0)
        {
            return new ModelBadge(bestLetter, bestColorHex, true);
        }

        foreach (var (keyword, letter, colorHex) in DisplayNameKeywords)
        {
            if (modelId.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return new ModelBadge(letter, colorHex, true);
            }
        }

        return ModelBadge.Unmatched;
    }
}
