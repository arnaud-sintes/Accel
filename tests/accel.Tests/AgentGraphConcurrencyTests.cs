using Accel.App.ViewModels;
using Accel.Metrics;
using Xunit;

namespace Accel.Tests;

/// <summary>Sub-agents running at the same time: in one session, and in two.</summary>
public sealed class AgentGraphConcurrencyTests
{
    private static string Tick(string session, params string[] agents) =>
        $"{{\"session_id\":\"{session}\",\"tasks\":[{string.Join(",", agents.Select(a => $"{{\"id\":\"{a}\"}}"))}]}}";

    private static string[] Live(SessionState state) =>
        state.GetAllAgents().Where(a => a.Status == AgentStatus.Live).Select(a => a.AgentId).Order().ToArray();

    [Fact]
    public void One_sessions_tick_leaves_the_other_sessions_agents_alone()
    {
        var state = new SessionState();

        MetricsPipeline.HandleSubagentStatusLine(Tick("s1", "a1", "a2"), state);
        MetricsPipeline.HandleSubagentStatusLine(Tick("s2", "b1"), state);

        Assert.Equal("a1 a2 b1", string.Join(" ", Live(state)));

        // Within its own session, an agent that leaves the list is still dropped.
        MetricsPipeline.HandleSubagentStatusLine(Tick("s1", "a2"), state);

        Assert.Equal("a2 b1", string.Join(" ", Live(state)));
    }

    [Fact]
    public void Concurrent_agents_keep_their_order_whoever_reported_last()
    {
        var state = new SessionState();
        var start = DateTime.UtcNow.AddMinutes(-5);
        state.UpdateSessionSnapshot(new SessionSnapshot(
            SessionId: "s1", ModelId: "claude-opus-5", ModelDisplayName: "Opus", EffortLevel: "high",
            ContextWindowSize: 200_000, UsedTokens: 1, UsedPercentage: 0, RemainingPercentage: 100,
            CostUsd: null, PayloadVersion: null, ReceivedAtUtc: DateTime.UtcNow));

        void Report(string id, int startedSecond, int reportedSecond) => state.UpdateAgentRecord(new AgentRecord(
            AgentId: id, AgentType: "general-purpose", ParentSessionId: "s1", ModelId: "claude-sonnet-5",
            EffortLevel: "medium", InputTokens: 1, OutputTokens: 1, CacheCreationInputTokens: 0, CacheReadInputTokens: 0,
            ContextWindowSize: 200_000, Status: AgentStatus.Live, ReceivedAtUtc: start.AddSeconds(reportedSecond),
            Source: "subagentStatusLine", StartedAtUtc: start.AddSeconds(startedSecond), StartedAtSource: "task_start_time"));

        var projects = Path.Combine(Path.GetTempPath(), "accel-graph-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(projects, "C--work"));
        File.WriteAllText(Path.Combine(projects, "C--work", "s1.jsonl"), "{\"type\":\"user\",\"cwd\":\"C:\\\\work\"}\n");
        try
        {
            var builder = new RootsTreeBuilder();
            string Order() => string.Join(' ', builder.Build(new[] { @"C:\work" }, state, projects)
                .Roots.SelectMany(r => r.Sessions).Single(s => s.SessionId == "s1").Agents.Select(a => a.AgentId));

            Report("first", 1, 10);
            Report("second", 2, 20);
            var before = Order();
            Report("first", 1, 30);

            Assert.Equal("first second", before);
            Assert.Equal("first second", Order());
        }
        finally
        {
            Directory.Delete(projects, recursive: true);
        }
    }

    [Theory]
    [InlineData(2, 130)] // one row fits
    [InlineData(4, 130)]
    [InlineData(3, 160)] // two rows, a shorter second column
    [InlineData(7, 220)]
    public void No_connector_runs_through_another_card(int children, double height)
    {
        var layout = AgentGraphLayout.Compute(children, height);

        foreach (var edge in layout.Edges)
        {
            foreach (var (x, y) in Sample(edge))
            {
                foreach (var card in layout.Children.Where(c => c.Index != edge.ChildIndex))
                {
                    var inside = x > card.X + 1 && x < card.X + card.Width - 1 && y > card.Y + 1 && y < card.Y + card.Height - 1;
                    Assert.False(inside, $"the connector of card {edge.ChildIndex} crosses card {card.Index} at {x:F0},{y:F0}");
                }
            }
        }
    }

    private static IEnumerable<(double X, double Y)> Sample(AgentGraphEdge e)
    {
        if (e.Route is { } route)
        {
            for (var s = 1; s < route.Count; s++)
            {
                for (var i = 0; i <= 200; i++)
                {
                    var t = i / 200.0;
                    yield return (route[s - 1].X + ((route[s].X - route[s - 1].X) * t), route[s - 1].Y + ((route[s].Y - route[s - 1].Y) * t));
                }
            }

            yield break;
        }

        for (var i = 0; i <= 200; i++)
        {
            double t = i / 200.0, u = 1 - t;
            yield return (
                (u * u * u * e.StartX) + (3 * u * u * t * e.C1X) + (3 * u * t * t * e.C2X) + (t * t * t * e.EndX),
                (u * u * u * e.StartY) + (3 * u * u * t * e.C1Y) + (3 * u * t * t * e.C2Y) + (t * t * t * e.EndY));
        }
    }
}
