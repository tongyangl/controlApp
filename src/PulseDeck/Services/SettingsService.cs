using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using PulseDeck.Models;

namespace PulseDeck.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _settingsPath;
    private readonly object _lock = new();
    private AppSettings _current;

    public event Action<AppSettings>? SettingsChanged;

    public SettingsService()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PulseDeck");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        _current = LoadInternal();
    }

    public AppSettings Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    public void Update(Action<AppSettings> mutator)
    {
        AppSettings snapshot;
        lock (_lock)
        {
            mutator(_current);
            SaveInternal(_current);
            ApplyStartupSetting(_current.LaunchOnStartup);
            snapshot = _current;
        }
        SettingsChanged?.Invoke(snapshot);
    }

    public void Replace(AppSettings newSettings)
    {
        lock (_lock)
        {
            _current = newSettings;
            SaveInternal(_current);
            ApplyStartupSetting(_current.LaunchOnStartup);
        }
        SettingsChanged?.Invoke(newSettings);
    }

    private AppSettings LoadInternal()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (parsed is not null)
                    return parsed;
            }
        }
        catch
        {
            // Fallback to defaults if config is corrupted
        }

        var defaults = new AppSettings();
        SaveInternal(defaults);
        return defaults;
    }

    private void SaveInternal(AppSettings settings)
    {
        try
        {
            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Ignore write failures
        }
    }

    private static void ApplyStartupSetting(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key is null) return;

            const string valueName = "PulseDeck";
            if (enabled)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                    key.SetValue(valueName, $"\"{exePath}\" --minimized");
            }
            else
            {
                if (key.GetValue(valueName) is not null)
                    key.DeleteValue(valueName, false);
            }
        }
        catch
        {
            // Non-fatal
        }
    }
}
