using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Fosheptic.Scanner.UI;

/// <summary>Buttons that act on the chosen rows of a table appear together with the rows.</summary>
internal static class ListActions
{
    internal static readonly IReadOnlyDictionary<string, string> TableOfButton = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["BtnSelectAllAppCaches"] = "AppCacheGrid",
        ["BtnCleanAppCaches"] = "AppCacheGrid",
        ["BtnSelectAllOrphans"] = "OrphanGrid",
        ["BtnTrashOrphans"] = "OrphanGrid",
        ["BtnDefenderExclRemove"] = "DefenderExclusionsGrid",
        ["BtnPersistCleanIfeo"] = "PersistenceGrid",
        ["BtnPersistCleanWmi"] = "PersistenceGrid",
        ["BtnSelectAllPersistence"] = "PersistenceGrid",
        ["BtnIocQuarantine"] = "IocResultsGrid",
        ["BtnVaultRestore"] = "QuarantineVaultGrid",
        ["BtnVaultDelete"] = "QuarantineVaultGrid",
        ["BtnAcRemoveService"] = "AcServicesGrid",
        ["BtnAcQuarantineRemnant"] = "AcRemnantsGrid",
        ["BtnAcRecycleRemnant"] = "AcRemnantsGrid",
        ["BtnAcRestoreRollback"] = "AcRollbackGrid",
        ["BtnCleanUpdateRemnants"] = "UpdateRemnantsGrid",
        ["BtnSelectAllUpdateRemnants"] = "UpdateRemnantsGrid",
        ["BtnStorageTrashDupes"] = "StorageDuplicatesGrid",
        ["BtnStorageOpenLocation"] = "StorageLargeFilesGrid",
        ["BtnStorageTrashLarge"] = "StorageLargeFilesGrid",
        ["BtnStorageSelectExtras"] = "StorageDuplicatesGrid",
        ["BtnStorageClearSelection"] = "StorageDuplicatesGrid",
        ["BtnDeepCleanRun"] = "DeepCleanTargetsGrid",
        ["BtnApplySelectedDns"] = "DnsBenchmarkGrid",
        ["BtnGuardBlockSelected"] = "GuardResultsGrid",
        ["BtnFirewallUnblock"] = "FirewallRulesGrid",
        ["BtnHostsRemove"] = "HostsGrid",
        ["BtnRemoveExtension"] = "ExtensionsGrid",
        ["BtnSelectAllExtensions"] = "ExtensionsGrid",
        ["BtnLaunchUninstaller"] = "InstalledAppsGrid",
        ["BtnScanLeftovers"] = "InstalledAppsGrid",
        ["BtnCleanLeftovers"] = "LeftoversGrid",
        ["BtnSelectAllLeftovers"] = "LeftoversGrid",
        ["BtnRemoveAppx"] = "AppxGrid",
        ["BtnToggleTask"] = "ScheduledTasksGrid",
        ["BtnToggleContextMenu"] = "ContextMenuGrid",
        ["BtnTerminateLock"] = "LockingProcessesGrid",
        ["BtnUpgradeWinget"] = "WingetUpgradesGrid",
        ["BtnSelectAllWinget"] = "WingetUpgradesGrid",
        ["BtnHubUpgradeWinget"] = "HubWingetUpgradesGrid",
        ["BtnHubSelectAllWinget"] = "HubWingetUpgradesGrid",
        ["BtnOpenDriverVendorUrl"] = "DriverUpdatesGrid",
    };

    internal static void Attach(FrameworkElement window)
    {
        foreach (var (button, table) in TableOfButton)
        {
            if (window.FindName(button) is not Button b || window.FindName(table) is not DataGrid grid) continue;
            b.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(ItemsControl.HasItems))
            {
                Source = grid,
                Converter = new BooleanToVisibilityConverter()
            });
        }
    }
}
