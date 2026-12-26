using System.IO;
using System.IO.Enumeration;

namespace Fosheptic.Scanner.SystemTools;

/// <summary>
/// How much a folder holds. The sizes come with the listing itself, so no file has to be opened or asked for on its own.
/// Links are not followed and not counted.
/// </summary>
internal static class FolderSize
{
    private static readonly EnumerationOptions Everything = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };

    internal static (long Bytes, int Files) Measure(string folder)
    {
        var bytes = 0L;
        var files = 0;
        try
        {
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return (0, 0);
            var sizes = new FileSystemEnumerable<long>(folder, (ref FileSystemEntry entry) => entry.Length, Everything)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory
            };
            foreach (var size in sizes)
            {
                bytes += size;
                files++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // What could be read up to here counts.
        }
        return (bytes, files);
    }
}
