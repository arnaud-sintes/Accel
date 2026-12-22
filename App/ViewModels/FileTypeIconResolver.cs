namespace Accel.App.ViewModels;

using System;
using System.Collections.Generic;
using System.IO;

/// <summary>
/// Maps a file name's extension to a short chip label and a pastel background colour by kind (code, document, data, other) for panel B's
/// file tree row (<see cref="FilesPanelNodeViewModel"/>). WPF-free and static so it stays trivially
/// unit-testable, same rationale as <see cref="Accel.Metrics.ModelBadgeTable"/>/
/// <see cref="SessionVisualStateResolver"/> for their own hex-string tables.
/// </summary>
public static class FileTypeIconResolver
{
    /// <summary>Fallback chip for any extension not in <see cref="Table"/> - a neutral gray dot
    /// rather than no chip at all, so every file row reads consistently.</summary>
    public static readonly (string Label, string ColorHex) Unknown = (string.Empty, "#FF3E4E70");

    private static readonly Dictionary<string, (string Label, string ColorHex)> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        [".md"] = ("MD", "#FFC3B5F5"),
        [".markdown"] = ("MD", "#FFC3B5F5"),
        [".json"] = ("{}", "#FFF6E08C"),
        [".jsonc"] = ("{}", "#FFF6E08C"),
        [".ts"] = ("TS", "#FF7FC4F0"),
        [".tsx"] = ("TSX", "#FF7FC4F0"),
        [".js"] = ("JS", "#FF7FC4F0"),
        [".jsx"] = ("JSX", "#FF7FC4F0"),
        [".cpp"] = ("C++", "#FF7FC4F0"),
        [".cc"] = ("C++", "#FF7FC4F0"),
        [".cxx"] = ("C++", "#FF7FC4F0"),
        [".h"] = ("H", "#FF7FC4F0"),
        [".hpp"] = ("H", "#FF7FC4F0"),
        [".cs"] = ("C#", "#FF7FC4F0"),
        [".csproj"] = ("CS", "#FF7FC4F0"),
        [".sln"] = ("SLN", "#FF7FC4F0"),
        [".py"] = ("PY", "#FF7FC4F0"),
        [".yml"] = ("YML", "#FFF6E08C"),
        [".yaml"] = ("YML", "#FFF6E08C"),
        [".xml"] = ("XML", "#FFF6E08C"),
        [".css"] = ("CSS", "#FF7FC4F0"),
        [".html"] = ("HTM", "#FF7FC4F0"),
        [".sh"] = ("SH", "#FF9CA8C0"),
        [".ps1"] = ("PS1", "#FF9CA8C0"),
        [".txt"] = ("TXT", "#FF9CA8C0"),
    };

    /// <summary>Never called for a directory row (see <see cref="FilesPanelNodeViewModel.IconLabel"/>) -
    /// only ever passed a file name.</summary>
    public static (string Label, string ColorHex) Resolve(string fileName)
    {
        string ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && Table.TryGetValue(ext, out var entry) ? entry : Unknown;
    }
}
