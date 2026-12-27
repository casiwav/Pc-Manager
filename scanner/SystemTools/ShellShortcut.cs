using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>Rewrites the arguments of a .lnk through Windows' own shortcut object, then reads them back.</summary>
internal static class ShellShortcut
{
    internal static (bool Ok, string Error) SetArguments(string shortcutPath, string arguments)
    {
        if (!shortcutPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(shortcutPath) ||
            !RestoreGuard.IsSafeFileTarget(shortcutPath))
        {
            return (false, UiText.Pick("Kısayol bulunamadı ya da değiştirilmesi güvenli değil.", "The shortcut was not found or is not safe to change."));
        }

        object? shell = null;
        object? link = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            shell = type is null ? null : Activator.CreateInstance(type);
            if (shell is null) return (false, "WScript.Shell");

            link = type!.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, [shortcutPath]);
            if (link is null) return (false, "CreateShortcut");
            link.GetType().InvokeMember("Arguments", BindingFlags.SetProperty, null, link, [arguments]);
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, []);

            var written = PersistenceAndHijackCleaner.ExtractLnkArguments(File.ReadAllBytes(shortcutPath))?.TrimEnd('\0') ?? string.Empty;
            return written == arguments
                ? (true, string.Empty)
                : (false, UiText.Pick("Kısayol değişmedi.", "The shortcut did not change."));
        }
        catch (Exception ex) when (ex is COMException or TargetInvocationException or IOException or UnauthorizedAccessException)
        {
            return (false, (ex as TargetInvocationException)?.InnerException?.Message ?? ex.Message);
        }
        finally
        {
            if (link is not null) Marshal.FinalReleaseComObject(link);
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
    }
}
