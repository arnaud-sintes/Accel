using System.Text;
using System.Text.Json;

namespace Accel.Metrics;

/// <summary>A background command or monitor a session started and has not been told the end of.</summary>
/// <param name="Kind">"shell" or "monitor".</param>
public sealed record BackgroundTask(string TaskId, string Kind, string Description, string Command, DateTime? StartedAtUtc);

/// <summary>
/// Follows one session transcript for its background tasks. A task starts with a tool result that carries its id
/// (<c>backgroundTaskId</c>, or a Monitor's <c>taskId</c>) and ends with a <c>&lt;task-notification&gt;</c> that
/// gives a status, or with a TaskStop result. A task can start far behind the tail window the other readers use,
/// so the whole file is read once and only what is appended after that. Never throws.
///
/// <para>Commands started by a sub-agent are in its own transcript and are not seen here; the session's
/// <c>shell</c> status still covers them.</para>
/// </summary>
public sealed class BackgroundTaskReader
{
    // Calls whose result has not arrived yet: the command text is on the call, the task id on the result.
    private readonly Dictionary<string, (string Kind, string Description, string Command)> _calls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BackgroundTask> _open = new(StringComparer.Ordinal);
    private long _offset;

    public IReadOnlyList<BackgroundTask> Read(string path)
    {
        lock (_open)
        {
            try
            {
                ReadAppended(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked or gone: keep what is known, try again next time.
            }

            return _open.Values.OrderBy(t => t.StartedAtUtc).ToArray();
        }
    }

    private void ReadAppended(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length < _offset)
        {
            _offset = 0;
            _calls.Clear();
            _open.Clear();
        }

        stream.Position = _offset;
        var buffer = new byte[64 * 1024];
        var line = new MemoryStream();
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            int start = 0;
            int end;
            while ((end = Array.IndexOf(buffer, (byte)'\n', start, read - start)) >= 0)
            {
                line.Write(buffer, start, end - start);
                _offset += line.Length + 1;
                Apply(Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length));
                line.SetLength(0);
                start = end + 1;
            }

            // A line still being written stays unconsumed: _offset only moves past whole lines.
            line.Write(buffer, start, read - start);
        }
    }

    private void Apply(string line)
    {
        // Parsing every line of a long transcript is the cost to avoid; most cannot matter.
        if (!Mentions(line, "\"tool_use\"") && !Mentions(line, "\"tool_result\"") && !Mentions(line, "task-notification"))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            switch (Text(root, "type"))
            {
                case "assistant":
                    ApplyCalls(root);
                    break;
                case "user":
                    ApplyResult(root);
                    break;
                case "queue-operation":
                    ApplyNotification(Text(root, "content"));
                    break;
            }
        }
        catch (JsonException)
        {
            // A damaged line says nothing.
        }
    }

    private static bool Mentions(string line, string text) => line.Contains(text, StringComparison.Ordinal);

    private void ApplyCalls(JsonElement root)
    {
        foreach (var block in Blocks(root))
        {
            string? name = Text(block, "name");
            if (Text(block, "type") != "tool_use" || name is not ("Bash" or "PowerShell" or "Monitor")
                || Text(block, "id") is not { } id || !block.TryGetProperty("input", out var input))
            {
                continue;
            }

            _calls[id] = (name == "Monitor" ? "monitor" : "shell", Text(input, "description") ?? string.Empty, Text(input, "command") ?? string.Empty);
        }
    }

    private void ApplyResult(JsonElement root)
    {
        // A finished task's notification can also come as the user message itself.
        if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object
            && Text(message, "content") is { } content)
        {
            ApplyNotification(content);
            return;
        }

        var call = default((string Kind, string Description, string Command));
        bool known = false;
        foreach (var block in Blocks(root))
        {
            if (Text(block, "tool_use_id") is { } id && _calls.Remove(id, out var found))
            {
                call = found;
                known = true;
            }
        }

        if (!root.TryGetProperty("toolUseResult", out var result) || result.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        // TaskStop answers with the id it stopped.
        if (Text(result, "task_id") is { } stopped && result.TryGetProperty("message", out _))
        {
            _open.Remove(stopped);
            return;
        }

        string? taskId = Text(result, "backgroundTaskId") ?? (known && call.Kind == "monitor" ? Text(result, "taskId") : null);
        if (!known || string.IsNullOrEmpty(taskId))
        {
            return;
        }

        DateTime? startedAt = root.TryGetProperty("timestamp", out var at) && at.ValueKind == JsonValueKind.String
            && at.TryGetDateTime(out var parsed) ? parsed.ToUniversalTime() : null;
        _open[taskId] = new BackgroundTask(taskId, call.Kind, call.Description, call.Command, startedAt);
    }

    private void ApplyNotification(string? content)
    {
        // Only a notification as a whole message: a command or a reply may merely quote one.
        if (content is null || !content.StartsWith("<task-notification>", StringComparison.Ordinal))
        {
            return;
        }

        // The status is what makes it an end: a monitor's events carry none.
        if (Between(content, "<task-id>", "</task-id>") is { } taskId && Between(content, "<status>", "</status>") is not null)
        {
            _open.Remove(taskId);
        }
    }

    private static string? Between(string text, string open, string close)
    {
        int start = text.IndexOf(open, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += open.Length;
        int end = text.IndexOf(close, start, StringComparison.Ordinal);
        return end < 0 ? null : text[start..end].Trim();
    }

    private static IEnumerable<JsonElement> Blocks(JsonElement root) =>
        root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object
        && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
            ? content.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object)
            : [];

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
