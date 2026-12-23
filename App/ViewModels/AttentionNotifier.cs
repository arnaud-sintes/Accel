namespace Accel.App.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>A desktop notification to raise.</summary>
/// <param name="SessionId">The session a click goes to.</param>
public sealed record AttentionNotification(string SessionId, string Title, string Body);

/// <summary>
/// Decides when a listed need deserves a desktop notification: once per session and kind, only while Accel is in
/// the background, and never for something already seen - in the chip, or on screen - while it was in front.
/// </summary>
public sealed class AttentionNotifier
{
    private readonly HashSet<(string, Accel.Metrics.AttentionKind)> _done = new();

    public AttentionNotification? Next(
        IReadOnlyCollection<InboxCandidate> candidates, IReadOnlyCollection<InboxItem> items, bool windowActive)
    {
        // Answered or viewed: the next need of that session is a new one.
        var live = candidates.Select(c => (c.SessionId, c.Need)).ToHashSet();
        _done.RemoveWhere(k => !live.Contains(k));

        if (windowActive)
        {
            _done.UnionWith(items.Select(i => (i.SessionId, i.Need)));
            _done.UnionWith(candidates.Where(c => c.IsFocused).Select(c => (c.SessionId, c.Need)));
            return null;
        }

        var fresh = items.Where(i => _done.Add((i.SessionId, i.Need))).ToList();
        if (fresh.Count == 0)
        {
            return null;
        }

        // Windows shows one notification at a time, so several at once are one summary; a click goes to the oldest.
        var first = fresh[0];
        return fresh.Count == 1
            ? new AttentionNotification(
                first.SessionId,
                Cut(first.Name, 63),
                Cut(first.Detail.Length == 0 ? first.Label : $"{first.Label}: {first.Detail}", 255))
            : new AttentionNotification(
                first.SessionId,
                $"{fresh.Count} sessions need you",
                Cut(string.Join(", ", fresh.Select(i => i.Name)), 255));
    }

    // The lengths Windows accepts for a notification's title and text.
    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
