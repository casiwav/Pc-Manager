using System.IO;
using Fosheptic.Scanner.SystemTools;
using Xunit;

namespace Fosheptic.Scanner.Tests;

public sealed class FolderSizeTests
{
    [Fact]
    public void Counts_every_file_below_the_folder_and_only_files()
    {
        var root = Directory.CreateTempSubdirectory("fosheptic-size-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "a", "b"));
            File.WriteAllBytes(Path.Combine(root, "one.bin"), new byte[100]);
            File.WriteAllBytes(Path.Combine(root, "a", "two.bin"), new byte[2000]);
            File.WriteAllBytes(Path.Combine(root, "a", "b", "empty.bin"), []);
            var hidden = Path.Combine(root, "a", "b", "hidden.bin");
            File.WriteAllBytes(hidden, new byte[30]);
            File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);

            Assert.Equal((100L + 2000 + 30, 4), Count(root));
            Assert.Equal((0L, 0), FolderSize.Measure(Path.Combine(root, "missing")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    // The way it was counted before: one question per file.
    private static (long, int) Count(string root)
    {
        var measured = FolderSize.Measure(root);
        var files = Directory.GetFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint });
        Assert.Equal((files.Sum(f => new FileInfo(f).Length), files.Length), measured);
        return measured;
    }
}
