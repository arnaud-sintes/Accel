using System.Net;
using System.Text;
using System.Text.Json;
using Accel.App.ViewModels;
using Accel.Metrics;
using Accel.Orchestration;
using Accel.Server;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace Accel.Tests;

/// <summary>The "needs you" inbox: the rules, the hooks that feed them, the list and the panel marks.</summary>
public sealed class AttentionTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 10, 0, 0, DateTimeKind.Utc);

    private static ClaudeSessionStatusSnapshot Status(string status, DateTime changed, string? waitingFor = null) =>
        new(1, "s", null, null, status, null, null, waitingFor, new DateTimeOffset(changed).ToUnixTimeMilliseconds());

    [Fact]
    public void WaitingIsBlocked_WithTheRequestOfThatMoment()
    {
        var note = new SessionNote("Bash", "npm test", Now);

        var attention = AttentionResolver.Resolve(true, Status("waiting", Now.AddSeconds(1)), note, null, SessionActivity.Idle);

        Assert.Equal((AttentionKind.Blocked, "Permission", "npm test"), (attention.Kind, attention.Label, attention.Detail));
    }

    [Fact]
    public void AnOldRequestIsNotShownForANewWait()
    {
        var note = new SessionNote("Bash", "rm old", Now.AddMinutes(-5));

        var attention = AttentionResolver.Resolve(
            true, Status("waiting", Now, "input needed"), note, null, SessionActivity.Idle);

        Assert.Equal(("Waiting", "input needed"), (attention.Label, attention.Detail));
    }

    [Theory]
    [InlineData(false, SessionActivity.Idle, AttentionKind.Finished)]
    [InlineData(true, SessionActivity.Idle, AttentionKind.Failed)]
    [InlineData(false, SessionActivity.Working, AttentionKind.None)]
    public void AnEndedTurnIsFinishedOrFailed_UnlessWorkResumed(bool failed, SessionActivity activity, AttentionKind expected)
    {
        var note = new SessionNote(TurnText: "done", TurnFailed: failed);

        Assert.Equal(expected, AttentionResolver.Resolve(true, Status("idle", Now), note, Now, activity).Kind);
        Assert.Equal(AttentionKind.None, AttentionResolver.Resolve(false, null, note, Now, activity).Kind);
    }

    [Fact]
    public void RequestTextIsOnePlainShortLine()
    {
        using var input = JsonDocument.Parse("""{"command":"echo a\n\u001b[31m\u202eb"}""");

        Assert.Equal("echo a [31mb", AttentionResolver.DescribeRequest("Bash", input.RootElement));
        Assert.Equal(160, AttentionResolver.PlainLine(new string('x', 500)).Length);
    }

    [Fact]
    public async Task TheHooksFeedTheSessionNotes()
    {
        var state = new SessionState();
        await using var app = EventServer.Build(0, state: state, roots: Array.Empty<string>());
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        async Task Post(string route, string json) =>
            Assert.Equal(HttpStatusCode.NoContent,
                (await client.PostAsync(route, new StringContent(json, Encoding.UTF8, "application/json"))).StatusCode);

        await Post("/events/permission-request",
            """{"session_id":"a","tool_name":"AskUserQuestion","tool_input":{"questions":[{"question":"Keep it?"}]}}""");
        await Post("/events/stop", """{"session_id":"b","last_assistant_message":"All done."}""");
        await Post("/events/stop-failure", """{"session_id":"c","error":"overloaded"}""");

        Assert.Equal(("AskUserQuestion", "Keep it?"), (state.NoteOf("a")!.RequestTool, state.NoteOf("a")!.RequestText));
        Assert.Equal(("All done.", false), (state.NoteOf("b")!.TurnText, state.NoteOf("b")!.TurnFailed));
        Assert.Equal(("overloaded", true), (state.NoteOf("c")!.TurnText, state.NoteOf("c")!.TurnFailed));
        Assert.True(state.TryGetSession("c", out var failed) && failed!.WaitingSinceUtc is not null);
    }

    private static InboxCandidate Candidate(string id, AttentionKind kind, int minutesAgo, bool focused = false) =>
        new(id, id.ToUpperInvariant(), new Attention(kind, "L", "D", Now.AddMinutes(-minutesAgo)), kind, focused);

    [Fact]
    public void Inbox_ListsOldestFirst_AfterTheDelay_WithoutTheSessionInView()
    {
        var inbox = new AttentionInboxViewModel();
        var candidates = new[]
        {
            Candidate("new", AttentionKind.Finished, 1),
            Candidate("old", AttentionKind.Blocked, 4),
            Candidate("seen", AttentionKind.Blocked, 9, focused: true),
        };

        inbox.Update(candidates, Now, windowActive: true);
        Assert.False(inbox.HasItems);
        Assert.True(inbox.HasPending);

        inbox.Update(candidates, Now + AttentionInboxViewModel.Delay, windowActive: true);

        Assert.Equal(new[] { "old", "new" }, inbox.Items.Select(i => i.SessionId));
        Assert.Equal(("2 need you", AttentionKind.Blocked, "4 min"), (inbox.ChipText, inbox.TopNeed, inbox.Items[0].Age));
        Assert.Equal(new[] { "old", "new", "old" }, new[] { inbox.Next(), inbox.Next(), inbox.Next() });
    }

    [Fact]
    public void Notifies_OncePerNeed_OnlyInTheBackground_AndNotForWhatWasSeen()
    {
        var notifier = new AttentionNotifier();
        InboxItem Item(string id) => new(id, id.ToUpperInvariant(), AttentionKind.Blocked, "Permission", "npm test", "1 min");
        var a = Candidate("a", AttentionKind.Blocked, 1);
        var b = Candidate("b", AttentionKind.Blocked, 1, focused: true);

        // In front: "a" is listed in the chip and "b" is on screen, so neither is news after leaving.
        Assert.Null(notifier.Next(new[] { a, b }, new[] { Item("a") }, windowActive: true));
        Assert.Null(notifier.Next(new[] { a, b }, new[] { Item("a"), Item("b") }, windowActive: false));

        var c = Candidate("c", AttentionKind.Blocked, 0);
        Assert.Equal(
            new AttentionNotification("c", "C", "Permission: npm test"),
            notifier.Next(new[] { a, c }, new[] { Item("a"), Item("c") }, windowActive: false));
        Assert.Null(notifier.Next(new[] { a, c }, new[] { Item("a"), Item("c") }, windowActive: false));

        // Answered, then asking again - together with another one, as a summary.
        notifier.Next(Array.Empty<InboxCandidate>(), Array.Empty<InboxItem>(), windowActive: false);
        var both = notifier.Next(new[] { a, c }, new[] { Item("a"), Item("c") }, windowActive: false);
        Assert.Equal(("a", "2 sessions need you", "A, C"), (both!.SessionId, both.Title, both.Body));
    }

    [Fact]
    public void Panel_MarksTheNeed_AndViewingNeverClearsAPrompt()
    {
        const string root = @"C:\projects";
        var feed = new FakeTelemetryFeed();
        var vm = new RootsPanelViewModel(feed, new RecordingUiThreadDispatcher());
        var blocked = TelemetryFixtures.Session("blocked", isLive: true) with { Attention = "blocked", AttentionLabel = "Permission" };
        var done = TelemetryFixtures.Session("done", isLive: true) with { Attention = "finished", WaitingSinceUtc = Now };

        feed.Publish(TelemetryFixtures.Tree(new[] { TelemetryFixtures.Root(root, blocked, done) }));
        vm.Acknowledge("blocked");
        Assert.Equal(AttentionKind.Blocked, vm.NeedOfSession("blocked"));
        Assert.Equal(AttentionKind.Finished, vm.NeedOfSession("done"));

        var folder = vm.FindChain(root)![0];
        folder.IsExpanded = false;
        Assert.Equal(AttentionKind.Blocked, folder.FolderNeed);

        vm.Acknowledge("done");
        Assert.Equal(AttentionKind.None, vm.NeedOfSession("done"));
        Assert.Equal(new[] { "blocked" }, vm.SessionsNeedingYou().Select(n => n.Key));
    }
}
