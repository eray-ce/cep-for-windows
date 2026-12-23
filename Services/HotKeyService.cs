using System;
using System.Collections.Generic;
using System.Windows.Input;
using System.Windows.Interop;
using CEpWindows.Interop;
using CEpWindows.Models;

namespace CEpWindows.Services;

/// <summary>
/// Win32 RegisterHotKey ile ana pencere kısayolunu (varsayılan Ctrl+I)
/// ve her pin için atanan özel global kısayolları yönetir.
/// </summary>
public sealed class HotKeyService : IDisposable
{
    private const int MainHotKeyId = 1000;
    private const int LauncherHotKeyId = 1001;
    private const int PinHotKeyStartId = 2000;

    private HwndSource? _hwndSource;
    private readonly Dictionary<int, string> _pinHotKeys = new();
    private bool _mainRegistered;
    private bool _launcherRegistered;

    public event Action? MainHotKeyPressed;
    public event Action? LauncherHotKeyPressed;
    public event Action<string>? PinHotKeyPressed;

    public void Start()
    {
        if (_hwndSource != null) return;
        var parameters = new HwndSourceParameters("CEpHotKeyHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
        RegisterMainHotKey();
        RegisterLauncherHotKey();
    }

    public bool RegisterMainHotKey()
    {
        if (_hwndSource == null) return false;
        if (_mainRegistered)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, MainHotKeyId);
            _mainRegistered = false;
        }

        var mods = AppSettings.Shared.MainHotKeyModifiers | NativeMethods.MOD_NOREPEAT;
        var vk = AppSettings.Shared.MainHotKeyCode;
        _mainRegistered = NativeMethods.RegisterHotKey(_hwndSource.Handle, MainHotKeyId, mods, vk);
        return _mainRegistered;
    }

    public bool RegisterLauncherHotKey()
    {
        if (_hwndSource == null) return false;
        if (_launcherRegistered)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, LauncherHotKeyId);
            _launcherRegistered = false;
        }

        var mods = AppSettings.Shared.LauncherHotKeyModifiers | NativeMethods.MOD_NOREPEAT;
        var vk = AppSettings.Shared.LauncherHotKeyCode;
        _launcherRegistered = NativeMethods.RegisterHotKey(_hwndSource.Handle, LauncherHotKeyId, mods, vk);
        return _launcherRegistered;
    }

    public void SyncPinHotKeys(IEnumerable<ClipboardItem> items)
    {
        if (_hwndSource == null) return;

        foreach (var id in _pinHotKeys.Keys)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, id);
        }
        _pinHotKeys.Clear();

        int nextId = PinHotKeyStartId;
        foreach (var item in items)
        {
            if (!item.IsPinned || !item.HasGlobalShortcut) continue;
            var mods = item.ShortcutModifiers!.Value | NativeMethods.MOD_NOREPEAT;
            var vk = item.ShortcutKeyCode!.Value;
            if (NativeMethods.RegisterHotKey(_hwndSource.Handle, nextId, mods, vk))
            {
                _pinHotKeys[nextId] = item.Id;
                nextId++;
            }
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            var id = wParam.ToInt32();
            if (id == MainHotKeyId)
            {
                MainHotKeyPressed?.Invoke();
                handled = true;
            }
            else if (id == LauncherHotKeyId)
            {
                LauncherHotKeyPressed?.Invoke();
                handled = true;
            }
            else if (_pinHotKeys.TryGetValue(id, out var itemId))
            {
                PinHotKeyPressed?.Invoke(itemId);
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    public static uint ToWin32Modifiers(ModifierKeys mods)
    {
        uint result = 0;
        if (mods.HasFlag(ModifierKeys.Control)) result |= NativeMethods.MOD_CONTROL;
        if (mods.HasFlag(ModifierKeys.Alt)) result |= NativeMethods.MOD_ALT;
        if (mods.HasFlag(ModifierKeys.Shift)) result |= NativeMethods.MOD_SHIFT;
        if (mods.HasFlag(ModifierKeys.Windows)) result |= NativeMethods.MOD_WIN;
        return result;
    }

    public static string FormatShortcut(uint modifiers, uint vk)
    {
        var parts = new List<string>();
        if ((modifiers & NativeMethods.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & NativeMethods.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & NativeMethods.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((modifiers & NativeMethods.MOD_WIN) != 0) parts.Add("Win");
        parts.Add(FormatVirtualKey(vk));
        return string.Join("+", parts);
    }

    private static string FormatVirtualKey(uint vk)
    {
        if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
        if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
        if (vk >= 0x70 && vk <= 0x7B) return $"F{vk - 0x6F}";
        return vk switch
        {
            0x20 => "Space",
            0x09 => "Tab",
            0x0D => "Enter",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => KeyInterop.KeyFromVirtualKey((int)vk).ToString()
        };
    }

    public void Dispose()
    {
        if (_hwndSource != null)
        {
            if (_mainRegistered)
                NativeMethods.UnregisterHotKey(_hwndSource.Handle, MainHotKeyId);
            if (_launcherRegistered)
                NativeMethods.UnregisterHotKey(_hwndSource.Handle, LauncherHotKeyId);
            foreach (var id in _pinHotKeys.Keys)
                NativeMethods.UnregisterHotKey(_hwndSource.Handle, id);
            _pinHotKeys.Clear();
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }
}
