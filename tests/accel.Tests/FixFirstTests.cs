using System.Text;
using Accel.Cli;
using Accel.Metrics;
using Xunit;

namespace Accel.Tests;

/// <summary>Step A of TODO.md: bugs the planned features would stand on.</summary>
public sealed class FixFirstTests : IDisposable
{
    private const string Accented = "Vérifié — déjà à côté, 100 €";

    private readonly string _root = Directory.CreateTempSubdirectory("accel-fix-").FullName;

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // git objects are read-only
        }

        Directory.Delete(_root, recursive: true);
    }

    private static SessionSnapshot StatusLine() =>
        new("s1", "model", "Model", "high", 1000, 10, 1.0, 99.0, null, "1", DateTime.UtcNow);

    [Fact]
    public void A1_AStatusLineKeepsTheWaitingMarkAndTheEnd()
    {
        var state = new SessionState();
        state.MarkSessionWaiting("s1");
        state.MarkSessionEnded("s1");

        state.UpdateSessionSnapshot(StatusLine());

        Assert.True(state.TryGetSession("s1", out var snapshot));
        Assert.NotNull(snapshot!.WaitingSinceUtc);
        Assert.True(snapshot.Ended);
        Assert.Equal("model", snapshot.ModelId);
    }

    [Fact]
    public void A1_AResumedSessionIsLiveAgain()
    {
        var state = new SessionState();
        state.UpdateSessionSnapshot(StatusLine());
        state.MarkSessionEnded("s1");

        state.MarkSessionStarted("s1");

        Assert.True(state.TryGetSession("s1", out var snapshot));
        Assert.False(snapshot!.Ended);
    }

    [Fact]
    public async Task A2_HookInputIsReadAsUtf8()
    {
        using var reader = HookInput.Reader(new MemoryStream(Encoding.UTF8.GetBytes(Accented)));

        Assert.Equal(Accented, await reader.ReadToEndAsync());
    }

    [Fact]
    public void A3_CommittedContentKeepsItsAccents()
    {
        var repo = GitTestRepo.InitRepo(Path.Combine(_root, "repo"));
        File.WriteAllText(Path.Combine(repo, "a.txt"), Accented + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        GitTestRepo.RunGit(repo, "-c core.autocrlf=false add a.txt");
        GitTestRepo.RunGit(repo, "commit -m one");

        // A windowed app decodes a child's output with the machine's code page, not UTF-8.
        var console = Console.OutputEncoding;
        try
        {
            Console.OutputEncoding = Encoding.Latin1;
            Assert.Equal(Accented + "\n", GitStatusBuilder.ReadCommittedContent(repo, "a.txt"));
        }
        finally
        {
            Console.OutputEncoding = console;
        }
    }

    [Fact]
    public async Task A4_AConflictedPullIsReportedAsAConflict()
    {
        var origin = GitTestRepo.InitRepo(Path.Combine(_root, "origin"));
        File.WriteAllText(Path.Combine(origin, "a.txt"), "base\n");
        GitTestRepo.RunGit(origin, "add -A");
        GitTestRepo.RunGit(origin, "commit -m base");
        var clone = Path.Combine(_root, "clone");
        GitTestRepo.RunGit(_root, $"clone \"{origin}\" clone");
        GitTestRepo.RunGit(clone, "config user.email test@example.com");
        GitTestRepo.RunGit(clone, "config user.name Test");
        GitTestRepo.RunGit(clone, "config pull.rebase false");
        foreach (var (path, text) in new[] { (origin, "theirs\n"), (clone, "ours\n") })
        {
            File.WriteAllText(Path.Combine(path, "a.txt"), text);
            GitTestRepo.RunGit(path, "commit -am change");
        }

        var result = await GitActionsService.PullAsync(clone);

        Assert.Equal(GitActionOutcome.Conflict, result.Outcome);
    }

    [Fact]
    public void A5_StatusDoesNotRunTheRepositorysCommands()
    {
        var repo = GitTestRepo.InitRepo(Path.Combine(_root, "repo"));
        File.WriteAllText(Path.Combine(repo, "a.txt"), "a\n");
        GitTestRepo.RunGit(repo, "config core.fsmonitor \"echo ran > fsmonitor-ran; false\"");

        Assert.NotNull(GitStatusBuilder.Build(repo));
        Assert.NotNull(GitStatusBuilder.BuildSummary(repo));

        Assert.False(File.Exists(Path.Combine(repo, "fsmonitor-ran")));
    }

    [Fact]
    public void A5_StatusNamesAreReadAsTheyAre()
    {
        var repo = GitTestRepo.InitRepo(Path.Combine(_root, "repo"));
        File.WriteAllText(Path.Combine(repo, "old name.txt"), "a\nb\nc\n");
        GitTestRepo.RunGit(repo, "add -A");
        GitTestRepo.RunGit(repo, "commit -m one");
        GitTestRepo.RunGit(repo, "mv \"old name.txt\" \"new name.txt\"");
        File.WriteAllText(Path.Combine(repo, "été 1.txt"), "x\n");

        var entries = GitStatusBuilder.Build(repo)!;

        Assert.Equal(["new name.txt", "été 1.txt"], entries.Select(e => e.Path).Order(StringComparer.Ordinal));
    }
}
