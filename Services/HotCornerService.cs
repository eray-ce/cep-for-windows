using System;
using System.Windows.Forms;
using System.Windows.Threading;
using Microsoft.Win32;
using CEpWindows.Interop;
using CEpWindows.Models;

namespace CEpWindows.Services;

/// <summary>
/// Fare seçili ekran köşesine (Sol Alt / Sağ Alt / Sol Üst / Sağ Üst) yanaştığında
/// CEp hızlı Dock barını tetikler. Çoklu monitör desteklidir.
/// Pil dostu adaptif polling ve ekran kilidinde otomatik duraklama içerir.
/// </summary>
public sealed class HotCornerService : IDisposable
{
    private const int TriggerZonePx = 18;
    private const int ResetZonePx = 64;
    private static readonly TimeSpan DwellDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(75);
    private static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan IdleThreshold = TimeSpan.FromMilliseconds(1200);

    private readonly DispatcherTimer _timer;
    private DateTime? _cornerEnteredAt;
    private DateTime _lastMoveUtc = DateTime.UtcNow;
    private NativeMethods.POINT _lastPt;
    private bool _hasLastPt;
    private bool _triggeredWhileInCorner;
    private bool _isSessionLocked;
    private bool _disposed;

    public event Action<Screen>? CornerTriggered;
    public Func<bool>? IsDockVisible { get; set; }

    public HotCornerService(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = ActiveInterval
        };
        _timer.Tick += OnTick;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (_disposed) return;
        if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.SessionLogoff)
        {
            _isSessionLocked = true;
            _timer.Stop();
            _cornerEnteredAt = null;
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.SessionLogon)
        {
            _isSessionLocked = false;
            if (AppSettings.Shared.HotCornerPosition != HotCornerPosition.Disabled)
            {
                _lastMoveUtc = DateTime.UtcNow;
                _timer.Interval = ActiveInterval;
                _timer.Start();
            }
        }
    }

    public void Start()
    {
        Stop();
        if (_isSessionLocked) return;
        if (AppSettings.Shared.HotCornerPosition == HotCornerPosition.Disabled)
            return;
        _lastMoveUtc = DateTime.UtcNow;
        _timer.Interval = ActiveInterval;
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        _cornerEnteredAt = null;
        _triggeredWhileInCorner = false;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var pos = AppSettings.Shared.HotCornerPosition;
        if (pos == HotCornerPosition.Disabled) return;

        // Sürükleme veya tıklama sırasında tetikleme
        if (NativeMethods.IsKeyDown(NativeMethods.VK_LBUTTON) ||
            NativeMethods.IsKeyDown(NativeMethods.VK_RBUTTON))
        {
            _cornerEnteredAt = null;
            return;
        }

        if (!NativeMethods.GetCursorPos(out var pt)) return;

        var now = DateTime.UtcNow;
        if (!_hasLastPt || pt.X != _lastPt.X || pt.Y != _lastPt.Y)
        {
            _lastPt = pt;
            _hasLastPt = true;
            _lastMoveUtc = now;
        }

        var screen = Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
        var bounds = screen.Bounds;

        bool inCorner;
        bool farEnough;

        switch (pos)
        {
            case HotCornerPosition.BottomLeft:
                inCorner = pt.X <= bounds.Left + TriggerZonePx && pt.Y >= bounds.Bottom - TriggerZonePx;
                farEnough = pt.X > bounds.Left + ResetZonePx || pt.Y < bounds.Bottom - ResetZonePx;
                break;
            case HotCornerPosition.BottomRight:
                inCorner = pt.X >= bounds.Right - TriggerZonePx && pt.Y >= bounds.Bottom - TriggerZonePx;
                farEnough = pt.X < bounds.Right - ResetZonePx || pt.Y < bounds.Bottom - ResetZonePx;
                break;
            case HotCornerPosition.TopLeft:
                inCorner = pt.X <= bounds.Left + TriggerZonePx && pt.Y <= bounds.Top + TriggerZonePx;
                farEnough = pt.X > bounds.Left + ResetZonePx || pt.Y > bounds.Top + ResetZonePx;
                break;
            case HotCornerPosition.TopRight:
                inCorner = pt.X >= bounds.Right - TriggerZonePx && pt.Y <= bounds.Top + TriggerZonePx;
                farEnough = pt.X < bounds.Right - ResetZonePx || pt.Y > bounds.Top + ResetZonePx;
                break;
            default:
                return;
        }

        if (inCorner)
        {
            if (_timer.Interval != ActiveInterval) _timer.Interval = ActiveInterval;
            if (IsDockVisible?.Invoke() == true)
            {
                _triggeredWhileInCorner = true;
                return;
            }
            if (_triggeredWhileInCorner) return;

            if (_cornerEnteredAt == null)
            {
                _cornerEnteredAt = now;
            }
            else if (now - _cornerEnteredAt.Value >= DwellDuration)
            {
                _triggeredWhileInCorner = true;
                _cornerEnteredAt = null;
                CornerTriggered?.Invoke(screen);
            }
        }
        else
        {
            _cornerEnteredAt = null;
            if (farEnough)
            {
                _triggeredWhileInCorner = false;
            }
            var desired = (now - _lastMoveUtc >= IdleThreshold) ? IdleInterval : ActiveInterval;
            if (_timer.Interval != desired) _timer.Interval = desired;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        Stop();
        _timer.Tick -= OnTick;
    }
}
