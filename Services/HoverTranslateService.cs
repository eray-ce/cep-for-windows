using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Threading;
using CEpWindows.Interop;
using CEpWindows.Models;
using Clipboard = System.Windows.Clipboard;
using Point = System.Windows.Point;

namespace CEpWindows.Services;

public sealed class HoverTranslationSnapshot
{
    public bool IsLoading { get; init; }
    public string? SourceWord { get; init; }
    public string? TranslatedWord { get; init; }
    public IReadOnlyList<string> WordAlternatives { get; init; } = Array.Empty<string>();
    public string? TranslatedSentence { get; init; }
    public string LanguageBadge { get; init; } = "EN → TR";
    public string CaptureSourceLabel { get; init; } = string.Empty;
    public string? StatusMessage { get; init; }
    public bool CopiedFeedback { get; init; }

    public string? PrimaryCopyText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(TranslatedWord))
            {
                if (!string.IsNullOrWhiteSpace(TranslatedSentence))
                    return $"{TranslatedWord}\n{TranslatedSentence}";
                return TranslatedWord;
            }
            return string.IsNullOrWhiteSpace(TranslatedSentence) ? null : TranslatedSentence;
        }
    }
}

public sealed record CapturedHoverText(string? Word, string? Sentence, string SourceLabel)
{
    public bool HasContent => !string.IsNullOrWhiteSpace(Word) || !string.IsNullOrWhiteSpace(Sentence);
}

internal sealed record TranslationResult(string Translated, IReadOnlyList<string> Alternatives, TranslateDirection Direction);

/// <summary>
/// 3 ücretsiz sağlayıcılı, HTTP 429 cooldown korumalı ve bellek önbellekli çeviri motoru.
/// 1) translate.googleapis.com (sözlük alternatifli)
/// 2) clients5.google.com/translate_a/t
/// 3) api.mymemory.translated.net
/// </summary>
internal sealed class QuickTranslator
{
    private const int MaxCacheEntries = 300;
    private readonly HttpClient _http;
    private readonly object _lock = new();
    private readonly Dictionary<string, TranslationResult> _cache = new();
    private readonly Queue<string> _cacheOrder = new();
    private DateTime _gtxCooldownUntilUtc = DateTime.MinValue;

    public QuickTranslator()
    {
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(4)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
    }

    public async Task<TranslationResult?> TranslateAsync(string text, TranslateDirection direction, CancellationToken ct)
    {
        var trimmed = text.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;

        var key = $"{direction}::{trimmed.ToLowerInvariant()}";
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var cached))
                return cached;
        }

        var (sl, tl) = direction == TranslateDirection.EnToTr ? ("en", "tr") : ("tr", "en");
        TranslationResult? result = null;

        bool canUseGtx;
        lock (_lock)
        {
            canUseGtx = DateTime.UtcNow >= _gtxCooldownUntilUtc;
        }

        if (canUseGtx)
        {
            result = await FetchFromGtxAsync(trimmed, sl, tl, direction, ct).ConfigureAwait(false);
        }

        if (result == null && !ct.IsCancellationRequested)
        {
            result = await FetchFromClients5Async(trimmed, sl, tl, direction, ct).ConfigureAwait(false);
        }

        if (result == null && !ct.IsCancellationRequested)
        {
            result = await FetchFromMyMemoryAsync(trimmed, sl, tl, direction, ct).ConfigureAwait(false);
        }

        if (result != null)
        {
            lock (_lock)
            {
                if (!_cache.ContainsKey(key))
                {
                    _cacheOrder.Enqueue(key);
                    while (_cacheOrder.Count > MaxCacheEntries)
                    {
                        var evicted = _cacheOrder.Dequeue();
                        _cache.Remove(evicted);
                    }
                }
                _cache[key] = result;
            }
        }

        return result;
    }

    private async Task<TranslationResult?> FetchFromGtxAsync(string text, string sl, string tl, TranslateDirection dir, CancellationToken ct)
    {
        var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={sl}&tl={tl}&dt=t&dt=bd&q={Uri.EscapeDataString(text)}";
        try
        {
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                lock (_lock)
                {
                    _gtxCooldownUntilUtc = DateTime.UtcNow.AddSeconds(90);
                }
                return null;
            }
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return null;

            var sb = new StringBuilder();
            var sentences = doc.RootElement[0];
            if (sentences.ValueKind == JsonValueKind.Array)
            {
                foreach (var seg in sentences.EnumerateArray())
                {
                    if (seg.ValueKind == JsonValueKind.Array && seg.GetArrayLength() > 0 && seg[0].ValueKind == JsonValueKind.String)
                    {
                        sb.Append(seg[0].GetString());
                    }
                }
            }

            var translated = sb.ToString().Trim();
            if (string.IsNullOrEmpty(translated)) return null;

            var alts = new List<string>();
            if (!text.Contains('\n') && doc.RootElement.GetArrayLength() > 1 && doc.RootElement[1].ValueKind == JsonValueKind.Array)
            {
                var mainLower = translated.ToLowerInvariant();
                foreach (var group in doc.RootElement[1].EnumerateArray())
                {
                    if (group.ValueKind != JsonValueKind.Array || group.GetArrayLength() < 2 || group[1].ValueKind != JsonValueKind.Array)
                        continue;

                    foreach (var termEl in group[1].EnumerateArray())
                    {
                        if (termEl.ValueKind != JsonValueKind.String) continue;
                        var term = termEl.GetString()?.Trim();
                        if (string.IsNullOrEmpty(term)) continue;
                        var lower = term.ToLowerInvariant();
                        if (lower != mainLower && !alts.Any(a => a.Equals(term, StringComparison.OrdinalIgnoreCase)))
                        {
                            alts.Add(term);
                            if (alts.Count >= 3) break;
                        }
                    }
                    if (alts.Count >= 3) break;
                }
            }

            return new TranslationResult(translated, alts, dir);
        }
        catch
        {
            return null;
        }
    }

    private async Task<TranslationResult?> FetchFromClients5Async(string text, string sl, string tl, TranslateDirection dir, CancellationToken ct)
    {
        var url = $"https://clients5.google.com/translate_a/t?client=dict-chrome-ex&sl={sl}&tl={tl}&q={Uri.EscapeDataString(text)}";
        try
        {
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);

            string? translated = null;
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var first = doc.RootElement[0];
                if (first.ValueKind == JsonValueKind.String)
                    translated = first.GetString();
                else if (first.ValueKind == JsonValueKind.Array && first.GetArrayLength() > 0 && first[0].ValueKind == JsonValueKind.String)
                    translated = first[0].GetString();
            }

            translated = translated?.Trim();
            if (string.IsNullOrEmpty(translated)) return null;

            return new TranslationResult(translated, Array.Empty<string>(), dir);
        }
        catch
        {
            return null;
        }
    }

    private async Task<TranslationResult?> FetchFromMyMemoryAsync(string text, string sl, string tl, TranslateDirection dir, CancellationToken ct)
    {
        var url = $"https://api.mymemory.translated.net/get?q={Uri.EscapeDataString(text)}&langpair={sl}|{tl}";
        try
        {
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("responseData", out var respData)) return null;
            if (!respData.TryGetProperty("translatedText", out var transEl) || transEl.ValueKind != JsonValueKind.String) return null;

            var translated = transEl.GetString()?.Trim();
            if (string.IsNullOrEmpty(translated)) return null;

            return new TranslationResult(translated, Array.Empty<string>(), dir);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Fare imlecinin altındaki metni Windows UI Automation (UIA) ile okur.
/// </summary>
internal static class WindowsScreenTextReader
{
    private const int MaxSentenceChars = 180;
    private static readonly int OwnPid = Environment.ProcessId;

    public static Task<CapturedHoverText> CaptureAtAsync(int screenX, int screenY)
    {
        return Task.Run(() => CaptureInternal(screenX, screenY));
    }

    private static CapturedHoverText CaptureInternal(int screenX, int screenY)
    {
        try
        {
            var element = AutomationElement.FromPoint(new Point(screenX, screenY));
            if (element == null)
                return new CapturedHoverText(null, null, "UIA");

            try
            {
                if (element.Current.ProcessId == OwnPid)
                    return new CapturedHoverText(null, null, "UIA");
            }
            catch { }

            // 1. Öncelik: TextPattern (tarayıcılar, Word, VS Code, Notepad, Electron)
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var textPatternObj) && textPatternObj is TextPattern textPattern)
            {
                try
                {
                    var range = textPattern.RangeFromPoint(new Point(screenX, screenY));
                    if (range != null)
                    {
                        var wordRange = range.Clone();
                        wordRange.ExpandToEnclosingUnit(TextUnit.Word);
                        var word = CleanText(wordRange.GetText(64));

                        string? sentence = null;
                        try
                        {
                            var lineRange = range.Clone();
                            lineRange.ExpandToEnclosingUnit(TextUnit.Line);
                            sentence = CleanSentence(lineRange.GetText(MaxSentenceChars + 40));
                        }
                        catch { }

                        if (string.IsNullOrWhiteSpace(sentence))
                        {
                            try
                            {
                                var paraRange = range.Clone();
                                paraRange.ExpandToEnclosingUnit(TextUnit.Paragraph);
                                sentence = CleanSentence(paraRange.GetText(MaxSentenceChars + 40));
                            }
                            catch { }
                        }

                        if (!string.IsNullOrWhiteSpace(word) || !string.IsNullOrWhiteSpace(sentence))
                        {
                            if (!string.IsNullOrWhiteSpace(word) && sentence != null &&
                                word.Equals(sentence, StringComparison.OrdinalIgnoreCase))
                            {
                                sentence = null;
                            }
                            return new CapturedHoverText(word, sentence, "UIA");
                        }
                    }
                }
                catch { }
            }

            // 2. Yedek: ValuePattern (metin kutuları, adres çubukları)
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var valObj) && valObj is ValuePattern valPattern)
            {
                var raw = CleanSentence(valPattern.Current.Value);
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    return SplitSingleText(raw, "UIA");
                }
            }

            // 3. Yedek: AutomationElement.Current.Name (butonlar, etiketler, menü öğeleri)
            var name = CleanSentence(element.Current.Name);
            if (!string.IsNullOrWhiteSpace(name))
            {
                return SplitSingleText(name, "UIA");
            }
        }
        catch
        {
            // UIA desteklemeyen / korumalı pencerelerde sessizce boş dön
        }

        return new CapturedHoverText(null, null, "UIA");
    }

    private static CapturedHoverText SplitSingleText(string text, string sourceLabel)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 1)
            return new CapturedHoverText(words[0], null, sourceLabel);
        if (words.Length <= 3 && text.Length <= 36)
            return new CapturedHoverText(text, null, sourceLabel);
        return new CapturedHoverText(null, text, sourceLabel);
    }

    private static string? CleanText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        s = s.Trim('"', '\'', '“', '”', '‘', '’', '(', ')', '[', ']', '{', '}', ',', '.', ';', ':', '!', '?');
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    private static string? CleanSentence(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        if (s.Length > MaxSentenceChars)
        {
            var cut = s.LastIndexOf(' ', MaxSentenceChars);
            s = (cut > 40 ? s[..cut] : s[..MaxSentenceChars]).Trim();
        }
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }
}

/// <summary>
/// Varsayılan Ctrl+Alt (AltGr korumalı!) veya Alt+Shift / Ctrl+Shift tuşlarına
/// 220 ms başka hiçbir tuşa basmadan basılı tutulduğunda fare altındaki metni çevirir.
/// Aktif değilken hiçbir fare timer'ı çalışmaz (0 CPU).
/// </summary>
public sealed class HoverTranslateService : IDisposable
{
    private const int DwellMs = 220;
    private const int MovePollMs = 80;
    private const int MoveThresholdPx = 34;
    private const int MoveDebounceMs = 320;

    private readonly Dispatcher _dispatcher;
    private readonly QuickTranslator _translator = new();
    private readonly NativeMethods.LowLevelKeyboardProc _hookProc;
    private IntPtr _hookId = IntPtr.Zero;

    private readonly DispatcherTimer _dwellTimer;
    private readonly DispatcherTimer _movePollTimer;
    private readonly DispatcherTimer _moveDebounceTimer;
    private readonly DispatcherTimer _copyResetTimer;

    private bool _leftCtrl;
    private bool _rightCtrl;
    private bool _leftAlt;
    private bool _rightAlt;
    private bool _leftShift;
    private bool _rightShift;
    private bool _leftWin;
    private bool _rightWin;

    private bool _isHoldingTrigger;
    private bool _abortedByOtherKey;
    private bool _isActive;

    private int _lastCapturedX;
    private int _lastCapturedY;
    private CapturedHoverText? _lastCapturedText;
    private HoverTranslationSnapshot? _currentSnapshot;
    private string _lastLookupKey = string.Empty;
    private CancellationTokenSource? _activeCts;

    public Func<bool>? IsPointerInsideBubble { get; set; }
    public event Action<HoverTranslationSnapshot, int, int>? ShowOrUpdateRequested;
    public event Action? HideRequested;

    public HoverTranslateService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _hookProc = HookCallback;

        _movePollTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(MovePollMs)
        };
        _movePollTimer.Tick += OnMovePollTick;

        _moveDebounceTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(MoveDebounceMs)
        };
        _moveDebounceTimer.Tick += (_, _) =>
        {
            _moveDebounceTimer.Stop();
            if (!_isActive || !_isHoldingTrigger || _abortedByOtherKey) return;
            if (IsPointerInsideBubble?.Invoke() == true) return;
            TriggerTranslationAtCurrentMouse();
        };

        _dwellTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(DwellMs)
        };
        _dwellTimer.Tick += (_, _) =>
        {
            _dwellTimer.Stop();
            if (!_isHoldingTrigger || _abortedByOtherKey) return;
            _isActive = true;
            _lastLookupKey = string.Empty;
            _movePollTimer.Start();
            TriggerTranslationAtCurrentMouse();
        };

        _copyResetTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1100)
        };
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            if (_currentSnapshot == null || !_isActive) return;
            _currentSnapshot = new HoverTranslationSnapshot
            {
                IsLoading = _currentSnapshot.IsLoading,
                SourceWord = _currentSnapshot.SourceWord,
                TranslatedWord = _currentSnapshot.TranslatedWord,
                WordAlternatives = _currentSnapshot.WordAlternatives,
                TranslatedSentence = _currentSnapshot.TranslatedSentence,
                LanguageBadge = _currentSnapshot.LanguageBadge,
                CaptureSourceLabel = _currentSnapshot.CaptureSourceLabel,
                StatusMessage = _currentSnapshot.StatusMessage,
                CopiedFeedback = false
            };
            ShowOrUpdateRequested?.Invoke(_currentSnapshot, _lastCapturedX, _lastCapturedY);
        };
    }

    public void Start()
    {
        Stop();
        if (!AppSettings.Shared.HoverTranslateEnabled) return;
        if (_hookId != IntPtr.Zero) return;

        var modHandle = NativeMethods.GetModuleHandle(null);
        _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _hookProc, modHandle, 0);
    }

    public void Restart()
    {
        Start();
    }

    public void Stop()
    {
        CancelAllWork();
        if (_hookId != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
        _leftCtrl = _rightCtrl = _leftAlt = _rightAlt = _leftShift = _rightShift = _leftWin = _rightWin = false;
        _isHoldingTrigger = false;
        _abortedByOtherKey = false;
        if (_isActive)
        {
            _isActive = false;
            HideRequested?.Invoke();
        }
    }

    public void CopyCurrentTranslation()
    {
        var text = _currentSnapshot?.PrimaryCopyText;
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            return;
        }

        if (_currentSnapshot != null)
        {
            _currentSnapshot = new HoverTranslationSnapshot
            {
                IsLoading = false,
                SourceWord = _currentSnapshot.SourceWord,
                TranslatedWord = _currentSnapshot.TranslatedWord,
                WordAlternatives = _currentSnapshot.WordAlternatives,
                TranslatedSentence = _currentSnapshot.TranslatedSentence,
                LanguageBadge = _currentSnapshot.LanguageBadge,
                CaptureSourceLabel = _currentSnapshot.CaptureSourceLabel,
                StatusMessage = _currentSnapshot.StatusMessage,
                CopiedFeedback = true
            };
            ShowOrUpdateRequested?.Invoke(_currentSnapshot, _lastCapturedX, _lastCapturedY);
            _copyResetTimer.Stop();
            _copyResetTimer.Start();
        }
    }

    public void RetranslateCurrent()
    {
        if (_lastCapturedText == null || !_lastCapturedText.HasContent)
        {
            var dir = AppSettings.Shared.TranslateDirection;
            if (_currentSnapshot != null)
            {
                _currentSnapshot = new HoverTranslationSnapshot
                {
                    IsLoading = _currentSnapshot.IsLoading,
                    SourceWord = _currentSnapshot.SourceWord,
                    TranslatedWord = _currentSnapshot.TranslatedWord,
                    WordAlternatives = _currentSnapshot.WordAlternatives,
                    TranslatedSentence = _currentSnapshot.TranslatedSentence,
                    LanguageBadge = AppSettings.TranslateDirectionLabel(dir),
                    CaptureSourceLabel = _currentSnapshot.CaptureSourceLabel,
                    StatusMessage = _currentSnapshot.StatusMessage,
                    CopiedFeedback = false
                };
                ShowOrUpdateRequested?.Invoke(_currentSnapshot, _lastCapturedX, _lastCapturedY);
            }
            return;
        }

        _lastLookupKey = string.Empty;
        StartTranslateCaptured(_lastCapturedText, _lastCapturedX, _lastCapturedY);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && AppSettings.Shared.HoverTranslateEnabled)
        {
            int msg = wParam.ToInt32();
            bool isDown = msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN;
            bool isUp = msg == NativeMethods.WM_KEYUP || msg == NativeMethods.WM_SYSKEYUP;

            if (isDown || isUp)
            {
                var kbd = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
                uint vk = kbd.vkCode;
                bool isModifier = UpdateModifierState(vk, kbd.flags, isDown);

                if (isModifier)
                {
                    bool matched = MatchesTrigger(AppSettings.Shared.TranslateTrigger);
                    _dispatcher.BeginInvoke(() => HandleTriggerMatchChanged(matched));
                }
                else if (isDown && _isHoldingTrigger)
                {
                    uint capturedVk = vk;
                    _dispatcher.BeginInvoke(() => HandleNonModifierKeyDown(capturedVk));
                }
            }
        }

        return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private bool UpdateModifierState(uint vk, uint flags, bool isDown)
    {
        bool extended = (flags & 0x01) != 0;
        switch (vk)
        {
            case NativeMethods.VK_LCONTROL:
                _leftCtrl = isDown;
                return true;
            case NativeMethods.VK_RCONTROL:
                _rightCtrl = isDown;
                return true;
            case NativeMethods.VK_CONTROL:
                if (extended) _rightCtrl = isDown; else _leftCtrl = isDown;
                return true;
            case NativeMethods.VK_LMENU:
                _leftAlt = isDown;
                return true;
            case NativeMethods.VK_RMENU:
                _rightAlt = isDown;
                return true;
            case NativeMethods.VK_MENU:
                if (extended) _rightAlt = isDown; else _leftAlt = isDown;
                return true;
            case NativeMethods.VK_LSHIFT:
                _leftShift = isDown;
                return true;
            case NativeMethods.VK_RSHIFT:
                _rightShift = isDown;
                return true;
            case NativeMethods.VK_SHIFT:
                if (extended) _rightShift = isDown; else _leftShift = isDown;
                return true;
            case NativeMethods.VK_LWIN:
                _leftWin = isDown;
                return true;
            case NativeMethods.VK_RWIN:
                _rightWin = isDown;
                return true;
            default:
                return false;
        }
    }

    private bool MatchesTrigger(TranslateTriggerModifier trigger)
    {
        bool anyCtrl = _leftCtrl || _rightCtrl;
        bool anyShift = _leftShift || _rightShift;
        bool anyAlt = _leftAlt || _rightAlt;
        bool anyWin = _leftWin || _rightWin;
        if (anyWin) return false;

        return trigger switch
        {
            // Türkçe Q/F AltGr tuşu sentetik LControl+RMenu ürettiği için RMenu dışlanır!
            TranslateTriggerModifier.CtrlAlt => anyCtrl && _leftAlt && !_rightAlt && !anyShift,
            TranslateTriggerModifier.AltShift => _leftAlt && anyShift && !anyCtrl && !_rightAlt,
            TranslateTriggerModifier.CtrlShift => anyCtrl && anyShift && !anyAlt,
            _ => false
        };
    }

    private void HandleTriggerMatchChanged(bool matched)
    {
        if (matched)
        {
            if (!_isHoldingTrigger)
            {
                _isHoldingTrigger = true;
                if (!_abortedByOtherKey && !_isActive)
                {
                    _dwellTimer.Stop();
                    _dwellTimer.Start();
                }
            }
        }
        else
        {
            _isHoldingTrigger = false;
            _abortedByOtherKey = false;
            CancelAllWork();
            if (_isActive)
            {
                _isActive = false;
                _lastLookupKey = string.Empty;
                HideRequested?.Invoke();
            }
        }
    }

    private void HandleNonModifierKeyDown(uint vk)
    {
        if (!_isHoldingTrigger) return;

        if (_isActive && vk == NativeMethods.VK_C)
        {
            CopyCurrentTranslation();
            return;
        }

        if (_isActive && vk == NativeMethods.VK_TAB)
        {
            AppSettings.Shared.ToggleTranslateDirection();
            RetranslateCurrent();
            return;
        }

        _abortedByOtherKey = true;
        CancelAllWork();
        if (_isActive)
        {
            _isActive = false;
            HideRequested?.Invoke();
        }
    }

    private void OnMovePollTick(object? sender, EventArgs e)
    {
        if (!_isActive || !_isHoldingTrigger || _abortedByOtherKey)
        {
            _movePollTimer.Stop();
            return;
        }

        if (IsPointerInsideBubble?.Invoke() == true)
        {
            _moveDebounceTimer.Stop();
            return;
        }

        if (!NativeMethods.GetCursorPos(out var pt)) return;
        double dx = pt.X - _lastCapturedX;
        double dy = pt.Y - _lastCapturedY;
        if (Math.Sqrt(dx * dx + dy * dy) < MoveThresholdPx) return;

        _moveDebounceTimer.Stop();
        _moveDebounceTimer.Start();
    }

    private void CancelAllWork()
    {
        _dwellTimer.Stop();
        _movePollTimer.Stop();
        _moveDebounceTimer.Stop();
        _copyResetTimer.Stop();
        try
        {
            _activeCts?.Cancel();
            _activeCts?.Dispose();
        }
        catch { }
        _activeCts = null;
    }

    private void TriggerTranslationAtCurrentMouse()
    {
        _activeCts?.Cancel();
        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;

        if (!NativeMethods.GetCursorPos(out var pt)) return;
        _lastCapturedX = pt.X;
        _lastCapturedY = pt.Y;

        var dir = AppSettings.Shared.TranslateDirection;
        var loadingSnap = new HoverTranslationSnapshot
        {
            IsLoading = true,
            LanguageBadge = AppSettings.TranslateDirectionLabel(dir)
        };
        _currentSnapshot = loadingSnap;
        ShowOrUpdateRequested?.Invoke(loadingSnap, pt.X, pt.Y);

        _ = Task.Run(async () =>
        {
            var captured = await WindowsScreenTextReader.CaptureAtAsync(pt.X, pt.Y).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return;

            if (!captured.HasContent)
            {
                await _dispatcher.BeginInvoke(() =>
                {
                    if (ct.IsCancellationRequested || !_isActive) return;
                    var emptySnap = new HoverTranslationSnapshot
                    {
                        IsLoading = false,
                        LanguageBadge = AppSettings.TranslateDirectionLabel(dir),
                        CaptureSourceLabel = captured.SourceLabel,
                        StatusMessage = "Fare altında okunabilir metin bulunamadı"
                    };
                    _currentSnapshot = emptySnap;
                    ShowOrUpdateRequested?.Invoke(emptySnap, pt.X, pt.Y);
                });
                return;
            }

            _lastCapturedText = captured;
            await PerformTranslateAsync(captured, dir, pt.X, pt.Y, ct).ConfigureAwait(false);
        }, ct);
    }

    private void StartTranslateCaptured(CapturedHoverText captured, int anchorX, int anchorY)
    {
        _activeCts?.Cancel();
        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;

        var dir = AppSettings.Shared.TranslateDirection;
        var loadingSnap = new HoverTranslationSnapshot
        {
            IsLoading = true,
            LanguageBadge = AppSettings.TranslateDirectionLabel(dir)
        };
        _currentSnapshot = loadingSnap;
        ShowOrUpdateRequested?.Invoke(loadingSnap, anchorX, anchorY);

        _ = PerformTranslateAsync(captured, dir, anchorX, anchorY, ct);
    }

    private async Task PerformTranslateAsync(CapturedHoverText captured, TranslateDirection direction, int anchorX, int anchorY, CancellationToken ct)
    {
        var wordText = captured.Word;
        var sentenceText = captured.Sentence;
        var lookupKey = $"{direction}|{wordText ?? string.Empty}|{sentenceText ?? string.Empty}";
        if (lookupKey == _lastLookupKey) return;

        bool combineBoth = !string.IsNullOrWhiteSpace(wordText) &&
                           !string.IsNullOrWhiteSpace(sentenceText) &&
                           !wordText.Equals(sentenceText, StringComparison.OrdinalIgnoreCase);

        string? translatedWord = null;
        IReadOnlyList<string> alternatives = Array.Empty<string>();
        string? translatedSentence = null;
        bool failed = false;

        if (combineBoth)
        {
            var combined = $"{wordText}\n{sentenceText}";
            var res = await _translator.TranslateAsync(combined, direction, ct).ConfigureAwait(false);
            if (res != null)
            {
                var lines = res.Translated
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim())
                    .Where(l => !string.IsNullOrEmpty(l))
                    .ToList();
                if (lines.Count > 0)
                {
                    translatedWord = lines[0];
                    if (lines.Count > 1)
                        translatedSentence = string.Join(" ", lines.Skip(1));
                }
            }
            else
            {
                failed = true;
            }
        }
        else if (!string.IsNullOrWhiteSpace(wordText))
        {
            var res = await _translator.TranslateAsync(wordText, direction, ct).ConfigureAwait(false);
            if (res != null)
            {
                translatedWord = res.Translated;
                alternatives = res.Alternatives;
            }
            else
            {
                failed = true;
            }
        }
        else if (!string.IsNullOrWhiteSpace(sentenceText))
        {
            var res = await _translator.TranslateAsync(sentenceText, direction, ct).ConfigureAwait(false);
            if (res != null)
            {
                translatedSentence = res.Translated;
            }
            else
            {
                failed = true;
            }
        }

        if (ct.IsCancellationRequested) return;

        await _dispatcher.BeginInvoke(() =>
        {
            if (ct.IsCancellationRequested || !_isActive) return;

            if (failed || (string.IsNullOrWhiteSpace(translatedWord) && string.IsNullOrWhiteSpace(translatedSentence)))
            {
                var errSnap = new HoverTranslationSnapshot
                {
                    IsLoading = false,
                    LanguageBadge = AppSettings.TranslateDirectionLabel(direction),
                    CaptureSourceLabel = captured.SourceLabel,
                    StatusMessage = "Çeviri alınamadı (bağlantıyı kontrol et)"
                };
                _currentSnapshot = errSnap;
                ShowOrUpdateRequested?.Invoke(errSnap, anchorX, anchorY);
                return;
            }

            _lastLookupKey = lookupKey;
            var okSnap = new HoverTranslationSnapshot
            {
                IsLoading = false,
                SourceWord = string.IsNullOrWhiteSpace(translatedWord) ? null : wordText,
                TranslatedWord = translatedWord,
                WordAlternatives = alternatives,
                TranslatedSentence = translatedSentence,
                LanguageBadge = AppSettings.TranslateDirectionLabel(direction),
                CaptureSourceLabel = captured.SourceLabel,
                CopiedFeedback = false
            };
            _currentSnapshot = okSnap;
            ShowOrUpdateRequested?.Invoke(okSnap, anchorX, anchorY);
        });
    }

    public void Dispose()
    {
        Stop();
    }
}
