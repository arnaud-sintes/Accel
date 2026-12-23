namespace Accel.App.ViewModels;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Accel.Metrics;
using CommunityToolkit.Mvvm.ComponentModel;

/// <summary>A session that needs the user, as the panel knows it.</summary>
public sealed record InboxCandidate(string SessionId, string Name, Attention Attention, AttentionKind Need, bool IsFocused);

/// <summary>One row of the "needs you" list.</summary>
public sealed record InboxItem(string SessionId, string Name, AttentionKind Need, string Label, string Detail, string Age)
{
    public string AutomationName => $"{Name}. {Label}. {Detail} {Age}";
}

/// <summary>
/// The "needs you" list behind the title bar chip: oldest first, without the session being looked at, and only
/// after a need has lasted <see cref="Delay"/> so that a prompt answered at once never flashes up.
/// </summary>
public sealed partial class AttentionInboxViewModel : ObservableObject
{
    public static readonly TimeSpan Delay = TimeSpan.FromSeconds(1.5);

    private readonly Dictionary<(string, AttentionKind), DateTime> _firstSeenUtc = new();
    private string? _lastOpened;

    public ObservableCollection<InboxItem> Items { get; } = new();

    [ObservableProperty]
    private bool _hasItems;

    [ObservableProperty]
    private string _chipText = string.Empty;

    /// <summary>The most urgent need listed: the chip's mark.</summary>
    [ObservableProperty]
    private AttentionKind _topNeed;

    /// <summary>A need is still within its delay: call <see cref="Update"/> again shortly.</summary>
    public bool HasPending { get; private set; }

    public void Update(IEnumerable<InboxCandidate> candidates, DateTime nowUtc, bool windowActive)
    {
        var current = candidates.Where(c => c.Need != AttentionKind.None && !(windowActive && c.IsFocused)).ToList();

        var keys = current.Select(c => (c.SessionId, c.Need)).ToHashSet();
        foreach (var gone in _firstSeenUtc.Keys.Where(k => !keys.Contains(k)).ToList())
        {
            _firstSeenUtc.Remove(gone);
        }

        HasPending = false;
        var shown = new List<InboxCandidate>();
        foreach (var candidate in current)
        {
            var key = (candidate.SessionId, candidate.Need);
            if (!_firstSeenUtc.TryGetValue(key, out var first))
            {
                _firstSeenUtc[key] = first = nowUtc;
            }

            if (nowUtc - first >= Delay)
            {
                shown.Add(candidate);
            }
            else
            {
                HasPending = true;
            }
        }

        var items = shown
            .OrderBy(c => c.Attention.SinceUtc ?? _firstSeenUtc[(c.SessionId, c.Need)])
            .Select(c => new InboxItem(
                c.SessionId, c.Name, c.Need, c.Attention.Label, c.Attention.Detail,
                AgeText(nowUtc - (c.Attention.SinceUtc ?? _firstSeenUtc[(c.SessionId, c.Need)]))))
            .ToList();

        if (!items.SequenceEqual(Items))
        {
            Items.Clear();
            foreach (var item in items)
            {
                Items.Add(item);
            }
        }

        HasItems = items.Count > 0;
        ChipText = items.Count == 1 ? "1 needs you" : $"{items.Count} need you";
        TopNeed = items.Select(i => i.Need).DefaultIfEmpty(AttentionKind.None).Max();
    }

    /// <summary>The session to go to on Ctrl+Shift+A: the one after the last opened, oldest first.</summary>
    public string? Next()
    {
        if (Items.Count == 0)
        {
            return null;
        }

        int last = Items.ToList().FindIndex(i => i.SessionId == _lastOpened);
        _lastOpened = Items[(last + 1) % Items.Count].SessionId;
        return _lastOpened;
    }

    public static string AgeText(TimeSpan age) =>
        age < TimeSpan.FromMinutes(1) ? "just now"
        : age < TimeSpan.FromHours(1) ? $"{(int)age.TotalMinutes} min"
        : age < TimeSpan.FromDays(1) ? $"{(int)age.TotalHours} h"
        : $"{(int)age.TotalDays} d";
}
