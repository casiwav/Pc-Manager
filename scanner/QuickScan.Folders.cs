using System.IO;
using System.Runtime.InteropServices;

namespace Fosheptic.Scanner;

/// <summary>The user's real Desktop and Downloads folders, including OneDrive redirection and moved folders.</summary>
internal static class UserFolders
{
    private static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    internal static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    internal static string Downloads
    {
        get
        {
            var pointer = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(DownloadsId, 0, IntPtr.Zero, out pointer) == 0 &&
                    Marshal.PtrToStringUni(pointer) is { Length: > 0 } path)
                    return path;
            }
            finally
            {
                if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer);
            }
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return profile.Length == 0 ? string.Empty : Path.Combine(profile, "Downloads");
        }
    }

    /// <summary>A junction or symbolic link. OneDrive folders are reparse points too, but not links.</summary>
    internal static bool IsLink(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) == 0) return false;
        FileSystemInfo info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
        return info.LinkTarget is not null;
    }

    /// <summary>A cloud file that is not on this PC. Reading it would download it.</summary>
    internal static bool IsOnlineOnly(string path)
    {
        // Offline, RecallOnOpen, RecallOnDataAccess
        const FileAttributes remote = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;
        return (File.GetAttributes(path) & remote) != 0;
    }

    [DllImport("shell32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);
}
