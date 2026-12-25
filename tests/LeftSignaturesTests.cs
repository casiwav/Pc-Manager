using Fosheptic.Scanner;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Wire;

namespace Fosheptic.Tests;

public sealed class LeftSignaturesTests
{
    private static Evidence Item(string source, string? path, string value = "file") =>
        new(source, "collected", value) { Name = Path.GetFileName(path), FullPath = path };

    [Fact]
    public async Task Programs_that_are_still_there_get_their_signature_and_nothing_else_changes()
    {
        var folder = Directory.CreateTempSubdirectory("fosheptic-sign-").FullName;
        try
        {
            string Touch(string name) { var p = Path.Combine(folder, name); File.WriteAllText(p, "x"); return p; }
            var signed = Touch("signed.exe");
            var plain = Touch("plain.exe");
            var archive = Touch("archive.zip");
            List<Evidence> evidence =
            [
                Item("shimcache-history", signed),
                Item("amcache-history", signed.ToUpperInvariant()) with { RelatedName = "Claimed Publisher" },
                Item("userassist-history", plain) with { RelatedName = "Claimed Publisher" },
                Item("download-history", archive),
                Item("shimcache-history", Path.Combine(folder, "gone.exe")),
                Item("application-events", signed) with { RelatedName = "module.dll" },
                Item("download-history", signed, "binary-heuristic-match") with { RelatedName = "rule" },
                Item("user-files", signed) with { Signature = "digest-mismatch" }
            ];
            var asked = 0;

            await QuickScan.CheckLeftSignatures(evidence, path =>
            {
                Interlocked.Increment(ref asked);
                return Path.GetFileName(path).StartsWith("signed", StringComparison.OrdinalIgnoreCase) ? ("trusted-offline", "Real Signer") : ("unsigned", null);
            }, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.Equal(2, asked); // one question per file, not per record
            Assert.Equal(["trusted-offline", "trusted-offline", "unsigned", null, null, null, null, "digest-mismatch"], evidence.Select(e => e.Signature));
            Assert.Equal("Real Signer", evidence[1].RelatedName);
            Assert.Equal("Claimed Publisher", evidence[2].RelatedName);
            Assert.Equal("module.dll", evidence[5].RelatedName);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Stops_when_the_time_is_used_up()
    {
        List<Evidence> evidence = [Item("shimcache-history", Environment.ProcessPath)];
        await QuickScan.CheckLeftSignatures(evidence, _ => throw new InvalidOperationException("must not be asked"), TimeSpan.Zero, TestContext.Current.CancellationToken);
        Assert.Null(evidence[0].Signature);
    }

    [Fact]
    public async Task One_slow_file_does_not_hold_up_the_scan()
    {
        using var release = new ManualResetEventSlim();
        List<Evidence> evidence = [Item("shimcache-history", Environment.ProcessPath)];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await QuickScan.CheckLeftSignatures(evidence, _ => { release.Wait(TimeSpan.FromSeconds(30)); return ("unsigned", null); },
                TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
            Assert.Null(evidence[0].Signature);
        }
        finally { release.Set(); }
    }

    [Fact]
    public void A_record_without_a_signature_is_not_called_unsigned()
    {
        var now = DateTimeOffset.UtcNow;
        var report = new ScanReport(2, Scope.Version, now, now,
        [
            Item("shimcache-history", @"C:\Games\gone.exe"),
            Item("shimcache-history", @"C:\Games\plain.exe") with { Signature = "unsigned" }
        ]) { Collectors = [] };

        var triage = SmartTriage.Evaluate(report, EvidenceAnalysis.Create(report), []);

        Assert.Equal(FileClassification.NotChecked, triage.AllRows[0].Classification);
        Assert.Equal(FileClassification.UnsignedSoftware, triage.AllRows[1].Classification);
        Assert.Equal(1, triage.NotCheckedCount);
        Assert.Equal(1, triage.UnsignedSoftwareCount);
    }
}
