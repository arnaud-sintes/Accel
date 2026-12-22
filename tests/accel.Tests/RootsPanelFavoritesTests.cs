namespace Accel.Tests;

using System;
using System.IO;
using System.Linq;
using Accel.App.Services;
using Accel.App.ViewModels;
using Accel.Server;
using Xunit;

/// <summary>Favorite root folders: how they persist, and panel A's "favorites only" filter.</summary>
public class RootsPanelFavoritesTests : IDisposable
{
    private const string RootA = @"C:\projects\a";
    private const string RootB = @"C:\projects\b";

    private readonly string _configPath = Path.Combine(Path.GetTempPath(), $"accel-favorites-test-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        File.Delete(_configPath);
        File.Delete(_configPath + ".bak");
    }

    private string[] StoredFavorites() => RootFoldersConfig.LoadFull(new[] { _configPath }).Favorites;

    private (RootsPanelViewModel Vm, FakeTelemetryFeed Feed) Build()
    {
        var feed = new FakeTelemetryFeed();
        var vm = new RootsPanelViewModel(feed, new RecordingUiThreadDispatcher(), configPath: _configPath);
        Publish(feed, "s-1");
        return (vm, feed);
    }

    private static void Publish(FakeTelemetryFeed feed, params string[] sessionIds) =>
        feed.Publish(TelemetryFixtures.Tree(new[]
        {
            TelemetryFixtures.Root(RootA, sessionIds.Select(id => TelemetryFixtures.Session(id)).ToArray()),
            TelemetryFixtures.Root(RootB),
        }));

    private static RootsPanelNodeViewModel Root(RootsPanelViewModel vm, string path) => vm.Roots.Single(r => r.Key == path);

    [Fact]
    public void ToggleFavorite_PersistsAndSurvivesARestart()
    {
        var (vm, _) = Build();

        vm.ToggleFavoriteCommand.Execute(Root(vm, RootB));

        Assert.True(Root(vm, RootB).IsFavorite);
        Assert.Equal(new[] { RootB }, StoredFavorites());
        var (restarted, _) = Build();
        Assert.True(Root(restarted, RootB).IsFavorite);
        Assert.False(Root(restarted, RootA).IsFavorite);

        restarted.ToggleFavoriteCommand.Execute(Root(restarted, RootB));

        Assert.False(Root(restarted, RootB).IsFavorite);
        Assert.Empty(StoredFavorites());
    }

    [Fact]
    public void ShowFavoritesOnly_HidesOtherRoots_AlsoAfterARebuild()
    {
        var (vm, feed) = Build();
        vm.ToggleFavoriteCommand.Execute(Root(vm, RootB));

        vm.ShowFavoritesOnly = true;
        Publish(feed, "s-1", "s-2");

        Assert.False(Root(vm, RootA).IsVisible);
        Assert.True(Root(vm, RootB).IsVisible);
        Assert.False(vm.HasNoFavoriteToShow);

        vm.ShowFavoritesOnly = false;

        Assert.All(vm.Roots, r => Assert.True(r.IsVisible));
    }

    [Fact]
    public void ShowFavoritesOnly_CombinesWithTheSearch()
    {
        var (vm, _) = Build();
        vm.ToggleFavoriteCommand.Execute(Root(vm, RootB));
        vm.ShowFavoritesOnly = true;

        vm.SearchText = "no-such-text-anywhere";
        Assert.All(vm.Roots, r => Assert.False(r.IsVisible));

        vm.SearchText = string.Empty;
        Assert.False(Root(vm, RootA).IsVisible);
        Assert.True(Root(vm, RootB).IsVisible);
    }

    [Fact]
    public void UnfavoritingTheLastOne_WhileFiltered_HidesItAndSaysSo()
    {
        var (vm, _) = Build();
        vm.ToggleFavoriteCommand.Execute(Root(vm, RootB));
        vm.ShowFavoritesOnly = true;

        vm.ToggleFavoriteCommand.Execute(Root(vm, RootB));

        Assert.False(Root(vm, RootB).IsVisible);
        Assert.True(vm.HasNoFavoriteToShow);
    }

    [Fact]
    public void OtherConfigWrites_KeepFavorites_AndRemovingARootDropsIt()
    {
        RootFoldersConfig.Save(_configPath, new[] { RootA, RootB },
            new System.Collections.Generic.Dictionary<string, SessionOverride>(), new System.Collections.Generic.HashSet<string>());
        RootFolderEditor.SetFavorite(_configPath, RootA, true);
        RootFolderEditor.SetFavorite(_configPath, RootB, true);

        RootFolderEditor.SetSessionDisplayName(_configPath, "s-1", "renamed");
        Assert.Equal(new[] { RootA, RootB }, StoredFavorites());

        RootFolderEditor.RemoveRoot(_configPath, RootA.ToUpperInvariant());
        Assert.Equal(new[] { RootB }, StoredFavorites());
    }
}
