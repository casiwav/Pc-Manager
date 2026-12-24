using System.Globalization;
using System.Text.RegularExpressions;
using Fosheptic.Scanner.UI;
using Fosheptic.Wire;

namespace Fosheptic.Scanner.Analysis;

/// <summary>The sentences of the scan verdict. Saved in English; <see cref="ToTurkish"/> translates them for display.</summary>
internal static class VerdictText
{
    internal static string Clean(int items, int signatures) =>
        $"Assessed {items} telemetry items across {signatures} signatures; no suspicious anomalies detected.";

    internal static string Assessed(int items, int signatures) =>
        $"Assessed {items} telemetry items across {signatures} signatures; no suspicious findings.";

    internal static string Suspicious(int count) => count <= 2
        ? $"{count} {(count == 1 ? "item warrants" : "items warrant")} inspection; context and publisher determine actual risk."
        : $"{count} corroborated anomalies detected requiring inspection.";

    internal static string Review(int count) => $"Review indicators to check: {count}.";

    internal static string Notices(int count) => $"Notices to read: {count}.";

    internal const string ProtectionOff = "Antivirus protection is off.";

    internal static string Incomplete(IEnumerable<string> titles) => $"These checks did not finish: {string.Join("; ", titles)}.";

    /// <summary>
    /// Core checks that did not finish. A record cap or partial access is not a failure.
    /// A missing Defender answer is fine while Windows reports a healthy antivirus provider.
    /// </summary>
    internal static IReadOnlyList<string> FailedCoreCollectors(ScanReport report)
    {
        var antivirusHealthy = IsAntivirusHealthy(report);
        return [.. (report.Collectors ?? [])
            .Where(c => c.Id is "windows-processes" or "user-files" or "windows-autoruns" or "defender-status" or "windows-security" or "kernel-drivers")
            .Where(c => c.Status is "unavailable" or "restricted" || c.Limitation == "time_budget")
            .Where(c => c.Id != "defender-status" || !antivirusHealthy)
            .Select(c => c.Id)];
    }

    internal static bool IsAntivirusOff(ScanReport report) =>
        !IsAntivirusHealthy(report) && (report.Evidence ?? []).Any(e =>
            e.Source == "defender-status" && e.Value == "disabled" &&
            e.Name is "AMServiceEnabled" or "AntivirusEnabled" or "RealTimeProtectionEnabled");

    private static bool IsAntivirusHealthy(ScanReport report) =>
        (report.Evidence ?? []).Any(e => e.Source == "windows-security" && e.Name == "antivirus-provider-health" && e.Value == "good");

    /// <summary>Returns null when the text holds none of the known sentences (older saved summaries).</summary>
    internal static string? ToTurkish(string summary)
    {
        var parts = new List<string>();

        void Add(string pattern, Func<Match, string> translate)
        {
            var match = Regex.Match(summary, pattern, RegexOptions.CultureInvariant);
            if (match.Success) parts.Add(translate(match));
        }

        static string Number(Match m, int group = 1) => m.Groups[group].Value.ToString(CultureInfo.InvariantCulture);

        Add(@"Assessed (\d+) telemetry items across (\d+) signatures; no suspicious (anomalies detected|findings)\.",
            m => $"{Number(m)} telemetri kaydı ve {Number(m, 2)} imza üzerinden değerlendirildi; şüpheli bulgu yok.");
        Add(@"(\d+) items? warrants? inspection; context and publisher determine actual risk\.",
            m => $"{Number(m)} şüpheli bulgu incelenmeli; gerçek riski bağlam ve yayıncı belirler.");
        Add(@"(\d+) corroborated anomalies detected requiring inspection\.",
            m => $"İnceleme gerektiren {Number(m)} şüpheli bulgu var.");
        Add(@"Review indicators to check: (\d+)\.", m => $"Kontrol edilecek inceleme göstergesi: {Number(m)}.");
        Add(@"Antivirus protection is off\.", _ => "Antivirüs koruması kapalı.");
        Add(@"These checks did not finish: ([^.]+)\.",
            m => $"Tamamlanamayan kontroller: {string.Join("; ", m.Groups[1].Value.Split("; ").Select(t => ShellHelpers.LocalizeSource(t, turkish: true)))}.");
        Add(@"Notices to read: (\d+)\.", m => $"Okunacak bilgi notu: {Number(m)}.");

        return parts.Count == 0 ? null : string.Join(' ', parts);
    }
}
