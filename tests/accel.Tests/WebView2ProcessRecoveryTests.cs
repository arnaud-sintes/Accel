namespace Accel.Tests;

using System;
using System.Threading;
using System.Windows.Controls;
using Accel.App.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Xunit;

public class WebView2ProcessRecoveryTests
{
    /// <summary>A graphics driver crashing the GPU process used to count as fatal: every markdown preview after
    /// that kept showing the document rendered before the crash, although the browser had recovered.</summary>
    [Theory]
    [InlineData(CoreWebView2ProcessFailedKind.GpuProcessExited, false)]
    [InlineData(CoreWebView2ProcessFailedKind.UtilityProcessExited, false)]
    [InlineData(CoreWebView2ProcessFailedKind.BrowserProcessExited, true)]
    [InlineData(CoreWebView2ProcessFailedKind.RenderProcessExited, true)]
    [InlineData(CoreWebView2ProcessFailedKind.RenderProcessUnresponsive, true)]
    public void RequiresReinitialization_OnlyWhenTheBrowserOrThePageIsGone(CoreWebView2ProcessFailedKind kind, bool expected) =>
        Assert.Equal(expected, WebView2ProcessRecovery.RequiresReinitialization(kind));

    [Fact]
    public void ReplaceControl_PutsANewControlInTheSamePlace() => RunOnSta(() =>
    {
        var old = new WebView2();
        var above = new Border();
        var panel = new Grid { Children = { old, above } };

        var replacement = WebView2ProcessRecovery.ReplaceControl(old);

        Assert.NotSame(old, replacement);
        Assert.Equal(2, panel.Children.Count);
        Assert.Same(replacement, panel.Children[0]);
        Assert.Same(above, panel.Children[1]);
    });

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            throw captured;
        }
    }
}
