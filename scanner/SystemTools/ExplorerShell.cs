using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>Closes the Windows shell for a moment and brings it back.</summary>
internal interface IShellRestart : IDisposable
{
    /// <summary>False when Windows did not close Explorer.</summary>
    bool Stop();

    /// <summary>False when Explorer is not running afterwards.</summary>
    bool Start();
}

/// <summary>
/// Uses the Windows Restart Manager, as installers do: it closes Explorer and starts it again for the signed-in user,
/// not with this app's administrator rights.
/// </summary>
internal sealed class ExplorerShell : IShellRestart
{
    private const uint RmForceShutdown = 1;
    private uint _session;
    private bool _open;

    public bool Stop()
    {
        var processes = new List<RmUniqueProcess>();
        using var current = Process.GetCurrentProcess();
        foreach (var process in Process.GetProcessesByName("explorer"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId != current.SessionId) continue;
                    var started = process.StartTime.ToFileTime();
                    processes.Add(new RmUniqueProcess
                    {
                        ProcessId = process.Id,
                        StartTimeLow = unchecked((uint)started),
                        StartTimeHigh = unchecked((uint)(started >> 32))
                    });
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // It exited meanwhile.
                }
            }
        }

        if (processes.Count == 0) return false;
        if (RmStartSession(out _session, 0, new StringBuilder(64)) != 0) return false;
        _open = true;
        return RmRegisterResources(_session, 0, null, (uint)processes.Count, [.. processes], 0, null) == 0 &&
               RmShutdown(_session, RmForceShutdown, IntPtr.Zero) == 0;
    }

    public bool Start()
    {
        if (_open) _ = RmRestart(_session, 0, IntPtr.Zero);
        // Explorer needs a moment to appear; Windows may also restart it by itself.
        if (Appears()) return true;
        // Nobody may be left without a desktop. Windows itself drops the administrator rights of a desktop Explorer.
        try
        {
            using var started = Process.Start(new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }
        return Appears();
    }

    private static bool Appears()
    {
        using var current = Process.GetCurrentProcess();
        for (var i = 0; i < 20; i++)
        {
            var running = false;
            foreach (var process in Process.GetProcessesByName("explorer"))
            {
                using (process)
                {
                    try { running |= process.SessionId == current.SessionId; }
                    catch (InvalidOperationException) { }
                }
            }
            if (running) return true;
            Thread.Sleep(250);
        }
        return false;
    }

    public void Dispose()
    {
        if (_open) _ = RmEndSession(_session);
        _open = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public int ProcessId;
        public uint StartTimeLow;
        public uint StartTimeHigh;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmStartSession(out uint sessionHandle, int sessionFlags, StringBuilder sessionKey);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmRegisterResources(uint session, uint fileCount, string[]? files, uint appCount, RmUniqueProcess[]? apps, uint serviceCount, string[]? services);

    [DllImport("rstrtmgr.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmShutdown(uint session, uint flags, IntPtr status);

    [DllImport("rstrtmgr.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmRestart(uint session, int flags, IntPtr status);

    [DllImport("rstrtmgr.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int RmEndSession(uint session);
}
