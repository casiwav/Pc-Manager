using Fosheptic.Scanner.SystemTools;
using Xunit;

namespace Fosheptic.Tests;

public sealed class PrivacyFixTests
{
    private sealed class FakeServices : IServiceControl
    {
        internal int Start_ = 2;
        internal bool Running = true;
        internal bool RefuseStop { get; init; }

        public int? StartType(string name) => Start_;
        public bool? IsRunning(string name) => Running;
        public (bool Ok, string Error) SetStart(string name, int start, bool? delayed = null) { Start_ = start; return (true, ""); }
        public (bool Ok, string Error) Stop(string name)
        {
            if (RefuseStop) return (false, "refused");
            Running = false;
            return (true, "");
        }
        public (bool Ok, string Error) Start(string name) { Running = true; return (true, ""); }
    }

    private sealed class FakeRegistry : IPrivacyRegistryStore, IPrivacyShieldRegistryStore
    {
        internal readonly Dictionary<string, int> Values = [];
        public (bool Exists, int? Value) ReadDword(bool localMachine, string subKey, string valueName) =>
            Values.TryGetValue(valueName, out var v) ? (true, v) : (false, null);
        public bool TryWriteDword(bool localMachine, string subKey, string valueName, int value, out string? error)
        {
            error = null;
            Values[valueName] = value;
            return true;
        }
        public bool TryDeleteValue(bool localMachine, string subKey, string valueName, out string? error)
        {
            error = null;
            Values.Remove(valueName);
            return true;
        }
    }

    private static string Temp() => Directory.CreateTempSubdirectory("fosh-privacy-").FullName;

    [Fact]
    public void DiagTrack_IsStopped_NotOnlyMarked_AndASurvivorIsReported()
    {
        var root = Temp();
        try
        {
            var registry = new FakeRegistry();
            var perf = new PerformanceOptimizer(Path.Combine(root, "perf.json"), registry, (_, _) => (true, "", ""));
            var services = new FakeServices();
            var manager = new PrivacyAndHostsManager(perf, registry, Path.Combine(root, "hosts"), root, services);

            Assert.True(manager.DisableDiagTrackService().Success);
            Assert.False(services.Running);
            Assert.Equal(4, services.Start_);

            var stubborn = new FakeServices { RefuseStop = true };
            Assert.False(new PrivacyAndHostsManager(perf, registry, Path.Combine(root, "hosts"), root, stubborn).DisableDiagTrackService().Success);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Telemetry_IsNotCalledOff_WhereTheEditionCannotTurnItOff()
    {
        Assert.False(WindowsEdition.CanTurnTelemetryOff("Professional"));
        Assert.False(WindowsEdition.CanTurnTelemetryOff("Core"));
        Assert.True(WindowsEdition.CanTurnTelemetryOff("EnterpriseS"));
        Assert.True(WindowsEdition.CanTurnTelemetryOff("Education"));

        var root = Temp();
        try
        {
            var registry = new FakeRegistry();
            var perf = new PerformanceOptimizer(Path.Combine(root, "perf.json"), registry, (_, _) => (true, "", ""));
            var message = new PrivacyAndHostsManager(perf, registry, Path.Combine(root, "hosts"), root, telemetryCanBeOff: () => false)
                .DisableWindowsTelemetry().Message;
            Assert.Contains(WindowsEdition.RequiredDataNote, message);

            var shield = new PrivacyAndBrowserAuditService(new FakeRegistry(), Path.Combine(root, "shield.json"), () => false);
            Assert.Contains(WindowsEdition.RequiredDataNote,
                shield.ApplyPrivacyToggles(new PrivacyToggleState(true, false, false, false, false)).Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PrivacyShield_WritesOnlyTheBoxesThatChanged_AndUntickingRemovesThePolicy()
    {
        var root = Temp();
        try
        {
            var registry = new FakeRegistry();
            var shield = new PrivacyAndBrowserAuditService(registry, Path.Combine(root, "shield.json"), () => true);

            shield.ApplyPrivacyToggles(new PrivacyToggleState(false, false, false, false, true));
            Assert.Equal(["DisableSearchBoxSuggestions"], registry.Values.Keys);

            shield.ApplyPrivacyToggles(new PrivacyToggleState(true, false, false, false, true));
            Assert.Equal(2, registry.Values.Count);

            shield.ApplyPrivacyToggles(new PrivacyToggleState(false, false, false, false, false));
            Assert.Empty(registry.Values);
            Assert.Equal(2, shield.ReadBackup()!.Entries.Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Extensions_AreListedOncePerProfile_AndRemovedOnlyWithTheBrowserClosed()
    {
        var root = Temp();
        try
        {
            var idFolder = Path.Combine(root, "User Data", "Profile 1", "Extensions", "abcdefgh");
            foreach (var version in new[] { "1.0_0", "10.0_0", "2.0_0" })
            {
                Directory.CreateDirectory(Path.Combine(idFolder, version));
                File.WriteAllText(Path.Combine(idFolder, version, "manifest.json"), $$"""{"name":"Thing","version":"{{version}}"}""");
            }

            var found = Assert.Single(new PrivacyAndBrowserAuditService(new FakeRegistry(), Path.Combine(root, "s.json"))
                .ScanBrowserExtensions([("Chrome", Path.Combine(root, "User Data"))]));
            Assert.Equal("10.0_0", found.Version);
            Assert.Equal("Profile 1", found.Profile);
            Assert.Equal(idFolder, found.FolderPath);

            var recycled = new List<string>();
            FindingCleanResult Recycle(string path) { recycled.Add(path); return new(true, "", path); }

            var running = PrivacyAndBrowserAuditService.RemoveExtension(found, name => name == "chrome", Recycle);
            Assert.False(running.Success);
            Assert.Empty(recycled);

            var done = PrivacyAndBrowserAuditService.RemoveExtension(found, _ => false, Recycle);
            Assert.True(done.Success);
            Assert.Equal([idFolder], recycled);
            Assert.Contains("chrome://extensions", done.Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
