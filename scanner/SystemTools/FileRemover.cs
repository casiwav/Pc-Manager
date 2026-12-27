using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Fosheptic.Scanner.SystemTools;

internal enum RemoveOutcome { Removed, InUse, Denied, Gone }

/// <summary>
/// Deletes one file or empty folder and says why it stayed. Files that belong to Windows itself (an old installation, for
/// example) refuse an administrator; they are then deleted with the backup right, the way Windows' own clean-up does it.
/// </summary>
internal static class FileRemover
{
    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    internal static RemoveOutcome Delete(FileInfo file)
    {
        try
        {
            if (file.IsReadOnly) file.IsReadOnly = false;
            file.Delete();
            return RemoveOutcome.Removed;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return RemoveOutcome.Gone; }
        catch (IOException ex) when (ex.HResult is SharingViolation or LockViolation) { return RemoveOutcome.InUse; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DeleteWithBackupRight(file.FullName); }
    }

    /// <summary>Only an empty folder, or a link: what a link points to is never touched.</summary>
    internal static bool DeleteFolder(string path)
    {
        try
        {
            Directory.Delete(path, recursive: false);
            return true;
        }
        catch (DirectoryNotFoundException) { return true; }
        catch (UnauthorizedAccessException) { return DeleteWithBackupRight(path) is RemoveOutcome.Removed or RemoveOutcome.Gone; }
        catch (IOException) { return false; }
    }

    private static RemoveOutcome DeleteWithBackupRight(string path)
    {
        using var handle = CreateFileW(@"\\?\" + path, DeleteAccess, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return Marshal.GetLastWin32Error() switch
            {
                2 or 3 => RemoveOutcome.Gone,
                32 or 33 => RemoveOutcome.InUse,
                _ => RemoveOutcome.Denied
            };
        }
        var flags = DispositionDelete | DispositionPosix | DispositionIgnoreReadOnly;
        if (SetFileInformationByHandle(handle, FileDispositionInfoEx, ref flags, sizeof(uint))) return RemoveOutcome.Removed;
        // A program file or library that is loaded right now can be opened but not deleted.
        return Marshal.GetLastWin32Error() is 5 or 32 ? RemoveOutcome.InUse : RemoveOutcome.Denied;
    }

    /// <summary>Asks Windows to delete these files before anything else starts at the next boot. Needs administrator rights.</summary>
    internal static int DeleteAtRestart(IEnumerable<string> files)
    {
        var count = 0;
        foreach (var file in files)
        {
            try
            {
                // Something may have replaced the file with a link since it was listed.
                if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (MoveFileExW(file, null, DelayUntilReboot)) count++;
        }
        return count;
    }

    /// <summary>Windows needs a restart to finish an update; its files must not be touched until then.</summary>
    internal static bool UpdateWaitsForRestart()
    {
        foreach (var key in new[]
                 {
                     @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
                     @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"
                 })
        {
            using var opened = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
            if (opened is not null) return true;
        }
        return false;
    }

    /// <summary>Turns the backup and restore rights on for as long as the returned object lives. Without them it does nothing.</summary>
    internal static IDisposable UseBackupRights() => new BackupRights();

    private sealed class BackupRights : IDisposable
    {
        private readonly List<Luid> _enabled = [];

        internal BackupRights()
        {
            foreach (var name in new[] { "SeBackupPrivilege", "SeRestorePrivilege" })
                if (LookupPrivilegeValueW(null, name, out var luid) && Switch(luid, true)) _enabled.Add(luid);
        }

        public void Dispose()
        {
            foreach (var luid in _enabled) Switch(luid, false);
            _enabled.Clear();
        }

        // True only when this call turned it on: a right that was on before stays on.
        private static bool Switch(Luid luid, bool on)
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x0020 | 0x0008, out var token)) return false;
            using (token)
            {
                var wanted = new TokenPrivileges { Count = 1, Luid = luid, Attributes = on ? 2u : 0u };
                var before = new TokenPrivileges();
                return AdjustTokenPrivileges(token, false, ref wanted, (uint)Marshal.SizeOf<TokenPrivileges>(), ref before, out _) &&
                       Marshal.GetLastWin32Error() == 0 && before.Count == 1;
            }
        }
    }

    private const uint DeleteAccess = 0x00010000;
    private const uint ShareAll = 7;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileDispositionInfoEx = 21;
    private const uint DispositionDelete = 0x1;
    private const uint DispositionPosix = 0x2;
    private const uint DispositionIgnoreReadOnly = 0x10;
    private const uint DelayUntilReboot = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint Low;
        public int High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint Count;
        public Luid Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref uint flags, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string from, string? to, uint flags);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? system, string name, out Luid luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        SafeAccessTokenHandle token, [MarshalAs(UnmanagedType.Bool)] bool disableAll, ref TokenPrivileges wanted, uint size,
        ref TokenPrivileges before, out uint needed);
}
