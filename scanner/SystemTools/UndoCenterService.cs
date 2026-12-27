using System.IO;
using Fosheptic.Scanner.UI;

namespace Fosheptic.Scanner.SystemTools;

internal enum UndoCategory { Performance, Tweaks, Privacy, Network, Windows, Files, Removed }

internal sealed record UndoOutcome(bool Success, string Message);

/// <summary>One change the app made and can take back. <paramref name="Undo"/> does the work and must not touch the UI.</summary>
internal sealed record UndoEntry(
    string Id,
    UndoCategory Category,
    string Title,
    string Detail,
    DateTimeOffset? When,
    bool RestartNeeded,
    Func<UndoOutcome> Undo);

internal sealed record UndoAllResult(int Restored, IReadOnlyList<string> Failed);

/// <summary>
/// Collects every backup the tools keep, so all changes can be taken back from one list.
/// The tools stay the owners of their backups: an entry disappears when its tool has retired the backup.
/// </summary>
internal sealed class UndoCenterService
{
    private readonly IReadOnlyList<Func<IEnumerable<UndoEntry>>> _sources;

    internal UndoCenterService(IReadOnlyList<Func<IEnumerable<UndoEntry>>>? sources = null) =>
        _sources = sources ?? DefaultSources();

    internal IReadOnlyList<UndoEntry> List()
    {
        var entries = new List<UndoEntry>();
        foreach (var source in _sources)
        {
            // One unreadable backup must not hide the others.
            try { entries.AddRange(source()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                           or System.Text.Json.JsonException or ArgumentException) { }
        }
        return entries.OrderByDescending(e => e.When ?? DateTimeOffset.MinValue).ToList();
    }

    /// <summary>
    /// Takes back every setting. Quarantined files are left out: bringing back files that were removed
    /// as suspicious has to be a decision about each file.
    /// </summary>
    internal UndoAllResult UndoAllSettings() => UndoAll(List().Where(e => !OneByOne(e)));

    /// <summary>Things removed as suspicious come back one at a time, never with "undo everything".</summary>
    internal static bool OneByOne(UndoEntry entry) => entry.Category is UndoCategory.Files or UndoCategory.Removed;

    /// <summary>
    /// What the uninstaller offers to take back. The HOSTS file is left out: going back to the first copy
    /// also removes lines the user added later, and there is no list on screen to decide from.
    /// </summary>
    internal IReadOnlyList<UndoEntry> ListForUninstall() =>
        List().Where(e => !OneByOne(e) && e.Id != "hosts").ToList();

    internal UndoAllResult UndoForUninstall() => UndoAll(ListForUninstall());

    private static UndoAllResult UndoAll(IEnumerable<UndoEntry> entries)
    {
        var restored = 0;
        var failed = new List<string>();
        foreach (var entry in entries)
        {
            var outcome = Run(entry);
            if (outcome.Success) restored++;
            else failed.Add($"{entry.Title}: {outcome.Message}");
        }
        return new UndoAllResult(restored, failed);
    }

    internal static UndoOutcome Run(UndoEntry entry)
    {
        try { return entry.Undo(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or System.Security.SecurityException or System.ComponentModel.Win32Exception)
        {
            return new UndoOutcome(false, ex.Message);
        }
    }

    private static IReadOnlyList<Func<IEnumerable<UndoEntry>>> DefaultSources()
    {
        var perf = new PerformanceOptimizer();
        return
        [
            () => FromPerformance(perf),
            () => FromDeepTweaks(new DeepTweakEngine()),
            () => FromPrivacy(new PrivacyAndHostsManager(), perf),
            () => FromPrivacyShield(new PrivacyAndBrowserAuditService()),
            () => FromDns(new NetworkAndDnsTool()),
            () => FromTasksAndMenus(new BloatwareAndTasksManager()),
            () => FromHosts(PrivacyAndHostsManager.GetDefaultHostsPath(), PrivacyAndHostsManager.GetDefaultBackupDir()),
            () => FromQuarantine(new DefenderAndQuarantineService()),
            () => FromRemnants(null),
            () => FromRemoved(RegistryRemovedItemStore.Instance),
            () => FromFirewall(new FirewallAndNetworkGuardService())
        ];
    }

    internal static IEnumerable<UndoEntry> FromRemoved(IRemovedItemStore store, RemovedItemRestorer? restorer = null)
    {
        restorer ??= new RemovedItemRestorer(store);
        foreach (var item in store.List())
        {
            yield return new UndoEntry("removed:" + item.Id, UndoCategory.Removed, item.Title,
                UiText.Pick("Kaldırılanı geri getirir: ", "Puts back what was removed: ") + item.Detail,
                item.RemovedAt, item.RestartNeeded, () => restorer.Restore(item));
        }
    }

    internal static IEnumerable<UndoEntry> FromFirewall(FirewallAndNetworkGuardService firewall)
    {
        foreach (var rule in firewall.ListFoshepticFirewallRulesAsync().GetAwaiter().GetResult())
        {
            yield return new UndoEntry("firewall:" + rule.RuleName, UndoCategory.Network,
                UiText.Pick("İnternet engeli: ", "Internet block: ") + Path.GetFileName(rule.Program),
                UiText.Pick("Güvenlik duvarı kuralı silinir: ", "The firewall rule is removed: ") + rule.Program,
                null, false,
                () =>
                {
                    var result = firewall.UnblockExecutableInternetAsync(rule.RuleName).GetAwaiter().GetResult();
                    return new(result.Success, result.Message);
                });
        }
    }

    internal static IEnumerable<UndoEntry> FromPerformance(PerformanceOptimizer perf)
    {
        if (perf.ReadBackup() is not { } backup) yield break;
        var names = new List<string>();
        // Backups from older versions have no change list; they put everything back.
        var changed = backup.ChangedSettings;
        if (changed is null || changed.Contains("power-plan")) names.Add(UiText.Pick("güç planı", "power plan"));
        if (changed is null || changed.Contains("game-mode")) names.Add(UiText.Pick("Oyun Modu", "Game Mode"));
        if (changed is null || changed.Contains("hags")) names.Add("HAGS");
        if (names.Count == 0) yield break;
        yield return new UndoEntry("perf", UndoCategory.Performance,
            UiText.Pick("Performans ayarları", "Performance settings"),
            UiText.Pick("Eski haline dönecek: ", "Goes back to how it was: ") + string.Join(", ", names),
            backup.SavedAt, names.Contains("HAGS"),
            () =>
            {
                var result = perf.RestoreBackup();
                return new(result.Success, result.Message);
            });
    }

    internal static IEnumerable<UndoEntry> FromDeepTweaks(DeepTweakEngine engine)
    {
        if (engine.ReadBackupFile() is not { } file) yield break;
        var catalog = DeepTweakEngine.GetCatalog();
        foreach (var item in file.Items.Values)
        {
            var definition = catalog.FirstOrDefault(d => d.Id.Equals(item.TweakId, StringComparison.OrdinalIgnoreCase));
            var id = item.TweakId;
            yield return new UndoEntry("tweak:" + id, UndoCategory.Tweaks,
                definition is null ? id : UiText.Pick(definition.TitleTr, definition.TitleEn),
                definition is null ? string.Empty : UiText.Pick(definition.NoteTr, definition.NoteEn),
                item.SavedAt, definition?.RequiresRestart ?? false,
                () =>
                {
                    var result = engine.RevertTweak(id);
                    return new(result.Success, result.Summary);
                });
        }
    }

    internal static IEnumerable<UndoEntry> FromPrivacy(PrivacyAndHostsManager privacy, PerformanceOptimizer perf)
    {
        var backup = perf.ReadBackup();
        if (backup?.PrivacyBackup is null) yield break;
        if (backup.ChangedSettings is { } changed && !changed.Contains("privacy")) yield break;
        yield return new UndoEntry("privacy", UndoCategory.Privacy,
            UiText.Pick("Telemetri ve reklam kimliği ayarları", "Telemetry and advertising ID settings"),
            UiText.Pick("Windows telemetrisi, reklam kimliği ve DiagTrack hizmeti eski haline döner.",
                "Windows telemetry, the advertising ID and the DiagTrack service go back to how they were."),
            backup.SavedAt, false,
            () =>
            {
                // Taking back the performance settings restores these too; that is not a failure.
                if (perf.ReadBackup()?.PrivacyBackup is null)
                    return new(true, UiText.Pick("Bu ayarlar zaten eski halinde.", "These settings are already back to how they were."));
                var result = privacy.RestorePrivacyDefaults();
                return new(result.Success, result.Message);
            });
    }

    internal static IEnumerable<UndoEntry> FromPrivacyShield(PrivacyAndBrowserAuditService shield)
    {
        if (shield.ReadBackup() is not { } backup) yield break;
        yield return new UndoEntry("privacy-shield", UndoCategory.Privacy,
            UiText.Pick("Gizlilik Kalkanı", "Privacy Shield"),
            UiText.Pick("Etkinlik geçmişi, kişiselleştirme ve arama önerisi ayarları eski haline döner.",
                "Activity history, tailored experiences and search suggestions go back to how they were."),
            backup.SavedAtUtc, false,
            () =>
            {
                var result = shield.RestorePrivacyDefaults();
                return new(result.Success, result.Message);
            });
    }

    internal static IEnumerable<UndoEntry> FromDns(NetworkAndDnsTool dns)
    {
        if (dns.ReadDnsBackup() is not { Adapters.Count: > 0 } backup) yield break;
        var detail = string.Join(" · ", backup.Adapters.Select(a =>
            $"{a.InterfaceName}: " + (a.WasDhcp || a.PreviousDnsServers.Count == 0
                ? UiText.Pick("otomatik", "automatic")
                : string.Join(", ", a.PreviousDnsServers.Take(2)))));
        yield return new UndoEntry("dns", UndoCategory.Network,
            UiText.Pick("DNS sunucuları", "DNS servers"),
            UiText.Pick("Eski haline dönecek: ", "Goes back to: ") + detail,
            backup.SavedAt, false,
            () =>
            {
                var result = dns.RestoreDnsFromBackup();
                return new(result.Success, result.Message);
            });
    }

    internal static IEnumerable<UndoEntry> FromTasksAndMenus(BloatwareAndTasksManager manager)
    {
        var backup = manager.LoadBackup();
        foreach (var task in backup.Tasks)
        {
            yield return new UndoEntry("task:" + task.FullName, UndoCategory.Windows,
                UiText.Pick("Zamanlanmış görev: ", "Scheduled task: ") + task.FullName.Split('\\')[^1],
                task.WasEnabled
                    ? UiText.Pick("Kapatılmıştı, yeniden açılır.", "It was turned off and gets turned on again.")
                    : UiText.Pick("Açılmıştı, yeniden kapatılır.", "It was turned on and gets turned off again."),
                task.CapturedAtUtc, false,
                () =>
                {
                    var entry = new ScheduledTaskEntry(task.FullName.Split('\\')[^1], string.Empty, task.FullName, string.Empty, !task.WasEnabled, null, null);
                    var result = manager.SetScheduledTaskEnabledAsync(entry, task.WasEnabled).GetAwaiter().GetResult();
                    return new(result.Success, result.Message);
                });
        }

        foreach (var menu in backup.ContextMenuExtensions)
        {
            yield return new UndoEntry("menu:" + menu.Id, UndoCategory.Windows,
                UiText.Pick("Sağ tık menüsü: ", "Right-click menu: ") + menu.Id.Split('\\', '|', ':')[^1],
                menu.WasEnabled
                    ? UiText.Pick("Kapatılmıştı, yeniden açılır.", "It was turned off and gets turned on again.")
                    : UiText.Pick("Açılmıştı, yeniden kapatılır.", "It was turned on and gets turned off again."),
                menu.CapturedAtUtc, false,
                () =>
                {
                    var result = manager.RestoreContextMenuExtension(menu);
                    return new(result.Success, result.Message);
                });
        }
    }

    internal static IEnumerable<UndoEntry> FromHosts(string hostsPath, string backupDir)
    {
        if (!Directory.Exists(backupDir)) yield break;
        // The oldest copy is the file as it was before the first edit made here.
        var original = new DirectoryInfo(backupDir).EnumerateFiles("hosts-*.bak").OrderBy(f => f.Name, StringComparer.Ordinal).FirstOrDefault();
        if (original is null || original.Length > 4 * 1024 * 1024) yield break;
        var saved = File.ReadAllBytes(original.FullName);
        if (File.Exists(hostsPath) && saved.AsSpan().SequenceEqual(File.ReadAllBytes(hostsPath))) yield break;
        yield return new UndoEntry("hosts", UndoCategory.Network,
            UiText.Pick("HOSTS dosyası", "HOSTS file"),
            UiText.Pick("Buradan yapılan ilk değişiklikten önceki haline döner. Sonradan eklenen satırlar silinir.",
                "Goes back to how it was before the first change made here. Lines added later are removed."),
            original.LastWriteTime, false,
            () =>
            {
                var result = PrivacyAndHostsManager.RestoreHostsBackup(original.FullName, hostsPath, backupDir);
                return new(result.Success, result.Message);
            });
    }

    internal static IEnumerable<UndoEntry> FromQuarantine(DefenderAndQuarantineService vault) =>
        vault.ListQuarantined().Select(q => new UndoEntry("quarantine:" + q.Id, UndoCategory.Files,
            q.FileName,
            vault.PreviewRestoreTarget(q) is { } place
                ? UiText.Pick($"Karantinada. Geri dönerse yeri: {place}", $"In quarantine. Would return to: {place}")
                : UiText.Pick("Karantinada. Kaydı beklenmeyen bir yeri gösterdiği için geri yüklenemez.", "In quarantine. Cannot be restored, because its record points to an unexpected place."),
            q.QuarantinedAtUtc, false,
            () =>
            {
                var result = vault.RestoreFile(q.Id);
                return new(result.Success, result.Message);
            }));

    internal static IEnumerable<UndoEntry> FromRemnants(string? rollbackLogPath) =>
        CheatRemnantCleaner.LoadRollbackLog(rollbackLogPath)
            .Where(r => !r.Restored && r.Mode == RemnantRemovalMode.Quarantine && File.Exists(r.QuarantinePath))
            .Select(r => new UndoEntry("remnant:" + r.RollbackId, UndoCategory.Files,
                Path.GetFileName(r.OriginalPath),
                UiText.Pick($"Karantinada. Geri dönerse yeri: {r.OriginalPath}", $"In quarantine. Would return to: {r.OriginalPath}"),
                r.RemovedAt, false,
                () =>
                {
                    var result = CheatRemnantCleaner.RestoreQuarantinedRemnant(r.RollbackId, rollbackLogPath);
                    return new(result.Success, result.Message);
                }));
}
