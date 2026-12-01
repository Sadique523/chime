using System.Text.Json;
using Chime.Models;
using Microsoft.Win32;

namespace Chime.Services;

public sealed class SettingsStore
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunName = "Chime";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _settingsPath;
    private readonly object _gate = new();

    public AppSettings Current { get; private set; }

    public SettingsStore()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Chime");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
        Current = Load();
        Current.StartWithWindows = IsStartupEnabled();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (parsed is not null)
                {
                    parsed.AppRules ??= new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);
                    return parsed;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupt settings file
        }

        return new AppSettings();
    }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                var json = JsonSerializer.Serialize(Current, JsonOptions);
                File.WriteAllText(_settingsPath, json);
            }
            catch
            {
                // Ignore transient disk write failures
            }
        }
    }

    public void SetDoNotDisturb(bool enabled)
    {
        Current.DoNotDisturb = enabled;
        Save();
    }

    public void SetAutoAdvertise(bool enabled)
    {
        Current.AutoAdvertise = enabled;
        Save();
    }

    public void SetPreferredDevice(string? deviceId)
    {
        Current.PreferredDeviceId = deviceId;
        Save();
    }

    public AppRule RecordAppSeen(string appIdentifier, string displayName)
    {
        lock (_gate)
        {
            if (!Current.AppRules.TryGetValue(appIdentifier, out var rule))
            {
                rule = new AppRule
                {
                    AppIdentifier = appIdentifier,
                    DisplayName = displayName,
                    Muted = false,
                    Count = 0
                };
                Current.AppRules[appIdentifier] = rule;
            }

            if (!string.IsNullOrWhiteSpace(displayName))
            {
                rule.DisplayName = displayName;
            }

            rule.Count++;
            rule.LastSeen = DateTimeOffset.Now;
        }

        Save();
        return Current.AppRules[appIdentifier];
    }

    public void SetAppMuted(string appIdentifier, bool muted)
    {
        lock (_gate)
        {
            if (Current.AppRules.TryGetValue(appIdentifier, out var rule))
            {
                rule.Muted = muted;
            }
            else
            {
                Current.AppRules[appIdentifier] = new AppRule
                {
                    AppIdentifier = appIdentifier,
                    DisplayName = appIdentifier,
                    Muted = muted
                };
            }
        }

        Save();
    }

    public bool IsAppMuted(string appIdentifier)
    {
        lock (_gate)
        {
            return Current.AppRules.TryGetValue(appIdentifier, out var rule) && rule.Muted;
        }
    }

    public string? GetCachedDisplayName(string appIdentifier)
    {
        lock (_gate)
        {
            if (Current.AppRules.TryGetValue(appIdentifier, out var rule) &&
                !string.IsNullOrWhiteSpace(rule.DisplayName) &&
                !string.Equals(rule.DisplayName, appIdentifier, StringComparison.OrdinalIgnoreCase))
            {
                return rule.DisplayName;
            }

            return null;
        }
    }

    public void SetStartWithWindows(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is not null)
            {
                if (enabled)
                {
                    var exePath = Environment.ProcessPath;
                    if (!string.IsNullOrWhiteSpace(exePath))
                    {
                        key.SetValue(AppRunName, $"\"{exePath}\" --minimized");
                    }
                }
                else
                {
                    key.DeleteValue(AppRunName, throwOnMissingValue: false);
                }
            }
        }
        catch
        {
            // Ignore registry errors
        }

        Current.StartWithWindows = IsStartupEnabled();
        Save();
    }

    private static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(AppRunName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }
}
