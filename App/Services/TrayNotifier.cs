namespace Accel.App.Services;

using System;
using System.Drawing;
using Accel.App.ViewModels;
using Forms = System.Windows.Forms;

/// <summary>
/// Desktop notifications through a notification-area icon, which needs no application identity or package. The icon
/// is there only from a notification until Accel comes back to the front.
/// </summary>
public sealed class TrayNotifier : IDisposable
{
    private Forms.NotifyIcon? _icon;
    private string _sessionId = string.Empty;

    /// <summary>The notification or the icon was clicked: the session to go to.</summary>
    public event Action<string>? Clicked;

    public void Show(AttentionNotification notification)
    {
        _sessionId = notification.SessionId;
        if (_icon is null)
        {
            _icon = new Forms.NotifyIcon
            {
                Icon = Environment.ProcessPath is { } exe ? Icon.ExtractAssociatedIcon(exe) : SystemIcons.Application,
                Text = "Accel",
            };
            _icon.BalloonTipClicked += (_, _) => Clicked?.Invoke(_sessionId);
            _icon.MouseClick += (_, _) => Clicked?.Invoke(_sessionId);
        }

        _icon.Visible = true;
        _icon.ShowBalloonTip(5000, notification.Title, notification.Body, Forms.ToolTipIcon.None);
    }

    public void Hide()
    {
        if (_icon is not null)
        {
            _icon.Visible = false;
        }
    }

    public void Dispose()
    {
        Hide(); // without this Windows keeps a dead icon until the pointer passes over it
        _icon?.Dispose();
        _icon = null;
    }
}
