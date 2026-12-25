using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.CSharp.RuntimeBinder;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>
/// Fosheptic runs as administrator, and what it starts inherits that. Web pages and the programs a user installed
/// just for themselves do not need it, so the desktop is asked to open them: they then run with the user's own
/// rights, and Windows asks as usual if a program wants more.
/// </summary>
internal static class UserLauncher
{
    private const int DesktopLocation = 0;
    private const int DesktopWindow = 8;
    private const int NeedDispatch = 1;
    private const int ShowNormal = 1;

    /// <returns>False when the desktop is not running or refuses; nothing was started then.</returns>
    [SupportedOSPlatform("windows")]
    internal static bool Open(string file, string arguments = "", string? folder = null)
    {
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is not { } shellType ||
                Activator.CreateInstance(shellType) is not { } shell)
            {
                return false;
            }

            var window = 0;
            dynamic? desktop = ((dynamic)shell).Windows().FindWindowSW(DesktopLocation, null, DesktopWindow, ref window, NeedDispatch);
            if (desktop is null) return false;

            // This Application object lives in Explorer, not in this process.
            desktop.Document.Application.ShellExecute(file, arguments, folder ?? string.Empty, "open", ShowNormal);
            return true;
        }
        catch (Exception ex) when (ex is COMException or RuntimeBinderException or InvalidCastException
            or UnauthorizedAccessException or ArgumentException or MissingMethodException)
        {
            return false;
        }
    }
}
