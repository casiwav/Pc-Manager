using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Fosheptic.Scanner.Analysis;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Scanner.UI;

internal static class ShellHelpers
{
    public static bool TryCopyText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch (COMException)
            {
                Thread.Sleep(25);
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    internal static ProcessStartInfo? BuildOpenInExplorerStartInfo(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var trimmed = path.Trim().Trim('"');
            if (trimmed.Length == 0 || trimmed.Any(char.IsControl)) return null;

            var explorerExe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe");

            var arg = File.Exists(trimmed)
                ? $"/select,{Path.GetFullPath(trimmed)}"
                : (Directory.Exists(trimmed) ? trimmed : Path.GetDirectoryName(trimmed)) is { Length: > 0 } dir && Directory.Exists(dir)
                    ? Path.GetFullPath(dir)
                    : null;

            if (arg is null) return null;

            var psi = new ProcessStartInfo
            {
                FileName = explorerExe,
                UseShellExecute = false
            };
            psi.ArgumentList.Add(arg);
            return psi;
        }
        catch
        {
            // Ignore restricted or malformed paths
        }
        return null;
    }

    public static bool OpenInExplorer(string? path)
    {
        var psi = BuildOpenInExplorerStartInfo(path);
        if (psi is null) return false;
        try
        {
            Process.Start(psi);
            return true;
        }
        catch
        {
            // Ignore shell launch errors on restricted/invalid paths
            return false;
        }
    }

    public static bool OpenHttpsUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return false;
        return OpenAddress(uri.AbsoluteUri);
    }

    /// <summary>For addresses the caller has checked: web pages and Windows Settings pages.</summary>
    internal static bool OpenAddress(string address, Func<string, bool>? openAsUser = null)
    {
        openAsUser ??= static a => OperatingSystem.IsWindows() && SystemTools.UserLauncher.Open(a);
        // The browser should not inherit this app's administrator rights.
        if (openAsUser(address)) return true;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = address,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return $"{bytes} B";
        double val = bytes / 1024.0;
        if (val < 1024) return UiText.Write($"{val:0.0} KB");
        val /= 1024.0;
        if (val < 1024) return UiText.Write($"{val:0.0} MB");
        val /= 1024.0;
        return UiText.Write($"{val:0.00} GB");
    }

    /// <summary>The scan stores these remarks in English; everything else in the field is a company name.</summary>
    public static string DisplayPublisher(string? publisher) => publisher switch
    {
        null or "" => "—",
        "Unverified Publisher" => UiText.Pick("Doğrulanmamış yayıncı", "Unverified publisher"),
        "Broken / Modified Signature" => UiText.Pick("Bozuk ya da değiştirilmiş imza", "Broken or changed signature"),
        "Unverified Chain" => UiText.Pick("Doğrulanmamış imza zinciri", "Unverified signature chain"),
        _ => string.IsNullOrWhiteSpace(publisher) ? "—" : publisher
    };

    public static string FormatDuration(double durationMs)
    {
        if (durationMs <= 0) return UiText.Pick("0,0 sn", "0.0s");
        var seconds = durationMs / 1000.0;
        if (seconds < 60)
            return UiText.Write($"{seconds:0.0}{UiText.Pick(" sn", "s")}");
        var mins = (int)(seconds / 60);
        var rem = seconds % 60;
        return UiText.Pick($"{mins} dk {rem:0} sn", $"{mins}m {rem:0}s");
    }

    /// <summary>One wording for hardware-accelerated GPU scheduling, wherever it is shown.</summary>
    internal static string DescribeHags(SystemTools.HagsState state) => state switch
    {
        { Supported: false } => UiText.Pick("Bu ekran kartı desteklemiyor", "Not supported by this graphics card"),
        { Enabled: true, RestartPending: true } => UiText.Pick("Açıldı, yeniden başlatınca etkili olur", "Turned on, takes effect after a restart"),
        { Enabled: false, RestartPending: true } => UiText.Pick("Kapatıldı, yeniden başlatınca etkili olur", "Turned off, takes effect after a restart"),
        { ByWindows: true } => UiText.Pick("Açık (Windows varsayılanı)", "On (Windows default)"),
        { Enabled: true } => UiText.Pick("Açık", "On"),
        { Enabled: false } => UiText.Pick("Kapalı", "Off"),
        _ => UiText.Pick("Bilinmiyor", "Unknown")
    };

    public static string FormatTimestamp(DateTimeOffset timestamp)
    {
        var local = timestamp.ToLocalTime();
        return local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public static string FormatTimestamp(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "—";
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt))
            return FormatTimestamp(dt);
        return iso;
    }

    public static (string Label, Brush Bg, Brush Border, Brush Fg) GetVerdictVisual(string? verdict)
    {
        var v = (verdict ?? string.Empty).Trim().ToLowerInvariant();
        if (v is "high" or "high-risk" or "high_risk" or "critical" or "suspicious" or "yuksek_risk" or "yüksek risk")
        {
            return (UiText.Pick("Yüksek Risk", "High Risk"),
                BrushOf("#2B1115"), BrushOf("#6B222A"), BrushOf("#FCA5A5"));
        }
        if (v is "action")
        {
            return (UiText.Pick("İşlem Gerekli", "Action Needed"),
                BrushOf("#2B1115"), BrushOf("#6B222A"), BrushOf("#FCA5A5"));
        }
        if (v is "incomplete")
        {
            return (UiText.Pick("Eksik Tarama", "Incomplete Scan"),
                BrushOf("#291E0A"), BrushOf("#614312"), BrushOf("#FCD34D"));
        }
        if (v is "review" or "review_required" or "needs-review" or "needs_review" or "warning" or "medium" or "inceleme")
        {
            return (UiText.Pick("İnceleme Gerekli", "Needs Review"),
                BrushOf("#291E0A"), BrushOf("#614312"), BrushOf("#FCD34D"));
        }
        if (v is "low" or "düşük" or "dusuk" or "low-risk" or "low_risk")
        {
            return (UiText.Pick("Düşük Risk", "Low Risk"),
                BrushOf("#161618"), BrushOf("#2C2C30"), BrushOf("#E4E4E7"));
        }
        return (UiText.Pick("Temiz", "Clean"),
            BrushOf("#161618"), BrushOf("#323236"), BrushOf("#F4F4F5"));
    }

    /// <summary>Translates the canonical (stored) verdict titles for display.</summary>
    public static string LocalizeVerdictTitle(string title) => LocalizeVerdictTitle(title, UiText.IsTurkish);

    public static string LocalizeVerdictTitle(string title, bool turkish) => !turkish ? title : title switch
    {
        "Clean" => "Temiz",
        "Review Recommended" => "İnceleme Önerilir",
        "Action Needed" => "İşlem Gerekli",
        "Incomplete Scan" => "Eksik Tarama",
        _ => title
    };

    /// <summary>The one-line verdict explanation; the stored summary is English only.</summary>
    public static string LocalizeVerdictSummary(string summary, int evidenceCount, int suspiciousCount, bool turkish) =>
        !turkish
            ? summary
            : VerdictText.ToTurkish(summary) ??
              $"{evidenceCount} telemetri kaydı ve {ForensicIntelDb.AllSignatures.Count} imza üzerinden değerlendirildi; {(suspiciousCount == 0 ? "şüpheli anomali tespit edilmedi" : $"{suspiciousCount} şüpheli bulgu incelenmeli")}.";

    /// <summary>Collector names are stored in English; translate them for display.</summary>
    public static string LocalizeSource(string title) => LocalizeSource(title, UiText.IsTurkish);

    public static string LocalizeSource(string title, bool turkish) => !turkish ? title : title switch
    {
        "Running Processes & Modules" => "Çalışan İşlemler ve Modüller",
        "User-Space & Startup Files" => "Kullanıcı ve Başlangıç Dosyaları",
        "Windows Prefetch" => "Windows Prefetch",
        "Application Crash Events" => "Uygulama Çökme Olayları",
        "Microsoft Defender Status" => "Microsoft Defender Durumu",
        "Windows Security Posture" => "Windows Güvenlik Durumu",
        "BAM / DAM Execution Records" => "BAM / DAM Çalıştırma Kayıtları",
        "USB Device History" => "USB Aygıt Geçmişi",
        "Startup & Autoruns" => "Başlangıç ve Otomatik Çalışanlar",
        "PowerShell Telemetry" => "PowerShell Kayıtları",
        "NTFS USN File Journal" => "NTFS USN Dosya Günlüğü",
        "Downloads, Desktop & Temp" => "İndirilenler, Masaüstü ve Temp",
        "Cleanup Tools & Kernel Drivers" => "Temizleme Araçları ve Sürücüler",
        "Event Log Clear Audit" => "Olay Günlüğü Silme Denetimi",
        "Removable Drive File Activity" => "Çıkarılabilir Sürücü Etkinliği",
        "Amcache Application Inventory" => "Amcache Uygulama Envanteri",
        "ShimCache Execution History" => "ShimCache Çalıştırma Geçmişi",
        "UserAssist Execution History" => "UserAssist Çalıştırma Geçmişi",
        "Network Connections" => "Ağ Bağlantıları",
        "Loaded Kernel Drivers" => "Yüklü Çekirdek Sürücüleri",
        _ => title
    };

    public static string LocalizeProvenance(string label) => !UiText.IsTurkish ? label : label switch
    {
        "Running Process" => "Çalışan İşlem",
        "Loaded Process Module" => "Yüklü İşlem Modülü",
        "File System" => "Dosya Sistemi",
        "User Startup Folder" => "Kullanıcı Başlangıç Klasörü",
        "Local Programs" => "Yerel Programlar",
        _ => label
    };

    public static string LocalizeFileCategory(LargeFileCategory category) => category switch
    {
        LargeFileCategory.Videos => UiText.Pick("Video", "Videos"),
        LargeFileCategory.Archives => UiText.Pick("Arşiv", "Archives"),
        LargeFileCategory.DiskImages => UiText.Pick("Disk kalıbı", "Disk images"),
        LargeFileCategory.Installers => UiText.Pick("Kurulum", "Installers"),
        LargeFileCategory.Documents => UiText.Pick("Belge", "Documents"),
        LargeFileCategory.Images => UiText.Pick("Görsel", "Images"),
        LargeFileCategory.Audio => UiText.Pick("Ses", "Audio"),
        LargeFileCategory.CodeAndData => UiText.Pick("Kod ve veri", "Code & data"),
        _ => UiText.Pick("Diğer", "Other")
    };

    public static string LocalizeSignature(string? label) => !UiText.IsTurkish ? label ?? "—" : label switch
    {
        null or "" => "—",
        "Unrecorded" => "Kaydedilmemiş",
        "Unsigned" or "unsigned" => "İmzasız",
        "Trusted Signature" or "trusted-offline" => "Güvenilir İmza",
        "Untrusted Chain" or "untrusted-offline" => "Güvenilmeyen Zincir",
        "Digest Mismatch" or "digest-mismatch" => "Özet Uyuşmazlığı",
        "Unavailable" or "unavailable" => "Alınamadı",
        "Signed" or "signed" => "İmzalı",
        _ => label
    };

    /// <summary>A process whose file could not be read was not checked, which is not the same as "unsigned".</summary>
    internal static (string Label, Brush Bg, Brush Border, Brush Fg) ProcessVisual(Analysis.FileClassification classification, string? path) =>
        string.IsNullOrWhiteSpace(path) && classification == Analysis.FileClassification.UnsignedSoftware
            ? GetSeverityVisual("info") with { Label = UiText.Pick("Okunamadı", "Not readable") }
            : GetClassificationVisual(classification.ToString());

    public static (string Label, Brush Bg, Brush Border, Brush Fg) GetSeverityVisual(string? severity)
    {
        var s = (severity ?? string.Empty).Trim().ToLowerInvariant();
        return s switch
        {
            "critical" or "kritik" => (UiText.Pick("KRİTİK", "CRITICAL"), BrushOf("#361016"), BrushOf("#8C2533"), BrushOf("#FDA4AF")),
            "high" or "yüksek" or "yuksek" => (UiText.Pick("YÜKSEK", "HIGH"), BrushOf("#2B1115"), BrushOf("#6B222A"), BrushOf("#FCA5A5")),
            "medium" or "orta" or "review" or "warning" => (UiText.Pick("ORTA", "MEDIUM"), BrushOf("#291E0A"), BrushOf("#614312"), BrushOf("#FCD34D")),
            "low" or "düşük" or "dusuk" => (UiText.Pick("DÜŞÜK", "LOW"), BrushOf("#161618"), BrushOf("#2C2C30"), BrushOf("#E4E4E7")),
            _ => (UiText.Pick("BİLGİ", "INFO"), BrushOf("#141416"), BrushOf("#323236"), BrushOf("#D4D4D4"))
        };
    }

    public static (string Label, Brush Bg, Brush Border, Brush Fg) GetClassificationVisual(string? classification)
    {
        var c = (classification ?? string.Empty).Trim().ToLowerInvariant();
        return c switch
        {
            "windowsos" or "ossystem" or "os_system" or "windows" => (UiText.Pick("Windows / OS", "Verified Windows OS"), BrushOf("#141416"), BrushOf("#2C2C30"), BrushOf("#A3A3A3")),
            "trustedthirdparty" or "trustedvendor" or "trusted_vendor" or "trusted" => (UiText.Pick("Güvenilir 3. Parti", "Trusted 3rd-Party"), BrushOf("#161618"), BrushOf("#323236"), BrushOf("#F4F4F5")),
            "unsignedsoftware" or "unsigned_software" or "unsigned" => (UiText.Pick("İmzasız", "Unsigned"), BrushOf("#291E0A"), BrushOf("#614312"), BrushOf("#FCD34D")),
            "notchecked" => (UiText.Pick("Kontrol edilmedi", "Not checked"), BrushOf("#141416"), BrushOf("#323236"), BrushOf("#A3A3A3")),
            "systemutility" or "system_utility" or "utility" => (UiText.Pick("Sistem Aracı", "System Tool"), BrushOf("#161618"), BrushOf("#2C2C30"), BrushOf("#E4E4E7")),
            "suspicious" or "anomalous" => (UiText.Pick("Şüpheli / Anomali", "Suspicious"), BrushOf("#2B1115"), BrushOf("#6B222A"), BrushOf("#FCA5A5")),
            _ => (UiText.Pick("Bilinmiyor", "Unknown"), BrushOf("#141416"), BrushOf("#323236"), BrushOf("#D4D4D4"))
        };
    }

    public static (string Label, Brush Bg, Brush Border, Brush Fg) GetCollectorStatusVisual(string? status)
    {
        var s = (status ?? string.Empty).Trim().ToLowerInvariant();
        return s switch
        {
            "ok" or "collected" or "complete" or "completed" => (UiText.Pick("Tamam", "OK"), BrushOf("#161618"), BrushOf("#323236"), BrushOf("#F4F4F5")),
            "absent" or "none" or "empty" => (UiText.Pick("Kayıt Yok", "No Records"), BrushOf("#141416"), BrushOf("#2A2A2E"), BrushOf("#A3A3A3")),
            "partial" or "degraded" or "limited" => (UiText.Pick("Kısmi", "Partial"), BrushOf("#291E0A"), BrushOf("#614312"), BrushOf("#FCD34D")),
            "skipped" or "unavailable" or "restricted" => (UiText.Pick("Atlandı", "Skipped"), BrushOf("#141416"), BrushOf("#323236"), BrushOf("#A3A3A3")),
            _ => (UiText.Pick("Hata", "Error"), BrushOf("#2B1115"), BrushOf("#6B222A"), BrushOf("#FCA5A5"))
        };
    }

    private static SolidColorBrush BrushOf(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
