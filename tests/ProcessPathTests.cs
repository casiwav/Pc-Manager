using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Tests;

[Collection(WpfCollection.Name)]
public sealed class ProcessPathTests
{
    [Fact]
    public void Reads_the_own_program_and_leaves_missing_ones_empty()
    {
        Assert.Equal(Environment.ProcessPath, ProcessPath.Of(Environment.ProcessId), ignoreCase: true);
        Assert.Null(ProcessPath.Of(0));
        Assert.Null(ProcessPath.Of(4));
        Assert.Null(ProcessPath.Of(int.MaxValue));
    }

    [Fact]
    public void Kernel_parts_are_windows_and_unread_files_are_not_called_unsigned()
    {
        var roots = ProcessTreeAndLockAnalyzer.BuildTreeFromFlatList(
        [
            (4, 0, "System", ""),
            (160, 4, "Registry", ""),
            (900, 1, "guarded.exe", ""),
            (901, 1, "loose.exe", @"C:\Temp\loose.exe")
        ]);
        var rows = ProcessTreeRowVm.Flatten(roots);

        string Label(int pid) => rows.Single(r => r.Pid == pid).ClassificationLabel;
        var windows = ShellHelpers.GetClassificationVisual(nameof(FileClassification.WindowsOS)).Label;
        Assert.Equal(windows, Label(4));
        Assert.Equal(windows, Label(160));
        Assert.Equal(UiText.Pick("Okunamadı", "Not readable"), Label(900));
        Assert.Equal(ShellHelpers.GetClassificationVisual(nameof(FileClassification.UnsignedSoftware)).Label, Label(901));
    }

    [Fact]
    public void Running_windows_core_processes_are_recognised()
    {
        var rows = ProcessTreeRowVm.Flatten(ProcessTreeAndLockAnalyzer.BuildProcessTree());
        var core = rows.Where(r => r.IndentedName.EndsWith("csrss.exe", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(core);
        Assert.All(core, r => Assert.NotEqual(
            ShellHelpers.GetClassificationVisual(nameof(FileClassification.UnsignedSoftware)).Label, r.ClassificationLabel));
    }
}
