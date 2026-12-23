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
    public uint MainHotKeyCode { get; set; } = NativeMethods.VK_I;
    public uint MainHotKeyModifiers { get; set; } = NativeMethods.MOD_CONTROL;
    public bool SnippetsEnabled { get; set; } = true;
}

public sealed class AppSettings
{
    private static readonly Lazy<AppSettings> LazyInstance = new(() => new AppSettings());
    public static AppSettings Shared => LazyInstance.Value;

    private readonly string _settingsPath;
    private AppSettingsData _data;

    public event Action? SettingsChanged;
    public event Action? MainHotKeyChanged;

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
        UpdateMainHotKey(NativeMethods.VK_I, NativeMethods.MOD_CONTROL);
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
                    if (parsed.MainHotKeyCode == 0 || parsed.MainHotKeyModifiers == 0)
                    {
                        parsed.MainHotKeyCode = NativeMethods.VK_I;
                        parsed.MainHotKeyModifiers = NativeMethods.MOD_CONTROL;
                    }
                    return parsed;
                }
            }
        }
        catch
        {
            // Bozuk ayar dosyası varsa varsayılanlarla başla
        }

        return new AppSettingsData();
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
