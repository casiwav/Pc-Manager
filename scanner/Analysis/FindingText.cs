using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.Analysis;

/// <summary>
/// Titles and descriptions of scan findings. Reports keep them in English, so saved and shared scans stay
/// comparable; <see cref="Localize"/> translates them only for display.
/// </summary>
internal static partial class FindingText
{
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.Ordinal);

    internal static string Localize(string? text) => Localize(text, UiText.IsTurkish);

    internal static string Localize(string? text, bool turkish)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return turkish ? ToTurkish(text) ?? text : text;
    }

    /// <summary>Returns null when the text is not one of the known sentences.</summary>
    internal static string? ToTurkish(string text)
    {
        if (Turkish.TryGetValue(text, out var exact)) return exact;
        if (Cache.TryGetValue(text, out var cached)) return cached;

        var translated = FromPattern(text) ?? FromSentences(text);
        if (translated is not null && Cache.Count < 4096) Cache[text] = translated;
        return translated;
    }

    private static string? FromPattern(string text)
    {
        foreach (var (pattern, turkish) in Patterns)
        {
            var match = pattern.Match(text);
            if (match.Success)
                return string.Format(CultureInfo.InvariantCulture, turkish,
                    [.. match.Groups.Cast<Group>().Select(g => (object)g.Value)]);
        }

        // "File (Publisher) — reason": keep the name, translate the reason.
        var dash = text.LastIndexOf(" — ", StringComparison.Ordinal);
        while (dash > 0)
        {
            var reason = text[(dash + 3)..];
            if ((Turkish.TryGetValue(reason, out var known) ? known : FromPattern(reason)) is { } translated)
                return $"{text[..dash]} — {translated}";
            dash = text.LastIndexOf(" — ", dash - 1, StringComparison.Ordinal);
        }
        return null;
    }

    // Collector notes are several fixed sentences in a row.
    private static string? FromSentences(string text)
    {
        var parts = SentenceBreak().Split(text);
        if (parts.Length < 2) return null;
        var any = false;
        for (var i = 0; i < parts.Length; i++)
        {
            if (!Turkish.TryGetValue(parts[i], out var known)) continue;
            parts[i] = known;
            any = true;
        }
        return any ? string.Join(' ', parts) : null;
    }

    [GeneratedRegex(@"(?<=\.) (?=[A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceBreak();

    private static (Regex, string) P(string pattern, string turkish) =>
        (new Regex($"^{pattern}$", RegexOptions.CultureInvariant | RegexOptions.Singleline), turkish);

    private static readonly (Regex Pattern, string Turkish)[] Patterns =
    [
        // Titles
        P(@"OEM hardware monitoring driver \((.*)\)", "Üretici donanım izleme sürücüsü ({1})"),
        P(@"System / developer utility \((.*)\)", "Sistem veya geliştirici aracı ({1})"),
        P(@"High-risk injection/tamper tool trace \((.*)\)", "Yüksek riskli enjeksiyon/müdahale aracı izi ({1})"),
        P(@"Signed binary digest mismatch \((.*)\)", "İmzalı dosyanın içeriği değişmiş ({1})"),
        P(@"Signed Binary Integrity Mismatch \((.*)\)", "İmzalı dosyanın bütünlüğü bozuk ({1})"),
        P(@"Tampered module loaded in running process \((.*)\)", "Çalışan işleme değiştirilmiş modül yüklenmiş ({1})"),
        P(@"DLL Proxy / Export Hijack \((.*)\)", "Vekil (proxy) DLL ({1})"),
        P(@"Unsigned Loaded Kernel Driver \((.*)\)", "İmzasız yüklü çekirdek sürücüsü ({1})"),
        P(@"Unsigned PE With High-Risk Imports \((.*)\)", "Yüksek riskli işlevler kullanan imzasız program ({1})"),

        // Indicator descriptions
        P(@"(.*) did not pass offline Authenticode trust verification\. Review its publisher and source location\.",
            "{1} çevrimdışı imza doğrulamasından geçemedi. Yayıncısına ve konumuna bakın."),
        P(@"(.*) has no Authenticode signature and resides in .*\. Unsigned tools are informational unless paired with behavioral anomalies\.",
            "{1} imzasız. Tek başına imzasız olmak bir tehlike göstermez; şüpheli davranışla birlikteyse inceleyin."),
        P(@"(\d+) programs or modules are in the temporary folder, for example (.*)\. Setups and updates often unpack files there\.",
            "Geçici klasörde {1} program veya modül var, örneğin {2}. Kurulumlar ve güncellemeler dosyalarını sık sık oraya açar."),
        P(@"(\d+) program files were deleted or renamed, for example (.*)\. Updates and cleaning do this every day\.",
            "{1} program dosyası silinmiş veya yeniden adlandırılmış, örneğin {2}. Güncellemeler ve temizlik bunu her gün yapar."),
        P(@"Windows still remembers (\d+) programs that ran, for example (.*)\. This is normal and says nothing bad about them\.",
            "Windows çalıştırılmış {1} programı hâlâ hatırlıyor, örneğin {2}. Bu olağandır, onlar hakkında kötü bir şey söylemez."),
        P(@"(\d+) programs or scripts in the temporary folder have no signature, for example (.*)\. Setups and developer tools leave such files behind\.",
            "Geçici klasörde {1} imzasız program veya betik var, örneğin {2}. Kurulumlar ve geliştirme araçları böyle dosyalar bırakır."),
        P(@"(.*) reported disabled during scan; another security suite may be managing protection\.",
            "{1} tarama sırasında kapalı göründü; korumayı başka bir güvenlik yazılımı yönetiyor olabilir."),
        P(@"(.*): offline Authenticode verification reported a hash mismatch between the binary on disk and its embedded signature\.",
            "{1}: diskteki dosya, içindeki imzayla uyuşmuyor."),
        P(@"Crash log (.*) referenced module (.*), which also appears among unverified user-space files\.",
            "{1} çökme kaydı {2} modülünü gösteriyor; bu ad doğrulanmamış dosyalar arasında da var."),
        P(@"Unexpected branch/hook prologue bytes detected at ntdll\.dll!(.*)\. Security products .* verify loaded modules\.",
            "ntdll.dll!{1} işlevinin başında beklenmeyen baytlar var. Antivirüsler ve oyun içi katmanlar da bunu yapabilir; yüklü modülleri kontrol edin."),
        P(@"Prefetch execution record found for (.*)\. Routine disk/privacy maintenance tools are informational unless paired with tampering\.",
            "{1} çalıştırılmış (Prefetch kaydı). Olağan temizlik araçları, müdahale izi yoksa bilgi amaçlıdır."),
        P(@"(.*) is listed among installed applications\.", "{1} kurulu uygulamalar arasında."),
        P(@"(.*) \(Windows telemetry/diagnostic service\) was stopped during scan\. Maintenance or admin policy can also stop services\.",
            "{1} (Windows tanılama hizmeti) tarama sırasında durmuştu. Bakım veya yönetici ilkesi de hizmetleri durdurabilir."),
        P(@"(.*) \(Windows telemetry/diagnostic service\) restarted recently after boot\.",
            "{1} (Windows tanılama hizmeti) açılıştan sonra yeniden başlatılmış."),
        P(@"Validly signed OEM hardware monitoring/sensor driver (.*) in standard location \((.*)\)\.",
            "Standart konumda, geçerli imzalı donanım izleme sürücüsü {1} ({2})."),
        P(@"Service registry trace matched known BYOVD / driver loader pattern for (.*)\. Hardware monitoring software can also install kernel drivers\.",
            "Hizmet kayıtlarındaki {1}, açığı bilinen sürücü kalıbıyla eşleşti. Donanım izleme yazılımları da çekirdek sürücüsü kurabilir."),
        P(@"Recent Items shortcut points to executable (.*) on removable media\.",
            "Son Öğeler'deki bir kısayol, çıkarılabilir sürücüdeki {1} programını gösteriyor."),
        P(@"NTFS USN journal recorded delete or rename for (.*)\. Software updates or cleanup routinely generate USN events\.",
            "{1} silinmiş veya yeniden adlandırılmış. Güncellemeler ve temizlik bu kayıtları sık sık oluşturur."),
        P(@"Executable/module \((.*)\) observed in temporary folder\. Installers and updaters commonly extract binaries to Temp\.",
            "Geçici klasörde program veya modül var ({1}). Kurulum ve güncelleme programları dosyalarını sık sık Temp'e çıkarır."),
        P(@"Recycle Bin \(\$I\) metadata recorded deletion of (.*)\.", "{1} silinmiş ve Geri Dönüşüm Kutusu'nda kaydı var."),
        P(@"(\d+) deleted programs or scripts are in the Recycle Bin, for example (.*)\. This is normal after removing files\.",
            "Geri Dönüşüm Kutusu'nda {1} silinmiş program veya betik var, örneğin {2}. Dosya sildikten sonra bu olağandır."),
        P(@"Module (.*) is loaded outside the process root and Windows System folders \((.*)\)\.",
            "{1} modülü, programın kendi klasörü ve Windows klasörleri dışından yüklenmiş ({2})."),
        P(@"(.*) was unpacked to Temp by a Bun based program \((.*)\)\. Such programs do this at every start\.",
            "{1}, Bun tabanlı bir program tarafından Temp'e çıkarılmış ({2}). Bu programlar bunu her açılışta yapar."),
        P(@"Private executable memory/PE region without a backing disk image observed in (.*?) \((.*)\)\.",
            "{1} içinde diskte karşılığı olmayan çalıştırılabilir bellek bölgesi görüldü ({2})."),
        P(@"Window for (.*?) uses display affinity exclusion flags \((.*)\)\.",
            "{1} penceresi ekran kaydından gizleniyor ({2})."),
        P(@"Process (.*?) triggered path staging, system name masquerading, or high-risk tool detection \((.*)\)\.",
            "{1} işlemi şüpheli konum, sistem adı taklidi veya yüksek riskli araç kuralına takıldı ({2})."),
        P(@"Windows DNS cache contained watchlisted domain (.*)\.", "Windows DNS önbelleğinde izleme listesindeki {1} alan adı var."),
        P(@"Windows service telemetry retained execution reference for (.*?) \((.*)\)\.",
            "Windows hizmet kayıtlarında {1} için çalıştırma izi var ({2})."),
        P(@"Unsigned binary (.*) matched static heuristic pattern \((.*)\) at (.*)\.",
            "İmzasız {1} dosyası şüpheli bir kalıpla ({2}) eşleşti: {3}."),
        P(@"Unsigned file (.*) has packed sections or high entropy \((.*)\)\. Verify origin and publisher\.",
            "İmzasız {1} dosyası paketlenmiş veya sıkıştırılmış ({2}). Kaynağını ve yayıncısını doğrulayın."),
        P(@"Microsoft Defender scan exclusion configured \((.*)\)\.", "Microsoft Defender taramasında hariç tutulan öğe var ({1})."),
        P(@"PCIe/hardware inventory includes FPGA/DMA bridge identifier \((.*?)\) \((.*)\)\.",
            "Donanım listesinde FPGA/DMA köprüsü kimliği var ({1}) ({2})."),
        P(@"Input device stack contains non-default filter driver \((.*?)\) \((.*)\)\.",
            "Klavye/fare sürücüleri arasında varsayılan olmayan bir filtre sürücüsü var ({1}) ({2})."),
        P(@"Kernel service/driver (.*?) installed outside System32\\drivers within last 7 days \((.*)\)\.",
            "{1} çekirdek sürücüsü son 7 günde System32\\drivers dışına kurulmuş ({2})."),
        P(@"Signed module (.*) showed digest mismatch or in-memory \.text section patch \((.*)\) at (.*)\.",
            "İmzalı {1} modülünün disk veya bellek içeriği değişmiş ({2}): {3}."),
        P(@"Module (.*) exhibited DLL proxy forwarding or companion tamper indicators \((.*)\) at (.*)\.",
            "{1} modülünde vekil DLL veya müdahale belirtisi var ({2}): {3}."),
        P(@"Process (.*?) holds a large unbacked private RWX memory allocation \((.*)\)\.",
            "{1} işleminde diskte karşılığı olmayan büyük bir yazılabilir ve çalıştırılabilir bellek bölgesi var ({2})."),
        P(@"Loaded kernel driver (.*?) failed offline Authenticode signature checks \((.*)\)\.",
            "Yüklü {1} çekirdek sürücüsü çevrimdışı imza denetiminden geçemedi ({2})."),
        P(@"Unsigned PE binary (.*) imports sensitive API combinations \((.*)\) at (.*)\.",
            "İmzasız {1} programı hassas Windows işlevlerini birlikte kullanıyor ({2}): {3}."),
        P(@"(.*) was changed on disk \((.*)\) and a file with this name fails trust checks\.",
            "{1} diskte değişmiş ({2}) ve bu addaki bir dosya güven denetiminden geçemiyor."),
        P(@"(\d+) program file changes? (?:was|were) recorded\. This is normal during updates\.",
            "{1} program dosyası değişikliği kaydedilmiş. Güncellemeler sırasında bu olağandır."),
        P(@"(.*) observed ""(.*)"" matching (.*)\. Admin, debugging, reverse-engineering, and network tools are informational unless tampered\.",
            "\"{2}\" adı {3} ile eşleşti. Yönetim, hata ayıklama ve ağ araçları, değiştirilmemişse bilgi amaçlıdır."),
        P(@"(.*) observed ""(.*)"" matching (.*)\. Verify path and user intent\.",
            "\"{2}\" adı {3} ile eşleşti. Dosyanın yolunu ve bilerek kullanılıp kullanılmadığını kontrol edin."),
        P(@"PowerShell telemetry recorded an execution policy change(.*)\.", "PowerShell çalıştırma ilkesi değiştirilmiş{1}."),
        P(@"PowerShell telemetry recorded a command disabling security protection(.*)\.",
            "Güvenlik korumasını kapatan bir PowerShell komutu kaydedilmiş{1}."),
        P(@"PowerShell telemetry recorded an event log clearing pattern(.*)\.", "Olay günlüğünü silen bir PowerShell komutu kaydedilmiş{1}."),
        P(@"PowerShell telemetry recorded remote download/execution syntax(.*)\.", "İndirip çalıştıran bir PowerShell komutu kaydedilmiş{1}."),
        P(@"Encoded PowerShell command syntax recorded(.*); installers and admin scripts may also use -EncodedCommand\.",
            "Kodlanmış bir PowerShell komutu kaydedilmiş{1}; kurulum programları ve yönetici betikleri de -EncodedCommand kullanabilir."),
        P(@"PSReadLine history includes protection or event/USN log command(.*)\.",
            "PowerShell komut geçmişinde koruma, olay günlüğü veya USN komutu var{1}."),
        P(@"PSReadLine history includes web transfer or dynamic execution command(.*)\.",
            "PowerShell komut geçmişinde indirme veya dinamik çalıştırma komutu var{1}."),

        // Triage details and classification reasons
        P(@"(.*) device recorded\.", "{1} aygıtı kaydedilmiş."),
        P(@"(.*?) failed offline Authenticode digest verification \((.*)\)\.", "{1} çevrimdışı imza özeti denetiminden geçemedi ({2})."),
        P(@"(.*?) loaded with invalid signature digest \((.*)\)\.", "{1} geçersiz imza özetiyle yüklenmiş ({2})."),
        P(@"Matched known BYOVD driver trace\.", "Açığı bilinen bir sürücüyle eşleşti."),
        P(@"Unsigned binary matched suspicious static indicator rules\.", "İmzasız dosya şüpheli içerik kurallarıyla eşleşti."),
        P(@"Unsigned staging executable combines packer/entropy with risk indicators\.",
            "Geçici klasördeki imzasız program hem paketlenmiş hem de risk belirtileri taşıyor."),
        P(@"(.*) imports high-risk Win32 APIs in staging path\.", "{1}, geçici klasörde yüksek riskli Windows işlevleri kullanıyor."),
        P(@"Inline hook prologue detected in ntdll\.dll export\.", "ntdll.dll işlevinde araya girme (hook) bulundu."),
        P(@"Private executable PE/RWX memory without backing disk file\.", "Diskte karşılığı olmayan çalıştırılabilir bellek."),
        P(@"Hardware FPGA/DMA bridge detected\.", "FPGA/DMA donanım köprüsü bulundu."),
        P(@"Process masquerades system binary name\.", "İşlem, bir sistem dosyasının adını taklit ediyor."),
        P(@"(.*) failed disk/memory integrity check\.", "{1} disk/bellek bütünlük denetiminden geçemedi."),
        P(@"(.*) exhibited proxy/hijack indicators\.", "{1} vekil DLL belirtileri gösterdi."),
        P(@"(.*) loaded without valid Authenticode signature\.", "{1} geçerli imza olmadan yüklenmiş."),
        P(@"Matched system/admin utility \((.*)\) without tamper anomalies\.", "Sistem veya yönetici aracıyla eşleşti ({1}); müdahale belirtisi yok."),
        P(@"Recognized system/admin utility \((.*)\)\.", "Tanınan sistem veya yönetici aracı ({1})."),
        P(@"Matched '(.*)' \((.*)\)\.", "'{1}' ile eşleşti ({2})."),
        P(@"(?!.* — )System or hardware utility \((.*)\) — usually safe to keep\.", "Sistem veya donanım aracı ({1}); genelde kalması güvenlidir."),
        P(@"(.*) — System or hardware utility \((.*)\) — usually safe to keep\.", "{1} — Sistem veya donanım aracı ({2}); genelde kalması güvenlidir."),
        P(@"Safe Windows operating system file \((.*)\)\. Do not delete\.", "Güvenli Windows sistem dosyası ({1}). Silmeyin."),
        P(@"Safe Windows operating system file \((.*)\)\.", "Güvenli Windows sistem dosyası ({1})."),
        P(@"Safe Windows operating system file\.", "Güvenli Windows sistem dosyası."),
        P(@"Broken digital signature — file contents do not match its embedded publisher signature\.",
            "Bozuk dijital imza: dosyanın içeriği yayıncının imzasıyla uyuşmuyor."),
        P(@"(.*) — Broken digital signature — file contents do not match its embedded publisher signature\.",
            "{1} — Bozuk dijital imza: dosyanın içeriği yayıncının imzasıyla uyuşmuyor."),
        P(@"Signed system or hardware tool \((.*)\) — usually safe\.", "İmzalı sistem veya donanım aracı ({1}); genelde güvenlidir."),
        P(@"(.*) — Signed system or hardware tool \((.*)\) — usually safe\.", "{1} — İmzalı sistem veya donanım aracı ({2}); genelde güvenlidir."),
        P(@"Verified signed application from (.*) — safe to keep\.", "{1} tarafından imzalanmış, doğrulanmış uygulama; kalması güvenlidir."),
        P(@"(.*) — Verified signed application from (.*) — safe to keep\.", "{1} — {2} tarafından imzalanmış, doğrulanmış uygulama; kalması güvenlidir."),
        P(@"Unverified low-level Windows driver \(\.sys\) outside standard folders\.",
            "Standart klasörlerin dışında, doğrulanmamış düşük seviyeli Windows sürücüsü (.sys)."),
        P(@"Unverified file in a staging folder combines packing/high entropy with process-injection APIs \((.*)\)\.",
            "Geçici klasördeki doğrulanmamış dosya hem paketlenmiş hem de işlem enjeksiyonu işlevleri kullanıyor ({1})."),
        P(@"Unverified file in a staging folder matched explicit high-risk strings \((.*)\)\.",
            "Geçici klasördeki doğrulanmamış dosya yüksek riskli metinlerle eşleşti ({1})."),
        P(@"Matched system or hardware utility \((.*)\) — usually safe\.", "Sistem veya donanım aracıyla eşleşti ({1}); genelde güvenlidir."),
        P(@"(.*) — Matched system or hardware utility \((.*)\) — usually safe\.", "{1} — Sistem veya donanım aracıyla eşleşti ({2}); genelde güvenlidir."),
        P(@"Verified application \((.*)\) — kept by your allowlist\.", "Doğrulanmış uygulama ({1}); izin listenizde."),
        P(@"(.*) — Verified application \((.*)\) — kept by your allowlist\.", "{1} — Doğrulanmış uygulama ({2}); izin listenizde."),
        P(@"Allowed by your local allowlist rule\.", "İzin listenizdeki bir kural bu dosyaya izin veriyor."),
        P(@"Safe verified application signed by (.*)\.", "{1} tarafından imzalanmış, doğrulanmış güvenli uygulama."),
        P(@"Unverified file inside a standard application folder — not necessarily dangerous; only delete if you don't recognize it\.",
            "Standart uygulama klasöründe doğrulanmamış dosya; tehlikeli olması gerekmez, yalnızca tanımıyorsanız silin."),
        P(@"(.*) — Unverified file inside a standard application folder — not necessarily dangerous; only delete if you don't recognize it\.",
            "{1} — Standart uygulama klasöründe doğrulanmamış dosya; tehlikeli olması gerekmez, yalnızca tanımıyorsanız silin."),
        P(@"Unverified user file — not necessarily dangerous; only delete if you don't recognize it\.",
            "Doğrulanmamış kullanıcı dosyası; tehlikeli olması gerekmez, yalnızca tanımıyorsanız silin."),
        P(@"(.*) — Unverified user file — not necessarily dangerous; only delete if you don't recognize it\.",
            "{1} — Doğrulanmamış kullanıcı dosyası; tehlikeli olması gerekmez, yalnızca tanımıyorsanız silin."),
        P(@"Signature chain could not be verified offline; only delete if you don't recognize it\.",
            "İmza zinciri çevrimdışı doğrulanamadı; yalnızca tanımıyorsanız silin."),
        P(@"Informational item with no tamper indicators detected\.", "Müdahale belirtisi olmayan, bilgi amaçlı kayıt.")
    ];
}
