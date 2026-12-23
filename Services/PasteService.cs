using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using CEpWindows.Interop;
using CEpWindows.Models;
using Clipboard = System.Windows.Clipboard;
using DataObject = System.Windows.DataObject;
using DataFormats = System.Windows.DataFormats;

namespace CEpWindows.Services;

/// <summary>
/// Panoya yazma, önceki pencereye odak iadesiyle doğrudan Ctrl+V yapıştırma,
/// Quicklink açma ve sürükle-bırak DataObject hazırlama servisi.
/// </summary>
public sealed class PasteService
{
    private readonly ClipboardMonitorService _monitor;

    public PasteService(ClipboardMonitorService monitor)
    {
        _monitor = monitor;
    }

    public bool CopyToClipboard(ClipboardItem item)
    {
        try
        {
            _monitor.SuppressBriefly(600);
            var data = new DataObject();
            data.SetData(ClipboardMonitorService.InternalMarkerFormat, true);

            if (item.Kind == ClipboardItemKind.Image)
            {
                var path = DatabaseService.Shared.GetImageFullPath(item.ImageFilename);
                var bmp = DatabaseService.Shared.LoadBitmap(item.ImageFilename);
                if (bmp == null) return false;

                data.SetImage(bmp);
                if (path != null)
                {
                    var files = new StringCollection { path };
                    data.SetFileDropList(files);
                }
            }
            else
            {
                data.SetText(item.TextContent ?? string.Empty);
            }

            Clipboard.SetDataObject(data, true);
            DatabaseService.Shared.TouchItem(item.Id);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void CopyRawTextSilently(string text)
    {
        try
        {
            _monitor.SuppressBriefly(600);
            var data = new DataObject();
            data.SetData(ClipboardMonitorService.InternalMarkerFormat, true);
            data.SetText(text);
            Clipboard.SetDataObject(data, true);
        }
        catch
        {
            // Sessizce geç
        }
    }

    public async Task ExecuteOrPasteAsync(ClipboardItem item, IntPtr targetHwnd, Action? hideWindowsBeforePaste = null)
    {
        if (item.Kind == ClipboardItemKind.Quicklink)
        {
            hideWindowsBeforePaste?.Invoke();
            OpenQuicklink(item.TextContent ?? string.Empty);
            DatabaseService.Shared.TouchItem(item.Id);
            return;
        }

        if (!CopyToClipboard(item)) return;

        hideWindowsBeforePaste?.Invoke();

        // Önceki pencere odağına dön ve Ctrl+V gönder
        await Task.Delay(45);
        if (targetHwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(targetHwnd);
            await Task.Delay(45);
        }

        SendCtrlV();
    }

    public static void OpenQuicklink(string rawTarget)
    {
        if (string.IsNullOrWhiteSpace(rawTarget)) return;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(rawTarget.Trim().Trim('"'));
            if (!expanded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !expanded.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !Path.IsPathRooted(expanded) &&
                !expanded.StartsWith(@"\\") &&
                expanded.Contains('.') &&
                !expanded.Contains(' '))
            {
                expanded = "https://" + expanded;
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = expanded,
                UseShellExecute = true
            });
        }
        catch
        {
            // Geçersiz yol veya URL
        }
    }

    public DataObject CreateDragDataObject(ClipboardItem item)
    {
        var data = new DataObject();

        if (item.Kind == ClipboardItemKind.Image)
        {
            var path = DatabaseService.Shared.GetImageFullPath(item.ImageFilename);
            if (path != null)
            {
                var files = new StringCollection { path };
                data.SetFileDropList(files);
            }
            var bmp = DatabaseService.Shared.LoadBitmap(item.ImageFilename);
            if (bmp != null)
            {
                data.SetImage(bmp);
            }
        }
        else
        {
            data.SetData(DataFormats.UnicodeText, item.TextContent ?? string.Empty);
            data.SetData(DataFormats.Text, item.TextContent ?? string.Empty);
        }

        return data;
    }

    public static void SendCtrlV()
    {
        // Takılı kalabilecek modifier tuşlarını önce temizle
        var inputs = new NativeMethods.INPUT[]
        {
            KeyInput(NativeMethods.VK_MENU, true),
            KeyInput(NativeMethods.VK_SHIFT, true),
            KeyInput(NativeMethods.VK_LWIN, true),
            KeyInput(NativeMethods.VK_CONTROL, false),
            KeyInput(NativeMethods.VK_V, false),
            KeyInput(NativeMethods.VK_V, true),
            KeyInput(NativeMethods.VK_CONTROL, true)
        };
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    public static void SendBackspaces(int count)
    {
        if (count <= 0) return;
        var inputs = new NativeMethods.INPUT[count * 2];
        for (int i = 0; i < count; i++)
        {
            inputs[i * 2] = KeyInput(NativeMethods.VK_BACK, false);
            inputs[i * 2 + 1] = KeyInput(NativeMethods.VK_BACK, true);
        }
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static NativeMethods.INPUT KeyInput(uint vk, bool keyUp)
    {
        return new NativeMethods.INPUT
        {
            type = NativeMethods.INPUT_KEYBOARD,
            U = new NativeMethods.InputUnion
            {
                ki = new NativeMethods.KEYBDINPUT
                {
                    wVk = (ushort)vk,
                    dwFlags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0
                }
            }
        };
    }
}
