using System.IO;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Scanner.UI;

internal enum HomeLevel { Unknown, Good, Look, Act }

/// <summary>What Home knows. Null means "not known yet", and nothing is claimed about it.</summary>
internal sealed record HomeFacts
{
    public required DateTimeOffset Now { get; init; }
    public bool ScansRead { get; init; }
    public DateTimeOffset? LastScan { get; init; }
    public int Suspicious { get; init; }
    public int ToCheck { get; init; }
    public SecurityPostureInfo? Security { get; init; }
    public IReadOnlyList<DiskHealthInfo>? Disks { get; init; }
    public IReadOnlyList<SmartDiskSnapshot>? SmartDisks { get; init; }
    public TimeSpan? Uptime { get; init; }
    public DateTimeOffset? LastClean { get; init; }
    public string? NewVersion { get; init; }
}

/// <summary>One thing to do: what, why, and the button that does it. <paramref name="Page"/> is the page the button opens, or "scan" / "clean".</summary>
internal sealed record HomeTask(string Id, HomeLevel Level, string Title, string Why, string Button, string Page);

internal sealed record HomeStatus(HomeLevel Level, string Headline, string Text, IReadOnlyList<HomeTask> Tasks)
{
    /// <summary>Answers "is my PC all right, and what should I do?" from the facts alone.</summary>
    internal static HomeStatus From(HomeFacts facts)
    {
        var tasks = Find(facts).OrderByDescending(t => t.Level).ToList();
        if (!facts.ScansRead)
        {
            return new(HomeLevel.Unknown, UiText.Pick("Bilgisayarına bakıyorum", "Looking at your PC"),
                UiText.Pick("Birazdan hazır.", "Ready in a moment."), []);
        }
        var level = tasks.Count == 0 ? HomeLevel.Good : tasks[0].Level;
        if (level == HomeLevel.Act)
        {
            return new(level, tasks[0].Title, tasks[0].Why, tasks);
        }
        if (facts.LastScan is null)
        {
            return new(HomeLevel.Unknown, UiText.Pick("Bilgisayarını tanıyalım", "Let's get to know your PC"),
                UiText.Pick("İlk tarama yaklaşık yarım dakika sürer. Yalnızca okur, hiçbir şeyi değiştirmez.",
                    "The first scan takes about half a minute. It only reads and changes nothing."), tasks);
        }
        if (level == HomeLevel.Look)
        {
            var count = tasks.Count(t => t.Level == HomeLevel.Look);
            return new(level, count == 1 ? UiText.Pick("Bir şeye göz atsan iyi olur", "One thing is worth a look")
                    : UiText.Pick($"{count} şeye göz atsan iyi olur", $"{count} things are worth a look"),
                UiText.Pick("Acil değil; vaktin olduğunda aşağıdakilere bak.", "Nothing urgent. Look at the list below when you have a minute."), tasks);
        }
        return new(HomeLevel.Good, UiText.Pick("Bilgisayarın iyi durumda", "Your PC is in good shape"),
            tasks.Count == 0
                ? UiText.Pick("Şu an yapman gereken bir şey yok.", "There is nothing you need to do right now.")
                : UiText.Pick("Bir sorun yok. İstersen aşağıdakileri de yapabilirsin.", "No problems. The list below is optional."), tasks);
    }

    private static IEnumerable<HomeTask> Find(HomeFacts f)
    {
        if (f.Suspicious > 0)
        {
            yield return new("suspicious", HomeLevel.Act,
                UiText.Pick($"{f.Suspicious} şüpheli dosya", f.Suspicious == 1 ? "1 suspicious file" : $"{f.Suspicious} suspicious files"),
                UiText.Pick("Tarama şüpheli dosya buldu. Ne olduklarına bakıp karar ver.", "The scan found suspicious files. See what they are and decide."),
                UiText.Pick("İncele", "Review"), "findings");
        }

        // With another antivirus Windows switches its own off, which is as it should be.
        if (f.Security is { DefenderRealTimeEnabled: false, OtherAntivirus: null or "" })
        {
            yield return new("antivirus", HomeLevel.Act, UiText.Pick("Antivirüs kapalı", "Antivirus is off"),
                UiText.Pick("Windows'un gerçek zamanlı koruması kapalı ve başka bir antivirüs görünmüyor.",
                    "The real-time protection of Windows is off and no other antivirus was found."),
                UiText.Pick("Korumayı aç", "Turn it on"), "securitycenter");
        }

        foreach (var disk in f.SmartDisks ?? [])
        {
            if (disk.HealthStatus is not ("Warning" or "Unhealthy")) continue;
            yield return new("disk-" + disk.DeviceId, HomeLevel.Act, UiText.Pick("Bir disk arıza belirtisi veriyor", "A drive reports a fault"),
                UiText.Pick($"{disk.Model} kendini sağlıksız bildiriyor. Önemli dosyalarını yedekle.", $"{disk.Model} says it is not healthy. Back up what matters."),
                UiText.Pick("Diske bak", "See the drive"), "health");
            break;
        }

        var checks = Math.Max(0, f.ToCheck - f.Suspicious);
        if (checks > 0)
        {
            yield return new("checks", HomeLevel.Look,
                UiText.Pick($"{checks} bulgu seni bekliyor", checks == 1 ? "1 finding to look at" : $"{checks} findings to look at"),
                UiText.Pick("Tarama bunları zararlı saymadı ama bir kez görmende fayda var.", "The scan did not call them harmful, but they are worth seeing once."),
                UiText.Pick("Gör", "See them"), "findings");
        }

        var windows = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";
        foreach (var disk in f.Disks ?? [])
        {
            if (!disk.Name.StartsWith(windows, StringComparison.OrdinalIgnoreCase) || disk.TotalGb <= 0) continue;
            if (disk.FreeGb >= 15 && disk.UsedPercent < 92) continue;
            var free = disk.FreeGb.ToString("0", UiText.Numbers);
            yield return new("space", HomeLevel.Look, UiText.Pick($"{windows} diskinde {free} GB kaldı", $"{free} GB left on {windows}"),
                UiText.Pick("Windows dolu bir diskte yavaşlar ve güncelleme kuramaz.", "Windows slows down on a full drive and cannot install updates."),
                UiText.Pick("Yer aç", "Free up space"), "clean");
        }

        if (f.LastScan is { } scan && Days(f.Now, scan) is >= 30 and var age)
        {
            yield return new("old-scan", HomeLevel.Look, UiText.Pick("Son tarama eskidi", "The last scan is old"),
                UiText.Pick($"{age} gün önce yapıldı. O günden beri kurulanlara bakılmadı.", $"It was {age} days ago. Nothing installed since then was checked."),
                UiText.Pick("Tara", "Scan"), "scan");
        }

        if (f.NewVersion is { Length: > 0 } version)
        {
            yield return new("app-update", HomeLevel.Good, UiText.Pick($"Fosheptic {version} çıktı", $"Fosheptic {version} is out"),
                UiText.Pick("Ayarların ve yedeklerin olduğu gibi kalır.", "Your settings and backups stay as they are."),
                UiText.Pick("Güncelle", "Update"), "update");
        }

        if (f.ScansRead && (f.LastClean is null || Days(f.Now, f.LastClean.Value) >= 30))
        {
            yield return new("clean", HomeLevel.Good, UiText.Pick("Gereksiz dosyaları temizle", "Clear out what you don't need"),
                f.LastClean is { } last
                    ? UiText.Pick($"Son temizlik {Days(f.Now, last)} gün önceydi.", $"The last clean was {Days(f.Now, last)} days ago.")
                    : UiText.Pick("Henüz temizlik yapmadın. Silmeden önce ne silineceğini görürsün.", "You have not cleaned yet. You see what goes before anything is deleted."),
                UiText.Pick("Bak", "Take a look"), "clean");
        }

        if (f.Uptime is { TotalDays: >= 7 } up)
        {
            yield return new("restart", HomeLevel.Good, UiText.Pick("Bilgisayarı yeniden başlat", "Restart your PC"),
                UiText.Pick($"{(int)up.TotalDays} gündür açık. Yeniden başlatmak bekleyen güncellemeleri tamamlar.", $"It has been on for {(int)up.TotalDays} days. A restart finishes waiting updates."),
                UiText.Pick("Güncellemeler", "Updates"), "updateshub");
        }
    }

    internal static int Days(DateTimeOffset now, DateTimeOffset then) => Math.Max(0, (now.LocalDateTime.Date - then.LocalDateTime.Date).Days);

    /// <summary>"today", "yesterday", "5 days ago".</summary>
    internal static string Ago(DateTimeOffset now, DateTimeOffset then) => Days(now, then) switch
    {
        0 => UiText.Pick("bugün", "today"),
        1 => UiText.Pick("dün", "yesterday"),
        var days => UiText.Pick($"{days} gün önce", $"{days} days ago")
    };
}
