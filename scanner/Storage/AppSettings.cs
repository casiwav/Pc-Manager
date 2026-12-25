using System.IO;
using System.Text.Json;

namespace Fosheptic.Scanner.Storage;

internal sealed record AppSettingsData
{
    public string Language { get; init; } = "en";
    public bool MinimizeToTray { get; init; } = true;
    public bool AutoRamCleanEnabled { get; init; } = false;
    public int AutoRamThresholdPercent { get; init; } = 75;
    public int AutoRamIntervalMinutes { get; init; } = 15;
    public bool AutoTempCleanOnStartup { get; init; } = false;
    public bool AutoTrimIdleProcesses { get; init; } = false;
    /// <summary>Hides the pages meant for experts. Nothing is switched off, and Ctrl+K still opens them.</summary>
    public bool SimpleView { get; init; }
    public bool CheckUpdatesOnStartup { get; set; } = true;
    public bool StartWithWindowsInTray { get; init; } = false;
    public bool ProtectGameShaderCaches { get; init; } = true;
    public bool EnableCommandDock { get; init; } = true;
    /// <summary>Global Ctrl+Shift+H. Off for new installs; a settings file written before this field existed keeps it on.</summary>
    public bool MiniHudHotkeyEnabled { get; init; }
    public bool ShowMiniHud { get; init; }
    public bool ThermalAlertEnabled { get; init; } = true;
    public bool GameWatcherEnabled { get; init; }
    /// <summary>True once <see cref="StartWithWindowsInTray"/> is known to be the user's own choice.</summary>
    public bool AutoStartChoiceRecorded { get; init; }
    public IReadOnlyList<string> ExcludedCacheEntries { get; init; } = [];

    public AppSettingsData() { }

    internal AppSettingsData(string language)
    {
        Language = language;
    }

    public bool Equals(AppSettingsData? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return string.Equals(Language, other.Language, StringComparison.Ordinal) &&
               MinimizeToTray == other.MinimizeToTray &&
               AutoRamCleanEnabled == other.AutoRamCleanEnabled &&
               AutoRamThresholdPercent == other.AutoRamThresholdPercent &&
               AutoRamIntervalMinutes == other.AutoRamIntervalMinutes &&
               AutoTempCleanOnStartup == other.AutoTempCleanOnStartup &&
               AutoTrimIdleProcesses == other.AutoTrimIdleProcesses &&
               SimpleView == other.SimpleView &&
               CheckUpdatesOnStartup == other.CheckUpdatesOnStartup &&
               StartWithWindowsInTray == other.StartWithWindowsInTray &&
               ProtectGameShaderCaches == other.ProtectGameShaderCaches &&
               EnableCommandDock == other.EnableCommandDock &&
               MiniHudHotkeyEnabled == other.MiniHudHotkeyEnabled &&
               ShowMiniHud == other.ShowMiniHud &&
               ThermalAlertEnabled == other.ThermalAlertEnabled &&
               GameWatcherEnabled == other.GameWatcherEnabled &&
               AutoStartChoiceRecorded == other.AutoStartChoiceRecorded &&
               (ExcludedCacheEntries ?? []).SequenceEqual(other.ExcludedCacheEntries ?? [], StringComparer.Ordinal);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Language);
        hash.Add(MinimizeToTray);
        hash.Add(AutoRamCleanEnabled);
        hash.Add(AutoRamThresholdPercent);
        hash.Add(AutoRamIntervalMinutes);
        hash.Add(AutoTempCleanOnStartup);
        hash.Add(AutoTrimIdleProcesses);
        hash.Add(SimpleView);
        hash.Add(CheckUpdatesOnStartup);
        hash.Add(StartWithWindowsInTray);
        hash.Add(ProtectGameShaderCaches);
        hash.Add(EnableCommandDock);
        hash.Add(MiniHudHotkeyEnabled);
        hash.Add(ShowMiniHud);
        hash.Add(ThermalAlertEnabled);
        hash.Add(GameWatcherEnabled);
        hash.Add(AutoStartChoiceRecorded);
        foreach (var entry in ExcludedCacheEntries ?? [])
            hash.Add(entry, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

internal sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    internal string FilePath { get; }

    private readonly Func<string, byte[]> _readBytes;
    private readonly Action<string, Exception> _log;
    private volatile bool _unreadable;

    internal AppSettings(
        string? filePath = null,
        Func<string, byte[]>? readBytes = null,
        Action<string, Exception>? log = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FOSHEPTIC", "settings.json")
            : filePath;
        _readBytes = readBytes ?? File.ReadAllBytes;
        _log = log ?? ((source, ex) => Entry.WriteCrashLog(source, ex));
    }

    internal AppSettingsData Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                _unreadable = false;
                return new AppSettingsData();
            }

            var data = Parse(_readBytes(FilePath));
            _unreadable = false;
            return Normalize(data);
        }
        catch (JsonException ex)
        {
            _unreadable = false;
            KeepBadCopy(ex);
            return new AppSettingsData();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file may be fine (locked by another program). Remember this so it is not overwritten.
            _unreadable = true;
            _log("Settings.ReadFailed", ex);
            return new AppSettingsData();
        }
    }

    private static AppSettingsData? Parse(byte[] bytes)
    {
        ReadOnlySpan<byte> json = bytes;
        if (json.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            json = json[3..];

        var data = JsonSerializer.Deserialize<AppSettingsData>(json, JsonOptions);
        if (data is null) return null;

        using var doc = JsonDocument.Parse(json.ToArray());
        var hasHotkeyField = doc.RootElement.EnumerateObject()
            .Any(p => string.Equals(p.Name, nameof(AppSettingsData.MiniHudHotkeyEnabled), StringComparison.OrdinalIgnoreCase));
        return hasHotkeyField ? data : data with { MiniHudHotkeyEnabled = true };
    }

    private void KeepBadCopy(Exception reason)
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
            var copy = $"{FilePath}.bad-{stamp}";
            File.Move(FilePath, copy, overwrite: true);
            _log($"Settings.Corrupt (kept as {Path.GetFileName(copy)})", reason);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _unreadable = true;
            _log("Settings.Corrupt (could not keep a copy)", ex);
        }
    }

    internal AppSettingsData Save(AppSettingsData settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = Normalize(settings);

        // After a failed read, check again: writing now could replace good settings with defaults.
        if (_unreadable)
        {
            _log("Settings.SaveSkipped", new IOException("settings.json could not be read, so it was not overwritten."));
            return normalized;
        }

        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var tmp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var bytes = JsonSerializer.SerializeToUtf8Bytes(normalized, JsonOptions);
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tmp, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { }
            }
        }
        return normalized;
    }

    internal AppSettingsData Update(Func<AppSettingsData, AppSettingsData> updater)
    {
        ArgumentNullException.ThrowIfNull(updater);
        return Save(updater(Load()));
    }

    internal string GetLanguage() => Load().Language;

    internal void SetLanguage(string language) => Save(Load() with { Language = NormalizeLanguage(language) });

    private static AppSettingsData Normalize(AppSettingsData? data)
    {
        if (data is null) return new AppSettingsData();
        return data with
        {
            Language = NormalizeLanguage(data.Language),
            AutoRamThresholdPercent = Math.Clamp(data.AutoRamThresholdPercent is > 0 ? data.AutoRamThresholdPercent : 75, 50, 95),
            AutoRamIntervalMinutes = Math.Clamp(data.AutoRamIntervalMinutes is > 0 ? data.AutoRamIntervalMinutes : 15, 5, 120),
            ExcludedCacheEntries = SystemTools.CacheExclusionPolicy.NormalizeExclusions(data.ExcludedCacheEntries)
        };
    }

    private static string NormalizeLanguage(string? lang) =>
        string.Equals(lang?.Trim(), "tr", StringComparison.OrdinalIgnoreCase) ? "tr" : "en";
}
