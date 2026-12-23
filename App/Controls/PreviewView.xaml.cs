namespace Accel.App.Controls;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using Accel.App.Services;
using Accel.Cli;
using Microsoft.Web.WebView2.Core;

/// <summary>
/// The single viewer behind every preview tab. The file's folder is served to the browser under a made-up host
/// name, one request at a time, so that a previewed page - whose scripts do run - can only read that folder:
/// every other address is refused (no network, and no way to Accel's own server), a content security policy
/// closes the sockets that request filtering does not see, and pop-ups, downloads, permissions and messages to
/// Accel are all off. The page reloads when a file it used changes.
/// </summary>
public partial class PreviewView : UserControl, IDisposable
{
    private const string Host = "accel-preview.invalid";

    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _reload;
    private Task? _initialization;
    private bool _browserUsed;
    private FileSystemWatcher? _watcher;
    private string? _folder;

    public PreviewView()
    {
        InitializeComponent();
        _reload = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _reload.Tick += (_, _) =>
        {
            _reload.Stop();
            Browser.CoreWebView2?.Reload();
        };
    }

    /// <summary>The file being shown, or null.</summary>
    public string? CurrentPath { get; private set; }

    /// <summary>As for the markdown preview, the control must be visible before the first call: the browser
    /// cannot start inside a collapsed panel.</summary>
    public async Task ShowAsync(string path)
    {
        await (_initialization is null or { IsFaulted: true } ? _initialization = InitializeAsync() : _initialization);

        if (string.Equals(CurrentPath, path, StringComparison.OrdinalIgnoreCase))
        {
            return; // already there; keeps the scroll position
        }

        CurrentPath = path;
        _folder = Path.GetDirectoryName(path)!;
        _used.Clear();
        _used.Add(path);
        Watch(_folder);
        Browser.CoreWebView2.Navigate($"https://{Host}/{Uri.EscapeDataString(Path.GetFileName(path))}");
    }

    /// <summary>Drops the page (and stops its scripts) once its tab is closed.</summary>
    public void Clear()
    {
        CurrentPath = null;
        _folder = null;
        _used.Clear();
        _reload.Stop();
        _watcher?.Dispose();
        _watcher = null;
        Browser.CoreWebView2?.Navigate("about:blank");
    }

    private async Task InitializeAsync()
    {
        if (_browserUsed)
        {
            Browser = WebView2ProcessRecovery.ReplaceControl(Browser);
        }

        _browserUsed = true;

        var userDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "accel-webview2-artifacts");
        Directory.CreateDirectory(userDataFolder);
        Browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0xFF, 0x00, 0x00, 0x00);

        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userDataFolder);
        await Browser.EnsureCoreWebView2Async(environment);
        var core = Browser.CoreWebView2;

        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDefaultScriptDialogsEnabled = false;

        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => e.Response = Respond(environment, e.Request.Uri);
        core.NavigationStarting += (_, e) => e.Cancel = !IsAllowed(e.Uri);
        core.FrameNavigationStarting += (_, e) => e.Cancel = !IsAllowed(e.Uri);
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_, e) =>
        {
            UiPerf.Log($"preview browser: {e.ProcessFailedKind} ({e.Reason})");
            if (WebView2ProcessRecovery.RequiresReinitialization(e.ProcessFailedKind))
            {
                _initialization = null;
                CurrentPath = null;
            }
        };
    }

    private static bool IsAllowed(string uri) =>
        uri.StartsWith($"https://{Host}/", StringComparison.OrdinalIgnoreCase)
        || uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)
        || uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
        || uri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase);

    private CoreWebView2WebResourceResponse? Respond(CoreWebView2Environment environment, string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            return environment.CreateWebResourceResponse(null, 403, "Blocked", string.Empty);
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            return null; // the browser's own viewers (PDF), data: and blob:
        }

        if (!string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase) || _folder is not { } folder)
        {
            return environment.CreateWebResourceResponse(null, 403, "Blocked", string.Empty);
        }

        var file = PreviewFiles.ResolveInFolder(folder, uri);
        if (file is null || !File.Exists(file))
        {
            return environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
        }

        try
        {
            var content = new MemoryStream();
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                stream.CopyTo(content);
            }

            content.Position = 0;
            _used.Add(file);

            var type = PreviewFiles.ContentTypeOf(file);
            var headers = $"Content-Type: {type}\nCache-Control: no-store\nX-Content-Type-Options: nosniff";
            if (type != "application/pdf")
            {
                headers += $"\nContent-Security-Policy: {PreviewFiles.ContentSecurityPolicy}";
            }

            return environment.CreateWebResourceResponse(content, 200, "OK", headers);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
        }
    }

    private void Watch(string folder)
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            watcher.Changed += OnFileChanged;
            watcher.Created += OnFileChanged;
            watcher.Renamed += OnFileChanged; // editors that save through a temporary file
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Without a watcher the tab just does not reload by itself.
        }
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_used.Contains(e.FullPath))
            {
                _reload.Stop();
                _reload.Start();
            }
        });

    public void Dispose()
    {
        _reload.Stop();
        _watcher?.Dispose();
        Browser.Dispose();
    }
}
