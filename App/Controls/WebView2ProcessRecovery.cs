namespace Accel.App.Controls;

using System;
using System.Threading.Tasks;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

/// <summary>
/// Shared by <see cref="TerminalView"/>, <see cref="MarkdownPreviewView"/> and <see cref="PreviewView"/> -
/// each hosts a long-lived, panel-singleton WebView2 control that can outlive many attach/render calls, so
/// they need the same defenses against one of its processes dying: recognizing which
/// <see cref="CoreWebView2.ProcessFailed"/> kinds mean the control has to be started over, starting it over
/// (<see cref="ReplaceControl"/>), and bounding an awaited WebView2 call so a wedged (but not yet
/// <c>ProcessFailed</c>-reported) process can't hang the caller forever.
/// </summary>
internal static class WebView2ProcessRecovery
{
    /// <summary>
    /// Whether <paramref name="kind"/> means the browser's own process or the page's render process died or
    /// stopped responding, so the page is gone and the control has to be started over.
    ///
    /// <para>Not the GPU process: the browser restarts it by itself, and the page and <c>CoreWebView2</c>
    /// carry on. A display driver can crash it at any time, even while the first page loads.</para>
    /// </summary>
    public static bool RequiresReinitialization(CoreWebView2ProcessFailedKind kind) => kind switch
    {
        CoreWebView2ProcessFailedKind.BrowserProcessExited => true,
        CoreWebView2ProcessFailedKind.RenderProcessExited => true,
        CoreWebView2ProcessFailedKind.RenderProcessUnresponsive => true,
        _ => false,
    };

    /// <summary>
    /// Puts a new control in the place of <paramref name="browser"/> and returns it. A WebView2 control can only
    /// be initialized once: a second <c>EnsureCoreWebView2Async</c>, with a new environment, throws. Starting
    /// over therefore always takes a new control, never the old one again.
    /// </summary>
    public static WebView2 ReplaceControl(WebView2 browser)
    {
        var siblings = ((Panel)browser.Parent).Children;
        int index = siblings.IndexOf(browser);
        siblings.RemoveAt(index);
        browser.Dispose();

        var replacement = new WebView2();
        siblings.Insert(index, replacement);
        return replacement;
    }

    /// <summary>
    /// Awaits <paramref name="task"/>, throwing <see cref="TimeoutException"/> instead of hanging
    /// forever if it doesn't complete within <paramref name="timeout"/>. Covers the gap between a
    /// process actually wedging and WebView2 reporting <see cref="CoreWebView2.ProcessFailed"/> for
    /// it (there is no guarantee that event fires promptly, or at all, for every hang).
    /// </summary>
    public static async Task WithTimeout(Task task, TimeSpan timeout, string description)
    {
        using var delayCts = new System.Threading.CancellationTokenSource();
        var delay = Task.Delay(timeout, delayCts.Token);
        var completed = await Task.WhenAny(task, delay).ConfigureAwait(false);
        if (completed == delay)
        {
            throw new TimeoutException($"{description} did not complete within {timeout}.");
        }

        delayCts.Cancel();
        await task.ConfigureAwait(false);
    }
}
