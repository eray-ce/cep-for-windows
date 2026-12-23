using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CEpWindows.Interop;
using CEpWindows.Models;
using Clipboard = System.Windows.Clipboard;

namespace CEpWindows.Services;

/// <summary>
/// Win32 WH_KEYBOARD_LL global klavye dinleyicisi ile herhangi bir uygulamada
/// kayıtlı kısaltmaları (ör. ;mail, ;iban) yakalayıp otomatik genişletir.
/// Türkçe klavye (Q/F), {tarih} ve {saat} yer tutucularını destekler; önceki panoyu korur.
/// </summary>
public sealed class SnippetService : IDisposable
{
    private const int MaxBufferLength = 36;
    private static readonly CultureInfo TrCulture = new("tr-TR");

    private readonly Dispatcher _dispatcher;
    private readonly PasteService _pasteService;
    private readonly NativeMethods.LowLevelKeyboardProc _hookCallback;

    private IntPtr _hookHandle = IntPtr.Zero;
    private string _buffer = string.Empty;
    private bool _isExpanding;

    public Func<IReadOnlyList<SnippetItem>>? SnippetsProvider { get; set; }

    public SnippetService(Dispatcher dispatcher, PasteService pasteService)
    {
        _dispatcher = dispatcher;
        _pasteService = pasteService;
        _hookCallback = HookProc;
    }

    public void Start()
    {
        Stop();
        if (!AppSettings.Shared.SnippetsEnabled) return;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        var moduleHandle = NativeMethods.GetModuleHandle(curModule?.ModuleName);
        _hookHandle = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_KEYBOARD_LL,
            _hookCallback,
            moduleHandle,
            0);
    }

    public void Stop()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
        _buffer = string.Empty;
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_isExpanding && AppSettings.Shared.SnippetsEnabled)
        {
            int msg = wParam.ToInt32();
            if (msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN)
            {
                var kbd = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                // Enjekte edilen (SendInput) tuşları yoksay
                const uint LLKHF_INJECTED = 0x10;
                if ((kbd.flags & LLKHF_INJECTED) == 0)
                {
                    ProcessKey(kbd.vkCode, kbd.scanCode);
                }
            }
        }
        return NativeMethods.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private void ProcessKey(uint vkCode, uint scanCode)
    {
        // Ctrl veya Win basılıysa tamponu sıfırla (AltGr = Ctrl+Alt hariç)
        bool ctrl = NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL);
        bool alt = NativeMethods.IsKeyDown(NativeMethods.VK_MENU);
        bool win = NativeMethods.IsKeyDown(NativeMethods.VK_LWIN) || NativeMethods.IsKeyDown(NativeMethods.VK_RWIN);
        if (win || (ctrl && !alt))
        {
            _buffer = string.Empty;
            return;
        }

        if (vkCode == NativeMethods.VK_BACK)
        {
            if (_buffer.Length > 0) _buffer = _buffer[..^1];
            return;
        }

        if (vkCode is NativeMethods.VK_RETURN or NativeMethods.VK_TAB or NativeMethods.VK_ESCAPE
            or NativeMethods.VK_LEFT or NativeMethods.VK_RIGHT or NativeMethods.VK_UP or NativeMethods.VK_DOWN)
        {
            _buffer = string.Empty;
            return;
        }

        var ch = VkToUnicode(vkCode, scanCode);
        if (string.IsNullOrEmpty(ch)) return;
        if (ch.Any(char.IsControl)) return;

        _buffer += ch;
        if (_buffer.Length > MaxBufferLength)
        {
            _buffer = _buffer[^MaxBufferLength..];
        }

        CheckMatch();
    }

    private void CheckMatch()
    {
        var snippets = SnippetsProvider?.Invoke();
        if (snippets == null || snippets.Count == 0) return;

        foreach (var snippet in snippets)
        {
            if (!snippet.IsEnabled || string.IsNullOrWhiteSpace(snippet.Keyword) || snippet.Keyword.Length < 2)
                continue;

            if (_buffer.EndsWith(snippet.Keyword, StringComparison.Ordinal))
            {
                var deleteCount = snippet.Keyword.Length;
                var expanded = ResolvePlaceholders(snippet.Content);
                _buffer = string.Empty;
                _isExpanding = true;
                _dispatcher.BeginInvoke(() => _ = ExpandAsync(deleteCount, expanded));
                return;
            }
        }
    }

    private async Task ExpandAsync(int deleteCount, string replacement)
    {
        string? savedText = null;
        try
        {
            if (Clipboard.ContainsText())
                savedText = Clipboard.GetText();

            await Task.Delay(35);
            PasteService.SendBackspaces(deleteCount);
            await Task.Delay(30);

            _pasteService.CopyRawTextSilently(replacement);
            await Task.Delay(25);
            PasteService.SendCtrlV();

            await Task.Delay(260);
            if (savedText != null)
            {
                _pasteService.CopyRawTextSilently(savedText);
            }
        }
        catch
        {
            // Genişletme sırasında hata olursa kilidi mutlaka kaldır
        }
        finally
        {
            _isExpanding = false;
        }
    }

    private static string ResolvePlaceholders(string input)
    {
        var output = input;
        if (output.Contains("{tarih}", StringComparison.Ordinal))
        {
            output = output.Replace("{tarih}", DateTime.Now.ToString("dd.MM.yyyy", TrCulture));
        }
        if (output.Contains("{saat}", StringComparison.Ordinal))
        {
            output = output.Replace("{saat}", DateTime.Now.ToString("HH:mm", TrCulture));
        }
        return output;
    }

    private static string VkToUnicode(uint vkCode, uint scanCode)
    {
        var keyState = new byte[256];
        if (NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT)) keyState[NativeMethods.VK_SHIFT] = 0x80;
        if (NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL)) keyState[NativeMethods.VK_CONTROL] = 0x80;
        if (NativeMethods.IsKeyDown(NativeMethods.VK_MENU)) keyState[NativeMethods.VK_MENU] = 0x80;
        if ((NativeMethods.GetKeyState(0x14) & 0x0001) != 0) keyState[0x14] = 0x01; // CapsLock

        var fgHwnd = NativeMethods.GetForegroundWindow();
        var threadId = fgHwnd != IntPtr.Zero ? NativeMethods.GetWindowThreadProcessId(fgHwnd, out _) : 0;
        var layout = NativeMethods.GetKeyboardLayout(threadId);

        var sb = new StringBuilder(4);
        int rc = NativeMethods.ToUnicodeEx(vkCode, scanCode, keyState, sb, sb.Capacity, 0, layout);
        return rc > 0 ? sb.ToString(0, rc) : string.Empty;
    }

    public void Dispose()
    {
        Stop();
    }
}
