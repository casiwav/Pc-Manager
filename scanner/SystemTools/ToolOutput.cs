using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>
/// How to read what Windows' command line tools write. A hidden tool gets a console of its own, and that console uses
/// the OEM code page. .NET would read it with the ANSI code page of a window app, which turns "Yüksek" into "Y?ksek"
/// on a Turkish PC, and a name that is read wrong cannot be used to change the thing it names.
/// </summary>
internal static class ToolOutput
{
    /// <summary>Runs in front of a PowerShell script whose output is read as UTF-8.</summary>
    internal const string PowerShellUtf8 = "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); ";

    internal static Encoding Utf8 => Encoding.UTF8;

    internal static Encoding Oem { get; } = FindOem();

    internal static ProcessStartInfo Reads(this ProcessStartInfo start, Encoding encoding)
    {
        start.StandardOutputEncoding = encoding;
        start.StandardErrorEncoding = encoding;
        return start;
    }

    private static Encoding FindOem()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)GetOEMCP());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.UTF8;
        }
    }

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetOEMCP();
}
