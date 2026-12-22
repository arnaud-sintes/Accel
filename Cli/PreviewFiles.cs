namespace Accel.Cli;

using System;
using System.Collections.Generic;
using System.IO;

/// <summary>
/// Which files a preview tab can show, and how its pages are served. Shared by the <c>open</c> command, the
/// server route and the viewer, so all three agree on what is acceptable.
/// </summary>
public static class PreviewFiles
{
    private static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico",
    };

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".htm"] = "text/html; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".ico"] = "image/x-icon",
        [".pdf"] = "application/pdf",
        [".css"] = "text/css; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".mjs"] = "text/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".txt"] = "text/plain; charset=utf-8",
        [".md"] = "text/plain; charset=utf-8",
        [".xml"] = "application/xml; charset=utf-8",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        [".ttf"] = "font/ttf",
        [".mp4"] = "video/mp4",
        [".webm"] = "video/webm",
    };

    /// <summary>What a previewed page may do: use files from its own folder and inline code, nothing else.</summary>
    public const string ContentSecurityPolicy =
        "default-src 'self' 'unsafe-inline' 'unsafe-eval' data: blob:; connect-src 'self'; form-action 'none'; " +
        "object-src 'none'; base-uri 'self'";

    /// <summary>Whether the file has no useful text view, so opening it means previewing it.</summary>
    public static bool IsPreviewOnly(string path) =>
        Images.Contains(Path.GetExtension(path)) || HasExtension(path, ".pdf");

    /// <summary>Whether a preview tab can show this kind of file.</summary>
    public static bool IsPreviewable(string path) =>
        IsPreviewOnly(path) || HasExtension(path, ".html") || HasExtension(path, ".htm") || HasExtension(path, ".svg");

    public static string ContentTypeOf(string path) =>
        ContentTypes.TryGetValue(Path.GetExtension(path), out var type) ? type : "application/octet-stream";

    /// <summary>
    /// Checks a path someone asked to preview: a fully qualified path on a drive (no network or device path, no
    /// alternate data stream) to an existing file of a previewable kind.
    /// </summary>
    public static bool TryValidate(string? path, out string fullPath, out string error)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            error = "A full file path is required.";
            return false;
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
        {
            error = "Network and device paths cannot be previewed.";
            return false;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = "That is not a valid path.";
            return false;
        }

        if (full.IndexOf(':', 2) >= 0 || !IsPreviewable(full))
        {
            error = "Only HTML, SVG, PNG, JPEG, GIF, WebP, BMP, ICO and PDF files can be previewed.";
            return false;
        }

        if (!File.Exists(full))
        {
            error = $"No such file: {full}";
            return false;
        }

        fullPath = full;
        error = string.Empty;
        return true;
    }

    /// <summary>
    /// The file a previewed page's request points at, inside <paramref name="folder"/>; null for anything that
    /// would leave the folder.
    /// </summary>
    public static string? ResolveInFolder(string folder, Uri request)
    {
        var relative = Uri.UnescapeDataString(request.AbsolutePath).TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
        if (relative.Length == 0 || relative.Contains(':'))
        {
            return null;
        }

        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static bool HasExtension(string path, string extension) =>
        string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase);
}
