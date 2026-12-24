namespace Accel.App.Services;

using System;
using System.IO;
using System.Text.Json;

/// <summary>Which side panels are collapsed, and the right panel's width in PREVIEW (0: not chosen).</summary>
public sealed record PanelLayout(bool SessionsCollapsed = false, bool FilesCollapsed = false, double PreviewWidth = 0);

/// <summary>Remembers the side panels between runs, in <c>%USERPROFILE%\.claude\accel-layout.json</c>.</summary>
public sealed class PanelLayoutStore
{
    private readonly string _path;

    public PanelLayoutStore(string? path = null) =>
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "accel-layout.json");

    /// <summary>Never throws: an unreadable or damaged file is both panels open.</summary>
    public PanelLayout Load()
    {
        try
        {
            return JsonSerializer.Deserialize<PanelLayout>(File.ReadAllText(_path)) ?? new PanelLayout();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new PanelLayout();
        }
    }

    public void Save(PanelLayout layout)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(layout));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The panels just open again next time.
        }
    }
}
