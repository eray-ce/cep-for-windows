using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CEpWindows.Interop;
using CEpWindows.Models;
using Clipboard = System.Windows.Clipboard;

namespace CEpWindows.Services;

/// <summary>
/// Win32 AddClipboardFormatListener ile sıfır CPU tüketimli Windows pano dinleyicisi.
/// Metin, URL ve ekran görüntülerini (Win+Shift+S / PrintScreen) otomatik yakalar;
/// şifre yöneticileri ve dahili CEp kopyalamalarını hariç tutar.
/// </summary>
public sealed class ClipboardMonitorService : IDisposable
{
    public const string InternalMarkerFormat = "CEpWindows.InternalCopy";

    private static readonly HashSet<string> ExcludedProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "1password",
        "bitwarden",
        "keepass",
        "keepassxc",
        "lastpass",
        "dashlane",
        "enpass",
        "nordpass",
        "roboform",
        "protonpass"
    };

    private HwndSource? _hwndSource;
    private bool _isListening;
    private DateTime _ignoreUntil = DateTime.MinValue;
    private readonly Dispatcher _dispatcher;

    public event Action<ClipboardItem>? ItemCaptured;

    public ClipboardMonitorService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public void Start()
    {
        if (_isListening) return;

        var parameters = new HwndSourceParameters("CEpClipboardListener")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
        NativeMethods.AddClipboardFormatListener(_hwndSource.Handle);
        _isListening = true;
    }

    public void SuppressBriefly(int milliseconds = 450)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        if (until > _ignoreUntil) _ignoreUntil = until;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_CLIPBOARDUPDATE)
        {
            if (DateTime.UtcNow >= _ignoreUntil)
            {
                // Bazı uygulamalar panoyu yazarken kısa kilit koyar -> 40ms gecikmeyle oku
                var timer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(45)
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    TryCaptureClipboard();
                };
                timer.Start();
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void TryCaptureClipboard()
    {
        if (DateTime.UtcNow < _ignoreUntil) return;

        var (sourceName, processName) = GetForegroundAppInfo();
        if (!string.IsNullOrEmpty(processName) && ExcludedProcesses.Contains(processName))
            return;

        try
        {
            var dataObj = Clipboard.GetDataObject();
            if (dataObj == null) return;

            // CEp dahili kopyalaması veya Windows şifre yöneticisi koruması
            if (dataObj.GetDataPresent(InternalMarkerFormat)) return;
            if (dataObj.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return;

            if (dataObj.GetDataPresent("CanIncludeInClipboardHistory"))
            {
                try
                {
                    if (dataObj.GetData("CanIncludeInClipboardHistory") is MemoryStream ms &&
                        ms.Length >= 4 &&
                        BitConverter.ToInt32(ms.ToArray(), 0) == 0)
                    {
                        return;
                    }
                }
                catch { }
            }

            // 1. Görsel / Ekran Görüntüsü önceliği
            if (Clipboard.ContainsImage())
            {
                var bitmapSource = Clipboard.GetImage();
                if (bitmapSource != null && bitmapSource.PixelWidth > 0 && bitmapSource.PixelHeight > 0)
                {
                    var pngBytes = EncodePng(bitmapSource);
                    if (pngBytes.Length > 0)
                    {
                        var item = DatabaseService.Shared.UpsertImageItem(
                            pngBytes,
                            bitmapSource.PixelWidth,
                            bitmapSource.PixelHeight,
                            sourceName);
                        ItemCaptured?.Invoke(item);
                        return;
                    }
                }
            }

            // 2. Metin / URL
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    var item = DatabaseService.Shared.UpsertTextItem(text, sourceName);
                    ItemCaptured?.Invoke(item);
                }
            }
        }
        catch
        {
            // Pano o an başka uygulama tarafından kilitliyse sessizce geç
        }
    }

    private static byte[] EncodePng(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public static (string DisplayName, string ProcessName) GetForegroundAppInfo()
    {
        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return ("Windows", string.Empty);

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return ("Windows", string.Empty);

            using var proc = Process.GetProcessById((int)pid);
            var procName = proc.ProcessName ?? string.Empty;
            string display = procName;
            try
            {
                var desc = proc.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) display = desc.Trim();
            }
            catch
            {
                // UWP veya korumalı sistem süreçlerinde MainModule erişilemeyebilir
            }

            return (string.IsNullOrWhiteSpace(display) ? "Windows" : display, procName);
        }
        catch
        {
            return ("Windows", string.Empty);
        }
    }

    public void Dispose()
    {
        if (_hwndSource != null)
        {
            if (_isListening)
            {
                NativeMethods.RemoveClipboardFormatListener(_hwndSource.Handle);
                _isListening = false;
            }
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }
}
