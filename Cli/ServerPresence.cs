namespace Accel.Cli;

using System;
using System.Globalization;
using System.Threading;

/// <summary>
/// Whether an Accel is listening on a port, told by a named mutex it holds for as long as it serves. A closed
/// local port takes about two seconds to refuse on Windows, which every synchronous hook would pay while Accel
/// is not running.
/// </summary>
public static class ServerPresence
{
    private static string Name(int port) => string.Create(CultureInfo.InvariantCulture, $@"Local\Accel.Server.{port}");

    /// <summary>Held by the server once the port is its own; disposing it (or the process ending) releases it.</summary>
    public static IDisposable Hold(int port) => new Mutex(initiallyOwned: false, Name(port));

    public static bool IsRunning(int port)
    {
        try
        {
            if (!Mutex.TryOpenExisting(Name(port), out var mutex))
            {
                return false;
            }

            mutex.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException)
        {
            return true; // Something holds the name: let the request decide.
        }
    }
}
