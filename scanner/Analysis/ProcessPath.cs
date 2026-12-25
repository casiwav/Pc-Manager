using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Fosheptic.Scanner.Analysis;

/// <summary>
/// The program file of a process. Process.MainModule reads the other process' memory, which Windows refuses for
/// protected ones (csrss, lsass, antivirus, anti-cheat); this asks the kernel for the name and nothing else.
/// </summary>
internal static class ProcessPath
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    internal static string? Of(int pid)
    {
        if (!OperatingSystem.IsWindows() || pid <= 4) return null;
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (process.IsInvalid) return null;

        var buffer = new char[1024];
        var length = (uint)buffer.Length;
        return QueryFullProcessImageNameW(process, 0, buffer, ref length) && length > 0
            ? new string(buffer, 0, (int)length)
            : null;
    }

    /// <summary>Parts of the kernel that Windows lists as processes; they have no program file.</summary>
    internal static bool IsKernelPart(int pid, string? name) =>
        pid <= 4 || name is "Registry" or "Memory Compression" or "MemCompression" or "Secure System";

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, [Out] char[] name, ref uint size);
}
