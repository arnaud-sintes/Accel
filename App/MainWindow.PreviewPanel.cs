namespace Accel.App;

using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Accel.App.Services;
using Accel.App.ViewModels;
using Accel.Server;

/// <summary>
/// The right panel's PROJECT / PREVIEW switch: <see cref="PreviewPanelViewModel"/> decides what is shown, this
/// puts it on screen and sizes the panel.
/// </summary>
public partial class MainWindow
{
    private readonly PreviewPanelViewModel _previewPanel = new();
    private RightPanelMode _appliedMode = RightPanelMode.Project;
    private double _projectWidth;
    private double _previewWidth;

    /// <summary>Test seam: what the right panel is showing.</summary>
    internal PreviewPanelViewModel PreviewPanel => _previewPanel;

    private void WirePreviewPanel(TabsViewModel tabs)
    {
        _previewPanel.Changed += RenderPreviewPanel;
        _previewPanel.UnseenChanged += (tabId, unseen) =>
        {
            if (FindSessionTab(tabId) is { } tab)
            {
                tab.HasUnseenPreview = unseen;
            }
        };

        tabs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TabsViewModel.SelectedTab))
            {
                FollowSelectedTab(tabs.SelectedTab);
            }
        };

        tabs.Tabs.CollectionChanged += (_, e) =>
        {
            // A tab being dragged along the strip is removed and put back: only forget one that is gone.
            foreach (var removed in e.OldItems?.OfType<TabViewModel>() ?? [])
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (FindSessionTab(removed.TabId) is null)
                    {
                        _previewPanel.Forget(removed.TabId);
                    }
                });
            }
        };

        FollowSelectedTab(tabs.SelectedTab);
    }

    /// <summary>A file, diff or preview tab keeps showing the previews of the session it belongs to.</summary>
    private void FollowSelectedTab(TabViewModel? tab)
    {
        if (tab is null || tab.HasPtySession)
        {
            _previewPanel.SetSession(tab?.TabId);
        }
        else if (tab.OriginTabId is { } origin && FindSessionTab(origin) is not null)
        {
            _previewPanel.SetSession(origin);
        }
    }

    private TabViewModel? FindSessionTab(string? tabId) =>
        tabId is null
            ? null
            : Tabs?.Tabs.FirstOrDefault(
                t => t.Kind == TabKind.Session && string.Equals(t.TabId, tabId, StringComparison.OrdinalIgnoreCase));

    /// <summary>A file sent by <c>accel open</c>. True when it went to the side panel of the session asking;
    /// a request from no session tab of Accel's, or for a full tab, opens a preview tab instead.</summary>
    public bool ShowPreview(PreviewRequest request)
    {
        // The tab id first: it still names the tab after a /clear has given the session a new id.
        var owner = FindSessionTab(request.TabId) ?? FindSessionTab(request.SessionId);
        if (owner is null || request.FullTab)
        {
            OpenPreview(request.Path, owner?.TabId ?? request.SessionId);
            return false;
        }

        // Not under the user's hands: whoever is typing in the panel keeps what they are looking at.
        var maySwitch = ReferenceEquals(Tabs!.SelectedTab, owner)
            && (_previewPanel.Mode == RightPanelMode.Preview || !PanelB.IsKeyboardFocusWithin);
        _previewPanel.Add(owner.TabId, request.Path, maySwitch);
        return true;
    }

    /// <summary>The user sends a file to the side panel of <paramref name="tabId"/>; without such a session
    /// tab, it opens as a preview tab.</summary>
    private void ShowInPanel(string path, string? tabId)
    {
        if (FindSessionTab(tabId) is not { } owner)
        {
            OpenPreview(path);
            return;
        }

        Tabs!.SelectedTab = owner;
        if (FilesSide.IsCollapsed)
        {
            Collapse(FilesSide, false);
        }

        _previewPanel.Show(owner.TabId, path);
    }

    private void ShowInPanelMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (MenuFilePath(sender) is { } path)
        {
            ShowInPanel(path, _previewPanel.SessionId);
        }
    }

    private void ShowTabInPanelMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TabViewModel { PreviewPath: { } path } tab)
        {
            ShowInPanel(path, FindSessionTab(tab.OriginTabId)?.TabId ?? _previewPanel.SessionId);
        }
    }

    private void ProjectSegment_Click(object sender, RoutedEventArgs e) => _previewPanel.SetMode(RightPanelMode.Project);

    private void PreviewSegment_Click(object sender, RoutedEventArgs e) => _previewPanel.SetMode(RightPanelMode.Preview);

    private void PreviewBack_Click(object sender, RoutedEventArgs e) => _previewPanel.Step(-1);

    private void PreviewForward_Click(object sender, RoutedEventArgs e) => _previewPanel.Step(1);

    private void PreviewOpenTab_Click(object sender, RoutedEventArgs e)
    {
        if (_previewPanel.CurrentPath is { } path)
        {
            OpenPreview(path, _previewPanel.SessionId);
            _previewPanel.SetMode(RightPanelMode.Project);
        }
    }

    private void RenderPreviewPanel()
    {
        var preview = _previewPanel.Mode == RightPanelMode.Preview;
        var path = _previewPanel.CurrentPath;

        ProjectSegment.IsChecked = !preview;
        PreviewSegment.IsChecked = preview;
        PreviewSegmentDot.Visibility = Shown(_previewPanel.HasUnseen);
        FilesRailDot.Visibility = Shown(_previewPanel.HasUnseen);
        RightPanelTitle.Text = preview ? "PREVIEW" : "FILES";
        FilesRailText.Text = RightPanelTitle.Text;
        ProjectPane.Visibility = Shown(!preview);
        PreviewPane.Visibility = Shown(preview);

        PreviewNameText.Text = path is null ? string.Empty : Path.GetFileName(path);
        PreviewNameText.ToolTip = path;
        PreviewPositionText.Text = _previewPanel.Count > 1 ? $"{_previewPanel.Position} / {_previewPanel.Count}" : string.Empty;
        PreviewBackButton.IsEnabled = _previewPanel.Position > 1;
        PreviewForwardButton.IsEnabled = _previewPanel.Position < _previewPanel.Count;
        PreviewOpenTabButton.IsEnabled = path is not null;
        PreviewEmptyText.Visibility = Shown(path is null);
        SidePreviewHost.Visibility = Shown(path is not null);

        ApplyPanelWidth();

        // Only while on screen: the browser cannot start inside a collapsed panel.
        if (preview && _previewPanel.IsShown && path is not null)
        {
            _ = ShowSidePreviewAsync(path);
        }
        else if (path is null && SidePreview.CurrentPath is not null)
        {
            SidePreview.Clear(); // stops a page that is no longer anyone's
        }

        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ShowSidePreviewAsync(string path)
    {
        try
        {
            await SidePreview.ShowAsync(path).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            UiPerf.Log($"side preview: {ex.GetType().Name}: {ex.Message}");
            PreviewNameText.Text = $"Could not show {Path.GetFileName(path)}: {ex.Message}";
        }
    }

    /// <summary>Widens the panel for PREVIEW and gives PROJECT its own width back.</summary>
    private void ApplyPanelWidth()
    {
        if (!_previewPanel.IsShown || _previewPanel.Mode == _appliedMode)
        {
            return;
        }

        _appliedMode = _previewPanel.Mode;
        var current = FilesColumn.Width.Value;
        if (_appliedMode == RightPanelMode.Preview)
        {
            _projectWidth = current;
            var columns = (FrameworkElement)PanelB.Parent;
            FilesColumn.Width = new GridLength(PreviewPanelViewModel.PreviewWidth(
                columns.ActualWidth, SessionsColumn.ActualWidth, _previewWidth, _projectWidth));
        }
        else
        {
            _previewWidth = current;
            FilesColumn.Width = new GridLength(_projectWidth);
            SavePanelLayout();
        }
    }

    private void SavePanelLayout()
    {
        if (_appliedMode == RightPanelMode.Preview && !FilesSide.IsCollapsed)
        {
            _previewWidth = FilesColumn.Width.Value;
        }

        PanelLayout?.Save(new PanelLayout(SessionsSide.IsCollapsed, FilesSide.IsCollapsed, _previewWidth));
    }
}
