using System.IO;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>
/// Backups live in the user's profile, where any program of the user can edit them, while this app runs as
/// administrator. Every restore therefore checks where it is about to write instead of trusting the record.
/// </summary>
internal static class RestoreGuard
{
    /// <summary>
    /// True for a local file path outside the Windows folder, also after following links on the way to it.
    /// The shared temporary folder is the one place in it where every user can write anyway.
    /// </summary>
    internal static bool IsSafeFileTarget(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            if (!IsLocalAndOutsideWindows(path)) return false;
            return ResolveLinks(Path.GetFullPath(path)) is { } resolved && IsLocalAndOutsideWindows(resolved);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>True when the path is a plain file directly inside the folder.</summary>
    internal static bool IsDirectChild(string? path, string folder)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(path));
            return parent is not null &&
                   parent.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase) &&
                   new FileInfo(path).LinkTarget is null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsLocalAndOutsideWindows(string path) =>
        Path.IsPathFullyQualified(path) &&
        !path.StartsWith(@"\\", StringComparison.Ordinal) &&
        !FileTrust.IsWindowsSystemDirectoryPath(Path.GetFullPath(path)) &&
        !IsInWindowsFolder(path);

    internal static bool IsInWindowsFolder(string path)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + '\\';
        var full = Path.GetFullPath(path);
        return full.StartsWith(windows, StringComparison.OrdinalIgnoreCase) &&
               !full.StartsWith(windows + @"Temp\", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ResolveLinks(string fullPath)
    {
        var current = fullPath;
        // A link can lead to another link higher up in its target; a real path needs only a few rounds.
        for (var round = 0; round < 16; round++)
        {
            var next = ResolveOneLink(current);
            if (next is null) return current;
            current = next;
        }
        return null;
    }

    private static string? ResolveOneLink(string fullPath)
    {
        for (var dir = new DirectoryInfo(fullPath); dir is not null; dir = dir.Parent)
        {
            if (!dir.Exists || dir.LinkTarget is null) continue;
            var target = dir.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? throw new IOException("Unresolved link.");
            return Path.GetFullPath(Path.Combine(target, Path.GetRelativePath(dir.FullName, fullPath)));
        }
        return null;
    }
}
