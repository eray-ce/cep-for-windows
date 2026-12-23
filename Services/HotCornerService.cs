using System;
using System.Windows.Forms;
using System.Windows.Threading;
using CEpWindows.Interop;
using CEpWindows.Models;

namespace CEpWindows.Services;

/// <summary>
/// Fare seçili ekran köşesine (Sol Alt / Sağ Alt / Sol Üst / Sağ Üst) yanaştığında
/// CEp hızlı Dock barını tetikler. Çoklu monitör desteklidir.
/// </summary>
public sealed class HotCornerService : IDisposable
{
    private const int TriggerZonePx = 18;
    private const int ResetZonePx = 64;
    private static readonly TimeSpan DwellDuration = TimeSpan.FromMilliseconds(220);

    private readonly DispatcherTimer _timer;
    private DateTime? _cornerEnteredAt;
    private bool _triggeredWhileInCorner;

    public event Action<Screen>? CornerTriggered;
    public Func<bool>? IsDockVisible { get; set; }

    public HotCornerService(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(75)
        };
        _timer.Tick += OnTick;
    }

    public void Start()
    {
        Stop();
        if (AppSettings.Shared.HotCornerPosition == HotCornerPosition.Disabled)
            return;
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
            if (IsDockVisible?.Invoke() == true)
            {
                _triggeredWhileInCorner = true;
                return;
            }
            if (_triggeredWhileInCorner) return;

            if (_cornerEnteredAt == null)
            {
                _cornerEnteredAt = DateTime.UtcNow;
            }
            else if (DateTime.UtcNow - _cornerEnteredAt.Value >= DwellDuration)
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
        }
    }

    public void Dispose()
    {
        Stop();
        _timer.Tick -= OnTick;
    }
}
