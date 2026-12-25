using Fosheptic.Scanner.Analysis;

namespace Fosheptic.Scanner.UI;

/// <summary>Says in plain words what a game still needs on this PC.</summary>
internal static class AntiCheatText
{
    internal static string Game(string target) => target switch
    {
        "Vanguard" => "Valorant, LoL (Vanguard)",
        "FACEIT" => "FACEIT",
        "EA Javelin" => "Battlefield 6 (EA Javelin)",
        "Ricochet" => "Call of Duty (Ricochet)",
        "EAC" => "Fortnite, Apex (EAC)",
        "BattlEye" => "PUBG, R6 Siege (BattlEye)",
        _ => target
    };

    /// <summary>What the game does not start without.</summary>
    internal static string Missing(AntiCheatTargetChecklist list)
    {
        var failed = list.Checks.Where(c => c.IsRequired && c.Status == "Fail").Select(Need).ToList();
        var unknown = list.Checks.Where(c => c.IsRequired && c.Status == "Warn").ToList();
        if (failed.Count > 0) return UiText.Join(", ", failed);
        return unknown.Count > 0
            ? UiText.Pick("Açılış ayarları okunamadı", "Boot settings could not be read")
            : UiText.Pick("Eksik yok", "Nothing is missing");
    }

    /// <summary>What only some players are asked for. Memory integrity can cost speed, so it is not advised to everyone.</summary>
    internal static string Optional(AntiCheatTargetChecklist list) => list.TargetName is "Vanguard" or "FACEIT"
        ? UiText.Join(", ", list.Checks.Where(c => c.Status != "Pass" && (c.Id is "hvci-vbs" or "kernel-dma")).Select(Need))
        : string.Empty;

    private static string Need(AntiCheatCheckItem check) => check.Id switch
    {
        "bcd-testsigning" => UiText.Pick("test imzası modunu kapat", "turn off test signing mode"),
        "bcd-nointegritychecks" => UiText.Pick("sürücü imza denetimini aç", "turn on driver signature checks"),
        "bcd-debug" => UiText.Pick("çekirdek hata ayıklamasını kapat", "turn off kernel debugging"),
        "secure-boot" => UiText.Pick("Güvenli Önyükleme'yi aç (BIOS)", "turn on Secure Boot (BIOS)"),
        "tpm-20" => UiText.Pick("TPM 2.0'ı aç (BIOS)", "turn on TPM 2.0 (BIOS)"),
        "hvci-vbs" => UiText.Pick("Bellek Bütünlüğü", "Memory Integrity"),
        "kernel-dma" => UiText.Pick("DMA koruması (IOMMU)", "DMA protection (IOMMU)"),
        _ => check.Title
    };

    internal static string Describe(AntiCheatSystemSnapshot s)
    {
        static string On(bool on) => on ? UiText.Pick("açık", "on") : UiText.Pick("kapalı", "off");
        var boot = !s.BcdEdit.ParsedSuccessfully ? UiText.Pick("okunamadı", "could not be read")
            : s.BcdEdit.TestSigningEnabled || s.BcdEdit.NoIntegrityChecksEnabled || s.BcdEdit.DebugEnabled ? UiText.Pick("değiştirilmiş", "changed")
            : UiText.Pick("olağan", "normal");
        var text = UiText.Join(" · ",
        [
            UiText.Write($"{UiText.Pick("Güvenli Önyükleme", "Secure Boot")}: {On(s.SecureBootEnabled)}"),
            UiText.Write($"TPM 2.0: {(s.Tpm20Ready ? UiText.Pick("var", "present") : UiText.Pick("yok ya da kapalı", "missing or off"))}"),
            UiText.Write($"{UiText.Pick("Bellek Bütünlüğü", "Memory Integrity")}: {On(s.HvciRunning)}"),
            UiText.Write($"{UiText.Pick("DMA koruması", "DMA protection")}: {On(s.KernelDmaProtectionEnabled)}"),
            UiText.Write($"{UiText.Pick("Açılış ayarları", "Boot settings")}: {boot}")]);
        return s.SuspiciousRootCertificates.Count == 0 ? text : UiText.Join("\n", [text, UiText.Pick(
            $"Bilinen kuruluşlara ait olmayan {s.SuspiciousRootCertificates.Count} kök sertifika var. İş yeri ya da antivirüs sertifikası olabilir: {string.Join(", ", s.SuspiciousRootCertificates.Take(3).Select(c => c.Subject))}",
            $"{s.SuspiciousRootCertificates.Count} root certificates are not from a well-known authority. They can belong to a workplace or an antivirus: {string.Join(", ", s.SuspiciousRootCertificates.Take(3).Select(c => c.Subject))}")]);
    }
}
