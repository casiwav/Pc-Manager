using System.Diagnostics;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.UI;
using Fosheptic.Wire;

namespace Fosheptic.Scanner;

internal enum ScanStage { Scanning, Analyzing, Completed }

internal sealed record ScanProgress(int Percent, string Message, ScanStage Stage);

internal static class ScanRunner
{
    internal static async Task<StoredScanRecord> RunAsync(
        Action<ScanProgress>? progress,
        CancellationToken token,
        LocalScanStore? store = null)
    {
        var sw = Stopwatch.StartNew();
        progress?.Invoke(new(2, UiText.Pick("Windows sistem taraması hazırlanıyor...", "Preparing Windows system scan..."), ScanStage.Scanning));

        var total = Scope.ExtendedCollectors.Count;

        Task CollectorProgress(int count)
        {
            var message = count switch
            {
                1 => UiText.Pick("Çalışan işlemler ve yüklü modüller inceleniyor", "Inspecting running processes & loaded modules"),
                2 => UiText.Pick("Kullanıcı alanı ve başlangıç programları taranıyor", "Scanning user-space & startup executables"),
                3 => UiText.Pick("Windows Prefetch çalıştırma geçmişi analiz ediliyor", "Analyzing Windows Prefetch execution history"),
                4 => UiText.Pick("Uygulama ve WER çökme olayları denetleniyor", "Auditing Application & WER crash events"),
                5 => UiText.Pick("Microsoft Defender durumu ve dışlamaları denetleniyor", "Checking Microsoft Defender status & exclusions"),
                6 => UiText.Pick("Windows güvenlik durumu denetleniyor", "Auditing Windows security posture"),
                7 => UiText.Pick("BAM / DAM çalıştırma kayıtları okunuyor", "Reading BAM / DAM execution records"),
                8 => UiText.Pick("USB aygıt geçmişi inceleniyor", "Inspecting USB device history"),
                9 => UiText.Pick("Başlangıç ve Autoruns kayıtları taranıyor", "Scanning startup & Autoruns entries"),
                10 => UiText.Pick("PowerShell günlükleri ve komut geçmişi analiz ediliyor", "Analyzing PowerShell logs & command history"),
                11 => UiText.Pick("NTFS USN dosya değişiklik günlüğü okunuyor", "Reading NTFS USN file change journal"),
                12 => UiText.Pick("İndirilenler, Masaüstü ve Temp klasörleri taranıyor", "Scanning Downloads, Desktop & Temp folders"),
                13 => UiText.Pick("Sistem temizleme araçları ve çekirdek sürücüleri denetleniyor", "Checking system cleanup tools & kernel drivers"),
                14 => UiText.Pick("Windows olay günlüğü silme kayıtları denetleniyor", "Auditing Windows event log clear records"),
                15 => UiText.Pick("Çıkarılabilir sürücü dosya etkinliği inceleniyor", "Inspecting removable drive file activity"),
                16 => UiText.Pick("Amcache uygulama envanteri okunuyor", "Reading Amcache application inventory"),
                17 => UiText.Pick("ShimCache çalıştırma geçmişi okunuyor", "Reading ShimCache execution history"),
                18 => UiText.Pick("UserAssist çalıştırma izi tamamlanıyor", "Finalizing UserAssist execution trace"),
                19 => UiText.Pick("Ağ bağlantıları listelendi", "Network connections listed"),
                _ => UiText.Pick("Yüklü çekirdek sürücüleri denetlendi", "Loaded kernel drivers checked")
            };
            var percent = 14 + 78 * Math.Clamp(count, 0, total) / Math.Max(1, total);
            progress?.Invoke(new(percent, message, ScanStage.Scanning));
            return Task.CompletedTask;
        }

        var report = await new QuickScan().Collect(
            CollectorProgress,
            token,
            (pct, msg) => progress?.Invoke(new(pct, LocalizeStage(msg), ScanStage.Scanning)));

        token.ThrowIfCancellationRequested();

        progress?.Invoke(new(95, UiText.Pick("Dosya sınıflandırması ve anomali analizi yapılıyor...", "Running file classification & anomaly analysis..."), ScanStage.Analyzing));
        var (analysis, triage) = await Task.Run(() =>
        {
            var a = EvidenceAnalysis.Create(report);
            var t = SmartTriage.Evaluate(report, a);
            return (a, t);
        }, token);

        token.ThrowIfCancellationRequested();

        progress?.Invoke(new(98, UiText.Pick("Tarama sonuçları yerel olarak kaydediliyor...", "Saving scan results locally..."), ScanStage.Analyzing));
        sw.Stop();
        var targetStore = store ?? new LocalScanStore();
        var saved = await Task.Run(() =>
            targetStore.Save(report, analysis, sw.Elapsed.TotalMilliseconds, triage.RiskScore, SmartTriage.CanonicalVerdict(triage, analysis), triage.VerdictLabel, triage.VerdictSummary),
            token);

        progress?.Invoke(new(100, UiText.Pick("Tarama tamamlandı.", "Scan completed."), ScanStage.Completed));
        return saved;
    }

    /// <summary>Translates the live stage messages raised from inside the collectors.</summary>
    internal static string LocalizeStage(string message) => message switch
    {
        "Inspecting active Windows & user processes" => UiText.Pick("Etkin Windows ve kullanıcı işlemleri inceleniyor", message),
        "Inspecting window overlays & DNS resolver cache" => UiText.Pick("Pencere katmanları ve DNS çözümleyici önbelleği inceleniyor", message),
        "Checking Windows service memory telemetry" => UiText.Pick("Windows servis belleği verileri denetleniyor", message),
        "Verifying binary & module integrity" => UiText.Pick("Program ve modül bütünlüğü doğrulanıyor", message),
        _ => message
    };
}
