namespace Accel.Metrics;

using System.Text.RegularExpressions;

/// <summary>
/// The short version number ("5.6") shown beside a row's model badge. Reads both shapes a row's model column
/// carries: the display name of a live session ("Sonnet 5.6") and the raw id of a transcript-derived one
/// ("claude-sonnet-5-6", "claude-haiku-4-5-20251001", or the older "claude-3-5-sonnet-20241022").
/// </summary>
public static partial class ModelVersionLabel
{
    // A version part is at most two digits, so the 8-digit release date of a dated id is never read as one.
    [GeneratedRegex(@"(?:fable|opus|sonnet|haiku)[\s-]+(\d{1,2})(?!\d)(?:[.-](\d{1,2})(?!\d))?", RegexOptions.IgnoreCase)]
    private static partial Regex FamilyThenVersion();

    [GeneratedRegex(@"claude-(\d{1,2})(?!\d)(?:-(\d{1,2})(?!\d))?-(?:fable|opus|sonnet|haiku)", RegexOptions.IgnoreCase)]
    private static partial Regex VersionThenFamily();

    /// <summary>The version, or an empty string when <paramref name="model"/> names none - never a guess.</summary>
    public static string From(string? model)
    {
        if (string.IsNullOrEmpty(model))
        {
            return string.Empty;
        }

        Match match = FamilyThenVersion().Match(model);
        if (!match.Success)
        {
            match = VersionThenFamily().Match(model);
        }

        if (!match.Success)
        {
            return string.Empty;
        }

        return match.Groups[2].Success ? $"{match.Groups[1].Value}.{match.Groups[2].Value}" : match.Groups[1].Value;
    }
}
