namespace Accel.Metrics;

using System;
using System.Linq;
using System.Text.Json;
using Accel.Orchestration;

/// <summary>Why a session needs the user, from the least urgent to the most.</summary>
public enum AttentionKind
{
    None,

    /// <summary>A turn ended and has not been looked at.</summary>
    Finished,

    /// <summary>A turn ended on an error.</summary>
    Failed,

    /// <summary>Stopped on a permission prompt or a question: nothing moves until the user answers.</summary>
    Blocked,
}

/// <summary>What hooks told about a session, beyond its figures.</summary>
public sealed record SessionNote(
    string? RequestTool = null,
    string? RequestText = null,
    DateTime? RequestAtUtc = null,
    string? TurnText = null,
    bool TurnFailed = false);

/// <param name="Label">"Permission", "Question", "Finished"...</param>
/// <param name="Detail">One plain line: the command, the question, the end of the answer.</param>
public sealed record Attention(AttentionKind Kind, string Label, string Detail, DateTime? SinceUtc)
{
    public static readonly Attention None = new(AttentionKind.None, string.Empty, string.Empty, null);
}

/// <summary>Decides what a session needs from its status file, its hooks and its activity. Pure.</summary>
public static class AttentionResolver
{
    public const string BlockedWire = "blocked";
    public const string FailedWire = "failed";
    public const string FinishedWire = "finished";

    private const int MaxDetail = 160;

    // The hook and the status file are written separately: a request this much older than the status change
    // still belongs to it.
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(10);

    public static Attention Resolve(
        bool isLive,
        ClaudeSessionStatusSnapshot? status,
        SessionNote? note,
        DateTime? waitingSinceUtc,
        SessionActivity activity)
    {
        if (!isLive)
        {
            return Attention.None;
        }

        if (status?.Status == ClaudeSessionStatusFile.StatusWaiting)
        {
            DateTime? changed = status.StatusUpdatedAt is { } millis
                ? DateTimeOffset.FromUnixTimeMilliseconds(millis).UtcDateTime
                : null;
            bool current = note?.RequestAtUtc is { } asked && (changed is null || asked >= changed - Slack);
            string label = !current ? "Waiting" : note!.RequestTool switch
            {
                "AskUserQuestion" => "Question",
                "ExitPlanMode" => "Plan to approve",
                _ => "Permission",
            };
            return new Attention(
                AttentionKind.Blocked,
                label,
                PlainLine(current ? note!.RequestText : status.WaitingFor),
                changed ?? note?.RequestAtUtc);
        }

        if (waitingSinceUtc is null || activity == SessionActivity.Working)
        {
            return Attention.None;
        }

        bool failed = note?.TurnFailed == true;
        return new Attention(
            failed ? AttentionKind.Failed : AttentionKind.Finished,
            failed ? "Failed" : "Finished",
            PlainLine(note?.TurnText),
            waitingSinceUtc);
    }

    /// <summary>What a permission request asks for, in one line.</summary>
    public static string DescribeRequest(string? tool, JsonElement input)
    {
        string? text = null;
        if (input.ValueKind == JsonValueKind.Object)
        {
            if (input.TryGetProperty("questions", out var questions) && questions.ValueKind == JsonValueKind.Array
                && questions.GetArrayLength() > 0 && questions[0].ValueKind == JsonValueKind.Object)
            {
                text = Text(questions[0], "question");
            }

            text ??= Text(input, "command") ?? Text(input, "file_path") ?? Text(input, "url") ?? Text(input, "description");
        }

        return PlainLine(text ?? tool);
    }

    /// <summary>Text from a session is untrusted: one line, no control or formatting characters, cut short.</summary>
    public static string PlainLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var plain = new string(text
            .Select(c => char.IsWhiteSpace(c) || char.IsControl(c) ? ' ' : c)
            .Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)
            .ToArray());
        plain = string.Join(' ', plain.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return plain.Length <= MaxDetail ? plain : plain[..(MaxDetail - 1)] + "…";
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static string? ToWire(AttentionKind kind) => kind switch
    {
        AttentionKind.Blocked => BlockedWire,
        AttentionKind.Failed => FailedWire,
        AttentionKind.Finished => FinishedWire,
        _ => null,
    };
}
