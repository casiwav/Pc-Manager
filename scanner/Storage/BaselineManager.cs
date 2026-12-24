using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.UI;
using Fosheptic.Wire;

namespace Fosheptic.Scanner.Storage;

internal sealed record BaselineItemChange(
    Evidence BaselineItem,
    Evidence CurrentItem,
    IReadOnlyList<string> ChangedFields);

internal sealed record BaselineDiffResult(
    IReadOnlyList<Evidence> AddedItems,
    IReadOnlyList<Evidence> RemovedItems,
    IReadOnlyList<BaselineItemChange> ChangedItems,
    int NewSuspiciousCount,
    int NewStartupOrDriverCount)
{
    /// <summary>New, changed and removed items in one list, ready to bind to a grid.</summary>
    public IReadOnlyList<BaselineDiffRow> Rows { get; init; } = [];

    /// <summary>Collector ids that did not succeed on both sides and were not compared.</summary>
    public IReadOnlyList<string> SkippedCollectors { get; init; } = [];
}

/// <summary><see cref="Change"/> is "new", "changed" or "removed".</summary>
internal sealed record BaselineDiffRow(
    string Change,
    string ChangeLabel,
    string Name,
    string Path,
    string SourceTitle,
    string ChangedFields,
    Evidence Item);

internal sealed record BaselineSnapshot(
    DateTimeOffset SavedAt,
    string MachineName,
    ScanReport Report);

internal sealed class BaselineManager
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    internal string BaselinePath { get; }

    internal BaselineManager(string? baselinePath = null)
    {
        BaselinePath = string.IsNullOrWhiteSpace(baselinePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOSHEPTIC", "baseline.json")
            : baselinePath;
    }

    internal bool Exists() => File.Exists(BaselinePath);

    internal BaselineSnapshot SaveBaseline(ScanReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var snapshot = new BaselineSnapshot(DateTimeOffset.UtcNow, Environment.MachineName, report);
        var dir = Path.GetDirectoryName(BaselinePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tmp = BaselinePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, JsonOptions);
        try
        {
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, BaselinePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { }
            }
        }
        return snapshot;
    }

    internal ScanReport? LoadBaseline()
    {
        if (!File.Exists(BaselinePath))
            return null;

        try
        {
            var json = File.ReadAllText(BaselinePath);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            if (TryGetProperty(root, "report", out var reportEl) && reportEl.ValueKind == JsonValueKind.Object)
                return reportEl.Deserialize<ScanReport>(JsonOptions) is { Evidence: not null } nested ? nested : null;

            if (TryGetProperty(root, "evidence", out var evEl) && evEl.ValueKind == JsonValueKind.Array)
                return JsonSerializer.Deserialize<ScanReport>(json, JsonOptions);

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal BaselineSnapshot? LoadSnapshot()
    {
        if (!File.Exists(BaselinePath))
            return null;

        try
        {
            using var stream = File.OpenRead(BaselinePath);
            var snap = JsonSerializer.Deserialize<BaselineSnapshot>(stream, JsonOptions);
            return snap?.Report is not null ? snap : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal bool DeleteBaseline()
    {
        if (!File.Exists(BaselinePath)) return false;
        try
        {
            File.Delete(BaselinePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal BaselineDiffResult? CompareWithSavedBaseline(ScanReport current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var baseline = LoadBaseline();
        return baseline is null ? null : CompareWithBaseline(baseline, current);
    }

    internal static BaselineDiffResult CompareWithBaseline(
        ScanReport baseline,
        ScanReport current,
        IReadOnlyList<AllowlistRule>? allowlistRules = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(current);
        var rules = allowlistRules ?? SmartTriage.LoadAllowlistRulesSafe();

        // A collector that failed on either side would make everything look new or removed.
        var skipped = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in (baseline.Collectors ?? []).Concat(current.Collectors ?? []))
        {
            if (c.Status is "unavailable" or "restricted" || c.Limitation == "time_budget")
                skipped.Add(c.Id);
        }

        ScanReport Comparable(ScanReport report) => report with
        {
            Evidence = (report.Evidence ?? [])
                .Where(e => !skipped.Contains(CollectorOf(e)) && !skipped.Contains(e.Source))
                .Where(e => rules.Count == 0 || !SmartTriage.IsItemAllowlisted(e, rules))
                .ToArray()
        };

        var before = Comparable(baseline);
        var after = Comparable(current);
        var baseMap = BuildKeyedMap(before.Evidence);
        var currMap = BuildKeyedMap(after.Evidence);

        var added = new List<Evidence>();
        var removed = new List<Evidence>();
        var changed = new List<BaselineItemChange>();

        foreach (var (key, currItem) in currMap)
        {
            if (!baseMap.TryGetValue(key, out var baseItem))
            {
                added.Add(currItem);
                continue;
            }

            var diffs = GetChangedFields(baseItem, currItem);
            if (diffs.Count > 0)
                changed.Add(new BaselineItemChange(baseItem, currItem, diffs));
        }

        foreach (var (key, baseItem) in baseMap)
        {
            if (!currMap.ContainsKey(key))
                removed.Add(baseItem);
        }

        static BaselineDiffRow Row(string change, string label, Evidence item, string fields = "") => new(
            change, label, item.Name ?? item.Value ?? "", item.FullPath ?? "",
            ShellHelpers.LocalizeSource(EvidenceAnalysis.TitleFor(CollectorOf(item))), fields, item);

        return new BaselineDiffResult(
            added,
            removed,
            changed,
            CountNewSuspicious(before, after, added, changed, rules),
            CountStartupOrDriverItems(added) + CountStartupOrDriverItems(changed.Select(c => c.CurrentItem)))
        {
            Rows =
            [
                .. added.Select(e => Row("new", UiText.Pick("Yeni", "New"), e)),
                .. changed.Select(c => Row("changed", UiText.Pick("Değişti", "Changed"), c.CurrentItem, string.Join(", ", c.ChangedFields))),
                .. removed.Select(e => Row("removed", UiText.Pick("Kaldırıldı", "Removed"), e))
            ],
            SkippedCollectors = [.. skipped]
        };
    }

    private static string CollectorOf(Evidence e) =>
        e.Value == "network-connection" ? "network-connections"
        : e.Provenance == "windows-kernel-driver-audit" ? "kernel-drivers"
        : e.Source;

    // Remote endpoints, memory addresses and region sizes differ on every run.
    private static string Stable(Evidence e, string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (e.Value == "network-connection")
            text = Regex.Replace(text, @"\s*\([^()]*:\d+\)$", "", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, @"\b(?:\d{1,3}\.){3}\d{1,3}:\d+\b", "ip:port", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, "0x[0-9A-Fa-f]+", "0x#", RegexOptions.CultureInvariant);
        return Regex.Replace(text, @"\d+ KB\b", "# KB", RegexOptions.CultureInvariant);
    }

    private static Dictionary<string, Evidence> BuildKeyedMap(Evidence[] items)
    {
        var map = new Dictionary<string, Evidence>(StringComparer.OrdinalIgnoreCase);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items.OrderBy(e => e.Sha256, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.SizeBytes))
        {
            var baseKey = IdentityKey(item);
            counts.TryGetValue(baseKey, out var n);
            // The number of open connections or memory regions of one program is not a change.
            if (n > 0 && item.Value is "network-connection" or "unbacked-exec-memory" or "private-rwx-memory") continue;
            counts[baseKey] = n + 1;
            map[n == 0 ? baseKey : $"{baseKey}#{n}"] = item;
        }

        return map;
    }

    private static string IdentityKey(Evidence e) =>
        $"{e.Source}|{e.Value ?? ""}|{Stable(e, e.Name)}|{Stable(e, e.FullPath)}";

    private static IReadOnlyList<string> GetChangedFields(Evidence a, Evidence b)
    {
        var fields = new List<string>();
        if (!string.Equals(a.Sha256, b.Sha256, StringComparison.OrdinalIgnoreCase)) fields.Add(nameof(Evidence.Sha256));
        if (!string.Equals(a.Signature, b.Signature, StringComparison.OrdinalIgnoreCase)) fields.Add(nameof(Evidence.Signature));
        if (a.SizeBytes != b.SizeBytes) fields.Add(nameof(Evidence.SizeBytes));
        if (!string.Equals(a.Coverage, b.Coverage, StringComparison.OrdinalIgnoreCase)) fields.Add(nameof(Evidence.Coverage));
        if (!string.Equals(a.Code, b.Code, StringComparison.OrdinalIgnoreCase)) fields.Add(nameof(Evidence.Code));
        if (!string.Equals(Stable(a, a.RelatedName), Stable(b, b.RelatedName), StringComparison.OrdinalIgnoreCase)) fields.Add(nameof(Evidence.RelatedName));
        if (!string.Equals(a.LocationClass, b.LocationClass, StringComparison.OrdinalIgnoreCase)) fields.Add(nameof(Evidence.LocationClass));
        return fields;
    }

    private static int CountNewSuspicious(
        ScanReport baseline,
        ScanReport current,
        List<Evidence> added,
        List<BaselineItemChange> changed,
        IReadOnlyList<AllowlistRule> rules)
    {
        var baseAnalysis = EvidenceAnalysis.Create(baseline);
        var currAnalysis = EvidenceAnalysis.Create(current);
        var baseTriage = SmartTriage.Evaluate(baseline, baseAnalysis, rules);
        var currTriage = SmartTriage.Evaluate(current, currAnalysis, rules);

        var baseKeys = new HashSet<string>(
            baseTriage.SuspiciousFindings.Select(f => $"{f.SourceId}|{f.Title}|{Stable(f.Item, f.Path)}"),
            StringComparer.OrdinalIgnoreCase);

        var newFindingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in currTriage.SuspiciousFindings)
        {
            var key = $"{f.SourceId}|{f.Title}|{Stable(f.Item, f.Path)}";
            if (!baseKeys.Contains(key))
                newFindingKeys.Add(key);
        }

        var rawSuspiciousCount = 0;
        foreach (var item in added)
        {
            if (IsDirectlySuspiciousEvidence(item))
                rawSuspiciousCount++;
        }
        foreach (var change in changed)
        {
            if (!IsDirectlySuspiciousEvidence(change.BaselineItem) && IsDirectlySuspiciousEvidence(change.CurrentItem))
                rawSuspiciousCount++;
        }

        return Math.Max(newFindingKeys.Count, rawSuspiciousCount);
    }

    private static bool IsDirectlySuspiciousEvidence(Evidence e)
    {
        if (e.Signature is "digest-mismatch" or "untrusted-offline")
            return true;

        return e.Value is "unbacked-exec-memory" or "inline-hook-detected" or "vulnerable-driver-trace"
            or "signed-binary-patched" or "dll-hijack-proxy" or "byovd-driver" or "rwx-memory-anomaly";
    }

    private static int CountStartupOrDriverItems(IEnumerable<Evidence> items)
    {
        var count = 0;
        foreach (var e in items)
        {
            if (IsStartupOrDriverItem(e))
                count++;
        }
        return count;
    }

    internal static bool IsStartupOrDriverItem(Evidence e)
    {
        var src = e.Source ?? string.Empty;
        if (src.Equals("windows-autoruns", StringComparison.OrdinalIgnoreCase) ||
            src.Equals("kernel-drivers", StringComparison.OrdinalIgnoreCase) ||
            src.Equals("windows-drivers", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var val = e.Value ?? string.Empty;
        if (val.Contains("autorun", StringComparison.OrdinalIgnoreCase) ||
            val.Contains("startup", StringComparison.OrdinalIgnoreCase) ||
            val.Contains("driver", StringComparison.OrdinalIgnoreCase) ||
            val.Equals("kernel-service-installed", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var path = e.FullPath ?? e.Name ?? string.Empty;
        return path.EndsWith(".sys", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}
