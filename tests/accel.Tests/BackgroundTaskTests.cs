using System.Text.Json;
using Accel.App.ViewModels;
using Accel.Metrics;
using Accel.Orchestration;
using Xunit;

namespace Accel.Tests;

public sealed class BackgroundTaskTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("accel-bg-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Transcript => Path.Combine(_dir, "session.jsonl");

    private static string Call(string id, string tool, string command) => JsonSerializer.Serialize(new
    {
        type = "assistant",
        message = new { content = new object[] { new { type = "tool_use", id, name = tool, input = new { command, description = "Serve" } } } },
    });

    private static string Result(string id, object toolUseResult) => JsonSerializer.Serialize(new
    {
        type = "user",
        timestamp = "2026-12-23T10:00:00Z",
        message = new { content = new object[] { new { type = "tool_result", tool_use_id = id, content = "ok" } } },
        toolUseResult,
    });

    private static string Ended(string taskId) => JsonSerializer.Serialize(new
    {
        type = "queue-operation",
        operation = "enqueue",
        content = $"<task-notification>\n<task-id>{taskId}</task-id>\n<status>completed</status>\n</task-notification>",
    });

    private void Append(params string[] lines) => File.AppendAllText(Transcript, string.Concat(lines.Select(l => l + "\n")));

    [Fact]
    public void Read_ListsABackgroundCommandUntilItsNotification()
    {
        var reader = new BackgroundTaskReader();
        Append(Call("t1", "Bash", "npm start"), Result("t1", new { backgroundTaskId = "b1" }));

        var task = Assert.Single(reader.Read(Transcript));
        Assert.Equal(("b1", "shell", "Serve", "npm start"), (task.TaskId, task.Kind, task.Description, task.Command));

        Append(Ended("b1"));
        Assert.Empty(reader.Read(Transcript));
    }

    [Fact]
    public void Read_DropsAStoppedMonitor_AndIgnoresAForegroundCommandOrAQuotedNotification()
    {
        var reader = new BackgroundTaskReader();
        Append(
            Call("t1", "Monitor", "tail -f log"), Result("t1", new { taskId = "m1" }),
            Call("t2", "Bash", "ls"), Result("t2", new { stdout = "<task-id>m1</task-id><status>completed</status>" }));
        Assert.Equal("monitor", Assert.Single(reader.Read(Transcript)).Kind);

        Append(Call("t3", "TaskStop", ""), Result("t3", new { task_id = "m1", message = "Successfully stopped task" }));
        Assert.Empty(reader.Read(Transcript));
    }

    [Fact]
    public void Read_WaitsForAWholeLine()
    {
        var reader = new BackgroundTaskReader();
        Append(Call("t1", "Bash", "sleep 9"));
        string result = Result("t1", new { backgroundTaskId = "b1" });
        File.AppendAllText(Transcript, result[..20]);
        Assert.Empty(reader.Read(Transcript));

        File.AppendAllText(Transcript, result[20..] + "\n");
        Assert.Single(reader.Read(Transcript));
    }

    [Theory]
    [InlineData(SessionActivity.Idle, "shell", false, SessionActivity.Shell)]
    [InlineData(SessionActivity.Working, "shell", false, SessionActivity.Shell)]
    [InlineData(SessionActivity.Idle, null, true, SessionActivity.Shell)]
    [InlineData(SessionActivity.Working, "busy", true, SessionActivity.Working)]
    [InlineData(SessionActivity.Idle, "idle", false, SessionActivity.Idle)]
    [InlineData(SessionActivity.None, "shell", true, SessionActivity.None)]
    public void WithShells_KeepsTheSpinnerForTurnsAndShowsTheShellOtherwise(
        SessionActivity activity, string? status, bool hasTasks, SessionActivity expected) =>
        Assert.Equal(expected, SessionActivityResolver.WithShells(activity, status, hasTasks));

    [Fact]
    public void ReadLiveBySession_SkipsDeadProcesses()
    {
        string sessions = Directory.CreateDirectory(Path.Combine(_dir, ".claude", "sessions")).FullName;
        File.WriteAllText(Path.Combine(sessions, "1.json"), """{"sessionId":"alive","status":"shell","startedAt":5}""");
        File.WriteAllText(Path.Combine(sessions, "2.json"), """{"sessionId":"dead","status":"busy"}""");

        var statuses = ClaudeSessionStatusFile.ReadLiveBySession(_dir, pid => pid == 1);

        var status = Assert.Single(statuses).Value;
        Assert.Equal(("alive", "shell", 5L), (status.SessionId, status.Status, status.StartedAt));
    }

    [Fact]
    public void ForTask_ShowsTheCommandOnOneLine()
    {
        var node = AgentGraphNodeViewModel.ForTask(
            new BackgroundTaskDto("b1", "shell", "", "echo a\n\techo b"), "parent", DateTime.UtcNow);

        Assert.Equal("echo a echo b", node.DisplayName);
        Assert.Equal(AgentGraphNodeRole.Task, node.Role);
        Assert.False(node.ShowEffortBars);
    }
}
