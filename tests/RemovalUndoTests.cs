using Fosheptic.Scanner.SystemTools;
using Xunit;

namespace Fosheptic.Tests;

public sealed class RemovalUndoTests
{
    private sealed class MemoryItems : IRemovedItemStore
    {
        internal readonly List<RemovedItem> Items = [];
        public IReadOnlyList<RemovedItem> List() => Items;
        public bool Add(RemovedItem item) { Items.Add(item); return true; }
        public void Remove(string id) => Items.RemoveAll(i => i.Id == id);
    }

    private sealed class MemoryRegistry : IPersistenceRegistryStore
    {
        internal readonly Dictionary<(bool, string, string), string> Values = [];
        internal bool Refuse { get; init; }

        public IReadOnlyList<string> GetSubKeyNames(bool localMachine, string subKeyPath) => [];
        public IReadOnlyList<string> GetValueNames(bool localMachine, string subKeyPath) =>
            Values.Keys.Where(k => k.Item1 == localMachine && k.Item2 == subKeyPath).Select(k => k.Item3).ToList();
        public string? ReadString(bool localMachine, string subKeyPath, string valueName) =>
            Values.GetValueOrDefault((localMachine, subKeyPath, valueName));
        public int? ReadDword(bool localMachine, string subKeyPath, string valueName) => null;
        public bool TrySetString(bool localMachine, string subKeyPath, string valueName, string value, out string? error)
        {
            error = null;
            Values[(localMachine, subKeyPath, valueName)] = value;
            return true;
        }
        public bool TrySetDword(bool localMachine, string subKeyPath, string valueName, int value, out string? error)
        {
            error = null;
            return true;
        }
        public bool TryDeleteValue(bool localMachine, string subKeyPath, string valueName, out string? error)
        {
            error = Refuse ? "refused" : null;
            if (Refuse) return false;
            Values.Remove((localMachine, subKeyPath, valueName));
            return true;
        }
    }

    private static string Temp() => Directory.CreateTempSubdirectory("fosh-undo-").FullName;

    [Fact]
    public void RemovedPolicy_IsNotedWithItsValue_AndARefusedOneIsNot()
    {
        var root = Temp();
        try
        {
            var policy = new BrowserPolicyHijackEntry("HKLM", "Chrome", @"SOFTWARE\Policies\Google\Chrome", "HomepageLocation", "http://bad", "set");
            var registry = new MemoryRegistry();
            registry.Values[(true, policy.SubKeyPath, policy.ValueName)] = "http://bad";
            var items = new MemoryItems();

            Assert.True(new PersistenceAndHijackCleaner(registry, root, items).RemoveBrowserPolicies([policy]).Success);
            var value = Assert.Single(Assert.Single(items.Items).Values!);
            Assert.Equal("http://bad", value.Data);

            var written = new List<RegistryValueBackup>();
            var restorer = new RemovedItemRestorer(items, v => { written.Add(v); return (true, ""); });
            Assert.True(restorer.Restore(items.Items[0]).Success);
            Assert.Equal([value], written);
            Assert.Empty(items.Items);

            var stubborn = new MemoryRegistry { Refuse = true };
            stubborn.Values[(true, policy.SubKeyPath, policy.ValueName)] = "http://bad";
            Assert.False(new PersistenceAndHijackCleaner(stubborn, root, items).RemoveBrowserPolicies([policy]).Success);
            Assert.Empty(items.Items);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Shortcut_LosesOnlyTheHijack_AndCanBePutBack()
    {
        Assert.Equal("--profile-directory=Default --app=https://mail.example",
            PersistenceAndHijackCleaner.CleanShortcutArguments("--profile-directory=Default --load-extension=C:\\x http://bad.example --app=https://mail.example"));

        var root = Temp();
        try
        {
            var items = new MemoryItems();
            var written = new List<(string, string)>();
            var cleaner = new PersistenceAndHijackCleaner(new MemoryRegistry(), root, items, (p, a) => { written.Add((p, a)); return (true, ""); });
            var shortcut = new BrowserShortcutHijackEntry(@"C:\Users\u\Desktop\Chrome.lnk", "Chrome", @"C:\chrome.exe", "http://bad.example", ["http"]);

            Assert.True(cleaner.RepairShortcuts([shortcut]).Success);
            Assert.Equal((shortcut.ShortcutPath, ""), Assert.Single(written));

            new RemovedItemRestorer(items, setShortcutArguments: (p, a) => { written.Add((p, a)); return (true, ""); }).Restore(items.Items[0]);
            Assert.Equal((shortcut.ShortcutPath, "http://bad.example"), written[1]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UsersOwnWinlogonShell_IsFoundAndRemoved()
    {
        var root = Temp();
        try
        {
            const string winlogon = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
            var registry = new MemoryRegistry();
            registry.Values[(false, winlogon, "Shell")] = @"C:\x\bad.exe";
            var cleaner = new PersistenceAndHijackCleaner(registry, root, new MemoryItems());

            var found = Assert.Single(cleaner.DetectWinlogonHijacks(), w => w.Hive == "HKCU");
            cleaner.RestoreWinlogonAndAppInitDefaults([found], []);

            Assert.False(registry.Values.ContainsKey((false, winlogon, "Shell")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Exclusion_ThatWindowsKeeps_IsNotCalledRemoved()
    {
        var root = Temp();
        try
        {
            var items = new MemoryItems();
            var entry = new DefenderExclusionEntry("Paths", @"C:\x", true, "");
            DefenderAndQuarantineService Service(bool stays) => new(Path.Combine(root, "q"), root, root, items,
                (_, _) => (true, ""), (_, _) => stays);

            Assert.False(Service(true).RemoveDefenderExclusions([entry]).Success);
            Assert.Empty(items.Items);

            Assert.True(Service(false).RemoveDefenderExclusions([entry]).Success);
            var added = new List<(string, string)>();
            new RemovedItemRestorer(items, addExclusion: (c, v) => { added.Add((c, v)); return (true, ""); }).Restore(items.Items[0]);
            Assert.Equal([("Paths", @"C:\x")], added);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Quarantine_ThatCannotRemoveTheOriginal_LeavesNoEntryBehind()
    {
        var root = Temp();
        try
        {
            var file = Path.Combine(root, "held.exe");
            File.WriteAllBytes(file, [1, 2, 3]);
            var vault = Path.Combine(root, "vault");
            var service = new DefenderAndQuarantineService(vault, root, root, deleteFile: _ => throw new IOException("busy"),
                holders: _ => ["Game (PID 9)"]);

            var result = service.QuarantineFile(file);

            Assert.False(result.Success);
            Assert.Contains("Game (PID 9)", result.Message);
            Assert.Empty(service.ListQuarantined());
            Assert.Empty(Directory.GetFiles(vault, "*.fshq"));
            Assert.True(File.Exists(file));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RemovedItems_AreListed_ButNeverPutBackByUndoAll()
    {
        var items = new MemoryItems();
        items.Add(new RemovedItem("1", RemovedKind.DefenderExclusion, "t", "d", DateTimeOffset.UtcNow, Path: "Paths", Data: @"C:\x"));
        var added = 0;
        var restorer = new RemovedItemRestorer(items, addExclusion: (_, _) => { added++; return (true, ""); });
        var center = new UndoCenterService([() => UndoCenterService.FromRemoved(items, restorer)]);

        Assert.Single(center.List());
        Assert.Equal(0, center.UndoAllSettings().Restored);
        Assert.Empty(center.ListForUninstall());
        Assert.Equal(0, added);
        Assert.True(UndoCenterService.Run(center.List()[0]).Success);
        Assert.Equal(1, added);
    }

    [Fact]
    public async Task Firewall_GivesSameNamedProgramsOwnRules_SkipsDuplicates_AndSaysWhenItIsOff()
    {
        var root = Temp();
        try
        {
            var first = Path.Combine(root, "a", "game.exe");
            var second = Path.Combine(root, "b", "game.exe");
            foreach (var path in new[] { first, second })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, [1]);
            }
            var rules = new List<FirewallComRule>();
            var on = true;
            var firewall = new FirewallAndNetworkGuardService(() => rules, () => on, (psi, _) =>
            {
                var name = psi.ArgumentList.Single(a => a.StartsWith("name=", StringComparison.Ordinal))[5..];
                var program = psi.ArgumentList.Single(a => a.StartsWith("program=", StringComparison.Ordinal))[8..];
                rules.Add(new FirewallComRule(name, 2, 0, program, true));
                return Task.FromResult((true, "", ""));
            });
            var token = TestContext.Current.CancellationToken;

            var one = await firewall.BlockExecutableInternetAsync(first, token);
            var two = await firewall.BlockExecutableInternetAsync(second, token);
            Assert.NotEqual(one.RuleName, two.RuleName);

            on = false;
            var again = await firewall.BlockExecutableInternetAsync(first, token);
            Assert.Equal(2, rules.Count);
            Assert.Equal(one.RuleName, again.RuleName);
            Assert.NotEqual(one.Message, again.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task HostName_ThatFailsAfterTheLimit_IsStillObserved()
    {
        var token = TestContext.Current.CancellationToken;
        var lookup = new TaskCompletionSource<System.Net.IPHostEntry>();
        var name = await FirewallAndNetworkGuardService.HostNameWithinAsync(lookup.Task, TimeSpan.FromMilliseconds(20), token);
        Assert.Null(name);

        lookup.SetException(new System.Net.Sockets.SocketException(11001));
        Assert.Null(await FirewallAndNetworkGuardService.HostNameWithinAsync(lookup.Task, TimeSpan.FromSeconds(1), token));
    }

    [Fact]
    public void DnsPreset_SetsIpv6Too_AndRestoreMakesItAutomaticAgain()
    {
        var root = Temp();
        try
        {
            var commands = new List<string>();
            NetworkAndDnsTool tool = null!;
            tool = new NetworkAndDnsTool(Path.Combine(root, "dns.json"), _ => "",
                (_, args, _) => { commands.Add(args); return (true, "", ""); },
                () => [tool.BuildAdapterInfo("{id}", "Ethernet", "NIC", "Ethernet", [])],
                _ => "");

            Assert.True(tool.ApplyDnsPreset("Ethernet", NetworkAndDnsTool.BuiltInProviders[0]).Success);
            Assert.Contains(commands, c => c.Contains("ipv6 set dnsservers") && c.Contains("2606:4700:4700::1111"));

            commands.Clear();
            Assert.True(tool.RestoreDnsFromBackup("Ethernet").Success);
            Assert.Contains(commands, c => c.Contains("ipv6 set dnsservers") && c.Contains("source=dhcp"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UsbScan_SaysWhatItDidNotLookAt()
    {
        var root = Temp();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "a", "b"));
            var skipped = new List<string>();
            PrivacyAndBrowserAuditService.ScanRemovableDrive(root, skipped);
            Assert.Single(skipped);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DefenderExit_IsDescribedAsWhatItMeans()
    {
        var threats = DefenderAndQuarantineService.ParseThreatNames("Threat                  : Virus:DOS/EICAR_Test_File\r\nResources : x\r\n");
        Assert.Equal(["Virus:DOS/EICAR_Test_File"], threats);
        Assert.Contains("EICAR", DefenderAndQuarantineService.DescribeExit(2, threats));
        Assert.NotEqual(DefenderAndQuarantineService.DescribeExit(0, []), DefenderAndQuarantineService.DescribeExit(2, []));
    }

    [Fact]
    public void Remnant_LeftAtItsPlaceByTheMove_IsNotCalledQuarantined_AndADamagedLogIsKept()
    {
        var root = Temp();
        try
        {
            var file = Path.Combine(root, "game", "version.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, [1]);
            var quarantine = Path.Combine(root, "quarantine");
            var log = Path.Combine(root, "rollback.json");
            File.WriteAllText(log, "not json");

            var copied = CheatRemnantCleaner.RemoveGameRemnant(file, RemnantRemovalMode.Quarantine, null, quarantine, log,
                (from, to) => File.Copy(from, to));
            Assert.False(copied.Success);
            Assert.Empty(Directory.GetFiles(quarantine));

            Assert.True(CheatRemnantCleaner.RemoveGameRemnant(file, RemnantRemovalMode.Quarantine, null, quarantine, log).Success);
            Assert.Equal("not json", File.ReadAllText(Assert.Single(Directory.GetFiles(root, "rollback.json.damaged-*"))));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ServiceRemoval_SaysWhenARestartIsNeeded_AndThatTheDriverFileStays()
    {
        var message = CheatRemnantCleaner.DescribeServiceRemoval("drv", @"C:\b.reg", stillListed: true, @"C:\x\drv.sys");
        Assert.Contains(@"C:\x\drv.sys", message);
        Assert.NotEqual(message, CheatRemnantCleaner.DescribeServiceRemoval("drv", @"C:\b.reg", stillListed: false, @"C:\x\drv.sys"));
    }
}
