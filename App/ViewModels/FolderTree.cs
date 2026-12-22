namespace Accel.App.ViewModels;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

/// <summary>One folder row of panel A's tree. <see cref="Path"/> is the configured root path when
/// <see cref="IsRoot"/>, else the shared parent folder; <see cref="Label"/> is what the row shows: the whole path
/// for a top-level row, the part below the parent row otherwise.</summary>
public sealed record FolderTreeNode(string Path, string Label, bool IsRoot, IReadOnlyList<FolderTreeNode> Children);

/// <summary>
/// Arranges the flat list of root folders as a tree, for display only. A folder gets a row when it is a root, or
/// when at least two rows would share it as parent; anything else is folded into its child's label. A drive is
/// never a grouping row unless it is itself a root. Matched on the path text, ignoring case, never on the disk.
/// </summary>
public static class FolderTree
{
    private static readonly char[] Separators = ['\\', '/'];

    private sealed class Trie
    {
        public string Path = string.Empty;
        public string? Root;
        public readonly SortedDictionary<string, Trie> Children = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The top-level rows, alphabetical; paths that are not rooted (a label, not a folder) come last, as
    /// given.</summary>
    public static IReadOnlyList<FolderTreeNode> Arrange(IEnumerable<string> rootPaths)
    {
        var drives = new SortedDictionary<string, Trie>(StringComparer.OrdinalIgnoreCase);
        var others = new List<FolderTreeNode>();

        foreach (var root in rootPaths)
        {
            string drive = System.IO.Path.IsPathRooted(root) ? System.IO.Path.GetPathRoot(root) ?? string.Empty : string.Empty;
            if (drive.Length == 0)
            {
                others.Add(new FolderTreeNode(root, root, true, []));
                continue;
            }

            string driveKey = drive.TrimEnd(Separators);
            if (!drives.TryGetValue(driveKey, out var node))
            {
                drives.Add(driveKey, node = new Trie { Path = drive });
            }

            int end = drive.Length;
            foreach (var segment in root[drive.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries))
            {
                int start = root.IndexOf(segment, end, StringComparison.Ordinal);
                end = start + segment.Length;
                if (!node.Children.TryGetValue(segment, out var child))
                {
                    node.Children.Add(segment, child = new Trie { Path = root[..end] });
                }

                node = child;
            }

            if (node.Root is null)
            {
                node.Root = root;
            }
            else
            {
                others.Add(new FolderTreeNode(root, root, true, [])); // the same folder written twice
            }
        }

        var top = new List<FolderTreeNode>();
        foreach (var drive in drives.Values)
        {
            if (drive.Root is not null)
            {
                top.Add(Build(drive, parentPath: null));
            }
            else
            {
                top.AddRange(drive.Children.Values.Select(c => Build(c, parentPath: null)));
            }
        }

        top.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
        top.AddRange(others);
        return top;
    }

    private static FolderTreeNode Build(Trie node, string? parentPath)
    {
        while (node.Root is null && node.Children.Count == 1)
        {
            node = node.Children.Values.First();
        }

        string path = node.Root ?? node.Path;
        string label = parentPath is null ? path : path[parentPath.TrimEnd(Separators).Length..].Trim(Separators);
        var children = node.Children.Values
            .Select(c => Build(c, path))
            .OrderBy(c => c.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new FolderTreeNode(path, label, node.Root is not null, children);
    }
}
