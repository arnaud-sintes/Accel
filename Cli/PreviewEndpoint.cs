namespace Accel.Cli;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

/// <summary>
/// How the <c>open</c> command reaches the running Accel: its port and a secret made at each start, written to
/// <c>%USERPROFILE%\.claude\accel-preview.json</c>. A web page cannot read that file, so it cannot ask Accel to
/// open anything.
/// </summary>
public sealed record PreviewEndpoint(int Port, string Token)
{
    public const string TokenHeader = "X-Accel-Token";

    /// <summary>Set by Accel in each session it starts: the tab the session runs in.</summary>
    public const string TabVariable = "ACCEL_TAB_ID";

    /// <summary>What the preview route answers when the file went to a session's side panel.</summary>
    public const string InPanel = "panel";

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string DefaultPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "accel-preview.json");

    /// <summary>The same secret, filed by port for the hook commands, so that a second Accel on another port does
    /// not take the first one's events away.</summary>
    public static string PathForPort(int port) =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude",
            string.Create(System.Globalization.CultureInfo.InvariantCulture, $"accel-endpoint-{port}.json"));

    public static PreviewEndpoint Create(int port) =>
        new(port, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Options));
    }

    public static PreviewEndpoint? TryLoad(string path)
    {
        try
        {
            var endpoint = JsonSerializer.Deserialize<PreviewEndpoint>(File.ReadAllText(path), Options);
            return endpoint is { Port: > 0, Token.Length: > 0 } ? endpoint : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}
