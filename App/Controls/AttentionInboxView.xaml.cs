namespace Accel.App.Controls;

using System;
using System.Windows;
using System.Windows.Controls;
using Accel.App.ViewModels;

/// <summary>The "needs you" chip and list. Its data context is an <see cref="AttentionInboxViewModel"/>.</summary>
public partial class AttentionInboxView : UserControl
{
    public AttentionInboxView() => InitializeComponent();

    /// <summary>A row was clicked: the session to go to.</summary>
    public event Action<string>? SessionRequested;

    private void Row_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is InboxItem item)
        {
            Chip.IsChecked = false;
            SessionRequested?.Invoke(item.SessionId);
        }
    }
}
