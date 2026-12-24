using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Fosheptic.Scanner.UI;

/// <summary>
/// Gives controls the name a screen reader says, taken from the text that already stands next to them on screen.
/// Runs again after a language change. A name written in XAML always wins.
/// Controls without a style of the theme also get its keyboard focus ring here.
/// </summary>
internal static class AccessibleNames
{
    private static readonly ConditionalWeakTable<Control, string> Given = [];

    /// <summary>Tables, lists and boxes whose neighbouring text is a status line or a long description.</summary>
    private static readonly Dictionary<string, (string Tr, string En)> Written = new(StringComparer.Ordinal)
    {
        ["PastScanCombo"] = ("Kayıtlı taramalar", "Saved scans"),
        ["FindingsGrid"] = ("Bulgular", "Findings"),
        ["CollectorFilterCombo"] = ("Toplayıcıya göre süz", "Filter by collector"),
        ["EvidenceGrid"] = ("Taranan öğeler", "Scanned items"),
        ["ThirdPartyGrid"] = ("3. parti yazılımlar", "3rd-party software"),
        ["UsbDevicesGrid"] = ("USB aygıtları", "USB devices"),
        ["ExternalActivityGrid"] = ("Harici sürücü etkinliği", "External drive activity"),
        ["IntelCategoryCombo"] = ("Kategoriye göre süz", "Filter by category"),
        ["IntelGrid"] = ("İmzalar", "Signatures"),
        ["HistoryGrid"] = ("Tarama geçmişi", "Scan history"),
        ["AllowlistGrid"] = ("İzin listesi", "Allowlist"),
        ["DiffEvidenceGrid"] = ("Değişen öğeler", "Changed items"),
        ["CmbAutoRamThreshold"] = ("RAM temizliği eşiği", "RAM cleaning threshold"),
        ["CacheExclusionInput"] = ("Atlanacak klasör", "Folder to skip"),
        ["HostsGrid"] = ("HOSTS satırları", "HOSTS lines"),
        ["StartupGrid"] = ("Başlangıç programları", "Startup programs"),
        ["LiveNetGrid"] = ("Ağ bağlantıları", "Network connections"),
        ["DriversGrid"] = ("Çekirdek sürücüleri", "Kernel drivers"),
        ["ProcTreeGrid"] = ("İşlem ağacı", "Process tree"),
        ["DefenderExclusionsGrid"] = ("Defender dışlamaları", "Defender exclusions"),
        ["PersistenceGrid"] = ("Kalıcılık kayıtları", "Persistence entries"),
        ["IocResultsGrid"] = ("Tehdit göstergeleri", "Threat indicators"),
        ["QuarantineVaultGrid"] = ("Karantinadaki dosyalar", "Quarantined files"),
        ["AcChecklistsGrid"] = ("Sistem bütünlüğü denetimi", "System integrity checks"),
        ["AcServicesGrid"] = ("Şüpheli hizmetler", "Suspicious services"),
        ["AcRemnantsGrid"] = ("Oyun klasörü kalıntıları", "Game folder remnants"),
        ["AcRollbackGrid"] = ("Geri alınabilir kalıntılar", "Remnants that can be restored"),
        ["UpdateRemnantsGrid"] = ("Eski güncelleme dosyaları", "Old update files"),
        ["HealthRepairLogText"] = ("Onarım çıktısı", "Repair output"),
        ["StorageCategoryCombo"] = ("Dosya türü", "File type"),
        ["StorageFoldersGrid"] = ("Büyük klasörler", "Large folders"),
        ["StorageLargeFilesGrid"] = ("Büyük dosyalar", "Large files"),
        ["StorageDuplicatesGrid"] = ("Çift dosyalar", "Duplicate files"),
        ["DeepCleanTargetsGrid"] = ("Temizlenebilecek önbellekler", "Caches that can be cleaned"),
        ["RepairOutputBox"] = ("Onarım çıktısı", "Repair output"),
        ["RestorePointsGrid"] = ("Geri yükleme noktaları", "Restore points"),
        ["GamePowerPlanCombo"] = ("Güç planı", "Power plan"),
        ["NetAdapterCombo"] = ("Ağ bağdaştırıcısı", "Network adapter"),
        ["DnsBenchmarkGrid"] = ("DNS hız sonuçları", "DNS speed results"),
        ["MinidumpsGrid"] = ("Mavi ekran kayıtları", "Blue screen records"),
        ["CrashEventsGrid"] = ("Çökme olayları", "Crash events"),
        ["ThirdPartyDriversGrid"] = ("3. parti sürücüler", "3rd-party drivers"),
        ["GuardResultsGrid"] = ("Başlangıç ve HOSTS değişiklikleri", "Startup and HOSTS changes"),
        ["FirewallRulesGrid"] = ("Güvenlik duvarı kuralları", "Firewall rules"),
        ["CamMicGrid"] = ("Kamera ve mikrofon kullanımı", "Camera and microphone use"),
        ["ExtensionsGrid"] = ("Tarayıcı eklentileri", "Browser extensions"),
        ["UsbFindingsGrid"] = ("USB tarama sonuçları", "USB scan results"),
        ["InstalledAppsGrid"] = ("Yüklü programlar", "Installed programs"),
        ["LeftoversGrid"] = ("Program artıkları", "Program leftovers"),
        ["AppxGrid"] = ("Windows uygulamaları", "Windows apps"),
        ["ScheduledTasksGrid"] = ("Zamanlanmış görevler", "Scheduled tasks"),
        ["ContextMenuGrid"] = ("Sağ tık menüsü öğeleri", "Right-click menu items"),
        ["LockingProcessesGrid"] = ("Dosyayı kilitleyen programlar", "Programs locking the file"),
        ["WingetUpgradesGrid"] = ("Uygulama güncellemeleri", "App updates"),
        ["HubWingetUpgradesGrid"] = ("Uygulama güncellemeleri", "App updates"),
        ["GamePingGrid"] = ("Oyun sunucusu gecikmesi", "Game server latency"),
        ["LanDevicesGrid"] = ("Yerel ağdaki cihazlar", "Devices on the local network"),
        ["SlowBootAppsGrid"] = ("Açılışı yavaşlatan programlar", "Programs slowing down startup"),
        ["DriverUpdatesGrid"] = ("Sürücüler", "Drivers"),
        ["WinUpdatesGrid"] = ("Windows güncellemeleri", "Windows updates"),
        ["FanManualSlider"] = ("Fan hızı", "Fan speed"),
        ["UpdateReleaseNotesBox"] = ("Sürüm notları", "Release notes"),
    };

    internal static void Apply(DependencyObject root)
    {
        foreach (var control in Controls(root))
        {
            // Controls that switched the focus picture off draw their own.
            if (control.FocusVisualStyle is not null) control.SetResourceReference(FrameworkElement.FocusVisualStyleProperty, "FocusRing");

            var current = AutomationProperties.GetName(control);
            var mine = Given.TryGetValue(control, out var given) && given == current;
            if (!string.IsNullOrEmpty(current) && !mine) continue;
            if (NameFor(control) is not { } name) continue;
            AutomationProperties.SetName(control, name);
            Given.AddOrUpdate(control, name);
        }
    }

    private static string? NameFor(Control control) => control switch
    {
        _ when Written.TryGetValue(control.Name, out var name) => UiText.Pick(name.Tr, name.En),
        TextBox { Name: ['F', 'a', 'n', 'C', 'u', 'r', 'v', 'e', 'T', var point] } => UiText.Pick($"Nokta {point} sıcaklığı", $"Point {point} temperature"),
        TextBox { Name: ['F', 'a', 'n', 'C', 'u', 'r', 'v', 'e', 'S', var point] } => UiText.Pick($"Nokta {point} fan hızı", $"Point {point} fan speed"),
        ButtonBase { Content: DependencyObject content } => Join(Texts(content)),
        ButtonBase or Expander => null,
        TextBox { Tag: string { Length: > 0 } placeholder } => placeholder,
        DataGrid => Neighbour(control, first: true),
        _ => Neighbour(control, first: false)
    };

    private static string? Join(IEnumerable<TextBlock> texts)
    {
        var parts = texts.Select(t => t.Text.Trim()).Where(t => t.Any(char.IsLetter)).ToList();
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>The closest text before the control: the label of a field, or the first line of the block above a table.</summary>
    private static string? Neighbour(DependencyObject control, bool first)
    {
        var current = control;
        while (LogicalTreeHelper.GetParent(current) is { } parent)
        {
            if (parent is Panel panel)
            {
                var index = current is UIElement element ? panel.Children.IndexOf(element) : -1;
                for (var i = index - 1; i >= 0; i--)
                {
                    var texts = Texts(panel.Children[i]).Select(t => t.Text.Trim()).Where(t => t.Any(char.IsLetter)).ToList();
                    if (texts.Count > 0) return (first ? texts[0] : texts[^1]).TrimEnd(':');
                }
            }
            current = parent;
        }
        return null;
    }

    private static IEnumerable<TextBlock> Texts(DependencyObject root)
    {
        if (root is TextBlock text) return [text];
        // The words on a button belong to the button, not to the field beside it.
        return root is ButtonBase ? [] : LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(Texts);
    }

    private static IEnumerable<Control> Controls(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is ButtonBase or TextBoxBase or Selector or Slider or Expander) yield return (Control)child;
            foreach (var inner in Controls(child)) yield return inner;
        }
    }
}
