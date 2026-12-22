namespace Accel.Tests;

using System;
using System.IO;
using System.Linq;
using Accel.App.ViewModels;
using Accel.Metrics;
using Xunit;

/// <summary>Panel A's roots arranged by parent folder: the arrangement itself, and what the panel does with it.</summary>
public class FolderTreeTests : IDisposable
{
    private readonly string _configPath = Path.Combine(Path.GetTempPath(), $"accel-foldertree-test-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        File.Delete(_configPath);
        File.Delete(_configPath + ".bak");
    }

    private static string Draw(System.Collections.Generic.IReadOnlyList<FolderTreeNode> rows) => string.Join(
        ", ", rows.Select(r => (r.IsRoot ? r.Label : $"<{r.Label}>") + (r.Children.Count > 0 ? $"[{Draw(r.Children)}]" : string.Empty)));

    [Fact]
    public void Arrange_NestsRootsInsideRoots_AndGroupsSharedParents()
    {
        var tree = FolderTree.Arrange(new[]
        {
            @"C:\dev\app\backend", @"C:\dev\app", @"C:\dev", @"C:\dev\side\two", @"C:\dev\side\one", @"C:\dev\tools\only\child",
        });

        Assert.Equal(@"C:\dev[app[backend], <side>[one, two], tools\only\child]", Draw(tree));
    }

    [Fact]
    public void Arrange_GroupsUnderAParentThatIsNotARoot_ButNeverUnderABareDrive()
    {
        Assert.Equal(@"<C:\dev>[a, b]", Draw(FolderTree.Arrange(new[] { @"C:\dev\b", @"C:\dev\a" })));
        Assert.Equal(@"C:\one, D:\two", Draw(FolderTree.Arrange(new[] { @"D:\two", @"C:\one" })));
        Assert.Equal(@"C:\one, C:\two", Draw(FolderTree.Arrange(new[] { @"C:\two", @"C:\one" })));
    }

    [Fact]
    public void Arrange_IgnoresCaseAndTrailingSeparators_AndKeepsLabelsThatAreNotPaths()
    {
        var tree = FolderTree.Arrange(new[] { "(unattributed)", @"C:\Dev\", @"c:\dev\x" });

        Assert.Equal(@"C:\Dev\[x], (unattributed)", Draw(tree));
        Assert.Equal(@"C:\Dev\", tree[0].Path);
    }

    private RootsPanelViewModel Build()
    {
        var feed = new FakeTelemetryFeed();
        var vm = new RootsPanelViewModel(feed, new RecordingUiThreadDispatcher(), configPath: _configPath);
        feed.Publish(TelemetryFixtures.Tree(new[]
        {
            TelemetryFixtures.Root(@"C:\dev\app"),
            TelemetryFixtures.Root(@"C:\dev\app\backend", TelemetryFixtures.Session("s-1", isLive: true) with { Activity = "working" }),
            TelemetryFixtures.Root(@"C:\dev\zed"),
        }));
        return vm;
    }

    [Fact]
    public void ACollapsedFolder_ShowsTheStateOfTheSessionsBelowIt()
    {
        var vm = Build();
        var group = vm.Roots.Single();
        Assert.Equal(RootsPanelNodeKind.Folder, group.Kind);
        Assert.True(group.IsExpanded);
        Assert.Equal(SessionActivity.None, group.FolderActivity);

        group.IsExpanded = false;

        Assert.Equal(SessionActivity.Working, group.FolderActivity);
        Assert.False(group.FolderNeedsYou);
    }

    [Fact]
    public void ACollapsedFolder_PutsAWaitingSessionBeforeAWorkingOne()
    {
        var feed = new FakeTelemetryFeed();
        var vm = new RootsPanelViewModel(feed, new RecordingUiThreadDispatcher(), configPath: _configPath);
        feed.Publish(TelemetryFixtures.Tree(new[]
        {
            TelemetryFixtures.Root(
                @"C:\dev\app",
                TelemetryFixtures.Session("busy", isLive: true) with { Activity = "working" },
                TelemetryFixtures.Session("waiting", isLive: true, waitingSinceUtc: DateTime.UtcNow)),
        }));
        var root = vm.Roots.Single();

        root.IsExpanded = false;

        Assert.True(root.FolderNeedsYou);
        Assert.Equal(SessionActivity.Idle, root.FolderActivity);
    }

    [Fact]
    public void ASessionBelongsToTheNearestRoot_AndARootWithSubFoldersHasNoPlaceholder()
    {
        var vm = Build();

        Assert.Equal(@"C:\dev\app\backend", vm.RootPathFor("s-1"));
        Assert.Equal("backend", vm.RootRow(@"C:\dev\app\backend").DisplayText);
        Assert.All(vm.RootRow(@"C:\dev\app").Children, c => Assert.Equal(RootsPanelNodeKind.Root, c.Kind));
    }

    [Fact]
    public void FavoritesOnly_KeepsTheWayToAFavorite_AndRestoresTheCollapsedFolder()
    {
        var vm = Build();
        vm.ToggleFavoriteCommand.Execute(vm.RootRow(@"C:\dev\app\backend"));
        vm.Roots.Single().IsExpanded = false;

        vm.ShowFavoritesOnly = true;

        Assert.True(vm.Roots.Single().IsVisible);
        Assert.True(vm.Roots.Single().IsExpanded);
        Assert.True(vm.RootRow(@"C:\dev\app").IsVisible);
        Assert.False(vm.RootRow(@"C:\dev\zed").IsVisible);

        vm.ShowFavoritesOnly = false;

        Assert.False(vm.Roots.Single().IsExpanded);
        Assert.True(vm.RootRow(@"C:\dev\zed").IsVisible);
    }
}
