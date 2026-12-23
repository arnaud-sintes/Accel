namespace Accel.Cli;

using System.IO;
using System.Text;

/// <summary>The payload Claude Code feeds a hook command on standard input.</summary>
public static class HookInput
{
    /// <summary>Claude Code writes UTF-8. <see cref="System.Console.In"/> would decode it with the console's code
    /// page and garble every accented character.</summary>
    public static TextReader Reader(Stream input) =>
        new StreamReader(input, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
}
