using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using CEpWindows.Interop;

namespace CEpWindows.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HotCornerPosition
{
    BottomLeft,
    BottomRight,
    TopLeft,
    TopRight,
    Disabled
}

public sealed class AppSettingsData
{
    public HotCornerPosition HotCornerPosition { get; set; } = HotCornerPosition.BottomLeft;
    public uint MainHotKeyCode { get; set; } = NativeMethods.VK_P;
    public uint MainHotKeyModifiers { get; set; } = NativeMethods.MOD_CONTROL;
    public uint LauncherHotKeyCode { get; set; } = NativeMethods.VK_SPACE;
    public uint LauncherHotKeyModifiers { get; set; } = NativeMethods.MOD_CONTROL;
    public int DefaultsVersion { get; set; } = 0;
    public bool SnippetsEnabled { get; set; } = true;
}

public sealed class AppSettings
{
    private const int CurrentDefaultsVersion = 2;
    private static readonly Lazy<AppSettings> LazyInstance = new(() => new AppSettings());
    public static AppSettings Shared => LazyInstance.Value;

    private readonly string _settingsPath;
    private AppSettingsData _data;

    public event Action? SettingsChanged;
    public event Action? MainHotKeyChanged;
    public event Action? LauncherHotKeyChanged;

    private AppSettings()
    {
        var appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CEp");
        Directory.CreateDirectory(appDir);
        _settingsPath = Path.Combine(appDir, "settings.json");
        _data = Load();
    }

    public HotCornerPosition HotCornerPosition
    {
        get => _data.HotCornerPosition;
        set
        {
            if (_data.HotCornerPosition == value) return;
            _data.HotCornerPosition = value;
            Save();
            SettingsChanged?.Invoke();
        }
    }

    public uint MainHotKeyCode
    {
        get => _data.MainHotKeyCode;
        private set => _data.MainHotKeyCode = value;
    }

    public uint MainHotKeyModifiers
    {
        get => _data.MainHotKeyModifiers;
        private set => _data.MainHotKeyModifiers = value;
    }

    public uint LauncherHotKeyCode
    {
        get => _data.LauncherHotKeyCode;
        private set => _data.LauncherHotKeyCode = value;
    }

    public uint LauncherHotKeyModifiers
    {
        get => _data.LauncherHotKeyModifiers;
        private set => _data.LauncherHotKeyModifiers = value;
    }

    public bool SnippetsEnabled
    {
        get => _data.SnippetsEnabled;
        set
        {
            if (_data.SnippetsEnabled == value) return;
            _data.SnippetsEnabled = value;
            Save();
            SettingsChanged?.Invoke();
        }
    }

    public string MainHotKeyDisplay =>
        Services.HotKeyService.FormatShortcut(MainHotKeyModifiers, MainHotKeyCode);

    public string LauncherHotKeyDisplay =>
        Services.HotKeyService.FormatShortcut(LauncherHotKeyModifiers, LauncherHotKeyCode);

    public void UpdateMainHotKey(uint keyCode, uint modifiers)
    {
        MainHotKeyCode = keyCode;
        MainHotKeyModifiers = modifiers;
        Save();
        MainHotKeyChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    public void ResetMainHotKeyToDefault()
    {
        UpdateMainHotKey(NativeMethods.VK_P, NativeMethods.MOD_CONTROL);
    }

    public void UpdateLauncherHotKey(uint keyCode, uint modifiers)
    {
        LauncherHotKeyCode = keyCode;
        LauncherHotKeyModifiers = modifiers;
        Save();
        LauncherHotKeyChanged?.Invoke();
        SettingsChanged?.Invoke();
    }

    public void ResetLauncherHotKeyToDefault()
    {
        UpdateLauncherHotKey(NativeMethods.VK_SPACE, NativeMethods.MOD_CONTROL);
    }

    public static bool OpensAtTop(HotCornerPosition pos) =>
        pos == HotCornerPosition.TopLeft || pos == HotCornerPosition.TopRight;

    public static bool PinsOnLeft(HotCornerPosition pos) =>
        pos == HotCornerPosition.BottomRight || pos == HotCornerPosition.TopRight;

    public static string ShortLabel(HotCornerPosition pos) => pos switch
    {
        HotCornerPosition.BottomLeft => "Sol Alt",
        HotCornerPosition.BottomRight => "Sağ Alt",
        HotCornerPosition.TopLeft => "Sol Üst",
        HotCornerPosition.TopRight => "Sağ Üst",
        _ => "Kapalı"
    };

    private AppSettingsData Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                var parsed = JsonSerializer.Deserialize<AppSettingsData>(json);
                if (parsed != null)
                {
                    bool changed = false;
                    if (parsed.DefaultsVersion < CurrentDefaultsVersion)
                    {
                        parsed.MainHotKeyCode = NativeMethods.VK_P;
                        parsed.MainHotKeyModifiers = NativeMethods.MOD_CONTROL;
                        parsed.LauncherHotKeyCode = NativeMethods.VK_SPACE;
                        parsed.LauncherHotKeyModifiers = NativeMethods.MOD_CONTROL;
                        parsed.DefaultsVersion = CurrentDefaultsVersion;
                        changed = true;
                    }
                    if (parsed.MainHotKeyCode == 0 || parsed.MainHotKeyModifiers == 0)
                    {
                        parsed.MainHotKeyCode = NativeMethods.VK_P;
                        parsed.MainHotKeyModifiers = NativeMethods.MOD_CONTROL;
                        changed = true;
                    }
                    if (parsed.LauncherHotKeyCode == 0 || parsed.LauncherHotKeyModifiers == 0)
                    {
                        parsed.LauncherHotKeyCode = NativeMethods.VK_SPACE;
                        parsed.LauncherHotKeyModifiers = NativeMethods.MOD_CONTROL;
                        changed = true;
                    }
                    if (changed)
                    {
                        _data = parsed;
                        Save();
                    }
                    return parsed;
                }
            }
        }
        catch
        {
            // Bozuk ayar dosyası varsa varsayılanlarla başla
        }

        var fresh = new AppSettingsData { DefaultsVersion = CurrentDefaultsVersion };
        _data = fresh;
        Save();
        return fresh;
    }

    private void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(_data, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Yazma hatasında uygulamayı düşürme
        }
    }
}
