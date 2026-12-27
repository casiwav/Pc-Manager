using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Tests;

public sealed class StartupGuardTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(
        Path.Combine(Path.GetTempPath(), "FoshepticGuard-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private sealed class NoRunValues : IGuardRegistryStore
    {
        public IReadOnlyList<(string ValueName, string Command)> ReadRunValues(bool localMachine, string subKeyPath) => [];

        public bool TryDeleteValue(bool localMachine, string subKeyPath, string valueName, out string? error) =>
            throw new InvalidOperationException("A new entry is switched off, not deleted.");
    }

    private sealed class Sources : IStartupSources
    {
        public List<(string Name, string Target)> Folder { get; } = [];
        public List<StartupTaskInfo> Tasks { get; } = [];
        public Dictionary<string, byte[]> Approved { get; } = [];

        public IReadOnlyList<(string Name, string Command)> ReadRunValues(StartupSourceKind source) => [];
        public IReadOnlyList<(string Name, string Target)> ReadFolderItems(StartupSourceKind source) =>
            source == StartupSourceKind.UserFolder ? Folder : [];
        public IReadOnlyList<StartupTaskInfo> ReadLogonTasks() => Tasks;
        public byte[]? ReadApproved(StartupSourceKind source, string name) => Approved.GetValueOrDefault(name);
        public bool WriteApproved(StartupSourceKind source, string name, byte[] value) { Approved[name] = value; return true; }
        public IReadOnlyList<(string Key, int State)> ReadPackagedTasks() => [];
        public bool WritePackagedTask(string key, int state) => true;
        public bool SetTaskEnabled(string fullName, bool enabled)
        {
            var i = Tasks.FindIndex(t => t.FullName == fullName);
            Tasks[i] = Tasks[i] with { Enabled = enabled };
            return true;
        }
    }

    private StartupAndHostsGuardService Guard(Sources sources)
    {
        var hosts = Path.Combine(_root, "hosts");
        if (!File.Exists(hosts)) File.WriteAllText(hosts, "127.0.0.1 localhost\n10.0.0.1 intranet\n");
        return new(new NoRunValues(), Path.Combine(_root, "baseline.json"), hosts, Path.Combine(_root, "hosts.bak"), sources);
    }

    [Fact]
    public void New_folder_shortcuts_and_tasks_are_found_and_switched_off()
    {
        var sources = new Sources();
        var guard = Guard(sources);
        guard.CaptureBaseline();
        sources.Folder.Add(("bad.lnk", @"C:\bad\bad.exe"));
        sources.Tasks.Add(new(@"\Bad", @"C:\bad\task.exe", "", true));

        var found = guard.CheckForChanges().NewStartupEntries;
        Assert.Equal(["bad.lnk", @"\Bad"], found.Select(e => e.ValueName));
        Assert.All(found, e => Assert.True(guard.BlockStartupEntry(e).Success));

        Assert.False(StartupManager.ParseStartupApprovedEnabled(sources.Approved["bad.lnk"]));
        Assert.False(sources.Tasks[0].Enabled);
        Assert.Empty(guard.CheckForChanges().NewStartupEntries);
    }

    [Fact]
    public void Restoring_hosts_shows_the_difference_and_keeps_the_replaced_file()
    {
        var guard = Guard(new Sources());
        guard.CaptureBaseline();
        var hosts = Path.Combine(_root, "hosts");
        File.WriteAllText(hosts, "127.0.0.1 localhost\n6.6.6.6 bank\n");

        Assert.Equal(["10.0.0.1 intranet"], guard.CheckForChanges().RemovedHostsLines);
        var diff = guard.PreviewHostsRestore()!.Value;
        Assert.Equal(["10.0.0.1 intranet"], diff.Returns);
        Assert.Equal(["6.6.6.6 bank"], diff.Drops);
        Assert.True(guard.RestoreHostsBackup().Success);
        Assert.Contains("6.6.6.6", File.ReadAllText(Assert.Single(Directory.GetFiles(_root, "hosts-guard-before-restore-*.txt"))));

        // A new record keeps the earlier one.
        guard.CaptureBaseline();
        Assert.Single(Directory.GetFiles(_root, "baseline.json.*.bak"));
    }
}
