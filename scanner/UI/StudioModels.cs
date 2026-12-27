using System.ComponentModel;
using System.Globalization;
using System.Windows.Media;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;
using Fosheptic.Wire;

namespace Fosheptic.Scanner.UI;

internal sealed record CollectorHealthVm(
    string Id,
    string Title,
    string StatusLabel,
    int Count,
    string Explanation,
    Brush StatusBg,
    Brush StatusBorder,
    Brush StatusFg)
{
    public string CountName => UiText.Pick("Kayıt:", "Records:");
}

internal sealed record FindingRowVm(
    string Kind,
    FileClassification Classification,
    string SourceId,
    string SeverityLabel,
    Brush SeverityBg,
    Brush SeverityBorder,
    Brush SeverityFg,
    string ClassificationLabel,
    Brush ClassBg,
    Brush ClassBorder,
    Brush ClassFg,
    string ClassificationReason,
    string Title,
    string WhyDangerous,
    string ActionHint,
    string DetailNote,
    string DetectionMethod,
    string VerifySteps,
    string Path,
    string Publisher,
    string SignatureStatus,
    string Sha256,
    string Provenance,
    string ObservedAtText,
    string SourceLabel,
    string Extension,
    string? VerifyExplorerCmd,
    string? VerifyPsCmd,
    string? VerifyUsnCmd,
    int OccurrenceCount = 1)
{
    public bool HasPath => !string.IsNullOrWhiteSpace(Path);
    public bool HasMultiple => OccurrenceCount > 1;
    public string OccurrenceBadge => OccurrenceCount > 1 ? $"×{OccurrenceCount}" : string.Empty;

    /// <summary>The untranslated title. Trace cleaning and the allowlist use it as a key.</summary>
    public string RawTitle { get; init; } = string.Empty;

    /// <summary>What the table shows in the app's language, so a search finds what the user reads.</summary>
    public static string ShownText(TriageFindingItem f) =>
        $"{ShellHelpers.GetClassificationVisual(f.Classification.ToString()).Label} {FindingText.Localize(f.Title)} {FindingText.Localize(f.WhyDangerous)} {ShellHelpers.GetSeverityVisual(f.Severity).Label}";

    public static FindingRowVm From(TriageFindingItem f)
    {
        var sev = ShellHelpers.GetSeverityVisual(f.Severity);
        var cls = ShellHelpers.GetClassificationVisual(f.Classification.ToString());
        var path = !string.IsNullOrWhiteSpace(f.FullPath) ? f.FullPath : (f.Path ?? string.Empty);
        var cmds = ForensicIntelDb.BuildVerificationCommands(path, f.Title);
        return new FindingRowVm(
            f.Kind,
            f.Classification,
            f.SourceId,
            sev.Label, sev.Bg, sev.Border, sev.Fg,
            UiText.IsTurkish || string.IsNullOrWhiteSpace(f.ClassificationLabel) ? cls.Label : f.ClassificationLabel,
            cls.Bg, cls.Border, cls.Fg,
            FindingText.Localize(f.ClassificationReason),
            FindingText.Localize(f.Title),
            FindingText.Localize(f.WhyDangerous),
            FindingText.Localize(f.ActionHint),
            FindingText.Localize(f.DetailNote),
            FindingText.Localize(f.DetectionMethod),
            FindingText.Localize(f.VerifySteps),
            path,
            ShellHelpers.DisplayPublisher(f.Publisher),
            SmartTriage.SignatureLabel(f.SignatureStatus),
            string.IsNullOrWhiteSpace(f.Sha256) ? "—" : f.Sha256,
            string.IsNullOrWhiteSpace(f.Provenance) ? "—" : ShellHelpers.LocalizeProvenance(f.Provenance),
            f.ObservedAt.HasValue ? ShellHelpers.FormatTimestamp(f.ObservedAt.Value) : "—",
            ShellHelpers.LocalizeSource(string.IsNullOrWhiteSpace(f.SourceTitle) ? f.SourceLabel : f.SourceTitle),
            string.IsNullOrWhiteSpace(f.Extension) ? "—" : f.Extension,
            cmds.ExplorerCommand,
            cmds.PowerShellCommand,
            cmds.UsnQueryCommand)
        {
            RawTitle = f.Title
        };
    }

    /// <summary>Something a rule noticed. It has a file of its own only when it is about exactly one record.</summary>
    public static FindingRowVm FromIndicator(OpenIndicator open, IReadOnlyList<EvidenceRow> rows)
    {
        var ind = open.Indicator;
        var sev = ShellHelpers.GetSeverityVisual(open.NeedsReview ? "review" : "notice");
        var record = ind.EvidenceIndexes is [var index] && index >= 0 && index < rows.Count ? rows[index] : null;
        // Rows without a file show their name as the path, "RealTimeProtectionEnabled" for example. That is no path.
        var path = record?.Item.FullPath ?? string.Empty;
        var classification = record?.Classification ?? FileClassification.NotChecked;
        var cls = path.Length == 0
            ? ShellHelpers.GetSeverityVisual("notice") with { Label = UiText.Pick("Genel", "General") }
            : ShellHelpers.GetClassificationVisual(classification.ToString());
        var count = ind.EvidenceIndexes.Length;
        return new FindingRowVm(
            IndicatorKind,
            classification,
            ind.Source,
            sev.Label, sev.Bg, sev.Border, sev.Fg,
            cls.Label, cls.Bg, cls.Border, cls.Fg,
            FindingText.Localize(ind.Description),
            FindingText.Localize(ind.Title),
            FindingText.Localize(ind.Description),
            open.NeedsReview
                ? UiText.Pick("Bunu siz ya da kurduğunuz bir program yaptıysa sorun yok; tanımıyorsanız araştırın.", "Fine if you or a program you installed did this. Look into it if you do not recognise it.")
                : string.Empty,
            UiText.Write($"{UiText.Pick("Kural", "Rule")}: {ind.Code} · {UiText.Pick("Eşleşen kayıt", "Matched records")}: {count}"),
            UiText.Write($"{UiText.Pick("Kural", "Rule")}: {ind.Code} · {UiText.Pick("Eşleşen kayıt", "Matched records")}: {count}"),
            string.Empty,
            path,
            record is null ? "—" : ShellHelpers.DisplayPublisher(record.Publisher),
            record is null ? "—" : SmartTriage.SignatureLabel(record.SignatureStatus),
            string.IsNullOrWhiteSpace(record?.Sha256) ? "—" : record.Sha256,
            string.IsNullOrWhiteSpace(record?.Provenance) ? "—" : ShellHelpers.LocalizeProvenance(record.Provenance),
            record?.ObservedAt is { } seen ? ShellHelpers.FormatTimestamp(seen) : "—",
            ShellHelpers.LocalizeSource(EvidenceAnalysis.TitleFor(ind.Source)),
            string.IsNullOrWhiteSpace(record?.Extension) ? "—" : record.Extension,
            null, null, null)
        {
            RawTitle = ind.Title
        };
    }

    private const string IndicatorKind = "indicator";

    /// <summary>A hint, not a verdict about a file: "select all" must not move or clean what it points at.</summary>
    public bool IsIndicator => Kind == IndicatorKind;

    /// <summary>The indicators that do not only repeat a finding that is listed already.</summary>
    public static List<FindingRowVm> IndicatorsOf(SmartTriageResult triage)
    {
        var listed = triage.SuspiciousFindings.Concat(triage.DualUseTools).Select(f => f.EvidenceIndex).ToHashSet();
        return [.. triage.OpenIndicators
            .Where(x => x.Indicator.EvidenceIndexes is not { Length: > 0 } indexes || !indexes.All(listed.Contains))
            .Select(x => FromIndicator(x, triage.AllRows))];
    }
}

internal sealed record EvidenceRowVm(
    int Index,
    FileClassification Classification,
    string SourceId,
    string SourceLabel,
    string Title,
    string ValueLabel,
    string Description,
    string Extension,
    string ClassificationLabel,
    Brush ClassBg,
    Brush ClassBorder,
    Brush ClassFg,
    string ClassificationReason,
    string Publisher,
    string SignatureLabel,
    string Sha256,
    string ProvenanceLabel,
    string FullPath,
    string ObservedAtText)
{
    public bool HasPath => !string.IsNullOrWhiteSpace(FullPath);

    public static string ShownText(EvidenceRow r) =>
        $"{ShellHelpers.GetClassificationVisual(r.Classification.ToString()).Label} {ShellHelpers.LocalizeSource(string.IsNullOrWhiteSpace(r.SourceTitle) ? r.SourceLabel : r.SourceTitle)}";

    public static EvidenceRowVm From(EvidenceRow r)
    {
        var cls = ShellHelpers.GetClassificationVisual(r.Classification.ToString());
        var fullPath = !string.IsNullOrWhiteSpace(r.FullPath) ? r.FullPath : (r.Item.FullPath ?? string.Empty);
        var observed = r.ObservedAt.HasValue
            ? ShellHelpers.FormatTimestamp(r.ObservedAt.Value)
            : (r.Item.ObservedAt.HasValue ? ShellHelpers.FormatTimestamp(r.Item.ObservedAt.Value) : "—");

        return new EvidenceRowVm(
            r.Index,
            r.Classification,
            r.SourceId,
            ShellHelpers.LocalizeSource(string.IsNullOrWhiteSpace(r.SourceTitle) ? r.SourceLabel : r.SourceTitle),
            r.Title,
            r.ValueLabel,
            r.Description,
            string.IsNullOrWhiteSpace(r.Extension) ? "—" : r.Extension,
            UiText.IsTurkish || string.IsNullOrWhiteSpace(r.ClassificationLabel) ? cls.Label : r.ClassificationLabel,
            cls.Bg, cls.Border, cls.Fg,
            FindingText.Localize(r.ClassificationReason),
            ShellHelpers.DisplayPublisher(r.Publisher),
            ShellHelpers.LocalizeSignature(string.IsNullOrWhiteSpace(r.SignatureStatus) ? r.SignatureLabel : SmartTriage.SignatureLabel(r.SignatureStatus)),
            string.IsNullOrWhiteSpace(r.Sha256) ? "—" : r.Sha256,
            ShellHelpers.LocalizeProvenance(string.IsNullOrWhiteSpace(r.Provenance) ? r.ProvenanceLabel : r.Provenance),
            fullPath,
            observed);
    }
}

internal sealed record ThirdPartyAppVm(
    string DisplayName,
    string Extension,
    string ClassificationLabel,
    Brush ClassBg,
    Brush ClassBorder,
    Brush ClassFg,
    string ClassificationReason,
    string Publisher,
    string SourcesText,
    string BestPath,
    string Signature,
    string Sha256,
    string Provenance,
    string RunCountText,
    string LastObservedText,
    int Count)
{
    public bool HasPath => !string.IsNullOrWhiteSpace(BestPath);

    public static ThirdPartyAppVm From(ThirdPartyAppGroup g)
    {
        var cls = ShellHelpers.GetClassificationVisual(g.Classification.ToString());
        var sources = string.Join(", ", g.Sources.Select(s => ShellHelpers.LocalizeSource(EvidenceAnalysis.TitleFor(s))).Distinct(StringComparer.OrdinalIgnoreCase));
        var bestPath = !string.IsNullOrWhiteSpace(g.FullPath) ? g.FullPath : (g.BestPath ?? string.Empty);
        return new ThirdPartyAppVm(
            g.DisplayName,
            string.IsNullOrWhiteSpace(g.Extension) ? "—" : g.Extension,
            UiText.IsTurkish || string.IsNullOrWhiteSpace(g.ClassificationLabel) ? cls.Label : g.ClassificationLabel,
            cls.Bg, cls.Border, cls.Fg,
            FindingText.Localize(g.ClassificationReason),
            ShellHelpers.DisplayPublisher(g.Publisher),
            sources,
            bestPath,
            ShellHelpers.LocalizeSignature(SmartTriage.SignatureLabel(string.IsNullOrWhiteSpace(g.SignatureStatus) ? g.Signature : g.SignatureStatus)),
            string.IsNullOrWhiteSpace(g.Sha256) ? "—" : g.Sha256,
            string.IsNullOrWhiteSpace(g.Provenance) ? "—" : ShellHelpers.LocalizeProvenance(g.Provenance),
            g.RunCount.HasValue ? g.RunCount.Value.ToString(CultureInfo.InvariantCulture) : "—",
            g.LastObservedAt.HasValue ? ShellHelpers.FormatTimestamp(g.LastObservedAt.Value) : "—",
            g.Count);
    }
}

internal sealed record UsbDeviceVm(
    string Name,
    string Vendor,
    string VidPidDisplay,
    string RiskBadgeText,
    Brush RiskBg,
    Brush RiskBorder,
    Brush RiskFg,
    string FirstSeen,
    string LastSeen,
    string Summary,
    string Provenance)
{
    public static UsbDeviceVm From(UsbDeviceEntry d)
    {
        (string label, Brush bg, Brush border, Brush fg) badge;
        if (d.IsDmaBridge)
            badge = ShellHelpers.GetSeverityVisual("critical") with { Label = "DMA / FPGA" };
        else if (d.IsSuspiciousHid)
            badge = ShellHelpers.GetSeverityVisual("high") with { Label = UiText.Pick("ŞÜPHELİ HID", "SUSPICIOUS HID") };
        else
            badge = ShellHelpers.GetSeverityVisual("info") with { Label = "NORMAL" };

        return new UsbDeviceVm(
            d.Item.Name ?? "USB Device",
            d.Vendor,
            string.IsNullOrWhiteSpace(d.VidPidDisplay) ? "—" : d.VidPidDisplay,
            badge.label, badge.bg, badge.border, badge.fg,
            string.IsNullOrWhiteSpace(d.FirstSeenDisplay) ? "—" : d.FirstSeenDisplay,
            string.IsNullOrWhiteSpace(d.LastSeenDisplay) ? "—" : d.LastSeenDisplay,
            d.Summary,
            d.ProvenanceText);
    }
}

internal sealed record ExternalActivityVm(
    string TypeLabel,
    string NameOrDrive,
    string Extension,
    string FullPath,
    string ObservedAtText)
{
    public bool HasPath => !string.IsNullOrWhiteSpace(FullPath);

    public static ExternalActivityVm From(ExternalDriveActivityEntry e) =>
        new(
            e.TypeLabel,
            e.NameOrDrive,
            string.IsNullOrWhiteSpace(e.Extension) ? "—" : e.Extension,
            e.FullPath ?? string.Empty,
            e.ObservedAt.HasValue ? ShellHelpers.FormatTimestamp(e.ObservedAt.Value) : "—");
}

internal sealed record IntelSignatureVm(
    string Id,
    string Name,
    string Category,
    string CategoryLabel,
    string SeverityLabel,
    Brush SeverityBg,
    Brush SeverityBorder,
    Brush SeverityFg,
    string AliasesText,
    string ExtensionsText,
    string CollectorsText,
    string Description,
    string DetectionMethod,
    string VerifySteps)
{
    public static IntelSignatureVm From(IntelSignature s)
    {
        var sev = ShellHelpers.GetSeverityVisual(s.Severity);
        return new IntelSignatureVm(
            s.Id,
            s.Name,
            s.Category,
            FindingText.Localize(s.CategoryLabel),
            sev.Label, sev.Bg, sev.Border, sev.Fg,
            string.Join(", ", s.Aliases),
            string.Join(" ", s.Extensions),
            string.Join(", ", s.Collectors.Select(c => ShellHelpers.LocalizeSource(EvidenceAnalysis.TitleFor(c)))),
            FindingText.Localize(s.Description),
            FindingText.Localize(s.DetectionMethod),
            FindingText.Localize(s.VerifySteps));
    }
}

internal sealed record ScanHistoryItemVm(
    string Id,
    string DisplayLabel,
    string CreatedAtText,
    string DurationText,
    string MachineName,
    string VerdictLabel,
    Brush VerdictBg,
    Brush VerdictBorder,
    Brush VerdictFg,
    int RiskScore,
    int EvidenceCount,
    int IndicatorCount,
    string CollectorsText,
    string Summary,
    string FilePath)
{
    public override string ToString() => DisplayLabel;

    public static ScanHistoryItemVm From(StoredScanSummary s)
    {
        var v = ShellHelpers.GetVerdictVisual(s.Verdict);
        var label = string.IsNullOrWhiteSpace(s.VerdictTitle) ? v.Label : ShellHelpers.LocalizeVerdictTitle(s.VerdictTitle);
        var ts = ShellHelpers.FormatTimestamp(s.CreatedAt);
        var unit = UiText.Pick("kayıt", "items");
        return new ScanHistoryItemVm(
            s.Id,
            $"{ts} · {label} ({s.EvidenceCount} {unit})",
            ts,
            ShellHelpers.FormatDuration(s.DurationMs),
            s.MachineName,
            label, v.Bg, v.Border, v.Fg,
            s.RiskScore,
            s.EvidenceCount,
            s.IndicatorCount,
            $"{s.AssessedCollectors}/{s.TotalCollectors}",
            s.Summary,
            s.FilePath);
    }
}

internal sealed record CollectorOptionVm(string Id, string Label)
{
    public override string ToString() => Label;
}

internal sealed record CategoryOptionVm(string Key, string Label)
{
    public override string ToString() => Label;
}

internal sealed record DiffEvidenceVm(
    string ChangeLabel,
    Brush ChangeBg,
    Brush ChangeBorder,
    Brush ChangeFg,
    string SourceLabel,
    string Name,
    string ValueLabel,
    string FullPath)
{
    public static DiffEvidenceVm From(Evidence e, bool added)
    {
        var vis = added
            ? ShellHelpers.GetCollectorStatusVisual("ok") with { Label = UiText.Pick("EKLENDİ", "ADDED") }
            : ShellHelpers.GetSeverityVisual("high") with { Label = UiText.Pick("KALDIRILDI", "REMOVED") };
        return new DiffEvidenceVm(
            vis.Label, vis.Bg, vis.Border, vis.Fg,
            ShellHelpers.LocalizeSource(EvidenceAnalysis.TitleFor(e.Source)),
            e.Name ?? "—",
            SmartTriage.ValueLabel(e.Value),
            e.FullPath ?? "—");
    }

    /// <summary>A row of the comparison with the saved baseline. For a changed item the type column says what changed.</summary>
    internal static DiffEvidenceVm From(BaselineDiffRow row)
    {
        if (row.Change != "changed") return From(row.Item, added: row.Change == "new") with { SourceLabel = row.SourceTitle };
        var vis = ShellHelpers.GetSeverityVisual("medium") with { Label = UiText.Pick("DEĞİŞTİ", "CHANGED") };
        var fields = row.ChangedFields.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(FieldLabel).Distinct();
        return new DiffEvidenceVm(vis.Label, vis.Bg, vis.Border, vis.Fg, row.SourceTitle,
            row.Name.Length == 0 ? "—" : row.Name, string.Join(", ", fields), row.Path.Length == 0 ? "—" : row.Path);
    }

    private static string FieldLabel(string field) => field switch
    {
        nameof(Evidence.Sha256) => UiText.Pick("içerik", "content"),
        nameof(Evidence.Signature) => UiText.Pick("imza", "signature"),
        nameof(Evidence.SizeBytes) => UiText.Pick("boyut", "size"),
        nameof(Evidence.LocationClass) => UiText.Pick("konum", "location"),
        nameof(Evidence.RelatedName) => UiText.Pick("ayrıntı", "detail"),
        _ => UiText.Pick("durum", "status")
    };
}

internal sealed record CollectorDeltaVm(
    string CollectorTitle,
    string BaselineText,
    string TargetText,
    string DeltaText)
{
    public static CollectorDeltaVm From(CollectorStatusDelta d)
    {
        var delta = d.TargetCount - d.BaselineCount;
        var sign = delta > 0 ? "+" : string.Empty;
        return new CollectorDeltaVm(
            d.CollectorTitle,
            $"{EvidenceAnalysis.StatusLabel(d.BaselineStatus)} ({d.BaselineCount})",
            $"{EvidenceAnalysis.StatusLabel(d.TargetStatus)} ({d.TargetCount})",
            $"{sign}{delta}");
    }
}

internal sealed class CacheCategoryVm
{
    public bool IsSelected { get; set; }
    public bool IsProtected { get; init; }
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string SizeText { get; init; } = string.Empty;
    public int FileCount { get; init; }
    public string ExistsText { get; init; } = string.Empty;

    public static CacheCategoryVm From(CacheCategoryPreview c, bool isProtected = false) =>
        new()
        {
            IsSelected = c.Exists && c.Bytes > 0 && !isProtected,
            IsProtected = isProtected,
            Id = c.Id,
            Label = CleanNames.Show(c.Label),
            Description = CleanNames.Show(c.Description),
            Path = c.Path,
            SizeText = ShellHelpers.FormatBytes(c.Bytes),
            FileCount = c.FileCount,
            ExistsText = isProtected
                ? UiText.Pick("Korunuyor", "Protected")
                : (c.Exists ? UiText.Pick("Mevcut", "Present") : UiText.Pick("Yok", "Absent"))
        };
}

internal sealed record StartupEntryVm(
    StartupEntry Entry,
    string Name,
    string Scope,
    string StatusLabel,
    Brush StatusBg,
    Brush StatusBorder,
    Brush StatusFg,
    string SignatureLabel,
    Brush SigBg,
    Brush SigBorder,
    Brush SigFg,
    string Command)
{
    public static StartupEntryVm From(StartupEntry e)
    {
        var st = e.Enabled
            ? ShellHelpers.GetCollectorStatusVisual("ok") with { Label = UiText.Pick("ETKİN", "ENABLED") }
            : ShellHelpers.GetCollectorStatusVisual("absent") with { Label = UiText.Pick("DEVRE DIŞI", "DISABLED") };

        var sigStr = ShellHelpers.LocalizeSignature(SmartTriage.SignatureLabel(e.SignatureStatus));
        var sigVis = (e.SignatureStatus ?? string.Empty).ToLowerInvariant() switch
        {
            "trusted-offline" or "signed" or "valid" => ShellHelpers.GetCollectorStatusVisual("ok"),
            "unsigned" or "untrusted-offline" or "digest-mismatch" => ShellHelpers.GetSeverityVisual("medium"),
            _ => ShellHelpers.GetCollectorStatusVisual("absent")
        };

        return new StartupEntryVm(
            e,
            e.Name,
            SourceLabel(e.Source),
            st.Label, st.Bg, st.Border, st.Fg,
            sigStr, sigVis.Bg, sigVis.Border, sigVis.Fg,
            e.Command);
    }

    internal static string SourceLabel(StartupSourceKind source) => source switch
    {
        StartupSourceKind.UserRun => "HKCU Run",
        StartupSourceKind.MachineRun => "HKLM Run",
        StartupSourceKind.MachineRun32 => "HKLM Run (32)",
        StartupSourceKind.UserFolder => UiText.Pick("Klasör (siz)", "Folder (you)"),
        StartupSourceKind.CommonFolder => UiText.Pick("Klasör (herkes)", "Folder (all)"),
        StartupSourceKind.PackagedTask => UiText.Pick("Store uygulaması", "Store app"),
        _ => UiText.Pick("Oturum görevi", "Logon task")
    };
}

internal sealed record DiskHealthVm(
    string Name,
    string VolumeLabel,
    string Format,
    string FreeText,
    string TotalText,
    double UsedPercent,
    Brush UsedFg)
{
    public string UsedPercentText => UiText.Write($"{UsedPercent:0.0}%");

    /// <summary>Colour only means something when the drive really is filling up.</summary>
    internal static Brush UsedBrush(double usedPercent) => usedPercent switch
    {
        >= 95 => ShellHelpers.GetSeverityVisual("high").Fg,
        >= 85 => ShellHelpers.GetSeverityVisual("medium").Fg,
        _ => ShellHelpers.GetCollectorStatusVisual("ok").Fg
    };

    public static DiskHealthVm From(DiskHealthInfo d) =>
        new(
            d.Name,
            string.IsNullOrWhiteSpace(d.VolumeLabel) ? "—" : d.VolumeLabel,
            d.DriveFormat,
            UiText.Write($"{d.FreeGb:0.0} GB"),
            UiText.Write($"{d.TotalGb:0.0} GB"),
            Math.Clamp(d.UsedPercent, 0, 100),
            UsedBrush(d.UsedPercent));
}

// =========================================================================
// V0.9.0 DEEP INSPECT, S.M.A.R.T., CLEANERS, PRIVACY, BASELINE & ALLOWLIST VMs
// =========================================================================

internal sealed record SmartDiskVm(
    string Model,
    string MediaBusText,
    string HealthStatus,
    Brush HealthBg,
    Brush HealthBorder,
    Brush HealthFg,
    string TempText,
    string WearText,
    string PowerOnText,
    string ErrorsText,
    string WarningSummary)
{
    public static SmartDiskVm From(SmartDiskSnapshot s)
    {
        var healthy = string.Equals(s.HealthStatus, "Healthy", StringComparison.OrdinalIgnoreCase);
        var warn = string.Equals(s.HealthStatus, "Warning", StringComparison.OrdinalIgnoreCase);
        var vis = healthy
            ? ShellHelpers.GetCollectorStatusVisual("ok") with { Label = s.HealthStatus }
            : warn
                ? ShellHelpers.GetSeverityVisual("medium") with { Label = s.HealthStatus }
                : ShellHelpers.GetSeverityVisual("high") with { Label = string.IsNullOrWhiteSpace(s.HealthStatus) ? "Unknown" : s.HealthStatus };

        var temp = s.TemperatureC.HasValue ? $"{s.TemperatureC.Value} °C" : "—";
        var wear = s.WearPercent.HasValue ? $"{s.WearPercent.Value}%" : "—";
        var poh = s.PowerOnHours.HasValue ? UiText.Write($"{s.PowerOnHours.Value}{UiText.Pick(" sa", "h")}") : "—";
        var errs = (s.ReadErrorsTotal.HasValue || s.WriteErrorsTotal.HasValue)
            ? $"R:{s.ReadErrorsTotal ?? 0} / W:{s.WriteErrorsTotal ?? 0}"
            : "—";

        return new SmartDiskVm(
            string.IsNullOrWhiteSpace(s.Model) ? "Physical Disk" : s.Model,
            $"{s.MediaType} · {s.BusType}",
            vis.Label switch
            {
                "Healthy" => UiText.Pick("Sağlıklı", "Healthy"),
                "Warning" => UiText.Pick("Uyarı", "Warning"),
                "Unknown" => UiText.Pick("Bilinmiyor", "Unknown"),
                var other => other
            },
            vis.Bg, vis.Border, vis.Fg,
            temp, wear, poh, errs,
            string.IsNullOrWhiteSpace(s.WarningSummary) ? "—" : s.WarningSummary);
    }
}

internal sealed record LiveNetConnVm(
    string Protocol,
    string LocalEndpoint,
    string RemoteEndpoint,
    string State,
    int Pid,
    string ProcessName,
    string ClassificationLabel,
    Brush ClassBg,
    Brush ClassBorder,
    Brush ClassFg,
    string ExecutablePath,
    string SignatureStatus,
    string Publisher)
{
    public static LiveNetConnVm From(NetworkConnectionEntry c)
    {
        var cls = ShellHelpers.ProcessVisual(c.Classification, c.ExecutablePath);
        return new LiveNetConnVm(
            c.Protocol,
            $"{c.LocalAddress}:{c.LocalPort}",
            string.IsNullOrWhiteSpace(c.RemoteAddress) ? "—" : $"{c.RemoteAddress}:{c.RemotePort}",
            string.IsNullOrWhiteSpace(c.State) ? "—" : c.State,
            c.Pid,
            string.IsNullOrWhiteSpace(c.ProcessName) ? $"PID {c.Pid}" : c.ProcessName,
            cls.Label,
            cls.Bg, cls.Border, cls.Fg,
            c.ExecutablePath ?? string.Empty,
            ShellHelpers.LocalizeSignature(SmartTriage.SignatureLabel(c.SignatureStatus)),
            ShellHelpers.DisplayPublisher(c.Publisher));
    }
}

internal sealed record KernelDriverVm(
    string StatusLabel,
    Brush StatusBg,
    Brush StatusBorder,
    Brush StatusFg,
    string DriverName,
    string Signer,
    string SignatureStatus,
    string NormalizedPath,
    string RawDevicePath,
    string BaseAddressHex,
    string Sha256,
    string ByovdReason)
{
    public static KernelDriverVm From(KernelDriverEntry d)
    {
        var vis = d.IsKnownVulnerableByovd
            ? ShellHelpers.GetSeverityVisual("critical") with { Label = UiText.Pick("RİSKLİ SÜRÜCÜ", "BYOVD RISK") }
            : d.IsUnsignedOrUntrusted
                ? ShellHelpers.GetSeverityVisual("medium") with { Label = UiText.Pick("İMZASIZ", "UNSIGNED") }
                : ShellHelpers.GetCollectorStatusVisual("ok") with { Label = d.IsWindowsSigned ? "WINDOWS" : UiText.Pick("İMZALI", "SIGNED") };

        return new KernelDriverVm(
            vis.Label, vis.Bg, vis.Border, vis.Fg,
            d.DriverName,
            string.IsNullOrWhiteSpace(d.Signer) ? "—" : d.Signer,
            ShellHelpers.LocalizeSignature(SmartTriage.SignatureLabel(d.SignatureStatus)),
            d.NormalizedPath ?? string.Empty,
            d.RawDevicePath ?? string.Empty,
            d.BaseAddressHex ?? "—",
            string.IsNullOrWhiteSpace(d.Sha256) ? "—" : d.Sha256,
            string.IsNullOrWhiteSpace(d.ByovdMatchReason) ? "—" : d.ByovdMatchReason);
    }
}

internal sealed record MemoryAnomalyVm(
    string KindLabel,
    Brush KindBg,
    Brush KindBorder,
    Brush KindFg,
    int Pid,
    string ProcessName,
    string AddressHex,
    string SizeText,
    string Protection,
    string Summary,
    string ExecutablePath)
{
    public static MemoryAnomalyVm From(MemoryAnomalyEntry m)
    {
        var vis = string.Equals(m.AnomalyKind, "unbacked-pe-header", StringComparison.OrdinalIgnoreCase)
            ? ShellHelpers.GetSeverityVisual("critical") with { Label = "UNBACKED PE" }
            : ShellHelpers.GetSeverityVisual("high") with { Label = "PRIVATE RWX" };

        return new MemoryAnomalyVm(
            vis.Label, vis.Bg, vis.Border, vis.Fg,
            m.Pid,
            m.ProcessName,
            m.AddressHex,
            ShellHelpers.FormatBytes(m.RegionSizeBytes),
            m.Protection,
            m.AnomalyKind == "private-rwx-region"
                ? UiText.Pick(
                    "Program, hem yazılabilir hem çalıştırılabilir büyük bir bellek alanı kullanıyor. Oyun katmanları ve bazı korumalar da bunu yapar.",
                    "The program uses a large memory area that is writable and executable. Game overlays and some protections do this too.")
                : UiText.Pick(
                    "Bellekte, diskte dosyası olmayan gizli bir program parçası var. Programı tanımıyorsanız kapatıp dosyasını inceleyin.",
                    m.Summary),
            m.ExecutablePath ?? string.Empty);
    }
}

internal sealed record ProcessTreeRowVm(
    string IndentedName,
    int Pid,
    int ParentPid,
    string ClassificationLabel,
    Brush ClassBg,
    Brush ClassBorder,
    Brush ClassFg,
    string ExecutablePath)
{
    public static List<ProcessTreeRowVm> Flatten(IReadOnlyList<ProcessNode> roots)
    {
        var list = new List<ProcessTreeRowVm>();
        void Visit(ProcessNode node, int depth)
        {
            var indent = depth == 0 ? string.Empty : new string(' ', Math.Min(depth, 8) * 3) + "└─ ";
            var cls = ShellHelpers.ProcessVisual(node.Classification, node.ExecutablePath);
            list.Add(new ProcessTreeRowVm(
                indent + node.Name,
                node.Pid,
                node.ParentPid,
                cls.Label,
                cls.Bg, cls.Border, cls.Fg,
                node.ExecutablePath ?? string.Empty));
            foreach (var child in node.Children)
                Visit(child, depth + 1);
        }
        foreach (var root in roots) Visit(root, 0);
        return list;
    }
}

internal sealed record FileLockRowVm(
    int Pid,
    string AppName,
    string ServiceShortName,
    string AppType,
    string ExecutablePath)
{
    public static FileLockRowVm From(FileLockingProcess p) =>
        new(
            p.Pid,
            p.AppName,
            string.IsNullOrWhiteSpace(p.ServiceShortName) ? "—" : p.ServiceShortName,
            p.AppType,
            string.IsNullOrWhiteSpace(p.ExecutablePath) ? "—" : p.ExecutablePath);
}

internal sealed class SelectableAppCacheVm
{
    public string Id { get; init; } = string.Empty;
    public bool IsSelected { get; set; }
    public string AppName { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string SizeText { get; init; } = string.Empty;
    public int FileCount { get; init; }
    public string Path { get; init; } = string.Empty;

    public static SelectableAppCacheVm From(AppCacheTarget t) =>
        new()
        {
            Id = t.Id,
            IsSelected = t.Exists && t.SizeBytes > 0,
            AppName = t.AppName,
            Category = CleanNames.Show(t.Category),
            SizeText = ShellHelpers.FormatBytes(t.SizeBytes),
            FileCount = t.FileCount,
            Path = t.Path
        };
}

internal sealed class OrphanRowVm
{
    public bool IsSelected { get; set; }
    public string FolderName { get; init; } = string.Empty;
    public string RootCategory { get; init; } = string.Empty;
    public string SizeText { get; init; } = string.Empty;
    public string LastModifiedText { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;

    public static OrphanRowVm From(OrphanCandidate o) =>
        new()
        {
            IsSelected = false,
            FolderName = o.FolderName,
            RootCategory = o.RootCategory,
            SizeText = ShellHelpers.FormatBytes(o.SizeBytes),
            LastModifiedText = ShellHelpers.FormatTimestamp(o.LastModified),
            Reason = o.Reason,
            Path = o.Path
        };
}

internal sealed class EditableHostsRowVm
{
    public int LineNumber { get; init; }
    public bool IsEnabled { get; set; }
    public string IpAddress { get; set; } = string.Empty;
    public string Hostname { get; set; } = string.Empty;
    public string Comment { get; set; } = string.Empty;
    public string RawLine { get; init; } = string.Empty;

    public static EditableHostsRowVm From(HostsEntry e) =>
        new()
        {
            LineNumber = e.LineNumber,
            IsEnabled = e.IsEnabled,
            IpAddress = e.IpAddress,
            Hostname = e.Hostname,
            Comment = e.Comment ?? string.Empty,
            RawLine = e.RawLine
        };

    public HostsEntry ToEntry() =>
        new(LineNumber, IpAddress, Hostname, Comment, IsEnabled, RawLine);
}

internal sealed record AllowlistRuleVm(
    string Id,
    string KindLabel,
    string Value,
    string Note,
    string CreatedAtText)
{
    public static AllowlistRuleVm From(AllowlistRule r) =>
        new(
            r.Id,
            CellText.Of(r.Kind),
            r.Value,
            string.IsNullOrWhiteSpace(r.Note) ? "—" : r.Note,
            ShellHelpers.FormatTimestamp(r.CreatedAt));
}

internal sealed record DeepTweakRowVm(
    string Id,
    DeepTweakCategory Category,
    string CategoryLabel,
    string Title,
    string Note,
    string CurrentDetail,
    bool IsApplied,
    string StatusLabel,
    Brush StatusBg,
    Brush StatusBorder,
    Brush StatusFg,
    string PresetTag,
    string RestartTag,
    System.Windows.Visibility RestartVisibility,
    string ActionButtonLabel)
{
    public static string CategoryTitle(DeepTweakCategory cat) => cat switch
    {
        DeepTweakCategory.CpuScheduler => UiText.Pick("CPU & Zamanlayıcı", "CPU & Scheduler"),
        DeepTweakCategory.GpuDisplay => UiText.Pick("GPU & Ekran", "GPU & Display"),
        DeepTweakCategory.NetworkLatency => UiText.Pick("Ağ Gecikmesi", "Network Latency"),
        DeepTweakCategory.StorageMemory => UiText.Pick("Depolama & Bellek", "Storage & Memory"),
        DeepTweakCategory.SafeServices => UiText.Pick("Güvenli Servisler", "Safe Services"),
        DeepTweakCategory.InputVisual => UiText.Pick("Giriş & Görsel", "Input & Visual"),
        _ => cat.ToString()
    };

    // Tweak details mix a state word with the raw value; only the word is translated.
    internal static string LocalizeDetail(string detail)
    {
        if (!UiText.IsTurkish) return detail;
        foreach (var (en, tr) in new[]
                 {
                     ("Default Visuals", "Varsayılan görünüm"), ("Slimmed", "Sadeleştirildi"), ("Unknown", "Bilinmiyor"),
                     ("Hibernation Enabled", "Hazırda bekletme açık"), ("Hibernation Off", "Hazırda bekletme kapalı"),
                     ("System Managed", "Sistem yönetiyor"), ("Locked in RAM", "RAM'de tutuluyor"),
                     ("Disabled on AC", "Prizdeyken kapalı"), ("Enabled on AC", "Prizdeyken açık"), ("AC Default", "Prizde varsayılan"),
                     ("Allowed (Default)", "İzinli (varsayılan)"), ("Automatic", "Otomatik"), ("Manual", "Elle"),
                     ("Disabled", "Kapalı"), ("Enabled", "Açık"), ("Default", "Varsayılan"), (" NIC(s)", " bağdaştırıcıda")
                 })
            detail = detail.Replace(en, tr, StringComparison.Ordinal);
        return detail;
    }

    public static DeepTweakRowVm From(DeepTweakState st)
    {
        var d = st.Definition;
        var vis = st.IsApplied
            ? ShellHelpers.GetCollectorStatusVisual("ok") with { Label = UiText.Pick("UYGULANDI", "APPLIED") }
            : ShellHelpers.GetCollectorStatusVisual("absent") with { Label = UiText.Pick("VARSAYILAN", "DEFAULT") };

        var presetTag = d.InSafePreset
            ? UiText.Pick("Güvenli + Oyun", "Safe + Gaming")
            : d.InGamingPreset
                ? UiText.Pick("Oyun Profili", "Gaming Preset")
                : UiText.Pick("İsteğe Bağlı", "Opt-in");

        return new DeepTweakRowVm(
            d.Id,
            d.Category,
            CategoryTitle(d.Category),
            UiText.IsTurkish ? d.TitleTr : d.TitleEn,
            UiText.IsTurkish ? d.NoteTr : d.NoteEn,
            string.IsNullOrWhiteSpace(st.CurrentDetail) ? "—" : LocalizeDetail(st.CurrentDetail),
            st.IsApplied,
            vis.Label, vis.Bg, vis.Border, vis.Fg,
            presetTag,
            UiText.Pick("Yeniden Başlatma Gerekir", "Restart Required"),
            d.RequiresRestart ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed,
            st.IsApplied ? UiText.Pick("Geri Al", "Revert") : UiText.Pick("Uygula", "Apply"));
    }
}

// =========================================================================
// NEW SUITES VIEWMODELS (Security Center, Anti-Cheat, Storage, Net/Game/BSOD)
// =========================================================================

internal sealed record PersistenceFindingRowVm(
    string Category,
    string Target,
    string Detail,
    string Reason,
    IfeoHijackEntry? Ifeo = null,
    WmiSubscriptionEntry? Wmi = null);

internal sealed record IocScanRowVm(
    string FilePath,
    string FileName,
    string RuleName,
    string Severity,
    string MatchedIndicators,
    string TrustStatus);

internal sealed record QuarantineRowVm(
    string Id,
    string FileName,
    string OriginalPath,
    string Reason,
    string QuarantinedAtText,
    string Sha256);

internal sealed record AntiCheatTargetRowVm(
    string TargetName,
    string ReadyLabel,
    string Summary,
    Brush StatusBg,
    Brush StatusBorder,
    Brush StatusFg,
    string ChecksSummary);

internal sealed record KernelServiceRowVm(
    string ServiceName,
    string NormalizedPath,
    string SignatureStatus,
    string FlagsText,
    string FindingReason,
    KernelServiceRemnantEntry Raw);

internal sealed record GameRemnantRowVm(
    string FileName,
    string Platform,
    string Kind,
    string SignatureStatus,
    string FilePath,
    string Reason,
    GameRemnantFinding Raw);

internal sealed record RemnantRollbackRowVm(
    string RollbackId,
    string ModeText,
    string OriginalPath,
    string RemovedAtText,
    string RestoredText);

internal sealed record DiskFolderRowVm(
    string Name,
    string SizeText,
    int FileCount,
    string Path);

internal sealed record DiskLargeFileRowVm(
    string Name,
    string CategoryText,
    string SizeText,
    string ModifiedText,
    string Path);

internal sealed class DuplicateFileRowVm : INotifyPropertyChanged
{
    private bool _isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;

    // Never pre-selected: the user ticks what should go.
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public bool IsKeep { get; init; }
    public long SizeBytes { get; init; }
    public string FileName { get; init; } = string.Empty;
    public string Directory { get; init; } = string.Empty;
    public string SizeText { get; init; } = string.Empty;
    public string Sha256Short { get; init; } = string.Empty;
    public string KeepBadge { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
}

internal sealed class DeepCleanTargetRowVm
{
    private bool _isSelected;

    /// <summary>False for protected targets: they can never be ticked.</summary>
    public bool CanSelect { get; init; } = true;

    public bool IsSelected
    {
        get => _isSelected && CanSelect;
        set => _isSelected = value;
    }

    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public string SizeText { get; init; } = string.Empty;
    public int FileCount { get; init; }
    public string Path { get; init; } = string.Empty;
}

internal sealed record AppxPackageRowVm(
    string Name,
    string Publisher,
    string Version,
    string ProtectionText,
    bool IsProtectedSystem,
    string PackageFullName);

internal sealed record ScheduledTaskRowVm(
    string TaskName,
    string TaskPath,
    string StateText,
    string Author,
    string ActionCommand,
    ScheduledTaskEntry Raw);

internal sealed record ContextMenuRowVm(
    string Name,
    string RegistryRoot,
    string Clsid,
    string StateText,
    string DllPath,
    ContextMenuExtensionEntry Raw);

internal sealed record DnsBenchmarkRowVm(
    string ProviderName,
    string PrimaryIpv4,
    string SecondaryIpv4,
    string AvgLatencyText,
    string JitterText,
    string PacketLossText,
    string ReachableText,
    DnsProviderPreset Provider);

internal sealed record MinidumpRowVm(
    string FileName,
    string TimestampText,
    string SizeText,
    string Format,
    string Summary,
    string FilePath);

internal sealed record CrashEventRowVm(
    string Source,
    int EventId,
    string TimestampText,
    string BugCheckText,
    string Summary);

internal sealed record ThirdPartyDriverRowVm(
    string PublishedName,
    string OriginalName,
    string ProviderName,
    string ClassName,
    string DriverVersion,
    string SignerName);

/// <summary>Allows one run of each named job at a time. Used on the UI thread and in tests.</summary>
internal sealed class SingleRunGuard
{
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);

    /// <summary>Returns null when the job is already running; dispose the lease to finish the job.</summary>
    internal IDisposable? TryEnter(string job)
    {
        lock (_running)
        {
            return _running.Add(job) ? new Lease(this, job) : null;
        }
    }

    private sealed class Lease(SingleRunGuard owner, string job) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            lock (owner._running)
            {
                if (_disposed) return;
                _disposed = true;
                owner._running.Remove(job);
            }
        }
    }
}

/// <summary>Texts of the confirmations shown before changes that are hard to undo. Every one names what changes.</summary>
internal static class ToolConfirmations
{
    private const int MaxListed = 15;

    internal static string MoveDuplicates(int count, long totalBytes) => UiText.Pick(
        $"{count} dosya ({ShellHelpers.FormatBytes(totalBytes)}) Geri Dönüşüm Kutusu'na taşınacak. Her gruptan en az bir kopya kalır. Devam edilsin mi?",
        $"{count} file(s) ({ShellHelpers.FormatBytes(totalBytes)}) will be moved to the Recycle Bin. At least one copy of every group stays. Continue?");

    internal static string RemoveAppx(IReadOnlyList<string> names) => UiText.Pick(
        $"Bu uygulama paketleri yalnızca sizin hesabınızdan kaldırılacak:\n\n{List(names)}\n\nUygulama verileri de silinebilir. Yeni açılan hesaplarda paketler yine bulunur. Devam edilsin mi?",
        $"These app packages will be removed from your account only:\n\n{List(names)}\n\nTheir app data may be deleted too. New accounts still get them. Continue?");

    internal static string DeleteQuarantined(IReadOnlyList<string> names) => UiText.Pick(
        $"Bu karantina kayıtları KALICI olarak silinecek:\n\n{List(names)}\n\nGeri yüklenemezler. Devam edilsin mi?",
        $"These quarantined items will be PERMANENTLY deleted:\n\n{List(names)}\n\nThey cannot be restored. Continue?");

    internal static string NetworkRepair() => UiText.Pick(
        "Ağ onarımı DNS önbelleğini ve ARP önbelleğini temizler ve Winsock kataloğunu sıfırlar.\n\nVPN veya güvenlik yazılımlarının yeniden kurulması gerekebilir. Bilgisayarı yeniden başlatmanız gerekir. Devam edilsin mi?",
        "Network repair flushes the DNS cache and ARP cache and resets the Winsock catalog.\n\nVPN or security software may need to be reinstalled. A restart is needed. Continue?");

    internal static string RemoveExclusions(IReadOnlyList<string> entries) => UiText.Pick(
        $"Bu Defender dışlamaları kaldırılacak:\n\n{List(entries)}\n\nDefender bu öğeleri yeniden tarayacak. Devam edilsin mi?",
        $"These Defender exclusions will be removed:\n\n{List(entries)}\n\nDefender will scan these items again. Continue?");

    internal static string CleanIfeo(IReadOnlyList<string> entries) => UiText.Pick(
        $"Bu IFEO kayıt defteri girdileri kaldırılacak:\n\n{List(entries)}\n\nÖnce yedek alınır. Devam edilsin mi?",
        $"These IFEO registry entries will be removed:\n\n{List(entries)}\n\nA backup is saved first. Continue?");

    internal static string CleanWmi(IReadOnlyList<string> entries) => UiText.Pick(
        $"Bu WMI abonelikleri silinecek:\n\n{List(entries)}\n\nBazı üretici araçları bunları kullanır. Devam edilsin mi?",
        $"These WMI subscriptions will be deleted:\n\n{List(entries)}\n\nSome vendor tools use them. Continue?");

    internal static string Shred(string path) => UiText.Pick(
        $"'{path}' dosyası 3 geçişli üzerine yazma ile KALICI olarak silinecek. SSD sürücülerde tüm blokların silinmesi garanti edilemez. Devam edilsin mi?",
        $"'{path}' will be PERMANENTLY shredded (3-pass overwrite). On SSDs, old blocks may remain. Continue?");

    private static string List(IReadOnlyList<string> items)
    {
        var lines = string.Join(Environment.NewLine, items.Take(MaxListed));
        var more = items.Count - MaxListed;
        return more > 0
            ? lines + Environment.NewLine + UiText.Pick($"... ve {more} öğe daha", $"... and {more} more")
            : lines;
    }
}
