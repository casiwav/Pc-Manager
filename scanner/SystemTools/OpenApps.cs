using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>Which program holds a cache right now, and closing it when the user asks for that.</summary>
internal interface IOpenApps
{
    bool IsRunning(string process);

    /// <summary>The process that keeps this file open, or null when nobody does.</summary>
    string? HolderOf(string file);

    bool CanClose(string process);

    /// <summary>True when no process of that name is left.</summary>
    bool Close(string process);
}

internal sealed class WindowsOpenApps : IOpenApps
{
    // These work for another program; closing only them would leave that program broken.
    private static readonly HashSet<string> HelpersOfOthers = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedgewebview2", "steamwebhelper", "explorer", "NVIDIA Overlay", "EpicWebHelper", "SocialClubHelper", "SearchHost", "Widgets"
    };

    private static readonly TimeSpan CloseTime = TimeSpan.FromSeconds(10);

    public bool IsRunning(string process)
    {
        var found = Process.GetProcessesByName(process);
        foreach (var one in found) one.Dispose();
        return found.Length > 0;
    }

    public string? HolderOf(string file)
    {
        try
        {
            using var _ = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            return null;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (IOException)
        {
            foreach (var holder in new FileUnlockerAndWingetService().FindLockingProcesses(file))
            {
                try
                {
                    using var process = Process.GetProcessById(holder.Pid);
                    return process.ProcessName;
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
            }
            return string.Empty; // held, but by nobody we may name
        }
    }

    public bool CanClose(string process) =>
        process.Length > 0 &&
        !HelpersOfOthers.Contains(process) &&
        !process.Equals(Process.GetCurrentProcess().ProcessName, StringComparison.OrdinalIgnoreCase) &&
        !FileUnlockerAndWingetService.IsProtectedSystemProcessName(process);

    /// <summary>
    /// Asks the windows to close first, as a click on X does. A window that stays is asking something ("save?"), so the
    /// program is then left alone. Only what goes on without a window, in the tray or as a helper, is ended.
    /// </summary>
    public bool Close(string process)
    {
        if (!CanClose(process)) return false;
        var session = Process.GetCurrentProcess().SessionId;
        var until = Stopwatch.StartNew();
        foreach (var window in WindowsOf(process, session)) PostMessageW(window, WmClose, IntPtr.Zero, IntPtr.Zero);
        while (WindowsOf(process, session).Count > 0)
        {
            if (until.Elapsed > CloseTime) return false;
            Thread.Sleep(200);
        }

        // Most programs end by themselves now and save their state while doing so.
        var grace = Stopwatch.StartNew();
        while (IsRunning(process) && grace.ElapsedMilliseconds < 3000) Thread.Sleep(200);
        foreach (var one in Process.GetProcessesByName(process))
        {
            using (one)
            {
                try
                {
                    if (one.SessionId != session) continue;
                    one.Kill();
                    one.WaitForExit(3000);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
            }
        }
        return !IsRunning(process);
    }

    private static List<IntPtr> WindowsOf(string process, int session)
    {
        var ids = new HashSet<int>();
        foreach (var one in Process.GetProcessesByName(process))
        {
            using (one)
            {
                try { if (one.SessionId == session) ids.Add(one.Id); }
                catch (InvalidOperationException) { }
            }
        }
        var found = new List<IntPtr>();
        if (ids.Count == 0) return found;
        EnumWindows((window, value) =>
        {
            _ = GetWindowThreadProcessId(window, out var owner);
            if (ids.Contains((int)owner) && IsWindowVisible(window)) found.Add(window);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private const uint WmClose = 0x0010;
    private delegate bool EnumWindowsProc(IntPtr window, IntPtr value);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr value);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
