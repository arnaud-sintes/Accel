namespace Accel.Cli;

using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

/// <summary>
/// <c>accel open &lt;file&gt; [--tab]</c>: asks the running Accel to show a file - in the side panel of the
/// session asking, or in a preview tab. Run by Claude Code
/// from a session (see <see cref="PreviewSkill"/>) or by hand. Unlike the hook verbs it reports what happened.
/// </summary>
public static class OpenCommand
{
    /// <summary>Set by Claude Code in the commands it runs: the session doing the asking.</summary>
    private const string SessionVariable = "CLAUDE_CODE_SESSION_ID";

    public static Task<int> RunAsync(string? path, bool fullTab = false) =>
        RunAsync(
            path,
            PreviewEndpoint.DefaultPath(),
            Environment.GetEnvironmentVariable(SessionVariable),
            Console.Out,
            Environment.GetEnvironmentVariable(PreviewEndpoint.TabVariable),
            fullTab);

    public static async Task<int> RunAsync(
        string? path, string endpointPath, string? sessionId, TextWriter output, string? tabId = null, bool fullTab = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            output.WriteLine("Usage: accel open <file> [--tab]");
            return 1;
        }

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            output.WriteLine("That is not a valid path.");
            return 1;
        }

        if (!PreviewFiles.TryValidate(full, out full, out var error))
        {
            output.WriteLine(error);
            return 1;
        }

        if (PreviewEndpoint.TryLoad(endpointPath) is not { } endpoint)
        {
            output.WriteLine("Accel is not running, so nothing was opened.");
            return 1;
        }

        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{endpoint.Port}/preview/open")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { path = full, sessionId, tabId, fullTab }), Encoding.UTF8, "application/json"),
            };
            request.Headers.Add(PreviewEndpoint.TokenHeader, endpoint.Token);
            using var response = await client.SendAsync(request).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                var place = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                output.WriteLine(place == PreviewEndpoint.InPanel
                    ? $"Shown in Accel's preview panel: {full}"
                    : $"Opened in Accel: {full}");
                return 0;
            }

            var reason = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            output.WriteLine(reason.Length > 0 ? reason : $"Accel refused the request ({(int)response.StatusCode}).");
            return 1;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            output.WriteLine("Accel did not answer, so nothing was opened.");
            return 1;
        }
    }
}
