using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Scanner.UI;

internal enum GuidedCleanState { Idle, Scanning, Ready, ConfirmBin, Cleaning, Done, Failed }

public sealed record CleanDetailVm(string Name, string Path, string AllPaths, string SizeText);

/// <summary>A program that is open during the preview. Ticked, it is closed right before the clean.</summary>
public sealed class CleanOpenAppVm : INotifyPropertyChanged
{
    private bool _isSelected;

    internal CleanOpenAppVm(string name, long bytes, bool canClose)
    {
        Name = name;
        Bytes = bytes;
        CanClose = canClose;
        var size = ShellHelpers.FormatBytes(bytes);
        Text = canClose ? $"{name} · {size}" : UiText.Pick($"{name} · {size} (kendiniz kapatın)", $"{name} · {size} (close it yourself)");
    }

    internal string Name { get; }
    internal long Bytes { get; }
    public bool CanClose { get; }
    public string Text { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>One row of the preview, and after the clean one row of the result.</summary>
public sealed class CleanGroupVm : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _isExpanded;

    internal CleanGroupVm(CleanGroupPreview preview)
    {
        Kind = preview.Kind;
        Bytes = preview.Bytes;
        CanSelect = preview.Files > 0;
        _isSelected = preview.SelectedByDefault;
        (Title, Description) = Texts(preview.Kind);
        SizeText = ShellHelpers.FormatBytes(preview.Bytes);
        FilesText = preview.Kind == CleanGroupKind.RecycleBin
            ? UiText.Pick($"{UiText.Count(preview.Files)} öğe", $"{UiText.Count(preview.Files)} items")
            : UiText.Pick($"{UiText.Count(preview.Files)} dosya", $"{UiText.Count(preview.Files)} files");
        Note = Join(
            preview.Protected
                ? UiText.Pick("Önbellek ayarınız bunu koruyor: siz işaretlemedikçe silinmez.", "Your cache setting protects this: it is only deleted if you tick it.")
                : string.Empty,
            OpenText(preview.OpenApps),
            RecentText(preview.Kind, preview.RecentBytes),
            preview.WaitingBytes > 0
                ? UiText.Pick(
                    $"{ShellHelpers.FormatBytes(preview.WaitingBytes)} duruyor: Windows bir güncellemeyi bitirmek için yeniden başlatılmayı bekliyor.",
                    $"{ShellHelpers.FormatBytes(preview.WaitingBytes)} stays: Windows needs a restart to finish an update.")
                : string.Empty);
        Details = preview.Sources
            .GroupBy(s => (Name: SourceName(s.Source), Open: s.OpenIn is not null))
            .Select(g => new CleanDetailVm(
                g.Key.Open ? UiText.Pick($"{g.Key.Name} (açık)", $"{g.Key.Name} (open)") : g.Key.Name,
                g.Count() == 1
                    ? g.First().Source.Path
                    : UiText.Pick($"{g.First().Source.Path} ve {g.Count() - 1} klasör daha", $"{g.First().Source.Path} and {g.Count() - 1} more folders"),
                string.Join(Environment.NewLine, g.Select(s => s.Source.Path)),
                ShellHelpers.FormatBytes(g.Sum(s => s.Bytes))))
            .ToList();
    }

    internal CleanGroupVm(CleanGroupResult result)
    {
        Kind = result.Kind;
        Bytes = result.FreedBytes;
        _isSelected = true;
        Title = Texts(result.Kind).Title;
        var inUse = result.SkippedFiles - result.DeniedFiles;
        var left = Join(
            inUse > 0
                ? UiText.Pick(
                    $"{UiText.Count(inUse)} dosya ({ShellHelpers.FormatBytes(result.InUseBytes)}) kaldı: başka bir program kullanıyor.",
                    $"{UiText.Count(inUse)} files ({ShellHelpers.FormatBytes(result.InUseBytes)}) stayed: another program is using them.")
                : string.Empty,
            result.DeniedFiles > 0
                ? UiText.Pick($"{UiText.Count(result.DeniedFiles)} dosyayı Windows sildirmedi.", $"Windows refused to delete {UiText.Count(result.DeniedFiles)} files.")
                : string.Empty,
            RecentText(result.Kind, result.RecentBytes));
        Description = left.Length == 0 ? UiText.Pick("Geride bir şey kalmadı.", "Nothing was left behind.") : left;
        SizeText = ShellHelpers.FormatBytes(result.FreedBytes);
        FilesText = UiText.Pick($"{UiText.Count(result.DeletedFiles)} silindi", $"{UiText.Count(result.DeletedFiles)} deleted");
        Note = string.Empty;
        Details = [];
    }

    private static string Join(params string[] parts) => string.Join(" ", parts.Where(p => p.Length > 0));

    // Says what stays and why, so that nobody has to wonder about files that are still there.
    private static string RecentText(CleanGroupKind kind, long bytes) => bytes == 0
        ? string.Empty
        : kind is CleanGroupKind.TemporaryFiles or CleanGroupKind.SetupLeftovers or CleanGroupKind.AppCache
            ? UiText.Pick(
                $"{ShellHelpers.FormatBytes(bytes)} duruyor: son 24 saatin dosyaları, bir program hâlâ kullanıyor olabilir.",
                $"{ShellHelpers.FormatBytes(bytes)} stays: files from the last 24 hours, a program may still need them.")
            : UiText.Pick(
                $"{ShellHelpers.FormatBytes(bytes)} duruyor: son 2 günün dosyaları.",
                $"{ShellHelpers.FormatBytes(bytes)} stays: files from the last 2 days.");

    private static string OpenText(IReadOnlyList<CleanOpenApp> apps) => apps.Count == 0
        ? string.Empty
        : UiText.Pick(
            $"{ShellHelpers.FormatBytes(apps.Sum(a => a.Bytes))} daha var, ama açık: {string.Join(", ", apps.Select(a => a.Name))}.",
            $"{ShellHelpers.FormatBytes(apps.Sum(a => a.Bytes))} more, but open: {string.Join(", ", apps.Select(a => a.Name))}.");

    internal CleanGroupKind Kind { get; }
    internal long Bytes { get; }
    public string Title { get; }
    public string Description { get; }
    public string SizeText { get; }
    public string FilesText { get; }
    public string Note { get; }
    public bool HasNote => Note.Length > 0;
    public bool CanSelect { get; internal set; }
    public IReadOnlyList<CleanDetailVm> Details { get; }
    public bool HasDetails => Details.Count > 0;
    public string DetailToggleText => IsExpanded
        ? UiText.Pick("Ayrıntıları gizle", "Hide details")
        : UiText.Pick("Nelerin silineceğini göster", "Show what will be deleted");

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            Raise(nameof(IsSelected));
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            Raise(nameof(IsExpanded));
            Raise(nameof(DetailToggleText));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>The places are named in English; what belongs to Windows gets a Turkish name, app names stay.</summary>
    internal static string SourceName(CleanSource source) => source.Id switch
    {
        "user-temp" => UiText.Pick("Kullanıcı geçici klasörü", "User temp folder"),
        "windows-temp" => UiText.Pick("Windows geçici klasörü", "Windows temp folder"),
        "store-temp" => UiText.Pick("Mağaza uygulamalarının geçici dosyaları", "Store app temp files"),
        "inet-cache" => UiText.Pick("Geçici internet dosyaları", "Temporary internet files"),
        "crash-dumps" => UiText.Pick("Uygulama çökme dökümleri", "App crash dumps"),
        "win-minidumps" => UiText.Pick("Mavi ekran dökümleri", "Blue screen dumps"),
        "win-kernel-reports" => UiText.Pick("Windows çekirdek raporları", "Windows kernel reports"),
        "wer" => UiText.Pick("Windows hata raporları", "Windows error reports"),
        "win-update-download" => UiText.Pick("Windows Update indirmeleri", "Windows Update downloads"),
        "win-delivery-opt" => UiText.Pick("Teslim en iyileştirme önbelleği", "Delivery Optimization cache"),
        "win-thumbnails" => UiText.Pick("Küçük resimler ve simgeler", "Thumbnails and icons"),
        "win-remote-desktop" => UiText.Pick("Uzak masaüstü görüntüleri", "Remote Desktop pictures"),
        "win-logs" => UiText.Pick("Windows günlükleri", "Windows logs"),
        "win-old" => UiText.Pick("Önceki Windows (Windows.old)", "Previous Windows (Windows.old)"),
        "win-setup" => UiText.Pick($"Windows kurulum dosyaları ({System.IO.Path.GetFileName(source.Path)})", source.Name),
        "driver-setup" => UiText.Pick(source.Name.Replace("driver installers", "sürücü kurulum dosyaları", StringComparison.Ordinal), source.Name),
        "adobe-media" => UiText.Pick("Adobe medya önbelleği", "Adobe media cache"),
        _ => source.Name
    };

    internal static (string Title, string Description) Texts(CleanGroupKind kind) => kind switch
    {
        CleanGroupKind.TemporaryFiles => (
            UiText.Pick("Geçici dosyalar", "Temporary files"),
            UiText.Pick("Programların ve kurulumların geride bıraktığı dosyalar. Son 24 saatin dosyaları kalır.",
                "Files left behind by programs and installers. Files from the last 24 hours are kept.")),
        CleanGroupKind.WindowsUpdate => (
            UiText.Pick("Windows güncelleme dosyaları", "Windows update files"),
            UiText.Pick("İnmiş ve kurulmuş güncellemelerin dosyaları. Son 2 günün dosyaları kalır.",
                "Files of updates that are already installed. Files from the last 2 days are kept.")),
        CleanGroupKind.WindowsCache => (
            UiText.Pick("Windows önbelleği", "Windows cache"),
            UiText.Pick("Küçük resimler, simgeler ve uzak masaüstü görüntüleri. Windows bunları yeniden oluşturur.",
                "Thumbnails, icons and Remote Desktop pictures. Windows builds them again.")),
        CleanGroupKind.Logs => (
            UiText.Pick("Günlük dosyaları", "Log files"),
            UiText.Pick("Windows'un ve programların tuttuğu eski kayıtlar. Son 2 günün dosyaları kalır.",
                "Old records kept by Windows and programs. Files from the last 2 days are kept.")),
        CleanGroupKind.CrashReports => (
            UiText.Pick("Çökme raporları", "Crash reports"),
            UiText.Pick("Eski hata kayıtları. Şu anda bir çökmeyi araştırıyorsanız işareti kaldırın.",
                "Old error records. Untick this if you are looking into a crash right now.")),
        CleanGroupKind.BrowserCache => (
            UiText.Pick("Tarayıcı önbelleği", "Browser cache"),
            UiText.Pick("Sitelerin kaydedilmiş resim ve dosyaları. Şifreler, oturumlar ve geçmiş silinmez.",
                "Saved pictures and files of websites. Passwords, sign-ins and history are not touched.")),
        CleanGroupKind.AppCache => (
            UiText.Pick("Uygulama önbelleği", "App cache"),
            UiText.Pick("Discord, Spotify, Steam gibi programların yeniden indirebildiği veriler. Hesabınız ve ayarlarınız kalır.",
                "Data that programs such as Discord, Spotify and Steam can download again. Your account and settings stay.")),
        CleanGroupKind.DeveloperCache => (
            UiText.Pick("Geliştirici paket önbelleği", "Developer package cache"),
            UiText.Pick("npm, NuGet, pip ve benzerlerinin paketleri. Silinirse bir sonraki kurulumda yeniden indirilir.",
                "Packages of npm, NuGet, pip and others. If deleted, the next install downloads them again.")),
        CleanGroupKind.ShaderCache => (
            UiText.Pick("Oyun gölgelendirici önbelleği", "Game shader cache"),
            UiText.Pick("Silinirse oyunlar ilk açılışta yavaşlar ve takılabilir. Yalnızca grafik hatası varsa silin.",
                "If deleted, games start slower and can stutter at first. Only delete it to fix graphics problems.")),
        CleanGroupKind.GameDownloads => (
            UiText.Pick("Oyun sunucusu indirmeleri", "Game server downloads"),
            UiText.Pick("FiveM sunucularının indirdiği dosyalar. Silinirse sunucuya bir sonraki girişte yeniden iner.",
                "Files downloaded by FiveM servers. If deleted, they download again the next time you join.")),
        CleanGroupKind.SetupLeftovers => (
            UiText.Pick("Eski kurulum dosyaları", "Old setup files"),
            UiText.Pick("Önceki Windows, Windows kurulum artıkları ve açılmış sürücü paketleri. Windows.old silinirse eski sürüme dönülemez; içinde eski kullanıcı dosyalarınız da olabilir.",
                "The previous Windows, Windows setup leftovers and unpacked driver packages. Without Windows.old you cannot go back to the old version, and it can hold your old user files.")),
        _ => (
            UiText.Pick("Geri Dönüşüm Kutusu", "Recycle Bin"),
            UiText.Pick("Kutudaki her şey kalıcı olarak silinir ve geri getirilemez.",
                "Everything in the bin is deleted for good and cannot be brought back."))
    };
}

/// <summary>"Clean my PC": looks, shows what it found, cleans what is ticked and says exactly what it gained.</summary>
public partial class GuidedCleanPanel : UserControl
{
    private readonly GuidedCleanService _service;
    private readonly CleanHistoryStore _history;
    private List<CleanGroupVm> _groups = [];
    private List<CleanOpenAppVm> _openApps = [];
    private GuidedCleanResult? _result;
    private CancellationTokenSource? _cts;
    private string? _error;
    private int? _atRestart;

    public GuidedCleanPanel() : this(null, null) { }

    internal GuidedCleanPanel(GuidedCleanService? service, CleanHistoryStore? history)
    {
        _service = service ?? new GuidedCleanService();
        _history = history ?? new CleanHistoryStore();
        InitializeComponent();
        Relic.Source = MercuryEffect.Picture("disk.png");
        ApplyLanguage();
    }

    internal GuidedCleanState State { get; private set; } = GuidedCleanState.Idle;
    internal IReadOnlyList<CleanGroupVm> Groups => _groups;
    internal IReadOnlyList<CleanOpenAppVm> OpenApps => _openApps;

    /// <summary>Hands the files that are in use to Windows, which deletes them at the next restart.</summary>
    internal Func<IReadOnlyList<string>, int> DeleteAtRestart { get; set; } = FileRemover.DeleteAtRestart;

    /// <summary>The user's cache protection settings, read again before every scan and clean.</summary>
    internal Func<(bool ProtectShaders, IReadOnlyList<string> Exclusions)> ReadRules { get; set; } = () => (false, []);

    internal event EventHandler? Cleaned;

    internal void ApplyLanguage()
    {
        // Rows hold their text, so a language change rebuilds them and keeps the ticks.
        if (_lastPreview is not null && State is GuidedCleanState.Ready or GuidedCleanState.ConfirmBin)
        {
            var ticked = _groups.Where(g => g.IsSelected).Select(g => g.Kind).ToHashSet();
            var closing = AppsToClose();
            ShowPreview(_lastPreview!, ticked);
            foreach (var app in _openApps) app.IsSelected = app.CanClose && closing.Contains(app.Name);
            return;
        }
        if (_result is not null && State == GuidedCleanState.Done)
        {
            ShowResult(_result, keepAnswer: true);
            return;
        }
        Render();
    }

    private IReadOnlyList<CleanGroupPreview>? _lastPreview;

    internal async Task ScanAsync()
    {
        if (State is GuidedCleanState.Scanning or GuidedCleanState.Cleaning) return;
        SetState(GuidedCleanState.Scanning);
        GroupList.ItemsSource = null;
        using var cts = _cts = new CancellationTokenSource();
        try
        {
            var (protect, exclusions) = ReadRules();
            var preview = await Task.Run(() => _service.Preview(protect, exclusions, cts.Token));
            ShowPreview(preview);
        }
        catch (OperationCanceledException)
        {
            SetState(GuidedCleanState.Idle);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _error = ex.Message;
            SetState(GuidedCleanState.Failed);
        }
        finally
        {
            _cts = null;
        }
    }

    internal void ShowPreview(IReadOnlyList<CleanGroupPreview> preview, IReadOnlySet<CleanGroupKind>? ticked = null)
    {
        _lastPreview = preview;
        _groups = preview.Select(p => new CleanGroupVm(p)).ToList();
        foreach (var group in _groups)
        {
            if (ticked is not null) group.IsSelected = group.CanSelect && ticked.Contains(group.Kind);
            group.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(CleanGroupVm.IsSelected)) return;
                // A changed choice takes back an open "empty the bin?" question.
                SetState(GuidedCleanState.Ready);
            };
        }
        _openApps = preview.SelectMany(p => p.OpenApps)
            .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new CleanOpenAppVm(g.Key, g.Sum(a => a.Bytes), g.All(a => a.CanClose)))
            .OrderByDescending(a => a.CanClose).ThenByDescending(a => a.Bytes).ToList();
        foreach (var app in _openApps) app.PropertyChanged += (_, _) => SetState(GuidedCleanState.Ready);
        OpenAppList.ItemsSource = _openApps;
        GroupList.ItemsSource = _groups;
        SetState(GuidedCleanState.Ready);
    }

    private async Task CleanAsync()
    {
        var selected = _groups.Where(g => g.IsSelected && g.CanSelect).Select(g => g.Kind).ToList();
        var closeApps = AppsToClose();
        if (selected.Count == 0 && closeApps.Count == 0) return;
        SetState(GuidedCleanState.Cleaning);
        GroupList.IsEnabled = false;
        using var cts = _cts = new CancellationTokenSource();
        try
        {
            var (protect, exclusions) = ReadRules();
            var progress = new Progress<CleanProgress>(p =>
            {
                if (State != GuidedCleanState.Cleaning) return;
                AmountText.Text = ShellHelpers.FormatBytes(p.FreedBytes);
                NoteText.Text = p.SourceName.Length > 0 ? p.SourceName : CleanGroupVm.Texts(p.Group).Title;
            });
            // The setting keeps the shader cache out of every automatic clean; a tick made here is the user's own word.
            protect &= !selected.Contains(CleanGroupKind.ShaderCache);
            var result = await Task.Run(() => _service.Clean(selected, protect, exclusions, progress, cts.Token, closeApps));
            if (result.DeletedFiles > 0)
                _history.Add(new CleanHistoryEntry(DateTimeOffset.Now, result.FreedBytes, result.DeletedFiles));
            ShowResult(result);
            Cleaned?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _error = ex.Message;
            SetState(GuidedCleanState.Failed);
        }
        finally
        {
            _cts = null;
            GroupList.IsEnabled = true;
        }
    }

    private HashSet<string> AppsToClose() =>
        _openApps.Where(a => a.IsSelected && a.CanClose).Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    internal void ShowResult(GuidedCleanResult result, bool keepAnswer = false)
    {
        _result = result;
        if (!keepAnswer) _atRestart = null;
        _groups = result.Groups.Select(g => new CleanGroupVm(g)).ToList();
        GroupList.ItemsSource = _groups;
        SetState(GuidedCleanState.Done);
    }

    private void SetState(GuidedCleanState state)
    {
        State = state;
        Render();
    }

    private void Render()
    {
        var busy = State is GuidedCleanState.Scanning or GuidedCleanState.Cleaning;
        Progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Progress.IsIndeterminate = busy;
        MainButton.IsEnabled = true;
        MainButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        var canFinishAtRestart = State == GuidedCleanState.Done && _result!.InUse.Count > 0 && _atRestart is null;
        SecondButton.Visibility = State is GuidedCleanState.Idle or GuidedCleanState.Failed || (State == GuidedCleanState.Done && !canFinishAtRestart)
            ? Visibility.Collapsed
            : Visibility.Visible;
        OpenAppCard.Visibility = State is GuidedCleanState.Ready or GuidedCleanState.ConfirmBin && _openApps.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        OpenAppTitle.Text = UiText.Pick("Açık programlar önbelleğini kilitliyor", "Open programs lock their cache");
        OpenAppText.Text = UiText.Pick(
            "İşaretledikleriniz temizlikten hemen önce kapatılır ve önbellekleri de silinir. Kaydedilmemiş işinizi önce kaydedin.",
            "The ones you tick are closed right before the clean, and their cache is deleted as well. Save your work first.");
        SecondButton.Content = State switch
        {
            GuidedCleanState.Ready => UiText.Pick("Yeniden tara", "Scan again"),
            GuidedCleanState.Done => UiText.Pick("Kalanı yeniden başlatınca sil", "Delete the rest at restart"),
            _ => UiText.Pick("Vazgeç", "Cancel")
        };
        FootText.Text = UiText.Pick(
            "Belgeler, fotoğraflar, indirilenler, oyun kayıtları ve kayıtlı şifreler bu taramaya hiç girmez. İşaretlenen önbellek dosyaları kalıcı olarak silinir.",
            "Documents, photos, downloads, game saves and saved passwords are never part of this scan. Ticked cache files are deleted for good.");

        switch (State)
        {
            case GuidedCleanState.Idle:
                HeadText.Text = LastCleanText();
                AmountText.Text = UiText.Pick("Yer açalım", "Free up space");
                NoteText.Text = UiText.Pick(
                    "Önce bakılır, bulunanlar gösterilir. Siz onaylamadan hiçbir şey silinmez.",
                    "It looks first and shows what it found. Nothing is deleted until you say so.");
                MainButton.Content = UiText.Pick("Taramayı başlat", "Start scan");
                break;

            case GuidedCleanState.Scanning:
                HeadText.Text = UiText.Pick("Önbellek ve geçici klasörlere bakılıyor", "Looking through cache and temp folders");
                AmountText.Text = UiText.Pick("Taranıyor…", "Scanning…");
                NoteText.Text = UiText.Pick("Henüz hiçbir şey silinmiyor.", "Nothing is being deleted yet.");
                break;

            case GuidedCleanState.Ready when _groups.All(g => !g.CanSelect) && _openApps.Count == 0:
                HeadText.Text = UiText.Pick("Tarama bitti", "Scan finished");
                AmountText.Text = UiText.Pick("Temizlenecek bir şey yok", "Nothing to clean");
                NoteText.Text = _groups.Count == 0
                    ? UiText.Pick("Bilgisayarınız zaten temiz.", "Your PC is already clean.")
                    : UiText.Pick("Duranların nedeni aşağıda yazıyor.", "Why the rest stays is written below.");
                MainButton.Content = UiText.Pick("Yeniden tara", "Scan again");
                SecondButton.Visibility = Visibility.Collapsed;
                break;

            case GuidedCleanState.Ready:
                var bytes = SelectedBytes();
                var any = _groups.Any(g => g.IsSelected && g.CanSelect) || AppsToClose().Count > 0;
                HeadText.Text = UiText.Pick("Seçtiklerinizle açılacak yer", "Space you gain with your selection");
                AmountText.Text = ShellHelpers.FormatBytes(bytes);
                NoteText.Text = UiText.Pick(
                    $"Bulunan toplam: {ShellHelpers.FormatBytes(_groups.Sum(g => g.Bytes) + _openApps.Sum(a => a.Bytes))}. İşaretsiz satırlara dokunulmaz.",
                    $"Found in total: {ShellHelpers.FormatBytes(_groups.Sum(g => g.Bytes) + _openApps.Sum(a => a.Bytes))}. Unticked rows are left alone.");
                MainButton.Content = UiText.Pick("Seçilenleri temizle", "Clean selected");
                MainButton.IsEnabled = any;
                break;

            case GuidedCleanState.ConfirmBin:
                HeadText.Text = UiText.Pick("Geri Dönüşüm Kutusu da seçili", "The Recycle Bin is also selected");
                AmountText.Text = UiText.Pick("Kutu boşaltılsın mı?", "Empty the bin?");
                var bin = _groups.First(g => g.Kind == CleanGroupKind.RecycleBin);
                NoteText.Text = UiText.Pick(
                    $"İçindeki {bin.FilesText} kalıcı olarak silinir ve geri getirilemez.",
                    $"The {bin.FilesText} in it are deleted for good and cannot be brought back.");
                MainButton.Content = UiText.Pick("Evet, hepsini temizle", "Yes, clean everything");
                break;

            case GuidedCleanState.Cleaning:
                HeadText.Text = UiText.Pick("Temizleniyor. Şu ana kadar açılan yer", "Cleaning. Space freed so far");
                AmountText.Text = ShellHelpers.FormatBytes(0);
                NoteText.Text = string.Empty;
                break;

            case GuidedCleanState.Done:
                var r = _result!;
                HeadText.Text = r.Cancelled
                    ? UiText.Pick("Temizlik durduruldu. O ana kadar açılan yer", "Clean stopped. Space freed until then")
                    : UiText.Pick("Temizlik bitti. Açılan yer", "Clean finished. Space freed");
                AmountText.Text = ShellHelpers.FormatBytes(r.FreedBytes);
                var note = UiText.Pick($"{UiText.Count(r.DeletedFiles)} dosya silindi.", $"{UiText.Count(r.DeletedFiles)} files deleted.");
                if (r.SkippedRunningApps.Count > 0)
                {
                    var names = string.Join(", ", r.SkippedRunningApps);
                    note += " " + UiText.Pick($"Açık olduğu için atlandı: {names}.", $"Skipped because it is open: {names}.");
                }
                if (r.WaitsForRestart)
                    note += " " + UiText.Pick(
                        "Güncelleme dosyaları duruyor: Windows önce yeniden başlatılmalı.",
                        "The update files stay: Windows has to restart first.");
                if (_atRestart is { } planned)
                    note += " " + UiText.Pick(
                        $"Kullanımdaki {UiText.Count(planned)} dosya, bilgisayar yeniden başladığında silinecek.",
                        $"{UiText.Count(planned)} files that are in use will be deleted when the PC restarts.");
                else if (r.InUse.Count > 0)
                    note += " " + UiText.Pick(
                        $"{UiText.Count(r.InUse.Count)} dosya ({ShellHelpers.FormatBytes(r.InUseBytes)}) kullanımda olduğu için kaldı.",
                        $"{UiText.Count(r.InUse.Count)} files ({ShellHelpers.FormatBytes(r.InUseBytes)}) stayed because they are in use.");
                NoteText.Text = note;
                MainButton.Content = UiText.Pick("Yeniden tara", "Scan again");
                break;

            case GuidedCleanState.Failed:
                HeadText.Text = UiText.Pick("Bir şey ters gitti", "Something went wrong");
                AmountText.Text = UiText.Pick("Tamamlanamadı", "Not completed");
                NoteText.Text = _error ?? string.Empty;
                MainButton.Content = UiText.Pick("Yeniden dene", "Try again");
                break;
        }
    }

    private long SelectedBytes() =>
        _groups.Where(g => g.IsSelected && g.CanSelect).Sum(g => g.Bytes) + _openApps.Where(a => a.IsSelected).Sum(a => a.Bytes);

    internal DateTimeOffset? LastClean => _history.Load().FirstOrDefault()?.When;

    private string LastCleanText()
    {
        var last = _history.Load().FirstOrDefault();
        if (last is null) return UiText.Pick("Henüz temizlik yapılmadı", "Not cleaned yet");
        var days = (DateTimeOffset.Now.Date - last.When.LocalDateTime.Date).Days;
        var when = days switch
        {
            <= 0 => UiText.Pick("bugün", "today"),
            1 => UiText.Pick("dün", "yesterday"),
            _ => UiText.Pick($"{days} gün önce", $"{days} days ago")
        };
        var size = ShellHelpers.FormatBytes(last.FreedBytes);
        return UiText.Pick($"Son temizlik: {when}, {size}", $"Last clean: {when}, {size}");
    }

    private async void OnMainClick(object sender, RoutedEventArgs args)
    {
        switch (State)
        {
            case GuidedCleanState.Ready when _groups.Any(g => g.Kind == CleanGroupKind.RecycleBin && g.IsSelected):
                SetState(GuidedCleanState.ConfirmBin);
                break;
            case GuidedCleanState.Ready when _groups.Any(g => g.CanSelect) || _openApps.Count > 0:
            case GuidedCleanState.ConfirmBin:
                await CleanAsync();
                break;
            default:
                await ScanAsync();
                break;
        }
    }

    private async void OnSecondClick(object sender, RoutedEventArgs args)
    {
        switch (State)
        {
            case GuidedCleanState.Scanning or GuidedCleanState.Cleaning:
                _cts?.Cancel();
                break;
            case GuidedCleanState.ConfirmBin:
                SetState(GuidedCleanState.Ready);
                break;
            case GuidedCleanState.Done:
                var files = _result!.InUse;
                _atRestart = await Task.Run(() => DeleteAtRestart(files));
                Render();
                break;
            default:
                await ScanAsync();
                break;
        }
    }

    private void OnToggleDetailsClick(object sender, RoutedEventArgs args)
    {
        if ((sender as FrameworkElement)?.DataContext is CleanGroupVm group) group.IsExpanded = !group.IsExpanded;
    }
}
