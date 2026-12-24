namespace Accel.Server;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Accel.Cli;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

/// <summary>A file to preview. <paramref name="SessionId"/> and <paramref name="TabId"/> say who asks, when
/// known; <paramref name="FullTab"/> asks for a tab rather than the session's side panel.</summary>
public sealed record PreviewRequest(string Path, string? SessionId = null, string? TabId = null, bool FullTab = false);

/// <summary>What the window plugs in so that <c>POST /preview/open</c> can show files.</summary>
public sealed class PreviewGate
{
    /// <summary>The secret a caller must send. Null until Accel is listening: every request is then refused.</summary>
    public string? Token { get; set; }

    /// <summary>Shows a validated file; true when it went to a session's side panel rather than a tab.</summary>
    public Func<PreviewRequest, Task<bool>>? Open { get; set; }
}

public static class PreviewRoutes
{
    private const int MaxBodyChars = 8 * 1024;

    public static void Map(WebApplication app, PreviewGate gate) =>
        app.MapPost("/preview/open", ctx => HandleAsync(ctx, gate));

    private static async Task HandleAsync(HttpContext ctx, PreviewGate gate)
    {
        // A browser sends Origin on a cross-site POST; the open command never does.
        if (ctx.Request.Headers.ContainsKey("Origin") || !IsAuthorized(ctx.Request, gate.Token))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (gate.Open is not { } open)
        {
            await RefuseAsync(ctx, StatusCodes.Status503ServiceUnavailable, "Accel's window is not ready.");
            return;
        }

        string? path = null;
        string? sessionId = null;
        string? tabId = null;
        var fullTab = false;
        try
        {
            var buffer = new char[MaxBodyChars];
            using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var length = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
            using var body = JsonDocument.Parse(new string(buffer, 0, length));
            path = body.RootElement.TryGetProperty("path", out var p) ? p.GetString() : null;
            sessionId = body.RootElement.TryGetProperty("sessionId", out var s) ? s.GetString() : null;
            tabId = body.RootElement.TryGetProperty("tabId", out var t) ? t.GetString() : null;
            fullTab = body.RootElement.TryGetProperty("fullTab", out var f) && f.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
        }

        if (!PreviewFiles.TryValidate(path, out var full, out var error))
        {
            await RefuseAsync(ctx, StatusCodes.Status400BadRequest, error);
            return;
        }

        if (await open(new PreviewRequest(full, sessionId, tabId, fullTab)))
        {
            await ctx.Response.WriteAsync(PreviewEndpoint.InPanel);
            return;
        }

        ctx.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    internal static bool IsAuthorized(HttpRequest request, string? token) =>
        !string.IsNullOrEmpty(token)
        && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(request.Headers[PreviewEndpoint.TokenHeader].ToString()),
            Encoding.UTF8.GetBytes(token));

    private static Task RefuseAsync(HttpContext ctx, int status, string reason)
    {
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsync(reason);
    }
}
