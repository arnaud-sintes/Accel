namespace Accel.Cli;

using System;
using System.IO;

/// <summary>
/// The Claude Code skill that teaches sessions to open preview tabs, written to the user's skills folder at
/// startup and removed by <c>--uninstall</c>. A skill of the same name that Accel did not write is left alone.
/// </summary>
public static class PreviewSkill
{
    private const string Marker = "<!-- managed by Accel: rewritten at each start -->";

    public static string DefaultPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".claude", "skills", "accel-preview", "SKILL.md");

    public static string Content(string exePath)
    {
        var exe = exePath.Replace('\\', '/');
        return $"""
            ---
            name: accel-preview
            description: Show a file to the user inside Accel, in the preview side panel or a tab. Use when the user asks to open, show or preview a mockup, page, image, screenshot, diagram or PDF (HTML, SVG, PNG, JPEG, GIF, WebP, BMP, ICO, PDF), and also without being asked as soon as you have made one of these for the user to look at.
            ---
            {Marker}

            **When to show without being asked.** If the environment variable `{PreviewEndpoint.TabVariable}` is set, Accel started
            this session: once a mockup, page, chart, diagram, image or PDF that you made for the user to look at is
            finished, show it, and say so in one line. Show each file once.

            Do not show on your own: source code or assets you edited as part of a project, test output, temporary or
            intermediate files, or images you made only to check your own work. If you are a sub-agent, leave this to
            the session that started you. If the variable is not set, show only when asked.

            Run, with the file's full path:

                "{exe}" open "<full path of the file>"

            From PowerShell, use `& "{exe}" open "<full path of the file>" | Write-Output` (without the pipe it neither waits
            nor shows the answer). The command prints where the file was shown.

            - The file appears in the preview panel beside your session, which suits images, diagrams and narrow pages.
              Add `--tab` after the path for a full-width tab (a full-page mockup, or when the user asks for a tab).
            - The preview reloads by itself when the file changes, so do not run the command again after editing it.
            - The page can only load files from its own folder and the folders below it. It has no network access,
              so inline what it needs: fonts, scripts and images from a CDN will not load.
            - If the command says Accel is not running, give the user the file path instead.

            """;
    }

    /// <summary>Writes the skill if it is missing or out of date. Never throws: it is a convenience.</summary>
    public static void Install(string skillPath, string exePath)
    {
        try
        {
            var content = Content(exePath);
            if (File.Exists(skillPath))
            {
                var existing = File.ReadAllText(skillPath);
                if (existing == content || !existing.Contains(Marker, StringComparison.Ordinal))
                {
                    return;
                }
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(skillPath))!);
            File.WriteAllText(skillPath, content);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void Remove(string skillPath)
    {
        try
        {
            if (!File.Exists(skillPath) || !File.ReadAllText(skillPath).Contains(Marker, StringComparison.Ordinal))
            {
                return;
            }

            File.Delete(skillPath);
            var folder = Path.GetDirectoryName(Path.GetFullPath(skillPath))!;
            if (Directory.GetFileSystemEntries(folder).Length == 0)
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
