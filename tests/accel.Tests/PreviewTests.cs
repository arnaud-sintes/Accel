namespace Accel.Tests;

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Accel.App.Controls;
using Accel.App.ViewModels;
using Accel.Cli;
using Accel.Server;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class PreviewFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("accel-preview-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Touch(string name, string content = "x")
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Theory]
    [InlineData("mock.html", true)]
    [InlineData("shot.PNG", true)]
    [InlineData("doc.pdf", true)]
    [InlineData("icon.svg", true)]
    [InlineData("program.exe", false)]
    [InlineData("notes.txt", false)]
    public void Only_viewable_kinds_are_accepted(string name, bool accepted) =>
        Assert.Equal(accepted, PreviewFiles.TryValidate(Touch(name), out _, out _));

    [Theory]
    [InlineData(null)]
    [InlineData("relative.html")]
    [InlineData(@"\\server\share\page.html")]
    [InlineData("//server/share/page.html")]
    [InlineData(@"C:\does\not\exist.html")]
    public void Unqualified_network_and_missing_paths_are_refused(string? path) =>
        Assert.False(PreviewFiles.TryValidate(path, out _, out _));

    [Theory]
    [InlineData(".html")]
    [InlineData(".htm")]
    [InlineData(".svg")]
    [InlineData(".png")]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".gif")]
    [InlineData(".webp")]
    [InlineData(".bmp")]
    [InlineData(".ico")]
    [InlineData(".pdf")]
    public void Every_previewable_kind_has_a_file_type_label(string extension)
    {
        Assert.True(PreviewFiles.IsPreviewable("a" + extension));
        Assert.InRange(FileTypeIconResolver.Resolve("a" + extension).Label.Length, 1, 3);
    }

    [Fact]
    public void Alternate_data_streams_are_refused() =>
        Assert.False(PreviewFiles.TryValidate(Touch("page.html") + ":hidden.html", out _, out _));

    [Fact]
    public void Each_folder_is_served_under_its_own_host_name()
    {
        var host = PreviewView.HostFor(_folder);

        Assert.Equal(host, PreviewView.HostFor(_folder.ToUpperInvariant() + Path.DirectorySeparatorChar));
        Assert.NotEqual(host, PreviewView.HostFor(Path.Combine(_folder, "sub")));
        Assert.Equal(host, new Uri($"https://{host}/page.html").Host);
        Assert.EndsWith(".accel-preview.invalid", host);
    }

    [Theory]
    [InlineData("https://accel-preview.invalid/page.html", true)]
    [InlineData("https://accel-preview.invalid/sub/a%20b.png", true)]
    [InlineData("https://accel-preview.invalid/%2e%2e%2fsecret.txt", false)]
    [InlineData("https://accel-preview.invalid/..%5C..%5Csecret.txt", false)]
    [InlineData("https://accel-preview.invalid/C:%5Csecret.txt", false)]
    public void A_page_cannot_reach_outside_its_folder(string address, bool allowed)
    {
        var resolved = PreviewFiles.ResolveInFolder(_folder, new Uri(address));

        Assert.Equal(allowed, resolved is not null);
    }

    [Fact]
    public void The_skill_is_written_updated_and_removed_but_a_foreign_one_is_left_alone()
    {
        var skill = Path.Combine(_folder, "accel-preview", "SKILL.md");

        PreviewSkill.Install(skill, @"C:\tools\accel.exe");
        Assert.Contains("\"C:/tools/accel.exe\" open", File.ReadAllText(skill));
        Assert.Contains($"`{PreviewEndpoint.TabVariable}` is set", File.ReadAllText(skill));
        PreviewSkill.Install(skill, @"D:\accel.exe");
        Assert.Contains("\"D:/accel.exe\" open", File.ReadAllText(skill));
        PreviewSkill.Remove(skill);
        Assert.False(File.Exists(skill));

        var foreign = Touch("SKILL.md", "mine");
        PreviewSkill.Install(foreign, @"D:\accel.exe");
        PreviewSkill.Remove(foreign);
        Assert.Equal("mine", File.ReadAllText(foreign));
    }

    [Fact]
    public void Open_takes_the_file_as_its_argument()
    {
        var parsed = ArgParser.Parse(["open", @"C:\a b\page.html"]);

        Assert.Equal(Verb.Open, parsed.Verb);
        Assert.Equal(@"C:\a b\page.html", parsed.FilePath);
    }

    [Fact]
    public async Task The_open_command_reaches_the_window_and_anything_else_is_refused()
    {
        var page = Touch("page.html");
        string? openedPath = null, openedSession = null;
        var gate = new PreviewGate
        {
            Token = "secret",
            Open = request =>
            {
                (openedPath, openedSession) = (request.Path, request.SessionId);
                return Task.FromResult(request.TabId is not null && !request.FullTab);
            },
        };
        await using var app = EventServer.Build(0, preview: gate);
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var port = new Uri(address).Port;

        var endpoint = Path.Combine(_folder, "endpoint.json");
        new PreviewEndpoint(port, "secret").Save(endpoint);
        var output = new StringWriter();

        Assert.Equal(0, await OpenCommand.RunAsync(page, endpoint, "session-1", output));
        Assert.Equal((page, "session-1"), (openedPath, openedSession));
        Assert.StartsWith("Opened in Accel:", output.ToString());

        var shown = new StringWriter();
        Assert.Equal(0, await OpenCommand.RunAsync(page, endpoint, "session-1", shown, tabId: "tab-1"));
        Assert.StartsWith("Shown in Accel's preview panel:", shown.ToString());

        using var client = new HttpClient();
        async Task<HttpStatusCode> Post(string? token, string? origin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/preview/open")
            {
                Content = new StringContent("{\"path\":\"C:/Windows/win.ini\"}", Encoding.UTF8, "application/json"),
            };
            if (token is not null)
            {
                request.Headers.Add(PreviewEndpoint.TokenHeader, token);
            }

            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.Forbidden, await Post(null, null));
        Assert.Equal(HttpStatusCode.Forbidden, await Post("wrong", null));
        Assert.Equal(HttpStatusCode.Forbidden, await Post("secret", "https://example.com"));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("secret", null));
        Assert.Equal(page, openedPath);
    }
}

public sealed class PreviewTabTests
{
    private static TabsViewModel Tabs() =>
        new(new FakePtySessionHost(), new Accel.App.Services.SessionSelectionService().AcquireWriter(),
            new RecordingUiThreadDispatcher());

    [Fact]
    public void A_request_from_the_session_in_view_brings_the_preview_forward()
    {
        var tabs = Tabs();
        tabs.AddTab("one", "one", projectPath: @"C:\p");

        var preview = tabs.OpenPreview(@"C:\p\page.html", "one");

        Assert.Same(preview, tabs.SelectedTab);
        Assert.Equal(TabKind.Preview, preview.Kind);
        Assert.Equal(@"C:\p\page.html", preview.PreviewPath);
    }

    [Fact]
    public void A_request_from_another_session_opens_behind_beside_that_session()
    {
        var tabs = Tabs();
        tabs.AddTab("one", "one", projectPath: @"C:\a");
        tabs.AddTab("two", "two", projectPath: @"C:\b");

        var preview = tabs.OpenPreview(@"C:\tmp\page.html", "one");

        Assert.Equal("two", tabs.SelectedTab!.TabId);
        Assert.Equal(1, tabs.Tabs.IndexOf(preview));
    }

    [Fact]
    public void Looking_at_a_file_is_not_interrupted_and_reopening_does_not_duplicate()
    {
        var tabs = Tabs();
        tabs.AddTab("one", "one");
        var file = tabs.AddFileTab(@"C:\p\page.html");

        var first = tabs.OpenPreview(@"C:\p\page.html", "one");
        var again = tabs.OpenPreview(@"C:\p\page.html", "one");

        Assert.Same(file, tabs.SelectedTab);
        Assert.Same(first, again);
        Assert.Equal(3, tabs.Tabs.Count);
    }

    [Fact]
    public void A_request_typed_by_hand_is_shown_at_once()
    {
        var tabs = Tabs();
        tabs.AddFileTab(@"C:\p\notes.txt");

        var preview = tabs.OpenPreview(@"C:\p\page.html");

        Assert.Same(preview, tabs.SelectedTab);
    }
}

public sealed class MarkdownPreviewImageTests
{
    [Fact]
    public void ADocumentInsideItsProject_IsServedFromTheProject()
    {
        var project = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);

        var (root, relative) = Accel.App.Controls.MarkdownPreviewView.SplitForHost(Path.Combine(project, "my docs"), project);

        Assert.Equal(project, root);
        Assert.Equal("my%20docs/", relative);
    }

    [Fact]
    public void ADocumentOutsideTheProject_IsServedFromItsOwnFolder()
    {
        var project = Path.Combine(Path.GetTempPath(), "some-project");
        Directory.CreateDirectory(project);
        var folder = Path.GetTempPath();

        var (root, relative) = Accel.App.Controls.MarkdownPreviewView.SplitForHost(folder, project);

        Assert.Equal(folder, root);
        Assert.Equal(string.Empty, relative);
    }

    [Fact]
    public void TheBaseUrl_IsOnlyAddedWhenThereIsOne()
    {
        Assert.DoesNotContain("<base", Accel.App.Controls.MarkdownPreviewView.BuildHtmlDocument("x"));
        Assert.Contains("<base href=\"https://accel-doc-1/\"", Accel.App.Controls.MarkdownPreviewView.BuildHtmlDocument("x", "https://accel-doc-1/"));
    }
}
