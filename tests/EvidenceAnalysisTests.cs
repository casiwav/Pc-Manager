using Fosheptic.Scanner;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Wire;

namespace Fosheptic.Tests;

public sealed class EvidenceAnalysisTests
{
    private static ScanReport Report(params Evidence[] evidence) => new(2, Scope.Version, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, evidence)
    {
        Collectors = Scope.ExtendedCollectors.Select(id => new CollectorResult(id, "absent", 0, null)).ToArray(),
        Findings = []
    };

    [Fact]
    public void Unsigned_files_in_the_temporary_folder_are_one_note_and_keep_their_own_findings()
    {
        Evidence Temp(string name, string value = "executable") =>
            new("user-files", "collected", value) { Name = name, Signature = "unsigned", LocationClass = "temporary", FullPath = $@"C:\Users\demo\AppData\Local\Temp\{name}" };

        var analysis = EvidenceAnalysis.Create(Report(Temp("one.exe"), Temp("two.dll"), Temp("packed.exe", "packed-unsigned-binary")));

        var note = Assert.Single(analysis.Indicators, i => i.Code == "unsigned-binary-review");
        Assert.Equal([0, 1, 2], note.EvidenceIndexes);
        Assert.StartsWith("3 programs", note.Description);
        Assert.Contains("3 imzasız", FindingText.ToTurkish(note.Description));
        Assert.Contains(analysis.Indicators, i => i.Code != "unsigned-binary-review" && i.EvidenceIndexes.Contains(2));
    }

    [Theory]
    [InlineData("download-history", "executable-download", "temp-executable-artifact")]
    [InlineData("windows-usn", "file-deleted", "usn-binary-deleted")]
    [InlineData("windows-processes", "dps-memory-trace", "dps-memory-trace")]
    public void Everyday_traces_are_one_note_per_kind(string source, string value, string code)
    {
        var files = Enumerable.Range(1, 40).Select(n => new Evidence(source, "collected", value) { Name = $"file{n}.exe", Provenance = "windows-temp-folder" });

        var note = Assert.Single(EvidenceAnalysis.Create(Report([.. files])).Indicators, i => i.Code == code);

        Assert.Equal(Enumerable.Range(0, 40), note.EvidenceIndexes);
        Assert.Contains("40", note.Description);
        Assert.Contains("file1.exe", note.Description);
        Assert.NotEqual(note.Description, FindingText.ToTurkish(note.Description));
        Assert.NotEqual(note.Title, FindingText.ToTurkish(note.Title));
    }

    [Fact]
    public void ReviewIndicatorsAreLinkedToEvidenceAndRespectSeverity()
    {
        var report = Report(
            new Evidence("user-files", "collected", "executable") { Name = "plugin.asi", Signature = "unsigned", FullPath = @"C:\Users\demo\Downloads\plugin.asi" },
            new("defender-status", "collected", "disabled") { Name = "RealTimeProtectionEnabled" },
            new("user-files", "collected", "executable") { Name = "library.dll", Signature = "untrusted-offline", FullPath = @"C:\Users\demo\Downloads\library.dll" });

        var analysis = EvidenceAnalysis.Create(report);
        Assert.Equal("review_required", analysis.Overall);
        Assert.Contains(analysis.Indicators, i => i.Code == "unsigned-binary-review" && i.Severity == "notice" && i.EvidenceIndexes.SequenceEqual(new[] { 0 }));
        Assert.Contains(analysis.Indicators, i => i.Code == "protection-disabled" && i.Severity == "notice");
        Assert.Contains(analysis.Indicators, i => i.Code == "file-trust-review" && i.Severity == "review" && i.EvidenceIndexes.SequenceEqual(new[] { 2 }));
        Assert.DoesNotContain(analysis.Indicators, i => i.Severity == "critical");
    }

    [Fact]
    public void LegitimateSignedFileAndAbsentSourcesDoNotCreateReviewFinding()
    {
        var analysis = EvidenceAnalysis.Create(Report(new Evidence("user-files", "collected", "executable")
        {
            Name = "helper.dll",
            Signature = "trusted-offline",
            FullPath = @"C:\Program Files\SampleVendor\helper.dll"
        }));
        Assert.Empty(analysis.Indicators);
        Assert.Equal("coverage_limited", analysis.Overall);
        Assert.Equal(0, analysis.AssessedSources);
    }

    [Fact]
    public void RunningInstallRootResolvesLocalUserAppsAndExcludesWindowsAndUncPaths()
    {
        var appDir = Path.Combine(Path.GetTempPath(), "custom-app");
        var exe = Path.Combine(appDir, "SampleApp.exe");
        Assert.Equal(appDir, FileSelection.RunningInstallRoot(exe));
        Assert.Null(FileSelection.RunningInstallRoot(@"C:\Windows\System32\notepad.exe"));
        Assert.Null(FileSelection.RunningInstallRoot(@"\\server\share\SampleApp\SampleApp.exe"));
    }
}
