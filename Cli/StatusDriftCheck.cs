namespace Accel.Cli;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Accel.Orchestration;

/// <summary>
/// The `doctor` check that Claude Code still writes the status files Accel reads: it compares them with
/// <c>claude agents --json</c>, which is documented. Informational only.
/// </summary>
public static class StatusDriftCheck
{
    public static void Run(TextWriter output, string claudePath)
    {
        output.WriteLine(Describe(ReadAgents(claudePath), ClaudeSessionStatusFile.ReadLiveBySession()));
    }

    public static string Describe(string? agentsJson, IReadOnlyDictionary<string, ClaudeSessionStatusSnapshot> files)
    {
        const string Unchecked = "[--] Session status files: not checked";
        try
        {
            using var document = JsonDocument.Parse(agentsJson ?? string.Empty);
            int compared = 0, missing = 0;
            foreach (var agent in document.RootElement.EnumerateArray())
            {
                if (agent.TryGetProperty("sessionId", out var id) && id.GetString() is { } sessionId
                    && agent.TryGetProperty("status", out _))
                {
                    compared++;
                    if (!files.TryGetValue(sessionId, out var file) || file.Status is null)
                    {
                        missing++;
                    }
                }
            }

            return compared == 0 ? $"{Unchecked} (no session is running)."
                : missing == 0 ? $"[OK] Session status files match `claude agents` ({compared} running)."
                : $"[!!] Session status files lack {missing} of {compared} running sessions: Claude Code may have changed them.";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return $"{Unchecked} (`claude agents --json` gave no readable list).";
        }
    }

    private static string? ReadAgents(string claudePath)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(claudePath, "agents --json")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            })!;
            var read = process.StandardOutput.ReadToEndAsync();
            if (!read.Wait(TimeSpan.FromSeconds(20)))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            return read.Result;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
