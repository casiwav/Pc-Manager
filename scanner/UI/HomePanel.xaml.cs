using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Scanner.UI;

public sealed class HomeTaskVm
{
    internal HomeTaskVm(HomeTask task, Brush dot) => (Task, Dot) = (task, dot);
    private HomeTask Task { get; }
    public Brush Dot { get; }
    public string Title => Task.Title;
    public string Why => Task.Why;
    public string Button => Task.Button;
    public string Page => Task.Page;
    public string Spoken => $"{Task.Button}: {Task.Title}";
}

/// <summary>The first page: how the PC is doing, what to do about it, and the way to the four main jobs.</summary>
public partial class HomePanel : UserControl
{
    private const int MostTasks = 4;

    private HomeFacts _facts = new() { Now = DateTimeOffset.Now };
    private string _shown = "";

    public HomePanel()
    {
        InitializeComponent();
        BtnGoClean.Tag = MercuryEffect.Picture("disk.png");
        BtnGoSecurity.Tag = MercuryEffect.Picture("shield.png");
        BtnGoSpeed.Tag = MercuryEffect.Picture("fan.png");
        BtnGoUpdates.Tag = MercuryEffect.Picture("arrows.png");
        ApplyLanguage();
    }

    /// <summary>A page to open, or "scan", "clean" or "ram".</summary>
    internal event Action<string>? Asked;

    internal HomeStatus Status { get; private set; } = HomeStatus.From(new HomeFacts { Now = DateTimeOffset.Now });

    internal void ApplyLanguage()
    {
        TasksTitle.Text = UiText.Pick("Yapılacaklar", "To do");
        LiveTitle.Text = UiText.Pick("Şu an", "Right now");
        CpuName.Text = UiText.Pick("İşlemci", "Processor");
        RamName.Text = UiText.Pick("Bellek", "Memory");
        GpuName.Text = UiText.Pick("Ekran kartı", "Graphics card");
        BtnPcMgrBoost.Content = UiText.Pick("RAM'i boşalt", "Free Up RAM");
        CleanTitle.Text = UiText.Pick("Temizlik", "Cleaning");
        SecurityTitle.Text = UiText.Pick("Güvenlik", "Security");
        SpeedTitle.Text = UiText.Pick("Hız", "Speed");
        UpdatesTitle.Text = UiText.Pick("Güncellemeler", "Updates");
        SpeedText.Text = UiText.Pick("Açılış programları, oyun modu ve fan", "Startup programs, game mode and fan");
        UpdatesText.Text = UiText.Pick("Sürücüler, Windows ve programlar", "Drivers, Windows and apps");
        _shown = "";
        Show();
    }

    /// <summary>Changes what is known. The page is only drawn again when that changes what it says.</summary>
    internal void Learn(Func<HomeFacts, HomeFacts> change)
    {
        _facts = change(_facts) with { Now = DateTimeOffset.Now };
        Show();
    }

    private void Show()
    {
        var status = HomeStatus.From(_facts);
        var scan = _facts.LastScan is { } last
            ? UiText.Pick($"Son tarama: {HomeStatus.Ago(_facts.Now, last)}", $"Last scan: {HomeStatus.Ago(_facts.Now, last)}")
            : _facts.ScansRead ? UiText.Pick("Henüz tarama yapılmadı", "No scan yet") : "";
        var security = SecurityWords();
        var clean = _facts.LastClean is { } cleaned
            ? UiText.Pick($"Son temizlik: {HomeStatus.Ago(_facts.Now, cleaned)}", $"Last clean: {HomeStatus.Ago(_facts.Now, cleaned)}")
            : UiText.Pick("Gereksiz dosyalar, büyük dosyalar", "Junk files, large files");

        var words = string.Join('\n', [status.Headline, status.Text, scan, security, clean, .. status.Tasks.Select(t => t.Id + t.Title + t.Why)]);
        if (words == _shown) return;
        _shown = words;

        Status = status;
        ScanLine.Text = scan;
        Headline.Text = status.Headline;
        Explain.Text = status.Text;
        SecurityText.Text = security;
        CleanText.Text = clean;

        var first = status.Tasks.FirstOrDefault(t => t.Level == HomeLevel.Act);
        MainButton.Content = first?.Button ?? UiText.Pick("Tarama Yap", "Run Scan");
        MainButton.Tag = first?.Page ?? "scan";
        SecondButton.Content = first is null ? UiText.Pick("PC'mi Temizle", "Clean My PC") : UiText.Pick("Tarama Yap", "Run Scan");
        SecondButton.Tag = first is null ? "clean" : "scan";

        var list = first is null ? status.Tasks : status.Tasks.Skip(1).ToList(); // the first one is the headline
        TaskList.ItemsSource = list.Take(MostTasks).Select(t => new HomeTaskVm(t, Dot(t.Level))).ToList();
        Lay(list.Count > 0);

        switch (status.Level)
        {
            case HomeLevel.Act: Mercury.SetMood(Color.FromRgb(0xFF, 0x30, 0x28), .75, 1.7); break;
            case HomeLevel.Look: Mercury.SetMood(Color.FromRgb(0xFF, 0x9A, 0x18), .6, 1.2); break;
            default: Mercury.SetMood(Color.FromRgb(0xBF, 0xD9, 0xFF), .35, 1); break;
        }
    }

    /// <summary>With nothing to do there is no list, and the live values take the whole row.</summary>
    private void Lay(bool withList)
    {
        TasksCard.Visibility = withList ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(LiveCard, withList ? 2 : 0);
        Grid.SetColumnSpan(LiveCard, withList ? 1 : 3);
        Gauges.Columns = withList ? 1 : 3;
        foreach (var gauge in new[] { CpuGauge, RamGauge, GpuGauge })
            gauge.Margin = withList ? new Thickness(0, 0, 0, 12) : new Thickness(0, 4, ReferenceEquals(gauge, GpuGauge) ? 0 : 34, 6);
        DockPanel.SetDock(BtnPcMgrBoost, withList ? Dock.Bottom : Dock.Right);
        BtnPcMgrBoost.Margin = withList ? new Thickness(0, 4, 0, 0) : new Thickness(34, 0, 0, 0);
        BtnPcMgrBoost.Padding = new Thickness(withList ? 14 : 22, 4, withList ? 14 : 22, 4);
        LiveTitle.Visibility = withList ? Visibility.Visible : Visibility.Collapsed;
        Dispatcher.InvokeAsync(() => Fit(_room), DispatcherPriority.Loaded);
    }

    internal const double HeroHeight = 292;
    internal double HeroScale => Hero.Height / HeroHeight;

    /// <summary>How much larger than usual the top of the page is. The church behind it grows with it.</summary>
    internal event Action<double>? HeroSized;

    private double _room;

    /// <summary>A tall window gives its spare room to the metal, not to an empty floor.</summary>
    internal void Fit(double height)
    {
        _room = height;
        if (height < 1 || Page.DesiredSize.Height < 1) return;
        var rest = Page.DesiredSize.Height - Hero.Height;
        var size = HeroHeight + Math.Clamp(height - rest - HeroHeight - 6, 0, 230);
        if (Math.Abs(Hero.Height - size) < 1) return;
        Hero.Height = size;
        var scale = size / HeroHeight;
        Mercury.Width = 400 * scale;
        Headline.FontSize = 50 * Math.Min(1.36, scale);
        Headline.LineHeight = Headline.FontSize * 1.04;
        Headline.MaxWidth = 560 * scale;
        HeroSized?.Invoke(scale);
    }

    private Brush Dot(HomeLevel level) => (Brush)FindResource(level switch
    {
        HomeLevel.Act => "StatusDangerFg",
        HomeLevel.Look => "StatusWarnFg",
        _ => "TextMutedBrush"
    });

    private string SecurityWords()
    {
        var guard = _facts.Security switch
        {
            { OtherAntivirus: { Length: > 0 } other } => UiText.Pick($"{other} koruyor", $"{other} is on guard"),
            { DefenderRealTimeEnabled: true } => UiText.Pick("Antivirüs açık", "Antivirus is on"),
            { DefenderRealTimeEnabled: false } => UiText.Pick("Antivirüs kapalı", "Antivirus is off"),
            _ => null
        };
        var found = _facts.LastScan is null ? null
            : _facts.ToCheck == 0 ? UiText.Pick("bulgu yok", "no findings")
            : UiText.Pick($"{_facts.ToCheck} bulgu", _facts.ToCheck == 1 ? "1 finding" : $"{_facts.ToCheck} findings");
        var parts = new[] { guard, found }.Where(p => p is not null).ToList();
        return parts.Count == 0 ? UiText.Pick("Tarama, antivirüs ve gizlilik", "Scan, antivirus and privacy") : string.Join(", ", parts);
    }

    internal void ShowLive(SystemHealthSnapshot now)
    {
        CpuText.Text = SystemHealthMonitor.FormatPercentInt(now.CpuUsagePercent);
        RamText.Text = UiText.Pick(
            $"{now.RamUsedGb.ToString("0.0", UiText.Numbers)} / {now.RamTotalGb.ToString("0", UiText.Numbers)} GB",
            $"{now.RamUsedGb.ToString("0.0", UiText.Numbers)} of {now.RamTotalGb.ToString("0", UiText.Numbers)} GB");
        var heat = now.GpuTempC is { } c ? $"{c:0} °C" : null;
        var load = now.GpuUsagePercent is { } p ? SystemHealthMonitor.FormatPercentInt(p) : null;
        GpuText.Text = string.Join(" · ", new[] { load, heat }.Where(x => x is not null)) is { Length: > 0 } text ? text : "—";
        WindowAnimations.AnimateProgressBar(CpuBar, now.CpuUsagePercent);
        WindowAnimations.AnimateProgressBar(RamBar, now.RamUsedPercent);
        WindowAnimations.AnimateProgressBar(GpuBar, now.GpuUsagePercent ?? 0);
        Learn(f => f with { Security = now.Security, Disks = now.Disks, SmartDisks = now.SmartDisks, Uptime = now.Uptime });
    }

    private void Ask(object sender)
    {
        if (sender is FrameworkElement { Tag: string page }) Asked?.Invoke(page);
    }

    private void OnMainClick(object sender, RoutedEventArgs args)
    {
        Mercury.Splash();
        Ask(sender);
    }

    private void OnSecondClick(object sender, RoutedEventArgs args) => Ask(sender);
    private void OnTaskClick(object sender, RoutedEventArgs args) => Ask(sender);

    private void OnRelicClick(object sender, RoutedEventArgs args) => Asked?.Invoke(
        ReferenceEquals(sender, BtnGoClean) ? "cleanhub" : ReferenceEquals(sender, BtnGoSecurity) ? "sechub" : ReferenceEquals(sender, BtnGoSpeed) ? "speedhub" : "updateshub");

    private void OnRamClick(object sender, RoutedEventArgs args) => Asked?.Invoke("ram");
}
