using Fosheptic.Scanner;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Wire;

namespace Fosheptic.Tests;

public sealed class FindingTextTests
{
    private static ScanReport Report(params Evidence[] evidence)
    {
        var now = DateTimeOffset.UtcNow;
        return new(2, Scope.Version, now, now, evidence)
        {
            Findings = [],
            Collectors = [.. Scope.ExtendedCollectors.Select(id => new CollectorResult(id, "collected", evidence.Count(e => e.Source == id), null))]
        };
    }

    [Fact]
    public void Every_signature_utility_and_guide_text_has_a_turkish_version()
    {
        var texts = ForensicIntelDb.AllSignatures.SelectMany(s => new[] { s.Description, s.DetectionMethod, s.VerifySteps })
            .Concat(ForensicIntelDb.CategoryLabels.Values)
            .Concat(ForensicIntelDb.DualUseCatalog.SelectMany(t => new[] { t.Subcategory, t.WhySuspicious, t.LegitUse, t.RecommendedAction }))
            .Concat(ForensicIntelDb.ManualGuideSteps.SelectMany(s => new[] { s.Title, s.Description }))
            .Distinct();

        var missing = texts.Where(t => FindingText.ToTurkish(t) is null).ToArray();
        Assert.True(missing.Length == 0, string.Join(Environment.NewLine, missing));
    }

    [Theory]
    [InlineData("windows-bam-dam", "limited", "record_limit")]
    [InlineData("kernel-drivers", "collected", null)]
    [InlineData("powershell-metadata", "unavailable", "access_denied")]
    [InlineData("usb-file-activity", "absent", null)]
    [InlineData("windows-processes", "limited", "deep_check_limit")]
    public void Collector_notes_are_translated_sentence_by_sentence(string id, string status, string? limit)
    {
        var report = Report() with { Collectors = [new CollectorResult(id, status, 0, limit)] };
        var note = Assert.Single(EvidenceAnalysis.Create(report).Coverage).Explanation;
        var turkish = FindingText.ToTurkish(note);
        Assert.NotNull(turkish);
        Assert.DoesNotMatch(@"\b(the|and|from|Data|Checks|Reads|Inspects|Record|Access)\b", turkish);
    }

    [Fact]
    public void Paths_and_names_survive_the_translation()
    {
        Assert.Equal(@"a.dll modülü, programın kendi klasörü ve Windows klasörleri dışından yüklenmiş (C:\Temp\x (1)\a.dll).",
            FindingText.ToTurkish(@"Module a.dll is loaded outside the process root and Windows System folders (C:\Temp\x (1)\a.dll)."));
        Assert.Equal("Tool {0} (Acme) — Doğrulanmamış kullanıcı dosyası; tehlikeli olması gerekmez, yalnızca tanımıyorsanız silin.",
            FindingText.ToTurkish("Tool {0} (Acme) — Unverified user file — not necessarily dangerous; only delete if you don't recognize it."));
        Assert.Equal("kdmap.sys — Açığı bilinen bir sürücüyle eşleşti.", FindingText.ToTurkish("kdmap.sys — Matched known BYOVD driver trace."));
        Assert.Null(FindingText.ToTurkish("Some text nobody wrote."));
        Assert.Equal("Some text nobody wrote.", FindingText.Localize("Some text nobody wrote.", turkish: true));
        Assert.Equal("Data collected.", FindingText.Localize("Data collected.", turkish: false));
    }

    [Fact]
    public void Many_deleted_programs_make_one_notice()
    {
        var report = Report([.. Enumerable.Range(1, 25).Select(i => new Evidence("download-history", "collected", "recycle-bin-deleted")
            {
                Name = $"setup{i}.exe", Provenance = "windows-recycle-bin"
            })]);
        var notice = Assert.Single(EvidenceAnalysis.Create(report).Indicators, i => i.Code == "recycle-bin-executable");
        Assert.Equal("notice", notice.Severity);
        Assert.Equal(25, notice.EvidenceIndexes.Length);
        Assert.StartsWith("Geri Dönüşüm Kutusu'nda 25 silinmiş program veya betik var, örneğin setup1.exe.", FindingText.ToTurkish(notice.Description));
    }

    [Theory]
    [InlineData(".bun-9f3a1c22-04bd77e1.node", "unsigned", "notice")]
    [InlineData(".bun-9f3a1c22-04bd77e1.node", "digest-mismatch", "review")]
    [InlineData("payload.node", "unsigned", "review")]
    [InlineData(".bun-loader.node", "unsigned", "review")]
    public void Bun_runtime_modules_in_temp_are_only_a_notice(string name, string signature, string severity)
    {
        var report = Report(
            new Evidence("windows-processes", "collected", "foreign-module")
            {
                Name = name, Signature = signature, Provenance = "windows-foreign-module-scan",
                FullPath = $@"C:\Users\test\AppData\Local\Temp\{name}"
            });
        var indicator = Assert.Single(EvidenceAnalysis.Create(report).Indicators, i => i.Code == "foreign-injected-module");
        Assert.Equal(severity, indicator.Severity);
        Assert.NotNull(FindingText.ToTurkish(indicator.Title));
        Assert.NotNull(FindingText.ToTurkish(indicator.Description));
    }
}
