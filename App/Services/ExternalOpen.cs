namespace Accel.App.Services;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

/// <summary>
/// Hands a file to the application Windows has registered for it ("Open with default app" in the FILES and GIT
/// menus). Windows would <b>run</b> a program or script given the same way, and the files listed there may come
/// from a cloned repository or have just been written by an agent, so those kinds are never offered.
/// </summary>
public static class ExternalOpen
{
    private const int NoAssociation = 1155; // ERROR_NO_ASSOCIATION

    private static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    {
        // programs and installers
        ".exe", ".com", ".scr", ".pif", ".dll", ".sys", ".cpl", ".msc", ".msi", ".msp", ".mst", ".jar",
        ".application", ".appref-ms", ".appx", ".appxbundle", ".msix", ".msixbundle", ".gadget", ".appinstaller",
        // scripts
        ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".psc1", ".vbs", ".vbe", ".js", ".jse", ".ws", ".wsf",
        ".wsh", ".wsc", ".msh", ".hta", ".py", ".pyw", ".pyz", ".pyzw", ".sh", ".rb", ".pl",
        // shortcuts and files that configure, install or mount something when opened
        ".lnk", ".url", ".website", ".scf", ".reg", ".inf", ".chm", ".iso", ".img", ".vhd", ".vhdx", ".xll", ".wll",
        ".settingcontent-ms", ".library-ms", ".search-ms", ".searchconnector-ms", ".diagcab",
    };

    /// <summary>Whether the file is safe to hand to Windows.</summary>
    public static bool CanOpen(string path)
    {
        // Windows ignores trailing dots and spaces, so "setup.exe." still runs.
        var name = Path.GetFileName(path).TrimEnd('.', ' ');
        return name.Length > 0 && !Runnable.Contains(Path.GetExtension(name));
    }

    /// <summary>Opens the file, showing Windows' "open with" dialog when nothing is registered for it.
    /// Returns the reason it could not, or null.</summary>
    public static string? Open(string path)
    {
        if (!CanOpen(path))
        {
            return "Accel does not launch programs or scripts.";
        }

        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            return "The file no longer exists.";
        }

        try
        {
            try
            {
                Process.Start(new ProcessStartInfo(full) { UseShellExecute = true })?.Dispose();
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == NoAssociation)
            {
                Process.Start(new ProcessStartInfo(full) { UseShellExecute = true, Verb = "openas" })?.Dispose();
            }

            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return ex.Message;
        }
    }
}
