using Xunit;
using Accel.App.ViewModels;
using Accel.Cli;
using Accel.Orchestration;

namespace Accel.Tests;

public sealed class PreviewPanelTests
{
    private readonly PreviewPanelViewModel _panel = new();
    private readonly Dictionary<string, bool> _marks = [];

    public PreviewPanelTests()
    {
        _panel.UnseenChanged += (id, unseen) => _marks[id] = unseen;
        _panel.SetSession("one");
    }

    [Fact]
    public void The_focused_session_switches_the_panel_and_another_one_is_only_marked()
    {
        _panel.Add("two", @"C:\p\b.html", maySwitch: false);

        Assert.Equal(RightPanelMode.Project, _panel.Mode);
        Assert.True(_marks["two"]);
        Assert.Null(_panel.CurrentPath);

        _panel.Add("one", @"C:\p\a.html", maySwitch: true);

        Assert.Equal(RightPanelMode.Preview, _panel.Mode);
        Assert.Equal(@"C:\p\a.html", _panel.CurrentPath);
        Assert.False(_marks.ContainsKey("one"));

        _panel.SetSession("two");

        Assert.Equal(@"C:\p\b.html", _panel.CurrentPath);
        Assert.False(_marks["two"]);
    }

    [Fact]
    public void A_busy_right_panel_is_not_taken_over()
    {
        _panel.Add("one", @"C:\p\a.html", maySwitch: false);

        Assert.Equal(RightPanelMode.Project, _panel.Mode);
        Assert.True(_panel.HasUnseen);

        _panel.SetMode(RightPanelMode.Preview);

        Assert.False(_panel.HasUnseen);
    }

    [Fact]
    public void A_collapsed_panel_is_marked_and_opens_on_what_is_new()
    {
        _panel.IsShown = false;

        _panel.Add("one", @"C:\p\a.html", maySwitch: true);

        Assert.Equal(RightPanelMode.Project, _panel.Mode);
        Assert.True(_panel.HasUnseen);

        _panel.IsShown = true;

        Assert.Equal(RightPanelMode.Preview, _panel.Mode);
        Assert.False(_panel.HasUnseen);
    }

    [Fact]
    public void A_file_is_listed_once_and_the_arrows_walk_the_list()
    {
        _panel.Add("one", @"C:\p\a.html", maySwitch: true);
        _panel.Add("one", @"C:\p\b.png", maySwitch: true);
        _panel.Add("one", @"C:\p\A.html", maySwitch: true);

        Assert.Equal((2, 2), (_panel.Position, _panel.Count));
        Assert.Equal(@"C:\p\A.html", _panel.CurrentPath);

        _panel.Step(-1);
        _panel.Step(-1);

        Assert.Equal(@"C:\p\b.png", _panel.CurrentPath);

        _panel.Step(1);

        Assert.Equal(2, _panel.Position);
    }

    [Fact]
    public void A_closed_tab_takes_its_list_with_it()
    {
        _panel.Add("one", @"C:\p\a.html", maySwitch: true);

        _panel.Forget("one");

        Assert.Equal(0, _panel.Count);
    }

    [Theory]
    [InlineData(1920, 360, 0, 360, 845)] // 44% of the window
    [InlineData(1536, 360, 0, 360, 508)] // the centre keeps its 80 columns
    [InlineData(1920, 360, 600, 360, 600)] // the width the user chose
    [InlineData(1200, 360, 0, 360, 360)] // no room: never narrower than in PROJECT
    public void The_preview_width_leaves_room_for_the_terminal(
        double window, double sessions, double remembered, double project, double expected) =>
        Assert.Equal(expected, PreviewPanelViewModel.PreviewWidth(window, sessions, remembered, project));

    [Fact]
    public void Open_takes_the_tab_flag()
    {
        Assert.True(ArgParser.Parse(["open", "page.html", "--tab"]).FullTab);
        Assert.False(ArgParser.Parse(["open", "page.html"]).FullTab);
    }

    [Theory]
    [InlineData("--session-id")]
    [InlineData("--resume")]
    public void A_session_is_told_which_tab_it_runs_in(string flag)
    {
        var resolution = new ClaudeCliResolution(ClaudeCliResolutionKind.NativeExe, Environment.ProcessPath);

        var spec = PtySession.CreateClaudeSpec([flag, "abc"], resolution: resolution);
        var forked = PtySession.CreateClaudeSpec(
            [flag, "abc"],
            environmentOverrides: new Dictionary<string, string?> { [PreviewEndpoint.TabVariable] = "new" },
            resolution: resolution);

        Assert.Equal("abc", spec.EnvironmentOverrides![PreviewEndpoint.TabVariable]);
        Assert.Equal("new", forked.EnvironmentOverrides![PreviewEndpoint.TabVariable]);
    }
}
