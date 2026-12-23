using System.Net;
using System.Text;
using Accel.Cli;
using Accel.Metrics;
using Accel.Orchestration;
using Accel.Server;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace Accel.Tests;

/// <summary>Step B: hook commands that skip a closed Accel, event routes that take only those commands, and
/// the session status monitor.</summary>
public sealed class EventFoundationTests : IDisposable
{
    private readonly string _home = Directory.CreateTempSubdirectory("accel-events-").FullName;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public void Presence_FollowsTheServerHoldingTheName()
    {
        int port = FreePort();
        Assert.False(ServerPresence.IsRunning(port));

        using (ServerPresence.Hold(port))
        {
            Assert.True(ServerPresence.IsRunning(port));
        }

        Assert.False(ServerPresence.IsRunning(port));
    }

    [Fact]
    public async Task StatusLine_StillPrintsWhenNothingIsSent()
    {
        var output = new MemoryStream();
        var options = new StatusLineCommandOptions
        {
            Port = FreePort(),
            SendToAccel = false,
            Input = new MemoryStream(Encoding.UTF8.GetBytes("{\"model\":{\"display_name\":\"Opus\"}}")),
            Output = output,
        };

        await StatusLineCommand.RunAsync(options);

        Assert.Contains("Opus", Encoding.UTF8.GetString(output.ToArray()));
    }

    [Theory]
    [InlineData(null, null, "abc-1", HttpStatusCode.Forbidden)]
    [InlineData("wrong", null, "abc-1", HttpStatusCode.Forbidden)]
    [InlineData("secret", "http://evil.example", "abc-1", HttpStatusCode.Forbidden)]
    [InlineData("secret", null, "../../x", HttpStatusCode.BadRequest)]
    [InlineData("secret", null, "abc-1", HttpStatusCode.NoContent)]
    public async Task EventRoutes_TakeOnlyAccelsOwnCommands(string? token, string? origin, string sessionId, HttpStatusCode expected)
    {
        var state = new SessionState();
        var gate = new PreviewGate { Token = "secret" };
        await using var app = EventServer.Build(0, state: state, roots: Array.Empty<string>(), preview: gate);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/events/stop")
        {
            Content = new StringContent($"{{\"session_id\":\"{sessionId}\"}}", Encoding.UTF8, "application/json"),
        };
        if (token is not null) request.Headers.Add(PreviewEndpoint.TokenHeader, token);
        if (origin is not null) request.Headers.Add("Origin", origin);

        using var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected == HttpStatusCode.NoContent, state.TryGetSession(sessionId, out _));
    }

    [Fact]
    public async Task Notify_SendsTheToken()
    {
        var state = new SessionState();
        var gate = new PreviewGate { Token = "secret" };
        await using var app = EventServer.Build(0, state: state, roots: Array.Empty<string>(), preview: gate);
        await app.StartAsync();

        await NotifyCommand.RunAsync(new Uri(app.Urls.First()).Port, "/events/stop",
            new StringReader("{\"session_id\":\"abc\"}"), token: "secret");

        Assert.True(state.TryGetSession("abc", out _));
    }

    private string Write(int pid, string json)
    {
        string path = ClaudeSessionStatusFile.DefaultPath(pid, _home);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Monitor_ReadsStatusesAndNeverTakesTheUnknownForIdle()
    {
        Write(1, """{"sessionId":"a","status":"waiting","waitingFor":"permission prompt"}""");
        Write(2, """{"sessionId":"b","status":"something-new"}""");
        Write(3, """{"sessionId":"c","status":"idle"}""");
        using var monitor = new SessionStatusMonitor(_home, pid => pid != 3);

        monitor.Refresh();

        Assert.Equal(new SessionStatus("a", SessionStatusKind.Waiting, "permission prompt"), monitor.Current["a"]);
        Assert.Equal(SessionStatusKind.Unknown, monitor.Current["b"].Kind);
        Assert.False(monitor.Current.ContainsKey("c")); // its process is gone
    }

    [Fact]
    public void Monitor_KeepsTheLastReadOverAHalfWrittenFile_AndSignalsOnlyRealChanges()
    {
        Write(1, """{"sessionId":"a","status":"busy"}""");
        using var monitor = new SessionStatusMonitor(_home, _ => true);
        monitor.Refresh();
        int changes = 0;
        monitor.Changed += () => changes++;

        Write(1, """{"sessionId":"a","sta""");
        monitor.Refresh();
        Write(1, """{"sessionId":"a","status":"busy","updatedAt":5}""");
        monitor.Refresh();

        Assert.Equal(SessionStatusKind.Busy, monitor.Current["a"].Kind);
        Assert.Equal(0, changes);

        Write(1, """{"sessionId":"a","status":"idle"}""");
        monitor.Refresh();
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Monitor_SeesAPromptWithinASecond()
    {
        Write(1, """{"sessionId":"a","status":"busy"}""");
        using var monitor = new SessionStatusMonitor(_home, _ => true);
        monitor.Start(TimeSpan.FromMinutes(1)); // the watcher alone
        var seen = new TaskCompletionSource();
        monitor.Changed += () => { if (monitor.Current["a"].Kind == SessionStatusKind.Waiting) seen.TrySetResult(); };

        Write(1, """{"sessionId":"a","status":"waiting","waitingFor":"permission prompt"}""");

        await seen.Task.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void DriftCheck_ReportsSessionsTheFilesLack()
    {
        var files = new Dictionary<string, ClaudeSessionStatusSnapshot>
        {
            ["a"] = new(1, "a", null, null, "idle", null),
        };

        Assert.StartsWith("[OK]", StatusDriftCheck.Describe("""[{"sessionId":"a","status":"idle"}]""", files));
        Assert.StartsWith("[!!]", StatusDriftCheck.Describe("""[{"sessionId":"b","status":"idle"}]""", files));
        Assert.StartsWith("[--]", StatusDriftCheck.Describe("not json", files));
    }
}
