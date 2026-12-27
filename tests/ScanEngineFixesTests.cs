using System.Text;
using Fosheptic.Scanner;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.UI;
using Fosheptic.Wire;

namespace Fosheptic.Tests;

/// <summary>These tests watch work that runs side by side, so other tests must not take the threads meanwhile.</summary>
[CollectionDefinition(nameof(RunsAlone), DisableParallelization = true)]
public sealed class RunsAlone;

[Collection(nameof(RunsAlone))]
public sealed class ScanEngineFixesTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("FoshepticEngine").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly FileTrust.TrustRoots Roots = new(
        @"c:\windows", @"c:\program files", @"c:\program files (x86)", @"c:\programdata", @"c:\users",
        drive => drive == 'd');

    private static ScanReport Report(Evidence[] evidence, params CollectorResult[] collectors) =>
        new(2, Scope.Version, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, evidence) { Collectors = collectors };

    private static Evidence File_(string path, string signature = "unsigned", string source = "user-files", string value = "executable") =>
        new(source, "collected", value) { Name = Path.GetFileName(path), FullPath = path, Signature = signature };

    private static StoredScanRecord Record(ScanReport report, string verdict = "no_indicators", string machine = "PC-1")
    {
        var analysis = EvidenceAnalysis.Create(report);
        return new("scan-1", DateTimeOffset.UtcNow, 10, machine, verdict, "", "", report.Evidence.Length, 0, 0, 0, report, analysis);
    }

    // 1. Verdict

    [Fact]
    public void Failed_core_collectors_give_an_incomplete_verdict_that_names_them()
    {
        var report = Report([],
            new("windows-processes", "limited", 0, "time_budget"),
            new("kernel-drivers", "unavailable", 0, "source_error"),
            new("windows-usn", "unavailable", 0, "source_error"));

        var triage = SmartTriage.Evaluate(report, allowlistRules: []);

        Assert.Equal("incomplete", triage.VerdictKey);
        Assert.Contains("Running Processes & Modules; Loaded Kernel Drivers.", triage.VerdictSummary);
        var turkish = ShellHelpers.LocalizeVerdictSummary(triage.VerdictSummary, 0, 0, turkish: true);
        Assert.Contains("Çalışan İşlemler ve Modüller; Yüklü Çekirdek Sürücüleri", turkish);
        Assert.Equal("Eksik Tarama", ShellHelpers.LocalizeVerdictTitle(triage.VerdictLabel, turkish: true));
        Assert.Equal("incomplete", SmartTriage.CanonicalVerdict(triage, EvidenceAnalysis.Create(report)));
    }

    [Fact]
    public void Record_caps_and_a_missing_Defender_answer_beside_healthy_antivirus_are_not_failures()
    {
        var report = Report(
            [new("windows-security", "collected", "good") { Name = "antivirus-provider-health" }],
            new("windows-processes", "limited", 50, "process_or_module_access"),
            new("user-files", "limited", 80, "record_limit"),
            new("defender-status", "unavailable", 0, "defender_query_failed"),
            new("windows-security", "collected", 1, null));

        Assert.Equal("clean", SmartTriage.Evaluate(report, allowlistRules: []).VerdictKey);
    }

    [Theory]
    [InlineData("poor", "review")]
    [InlineData("good", "clean")]
    public void Antivirus_off_is_reported_only_without_another_healthy_provider(string health, string verdict)
    {
        var report = Report(
        [
            new("defender-status", "collected", "disabled") { Name = "RealTimeProtectionEnabled" },
            new("windows-security", "collected", health) { Name = "antivirus-provider-health" }
        ]);

        var triage = SmartTriage.Evaluate(report, allowlistRules: []);

        Assert.Equal(verdict, triage.VerdictKey);
        Assert.Equal(verdict == "review", triage.VerdictSummary.Contains(VerdictText.ProtectionOff));
        Assert.Contains("Notices to read: 1.", triage.VerdictSummary);
    }

    // 2. USN

    [Fact]
    public void Updated_program_files_become_one_notice_unless_a_trust_problem_matches()
    {
        Evidence Usn(string name) => new("windows-usn", "collected", "file-modified") { Name = name, RelatedName = "overwritten" };
        var updates = Enumerable.Range(0, 40).Select(i => Usn($"update{i}.dll")).ToArray();

        var routine = EvidenceAnalysis.Create(Report([.. updates, Usn("evil.dll"),
            File_(@"C:\Program Files\App\evil.dll")], Scope.ExtendedCollectors.Select(id => new CollectorResult(id, "collected", 0, null)).ToArray()));
        var indicator = Assert.Single(routine.Indicators, i => i.Code == "usn-dll-modified");
        Assert.Equal("notice", indicator.Severity);
        Assert.Equal(41, indicator.EvidenceIndexes.Length);

        var risky = EvidenceAnalysis.Create(Report([.. updates, Usn("evil.dll"),
            File_(@"C:\Users\a\AppData\Local\Temp\evil.dll")], Scope.ExtendedCollectors.Select(id => new CollectorResult(id, "collected", 0, null)).ToArray()));
        Assert.Single(risky.Indicators, i => i.Code == "usn-dll-modified" && i.Severity == "review");
    }

    // 3 and 4. Collector engine

    private static CollectorStep Step(string id, Func<CancellationToken, QuickScan.Collection> run, int budgetMs = 20_000, int? softMs = null, string? after = null) =>
        new(id, ct => Task.FromResult(run(ct)), TimeSpan.FromMilliseconds(budgetMs),
            softMs is { } soft ? TimeSpan.FromMilliseconds(soft) : null, after);

    [Fact]
    public async Task A_timed_out_collector_keeps_its_partial_results_and_sees_cancellation()
    {
        using var sawCancel = new ManualResetEventSlim();
        var scan = new QuickScan();

        await scan.RunCollectors(
        [
            Step("hangs", ct =>
            {
                var records = QuickScan.NewRecords();
                records.Add(new("hangs", "collected", "one"));
                ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(20));
                if (ct.IsCancellationRequested) sawCancel.Set();
                return new("collected", records);
            }, budgetMs: 1000),
            Step("soft", _ =>
            {
                var records = QuickScan.NewRecords();
                records.Add(new("soft", "collected", "one"));
                while (!QuickScan.OutOfTime) Thread.Sleep(5);
                return new("collected", records);
            }, softMs: 50)
        ], _ => Task.CompletedTask, Ct);

        Assert.All(scan.CollectorResults, r =>
        {
            Assert.Equal("limited", r.Status);
            Assert.Equal("time_budget", r.Limitation);
            Assert.Equal(1, r.EvidenceCount);
        });
        Assert.True(sawCancel.Wait(TimeSpan.FromSeconds(10), Ct));
    }

    [Fact]
    public async Task Collectors_run_in_parallel_up_to_the_limit_and_report_in_plan_order()
    {
        var running = 0;
        var peak = 0;
        var firstDone = false;
        var dependentSawFirst = false;
        var gate = new object();
        using var together = new ManualResetEventSlim();
        var plan = new List<CollectorStep>();
        for (var i = 0; i < 8; i++)
        {
            var index = i;
            plan.Add(Step($"c{i}", _ =>
            {
                lock (gate)
                {
                    peak = Math.Max(peak, ++running);
                    if (running > 1) together.Set();
                }
                // The first one stays until another one runs beside it, however slow the machine is.
                if (index == 0) together.Wait(TimeSpan.FromSeconds(10));
                Thread.Sleep(40);
                lock (gate) running--;
                if (index == 0) firstDone = true;
                if (index == 1) dependentSawFirst = firstDone;
                return new("collected", [new($"c{index}", "collected", "x")]);
            }, after: i == 1 ? "c0" : null));
        }

        var progress = new List<int>();
        var scan = new QuickScan();
        await scan.RunCollectors(plan, n => { progress.Add(n); return Task.CompletedTask; }, Ct, maxParallel: 3);

        Assert.InRange(peak, 2, 3);
        Assert.True(dependentSawFirst);
        Assert.Equal(Enumerable.Range(1, 8), progress);
        Assert.Equal(plan.Select(s => s.Id), scan.CollectorResults.Select(r => r.Id));
        Assert.Equal(plan.Select(s => s.Id), scan.GatheredEvidence.Select(e => e.Source));
    }

    [Fact]
    public async Task A_failing_collector_is_recorded_and_the_others_still_run()
    {
        var scan = new QuickScan();
        await scan.RunCollectors(
            [Step("bad", _ => throw new UnauthorizedAccessException()), Step("good", _ => new("absent", []))],
            _ => Task.CompletedTask, Ct);

        Assert.Equal(new CollectorResult("bad", "unavailable", 0, "access_denied"), scan.CollectorResults[0]);
        Assert.Equal("absent", scan.CollectorResults[1].Status);
    }

    // 5. Old reports

    [Fact]
    public void Reports_with_18_collectors_keep_their_total()
    {
        var old = Report([], Scope.ForensicCollectors.Select(id => new CollectorResult(id, "collected", 0, null)).ToArray());

        var analysis = EvidenceAnalysis.Create(old);

        Assert.Equal((18, 18), (analysis.AssessedSources, analysis.TotalSources));
    }

    // 6. Trusted folders

    [Theory]
    [InlineData(@"C:\Windows\System32\a.exe", true)]
    [InlineData(@"\??\C:\Windows\System32\a.exe", true)]
    [InlineData(@"\SystemRoot\System32\drivers\a.sys", true)]
    [InlineData(@"\Device\HarddiskVolume3\Windows\System32\a.exe", true)]
    [InlineData(@"D:\Windows\System32\a.exe", true)]
    [InlineData(@"C:\Windows\explorer.exe", true)]
    [InlineData(@"E:\Windows\System32\a.exe", false)]
    [InlineData(@"C:\Users\x\Downloads\windows\system32\evil.exe", false)]
    [InlineData(@"\Device\HarddiskVolume3\Users\x\Windows\System32\evil.exe", false)]
    [InlineData(@"C:\Windows\System32\..\..\Users\x\evil.exe", false)]
    [InlineData(@"\\server\share\Windows\System32\evil.exe", false)]
    [InlineData(@"C:\Users\x\windows\explorer.exe", false)]
    public void Windows_folders_are_anchored_to_the_real_roots(string path, bool expected) =>
        Assert.Equal(expected, FileTrust.IsWindowsSystemDirectoryPath(path, Roots));

    [Theory]
    [InlineData(@"C:\Program Files\App\a.exe", true)]
    [InlineData(@"C:\Users\x\AppData\Local\Programs\App\a.exe", true)]
    [InlineData(@"E:\SteamLibrary\steamapps\common\g\a.exe", true)]
    [InlineData(@"C:\Users\x\scoop\apps\a\a.exe", true)]
    [InlineData(@"C:\Users\x\Downloads\Program Files\a.exe", false)]
    [InlineData(@"C:\Users\x\Downloads\nodejs\a.exe", false)]
    [InlineData(@"C:\Users\x\AppData\Local\Temp\dotnet\a.exe", false)]
    [InlineData(@"C:\ProgramData\Temp\a.exe", false)]
    [InlineData(@"C:\Users\x\programdata\a.exe", false)]
    public void Software_folders_are_anchored_and_vendor_folders_do_not_count_in_temp_or_downloads(string path, bool expected) =>
        Assert.Equal(expected, FileTrust.IsStandardSoftwareDirectoryPath(path, Roots));

    // 7 and 8. Publishers, names, DNS

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", true)]
    [InlineData("Hewlett-Packard Company", true)]
    [InlineData("Pegasus Software", false)]
    [InlineData("Intelligent Tools Ltd", false)]
    [InlineData("Adellion", false)]
    public void Trusted_publishers_match_whole_words(string signer, bool expected) =>
        Assert.Equal(expected, FileTrust.IsTrustedThirdPartySigner(signer));

    [Theory]
    [InlineData(@"C:\Users\Mach\OneDrive\report.exe", null, false)]
    [InlineData(@"C:\Users\Macho\Desktop\report.exe", null, false)]
    [InlineData(@"C:\Apps\subwoofer-control.exe", null, false)]
    [InlineData(@"C:\Apps\Machovka\a.exe", null, false)]
    [InlineData(@"C:\Apps\xenos64.exe", null, true)]
    [InlineData(@"C:\Apps\Cheat Engine\a.exe", null, true)]
    [InlineData(@"C:\Apps\dll_injector.exe", null, true)]
    [InlineData(@"C:\Apps\injector.exe", "trusted-offline", false)]
    [InlineData(@"C:\Apps\krnlinjector.exe", null, true)]
    [InlineData(@"C:\Apps\krnlinjector.exe", "trusted-offline", false)]
    [InlineData(@"C:\Apps\kdmapper.exe", "trusted-offline", true)]
    public void Threat_names_match_whole_words_outside_the_profile(string path, string? signature, bool expected) =>
        Assert.Equal(expected, FileHeuristics.IsKnownThreatName(path, signature));

    [Theory]
    [InlineData("auth.gg", true)]
    [InlineData("api.keyauth.win", true)]
    [InlineData("tzproject.cc", true)]
    [InlineData("oauth.ggpht.com", false)]
    [InlineData("auth.gg.example.com", false)]
    public void Watched_domains_match_by_suffix(string domain, bool expected) =>
        Assert.Equal(expected, QuickScan.IsWatchedDomain(domain));

    // 9. Backup copies

    [Theory]
    [InlineData("app.exe", "unsigned", "app_bak.exe", false)]
    [InlineData("foo.dll", "trusted-offline", "foo.orig.dll", false)]
    [InlineData("foo.dll", "unsigned", "foo.orig.dll", true)]
    public void A_backup_copy_alone_is_not_hijacking(string file, string trust, string sibling, bool flagged)
    {
        var finding = BinaryTamperAnalyzer.InspectPeBytesForTamper(new byte[64], file, trust, null,
            hasSiblingProxy: true, siblingProxyName: sibling);

        Assert.Equal(flagged, finding is not null);
    }

    // 10 and 11

    [Fact]
    public void Deep_targets_are_one_per_program_and_risky_ones_first()
    {
        string[] paths = [@"C:\Program Files\A\a.exe", @"C:\Program Files\A\a.exe",
            @"C:\Users\x\AppData\Local\Temp\b.exe", @"C:\PROGRAM FILES\A\A.EXE"];

        var ranked = QuickScan.RankDeepTargets(paths, p => p);

        Assert.Equal([paths[2], paths[0]], ranked);
    }

    [Fact]
    public void Ordinary_folders_are_not_links_and_known_folders_resolve()
    {
        Assert.False(UserFolders.IsLink(_temp));
        Assert.True(Path.IsPathFullyQualified(UserFolders.Downloads));
        Assert.True(Path.IsPathFullyQualified(UserFolders.Desktop));
    }

    // 12. Redaction

    [Fact]
    public void Redacted_exports_hide_Turkish_names_and_names_with_spaces()
    {
        var report = Report(
        [
            File_(@"C:\Users\Gökhan Yılmaz\Downloads\a.exe", "digest-mismatch"),
            File_(@"C:\Users\Ayşe Nur\Desktop\b.exe", "digest-mismatch"),
            new("user-files", "collected", "executable") { Name = "note", RelatedName = "owner Gökhan Yılmaz on ÇAĞRI-PC" }
        ]);
        var record = Record(report, machine: "ÇAĞRI-PC");

        foreach (var text in new[]
        {
            ReportExporter.ToRedactedJson(record, "Gökhan Yılmaz", "ÇAĞRI-PC"),
            ReportExporter.ToHtml(record, "en", redact: true, "Gökhan Yılmaz", "ÇAĞRI-PC"),
            ReportExporter.ToMarkdown(record, "tr", redact: true, "Gökhan Yılmaz", "ÇAĞRI-PC")
        })
        {
            // Undo HTML entities and JSON \u escapes, so an encoded name cannot hide from the check.
            var decoded = System.Text.RegularExpressions.Regex.Replace(System.Net.WebUtility.HtmlDecode(text),
                @"\\u([0-9A-Fa-f]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
            foreach (var secret in new[] { "Gökhan", "Yılmaz", "Ayşe", "Nur", "ÇAĞRI" })
                Assert.DoesNotContain(secret, decoded.Replace("Windows", ""), StringComparison.Ordinal);
            Assert.Contains("REDACTED", decoded);
        }
    }

    // 13. Command line

    private async Task<(int Code, string Out, string Error)> Cli(StoredScanRecord record, string? baselinePath = null, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await Entry.RunCliAsync(args, output, error,
            scanExecutor: (_, _) => Task.FromResult(record),
            store: new LocalScanStore(Path.Combine(_temp, "scans")),
            baselineManager: new BaselineManager(baselinePath ?? Path.Combine(_temp, "baseline.json")),
            token: Ct);
        return (code, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task Exit_codes_follow_the_current_verdict_and_new_options_write_files()
    {
        var clean = Record(Report([]), verdict: "review_required");
        var html = Path.Combine(_temp, "r.html");
        var markdown = Path.Combine(_temp, "r.md");

        var result = await Cli(clean, null, "--scan", "--save-baseline", "--export-html", html, "--export-md", markdown);
        Assert.Equal(0, result.Code);
        Assert.True(File.Exists(html) && File.Exists(markdown) && File.Exists(Path.Combine(_temp, "baseline.json")));

        var incomplete = Record(Report([], new CollectorResult("windows-processes", "unavailable", 0, "source_error")));
        Assert.Equal(4, (await Cli(incomplete, null, "--scan")).Code);
    }

    [Fact]
    public async Task A_damaged_baseline_is_an_error()
    {
        var path = Path.Combine(_temp, "damaged.json");
        File.WriteAllText(path, "{ not json");

        var result = await Cli(Record(Report([])), path, "--scan", "--diff-baseline");

        Assert.Equal(3, result.Code);
        Assert.Contains(path, result.Error);
    }

    // 14. Baseline diff

    [Fact]
    public void Diff_ignores_volatile_values_failed_collectors_and_allowed_files()
    {
        Evidence Connection(string endpoint) => new("windows-processes", "collected", "network-connection") { Name = $"app ({endpoint})" };
        Evidence Memory(string address) => new("windows-processes", "collected", "unbacked-exec-memory") { Name = "app", FullPath = $"Unbacked RWX @ {address} (64 KB)" };
        var allowed = File_(@"C:\Tools\allowed.exe", source: "user-files");
        var before = Report([Connection("1.1.1.1:443"), Memory("0x1000"), File_(@"C:\Temp\gone.exe", source: "windows-autoruns")],
            new CollectorResult("windows-autoruns", "collected", 1, null));
        var after = Report([Connection("8.8.8.8:80"), Connection("9.9.9.9:80"), Memory("0x2000"), allowed, File_(@"C:\Tools\new.exe")],
            new CollectorResult("windows-autoruns", "unavailable", 0, "source_error"));

        var diff = BaselineManager.CompareWithBaseline(before, after,
            [new AllowlistRule("1", AllowlistRuleKind.PathPrefix, allowed.FullPath!, null, DateTimeOffset.UtcNow)]);

        Assert.Equal("new.exe", Assert.Single(diff.AddedItems).Name);
        Assert.Empty(diff.RemovedItems);
        Assert.Empty(diff.ChangedItems);
        Assert.Equal("new", Assert.Single(diff.Rows).Change);
        Assert.Equal(["windows-autoruns"], diff.SkippedCollectors);
    }

    // 15. Allowlist file

    [Fact]
    public void A_damaged_allowlist_is_kept_as_a_copy()
    {
        var path = Path.Combine(_temp, "allow.json");
        File.WriteAllText(path, "[ broken", Encoding.UTF8);
        var store = new LocalAllowlistStore(path);

        Assert.Empty(store.LoadRules());
        Assert.Empty(store.LoadRules());
        store.AddRule(AllowlistRuleKind.PathPrefix, @"C:\Tools\a.exe");

        var copy = Assert.Single(Directory.GetFiles(_temp, "allow.json.corrupt-*"));
        Assert.Contains("[ broken", File.ReadAllText(copy));
        Assert.Single(store.LoadRules());
    }

    [Fact]
    public void An_unreadable_allowlist_is_never_overwritten()
    {
        var path = Path.Combine(_temp, "locked.json");
        var store = new LocalAllowlistStore(path);
        store.AddRule(AllowlistRuleKind.PathPrefix, @"C:\Tools\a.exe");
        var original = File.ReadAllText(path);

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => store.AddRule(AllowlistRuleKind.PathPrefix, @"C:\Tools\b.exe"));
            Assert.Throws<IOException>(() => store.SaveRules([]));
            Assert.False(store.RemoveRule("x"));
        }

        Assert.Equal(original, File.ReadAllText(path));
    }
}
