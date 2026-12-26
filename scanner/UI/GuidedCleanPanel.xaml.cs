using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner.Storage;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Scanner.UI;

internal enum GuidedCleanState { Idle, Scanning, Ready, ConfirmBin, Cleaning, Done, Failed }

public sealed record CleanDetailVm(string Name, string Path, string SizeText);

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
        RunningNote = RunningText(preview.SkippedRunningApps);
        Details = preview.Sources
            .Select(s => new CleanDetailVm(SourceName(s.Source), s.Source.Path, ShellHelpers.FormatBytes(s.Bytes)))
            .ToList();
    }

    internal CleanGroupVm(CleanGroupResult result)
    {
        Kind = result.Kind;
        Bytes = result.FreedBytes;
        _isSelected = true;
        Title = Texts(result.Kind).Title;
        Description = result.SkippedFiles == 0
            ? UiText.Pick("Tamamlandı.", "Done.")
            : UiText.Pick(
                $"{UiText.Count(result.SkippedFiles)} dosya silinemedi: başka bir program kullanıyor.",
                $"{UiText.Count(result.SkippedFiles)} files could not be deleted: another program is using them.");
        SizeText = ShellHelpers.FormatBytes(result.FreedBytes);
        FilesText = UiText.Pick($"{UiText.Count(result.DeletedFiles)} silindi", $"{UiText.Count(result.DeletedFiles)} deleted");
        RunningNote = string.Empty;
        Details = [];
    }

    internal CleanGroupKind Kind { get; }
    internal long Bytes { get; }
    public string Title { get; }
    public string Description { get; }
    public string SizeText { get; }
    public string FilesText { get; }
    public string RunningNote { get; }
    public bool HasRunningNote => RunningNote.Length > 0;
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

    /// <summary>The cleaners name their folders in English; Windows folders get a Turkish name, app names stay.</summary>
    internal static string SourceName(CleanSource source) => source.Id switch
    {
        "user-temp" => UiText.Pick("Kullanıcı geçici klasörü", "User temp folder"),
        "windows-temp" => UiText.Pick("Windows geçici klasörü", "Windows temp folder"),
        "crash-dumps" => UiText.Pick("Uygulama çökme dökümleri", "App crash dumps"),
        "win-minidumps" => UiText.Pick("Mavi ekran dökümleri", "Blue screen dumps"),
        "win-update-download" => UiText.Pick("Windows Update indirmeleri", "Windows Update downloads"),
        "win-delivery-opt-sw" or "win-delivery-opt-pd" => UiText.Pick("Teslim en iyileştirme önbelleği", "Delivery Optimization cache"),
        _ when source.Id.StartsWith("wer-", StringComparison.Ordinal) => UiText.Pick("Windows hata raporları", "Windows error reports"),
        _ when source.Group == CleanGroupKind.ShaderCache => source.Name.Replace(" Shader Cache", string.Empty, StringComparison.Ordinal),
        _ => source.Name
    };

    internal static string RunningText(IReadOnlyList<string> apps)
    {
        if (apps.Count == 0) return string.Empty;
        // "Google Chrome (Default)" and "Google Chrome (Profile 1)" are one open browser to the user.
        var names = string.Join(", ", apps.Select(a => a.Split(" (")[0]).Distinct(StringComparer.OrdinalIgnoreCase));
        return UiText.Pick(
            $"Açık olduğu için atlandı: {names}. Temizlemek için kapatıp yeniden tarayın.",
            $"Skipped because it is open: {names}. Close it and scan again to clean it.");
    }

    internal static (string Title, string Description) Texts(CleanGroupKind kind) => kind switch
    {
        CleanGroupKind.TemporaryFiles => (
            UiText.Pick("Geçici dosyalar", "Temporary files"),
            UiText.Pick("Programların ve kurulumların geride bıraktığı dosyalar. Son 24 saatin dosyaları kalır.",
                "Files left behind by programs and installers. Files from the last 24 hours are kept.")),
        CleanGroupKind.WindowsUpdate => (
            UiText.Pick("Windows güncelleme dosyaları", "Windows update files"),
            UiText.Pick("Eski güncelleme indirmeleri. Son 10 günün dosyaları kalır.",
                "Old update downloads. Files from the last 10 days are kept.")),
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
            UiText.Pick("Discord ve VS Code gibi uygulamaların geçici verisi. Hesabınız ve ayarlarınız kalır.",
                "Temporary data of apps such as Discord and VS Code. Your account and settings stay.")),
        CleanGroupKind.DeveloperCache => (
            UiText.Pick("Geliştirici paket önbelleği", "Developer package cache"),
            UiText.Pick("npm, NuGet ve pip paketleri. Silinirse bir sonraki kurulumda yeniden indirilir.",
                "npm, NuGet and pip packages. If deleted, the next install downloads them again.")),
        CleanGroupKind.ShaderCache => (
            UiText.Pick("Oyun gölgelendirici önbelleği", "Game shader cache"),
            UiText.Pick("Silinirse oyunlar ilk açılışta yavaşlar ve takılabilir. Yalnızca grafik hatası varsa silin.",
                "If deleted, games start slower and can stutter at first. Only delete it to fix graphics problems.")),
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
    private GuidedCleanResult? _result;
    private CancellationTokenSource? _cts;
    private string? _error;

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

    /// <summary>The user's cache protection settings, read again before every scan and clean.</summary>
    internal Func<(bool ProtectShaders, IReadOnlyList<string> Exclusions)> ReadRules { get; set; } = () => (false, []);

    internal event EventHandler? Cleaned;

    internal void ApplyLanguage()
    {
        // Rows hold their text, so a language change rebuilds them and keeps the ticks.
        if (_lastPreview is not null && State is GuidedCleanState.Ready or GuidedCleanState.ConfirmBin)
        {
            var ticked = _groups.Where(g => g.IsSelected).Select(g => g.Kind).ToHashSet();
            ShowPreview(_lastPreview!, ticked);
            return;
        }
        if (_result is not null && State == GuidedCleanState.Done)
        {
            ShowResult(_result);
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
        GroupList.ItemsSource = _groups;
        SetState(GuidedCleanState.Ready);
    }

    private async Task CleanAsync()
    {
        var selected = _groups.Where(g => g.IsSelected && g.CanSelect).Select(g => g.Kind).ToList();
        if (selected.Count == 0) return;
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
            var result = await Task.Run(() => _service.Clean(selected, protect, exclusions, progress, cts.Token));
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

    internal void ShowResult(GuidedCleanResult result)
    {
        _result = result;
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
        SecondButton.Visibility = State is GuidedCleanState.Idle or GuidedCleanState.Failed or GuidedCleanState.Done
            ? Visibility.Collapsed
            : Visibility.Visible;
        SecondButton.Content = State switch
        {
            GuidedCleanState.Ready => UiText.Pick("Yeniden tara", "Scan again"),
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

            case GuidedCleanState.Ready when _groups.Count == 0:
                HeadText.Text = UiText.Pick("Tarama bitti", "Scan finished");
                AmountText.Text = UiText.Pick("Temizlenecek bir şey yok", "Nothing to clean");
                NoteText.Text = UiText.Pick("Bilgisayarınız zaten temiz.", "Your PC is already clean.");
                MainButton.Content = UiText.Pick("Yeniden tara", "Scan again");
                SecondButton.Visibility = Visibility.Collapsed;
                break;

            case GuidedCleanState.Ready:
                var bytes = SelectedBytes();
                var any = _groups.Any(g => g.IsSelected && g.CanSelect);
                HeadText.Text = UiText.Pick("Seçtiklerinizle açılacak yer", "Space you gain with your selection");
                AmountText.Text = ShellHelpers.FormatBytes(bytes);
                NoteText.Text = UiText.Pick(
                    $"Bulunan toplam: {ShellHelpers.FormatBytes(_groups.Sum(g => g.Bytes))}. İşaretsiz satırlara dokunulmaz.",
                    $"Found in total: {ShellHelpers.FormatBytes(_groups.Sum(g => g.Bytes))}. Unticked rows are left alone.");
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
                if (r.SkippedRunningApps.Count > 0) note += " " + CleanGroupVm.RunningText(r.SkippedRunningApps);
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

    private long SelectedBytes() => _groups.Where(g => g.IsSelected && g.CanSelect).Sum(g => g.Bytes);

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
            case GuidedCleanState.Ready when _groups.Count > 0:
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
