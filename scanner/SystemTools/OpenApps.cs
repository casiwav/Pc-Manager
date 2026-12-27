using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>Which program holds a cache right now, and closing it when the user asks for that.</summary>
internal interface IOpenApps
{
    bool IsRunning(string process);

    /// <summary>
    /// The process that keeps this file open, null when nobody does, or an empty text when it is held but nobody can be named.
    /// </summary>
    /// <param name="app">The program the file belongs to, for when Windows does not say who holds it.</param>
    string? HolderOf(string file, string app);

    bool CanClose(string process);

    /// <summary>True when no process of that name is left.</summary>
    bool Close(string process);
}

internal sealed class WindowsOpenApps : IOpenApps
{
    // These work for another program or, like Steam, may be in the middle of a game or a download. The user closes them.
    private static readonly HashSet<string> HelpersOfOthers = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedgewebview2", "steam", "steamwebhelper", "explorer", "NVIDIA Overlay", "EpicWebHelper", "SocialClubHelper", "SearchHost", "Widgets"
    };

    private static readonly TimeSpan CloseTime = TimeSpan.FromSeconds(10);

    public bool IsRunning(string process)
    {
        var found = Process.GetProcessesByName(process);
        foreach (var one in found) one.Dispose();
        return found.Length > 0;
    }

    public string? HolderOf(string file, string app)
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
            var names = ProcessesUsing(file)
                .Concat(new FileUnlockerAndWingetService().FindLockingProcesses(file).Select(h => h.Pid))
                .Select(NameOf).OfType<string>();
            if (names.FirstOrDefault() is { } name) return name;
            return ProcessFor(app).FirstOrDefault(IsRunning) ?? string.Empty;
        }
    }

    internal static IEnumerable<string> ProcessFor(string app) => app switch
    {
        "Google Chrome" => ["chrome"],
        "Microsoft Edge" => ["msedge"],
        "Opera" or "Opera GX" => ["opera"],
        "Yandex Browser" => ["browser"],
        "VS Code" => ["Code"],
        _ => new[] { app, app.Replace(" ", string.Empty) }.Distinct()
    };

    /// <summary>The program behind a process: a built-in web view belongs to the program that started it.</summary>
    private static string? NameOf(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            if (!process.ProcessName.Equals("msedgewebview2", StringComparison.OrdinalIgnoreCase)) return process.ProcessName;
            var info = default(ProcessBasicInformation);
            if (NtQueryInformationProcess(process.Handle, 0, ref info, Marshal.SizeOf<ProcessBasicInformation>(), out _) != 0) return process.ProcessName;
            using var parent = Process.GetProcessById((int)info.Parent);
            // A later start means the number was given to somebody else after the real parent ended.
            return parent.StartTime <= process.StartTime ? parent.ProcessName : process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Asks the file system itself. The restart manager stays silent about some programs, Brave and Discord among them.
    /// </summary>
    internal static IReadOnlyList<int> ProcessesUsing(string file)
    {
        const uint readAttributes = 0x80, shareAll = 7, openExisting = 3;
        const int processIdsUsingFile = 47;
        using var handle = CreateFileW(file, readAttributes, shareAll, IntPtr.Zero, openExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) return [];
        const int size = 64 * 1024;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationFile(handle, out _, buffer, size, processIdsUsingFile) != 0) return [];
            var count = Math.Min(Marshal.ReadInt32(buffer), size / IntPtr.Size - 1);
            var own = Environment.ProcessId;
            return Enumerable.Range(1, count).Select(i => (int)Marshal.ReadIntPtr(buffer, i * IntPtr.Size)).Where(id => id != own).ToList();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        internal IntPtr ExitStatus, Peb, Affinity, Priority, Id, Parent;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatus
    {
        internal IntPtr Status, Information;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(
        string name, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);

    [DllImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryInformationFile(
        Microsoft.Win32.SafeHandles.SafeFileHandle file, out IoStatus status, IntPtr buffer, int size, int kind);

    [DllImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryInformationProcess(
        IntPtr process, int kind, ref ProcessBasicInformation info, int size, out int written);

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
