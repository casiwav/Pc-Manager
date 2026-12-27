using Fosheptic.Scanner.SystemTools;
using Xunit;

namespace Fosheptic.Tests;

public sealed class TraceAndRecycleTests
{
    private sealed class FakeTraceRegistry : ITraceRegistry
    {
        internal readonly Dictionary<(bool Machine, string Key), Dictionary<string, object>> Keys = [];
        internal bool RefuseMachine { get; init; }

        internal void Add(bool machine, string key, string name, object value)
        {
            if (!Keys.TryGetValue((machine, key), out var values)) Keys[(machine, key)] = values = [];
            values[name] = value;
        }

        public string[] SubKeyNames(bool localMachine, string path) => Keys.Keys
            .Where(k => k.Machine == localMachine && k.Key.StartsWith(path + "\\", StringComparison.Ordinal))
            .Select(k => k.Key[(path.Length + 1)..].Split('\\')[0]).Distinct().ToArray();

        public string[] ValueNames(bool localMachine, string path) =>
            Keys.TryGetValue((localMachine, path), out var values) ? [.. values.Keys] : [];

        public object? Value(bool localMachine, string path, string name) => Keys[(localMachine, path)][name];

        public void DeleteValue(bool localMachine, string path, string name)
        {
            if (localMachine && RefuseMachine) throw new UnauthorizedAccessException();
            Keys[(localMachine, path)].Remove(name);
        }
    }

    private const string Bam = @"SYSTEM\CurrentControlSet\Services\bam\State\UserSettings\S-1-5-21-1";
    private const string MuiCache = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
    private const string RunMru = @"Software\Microsoft\Windows\CurrentVersion\Explorer\RunMRU";
    private const string RecentDocs = @"Software\Microsoft\Windows\CurrentVersion\Explorer\RecentDocs";

    [Fact]
    public void TheFileOfThePathNamesTheTrace_NotTheTitleOfTheFinding()
    {
        Assert.Equal("cheatengine-x86_64", FindingCleaner.ExtractTraceBaseName(@"C:\Tools\cheatengine-x86_64.exe", "Cheat Engine"));
        Assert.Equal("TOOL", FindingCleaner.ExtractTraceBaseName(@"C:\Windows\Prefetch\TOOL.EXE-1A2B3C4D.pf", "A rule title"));
        Assert.Equal("SampleTool", FindingCleaner.ExtractTraceBaseName(null, "SampleTool.exe"));
        Assert.Equal("SampleTool", FindingCleaner.ExtractTraceBaseName("SampleTool.exe", null));
    }

    [Fact]
    public void RegistryTraces_MatchTheWholeFile_AndLeaveOthersAlone()
    {
        var registry = new FakeTraceRegistry();
        registry.Add(true, Bam, @"\Device\HarddiskVolume3\Apps\go.exe", new byte[] { 1 });
        registry.Add(false, MuiCache, @"C:\Apps\go.exe.FriendlyAppName", "Go");
        registry.Add(false, MuiCache, @"D:\Other\go.exe.FriendlyAppName", "Another go");
        registry.Add(false, RunMru, "a", "go\\1");
        registry.Add(false, RunMru, "b", "google-chrome\\1");
        registry.Add(false, RunMru, "c", "mongo.exe\\1");
        registry.Add(false, RecentDocs, "0", System.Text.Encoding.Unicode.GetBytes("go.exe\0"));
        registry.Add(false, RecentDocs, "1", System.Text.Encoding.Unicode.GetBytes("Django notes.txt\0"));

        var (removed, refused) = FindingCleaner.CleanRegistryExecutionTraces("go", @"C:\Apps\go.exe", "Some title", registry);

        Assert.Equal(4, removed);
        Assert.Empty(refused);
        Assert.Equal([@"D:\Other\go.exe.FriendlyAppName"], registry.ValueNames(false, MuiCache));
        Assert.Equal(["b", "c"], registry.ValueNames(false, RunMru));
        Assert.Equal(["1"], registry.ValueNames(false, RecentDocs));
    }

    [Fact]
    public void RefusedRecords_AreReported_AndTheFindingOfAFileStillThereStays()
    {
        var root = Directory.CreateTempSubdirectory("fosh-trace-").FullName;
        try
        {
            var exe = Path.Combine(root, "go.exe");
            File.WriteAllBytes(exe, [1]);
            var registry = new FakeTraceRegistry { RefuseMachine = true };
            registry.Add(true, Bam, exe, new byte[] { 1 });
            registry.Add(false, MuiCache, exe + ".FriendlyAppName", "Go");

            var result = FindingCleaner.CleanFindingTracesBatch(
                [new FindingTraceTarget(exe, "A rule title", "windows-bam-dam")],
                false,
                Path.Combine(root, "cleaned.json"),
                Path.Combine(root, "no-prefetch"),
                Path.Combine(root, "no-recent"),
                registryOverride: registry);

            Assert.Equal(1, result.DeletedRegistryTraceCount);
            Assert.Contains("BAM/DAM", Assert.Single(result.Errors));
            Assert.Equal([exe], result.KeptOnDisk);
            Assert.Empty(result.ClearedKeys);
            var report = Fosheptic.Scanner.ScanWindow.DescribeTraceResult(result);
            Assert.Contains("BAM/DAM", report);
            Assert.Contains(exe, report);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Recycle_NamesEveryFileThatStayed_WithTheProgramHoldingIt()
    {
        var batch = FindingCleaner.RecycleAll(
            [@"C:\a\ok.exe", @"C:\a\held.exe", @"C:\a\huge.bin"],
            path => path.EndsWith("ok.exe", StringComparison.Ordinal)
                ? new(true, "moved", path)
                : new(false, "kept", path, path.EndsWith("huge.bin", StringComparison.Ordinal)),
            path => path.EndsWith("held.exe", StringComparison.Ordinal) ? ["Game (PID 7)"] : []);

        Assert.Equal([@"C:\a\ok.exe"], batch.Moved);
        Assert.Equal(2, batch.Failed.Count);
        Assert.Contains("Game (PID 7)", batch.Failed[0].Reason);
        Assert.False(batch.Failed[0].CanDeletePermanently);
        Assert.True(batch.Failed[1].CanDeletePermanently);
    }

    [Fact]
    public void OnlyItemsThatDoNotFit_MayBeDeletedForGood()
    {
        var root = Directory.CreateTempSubdirectory("fosh-bin-").FullName;
        try
        {
            var file = Path.Combine(root, "big.bin");
            File.WriteAllBytes(file, new byte[64]);

            RecycleOutcome Move(RecycleBinVolumeState? state) =>
                SafeRecycleBin.Move(file, _ => state, (_, _) => (1, false), (_, _) => false);

            Assert.True(Move(new(DriveType.Fixed, false, false, 10)).TooLargeForBin);
            Assert.False(Move(new(DriveType.Fixed, false, true, 10)).TooLargeForBin);
            Assert.False(Move(new(DriveType.Removable, false, false, 10)).TooLargeForBin);
            Assert.False(Move(null).TooLargeForBin);
            Assert.True(File.Exists(file));

            Assert.True(FindingCleaner.DeletePermanently(file).Success);
            Assert.False(File.Exists(file));
            Assert.False(FindingCleaner.DeletePermanently(@"C:\Windows\System32\notepad.exe").Success);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
