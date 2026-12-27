using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Fosheptic.Scanner.SystemTools;

namespace Fosheptic.Scanner.UI;

public sealed class UndoRowVm : INotifyPropertyChanged
{
    private bool _asking;
    private string _error = string.Empty;

    internal UndoRowVm(UndoEntry entry, string header)
    {
        Entry = entry;
        Header = header;
        When = entry.When is { } when
            ? UiText.Pick("Değiştirildi: ", "Changed: ") + when.LocalDateTime.ToString("g")
            : string.Empty;
        if (entry.RestartNeeded)
        {
            var restart = UiText.Pick("Yeniden başlatınca etkili olur", "Takes effect after a restart");
            When = When.Length == 0 ? restart : $"{When} · {restart}";
        }
    }

    internal UndoEntry Entry { get; }
    public string Header { get; }
    public bool HasHeader => Header.Length > 0;
    public string Title => Entry.Title;
    public string Detail => Entry.Detail;
    public string When { get; }
    public string Error { get => _error; internal set { _error = value; Raise(nameof(Error)); Raise(nameof(HasError)); } }
    public bool HasError => _error.Length > 0;

    /// <summary>What was removed as suspicious asks once more before it comes back.</summary>
    internal bool Asking { get => _asking; set { _asking = value; Raise(nameof(ButtonText)); Raise(nameof(AccessibleButton)); } }
    public string ButtonText => _asking ? UiText.Pick("Emin misiniz?", "Are you sure?") : UiText.Pick("Geri al", "Undo");
    public string AccessibleButton => $"{ButtonText}: {Title}";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One list of everything the app has changed on this PC, each with its own undo.</summary>
public partial class UndoCenterPanel : UserControl
{
    private readonly UndoCenterService _service;
    private IReadOnlyList<UndoEntry> _entries = [];
    private bool _askingAll;
    private bool _busy;
    private bool _loaded;
    private string? _note;

    public UndoCenterPanel() : this(null) { }

    internal UndoCenterPanel(UndoCenterService? service)
    {
        _service = service ?? new UndoCenterService();
        InitializeComponent();
        Relic.Source = MercuryEffect.Picture("hourglass.png");
        ApplyLanguage();
    }

    internal IReadOnlyList<UndoRowVm> Rows { get; private set; } = [];

    internal event EventHandler? Changed;

    internal void ApplyLanguage()
    {
        RestoreTitle.Text = UiText.Pick("Daha geriye gitmek isterseniz", "If you need to go back further");
        RestoreText.Text = UiText.Pick(
            "Windows Sistem Geri Yükleme bütün bilgisayarı daha önceki bir güne döndürür. Belgelerinize dokunmaz.",
            "Windows System Restore takes the whole PC back to an earlier day. It does not touch your documents.");
        RestoreButton.Content = UiText.Pick("Sistem Geri Yükleme'yi aç", "Open System Restore");
        // Titles come from the service in the current language.
        if (_loaded && !_busy) _ = RefreshAsync();
        else Render();
    }

    internal async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        Render();
        try { Show(await Task.Run(_service.List)); }
        finally
        {
            _busy = false;
            Render();
        }
    }

    internal void Show(IReadOnlyList<UndoEntry> entries)
    {
        _loaded = true;
        _entries = entries;
        var rows = new List<UndoRowVm>();
        foreach (var group in entries.GroupBy(e => e.Category).OrderBy(g => g.Key))
        {
            var header = CategoryName(group.Key);
            foreach (var entry in group)
            {
                rows.Add(new UndoRowVm(entry, header));
                header = string.Empty;
            }
        }
        Rows = rows;
        EntryList.ItemsSource = rows;
        _askingAll = false;
        Render();
    }

    private static string CategoryName(UndoCategory category) => category switch
    {
        UndoCategory.Performance => UiText.Pick("Performans", "Performance"),
        UndoCategory.Tweaks => UiText.Pick("Derin ayarlar", "Deep tweaks"),
        UndoCategory.Privacy => UiText.Pick("Gizlilik", "Privacy"),
        UndoCategory.Network => UiText.Pick("Ağ", "Network"),
        UndoCategory.Windows => UiText.Pick("Windows ayarları", "Windows settings"),
        UndoCategory.Removed => UiText.Pick("Güvenlik için kaldırılanlar", "Removed for safety"),
        _ => UiText.Pick("Karantinadaki dosyalar", "Files in quarantine")
    };

    private void Render()
    {
        var settings = _entries.Count(e => !UndoCenterService.OneByOne(e));
        EntryList.IsEnabled = !_busy;
        AllButton.IsEnabled = !_busy;
        SecondButton.IsEnabled = !_busy;
        AllButton.Visibility = settings > 0 ? Visibility.Visible : Visibility.Collapsed;
        SecondButton.Content = _askingAll ? UiText.Pick("Vazgeç", "Cancel") : UiText.Pick("Listeyi yenile", "Refresh list");

        if (_askingAll)
        {
            HeadText.Text = UiText.Pick($"{settings} ayar geri alınsın mı?", $"Undo {settings} settings?");
            NoteText.Text = UiText.Pick(
                "Hepsi Fosheptic değiştirmeden önceki değerine döner. Karantinadaki dosyalar ve güvenlik için kaldırılanlar olduğu gibi kalır.",
                "Each goes back to the value it had before Fosheptic changed it. Quarantined files and things removed for safety stay as they are.");
            AllButton.Content = UiText.Pick("Evet, hepsini geri al", "Yes, undo all");
            return;
        }

        AllButton.Content = UiText.Pick("Tüm ayarları geri al", "Undo all settings");
        HeadText.Text = _busy
            ? UiText.Pick("Bir saniye…", "One moment…")
            : _entries.Count == 0
                ? UiText.Pick("Geri alınacak bir şey yok", "Nothing to undo")
                : UiText.Pick($"{_entries.Count} değişiklik geri alınabilir", $"{_entries.Count} changes can be undone");
        NoteText.Text = _note ?? (_entries.Count == 0
            ? UiText.Pick(
                "Fosheptic bir Windows ayarını değiştirdiğinde eski değeri saklar ve burada gösterir.",
                "When Fosheptic changes a Windows setting, it keeps the old value and lists it here.")
            : UiText.Pick(
                "Fosheptic'in bu bilgisayarda değiştirdikleri. Her biri eski değerine tek tek dönebilir. Silinen önbellek dosyaları geri gelmez.",
                "What Fosheptic changed on this PC. Each one can go back to its old value. Deleted cache files do not come back."));
    }

    private async void OnUndoClick(object sender, RoutedEventArgs args)
    {
        if ((sender as FrameworkElement)?.DataContext is not UndoRowVm row || _busy) return;
        await UndoAsync(row);
    }

    internal async Task UndoAsync(UndoRowVm row)
    {
        if (UndoCenterService.OneByOne(row.Entry) && !row.Asking)
        {
            foreach (var other in Rows) other.Asking = false;
            row.Asking = true;
            return;
        }

        _busy = true;
        Render();
        var outcome = await Task.Run(() => UndoCenterService.Run(row.Entry));
        _busy = false;
        row.Asking = false;
        if (!outcome.Success)
        {
            row.Error = outcome.Message;
            Render();
            return;
        }
        _note = UiText.Pick($"Geri alındı: {row.Title}", $"Undone: {row.Title}");
        await RefreshAsync();
        _note = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async void OnAllClick(object sender, RoutedEventArgs args)
    {
        if (_busy) return;
        if (!_askingAll)
        {
            _askingAll = true;
            Render();
            return;
        }

        _askingAll = false;
        _busy = true;
        Render();
        var result = await Task.Run(_service.UndoAllSettings);
        _busy = false;
        _note = UiText.Pick($"{result.Restored} ayar geri alındı.", $"{result.Restored} settings were undone.");
        if (result.Failed.Count > 0)
            _note += " " + UiText.Pick("Geri alınamayanlar: ", "Could not be undone: ") + string.Join(" · ", result.Failed);
        await RefreshAsync();
        _note = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async void OnSecondClick(object sender, RoutedEventArgs args)
    {
        if (_askingAll)
        {
            _askingAll = false;
            Render();
            return;
        }
        await RefreshAsync();
    }

    private void OnSystemRestoreClick(object sender, RoutedEventArgs args)
    {
        try
        {
            var path = Path.Combine(Environment.SystemDirectory, "rstrui.exe");
            using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or InvalidOperationException)
        {
            RestoreText.Text = UiText.Pick("Sistem Geri Yükleme açılamadı: ", "System Restore could not be opened: ") + ex.Message;
        }
    }
}
