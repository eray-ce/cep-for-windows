using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using CEpWindows.Interop;
using CEpWindows.Services;
using Screen = System.Windows.Forms.Screen;

namespace CEpWindows.UI;

public partial class TranslateBubbleWindow : Window
{
    private const double CursorOffsetPx = 34.0;
    private const double MarginPx = 8.0;

    public event Action? ToggleDirectionRequested;
    public event Action? CopyRequested;

    public TranslateBubbleWindow()
    {
        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.SetExStyleBit(hwnd, NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE, true);
            var src = HwndSource.FromHwnd(hwnd);
            src?.AddHook(WndProc);
        };
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    public bool IsPointerInsideBubble()
    {
        if (!IsVisible) return false;
        if (!NativeMethods.GetCursorPos(out var pt)) return false;

        var dpi = GetDpiScale();
        double cx = pt.X / dpi;
        double cy = pt.Y / dpi;
        return cx >= Left - 8 && cx <= Left + ActualWidth + 8 &&
               cy >= Top - 8 && cy <= Top + ActualHeight + 8;
    }

    public void ShowOrUpdate(HoverTranslationSnapshot snapshot, int cursorX, int cursorY)
    {
        DirectionBtn.Content = snapshot.LanguageBadge;
        SourceWordText.Text = snapshot.SourceWord ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(snapshot.CaptureSourceLabel))
        {
            SourceBadgeText.Text = snapshot.CaptureSourceLabel;
            SourceBadgeBorder.Visibility = Visibility.Visible;
        }
        else
        {
            SourceBadgeBorder.Visibility = Visibility.Collapsed;
        }

        if (!snapshot.IsLoading && !string.IsNullOrWhiteSpace(snapshot.PrimaryCopyText))
        {
            CopyBtn.Content = snapshot.CopiedFeedback ? "Kopyalandı ✓" : "Kopyala";
            CopyBtn.Visibility = Visibility.Visible;
        }
        else
        {
            CopyBtn.Visibility = Visibility.Collapsed;
        }

        if (snapshot.IsLoading)
        {
            StatusText.Text = "Çevriliyor...";
            StatusText.Visibility = Visibility.Visible;
            ResultPanel.Visibility = Visibility.Collapsed;
        }
        else if (!string.IsNullOrWhiteSpace(snapshot.StatusMessage))
        {
            StatusText.Text = snapshot.StatusMessage;
            StatusText.Visibility = Visibility.Visible;
            ResultPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            StatusText.Visibility = Visibility.Collapsed;
            ResultPanel.Visibility = Visibility.Visible;

            bool hasWord = !string.IsNullOrWhiteSpace(snapshot.TranslatedWord);
            bool hasSent = !string.IsNullOrWhiteSpace(snapshot.TranslatedSentence);

            if (hasWord)
            {
                TranslatedWordText.Text = snapshot.TranslatedWord;
                TranslatedWordText.Visibility = Visibility.Visible;
            }
            else
            {
                TranslatedWordText.Visibility = Visibility.Collapsed;
            }

            if (hasWord && snapshot.WordAlternatives.Count > 0)
            {
                AlternativesText.Text = string.Join(" • ", snapshot.WordAlternatives);
                AlternativesText.Visibility = Visibility.Visible;
            }
            else
            {
                AlternativesText.Visibility = Visibility.Collapsed;
            }

            SectionDivider.Visibility = (hasWord && hasSent) ? Visibility.Visible : Visibility.Collapsed;

            if (hasSent)
            {
                TranslatedSentenceText.Text = snapshot.TranslatedSentence;
                TranslatedSentenceText.Visibility = Visibility.Visible;
            }
            else
            {
                TranslatedSentenceText.Visibility = Visibility.Collapsed;
            }
        }

        if (!IsVisible)
        {
            PositionNearCursor(cursorX, cursorY, keepIfInside: false);
            Show();
        }
        else
        {
            PositionNearCursor(cursorX, cursorY, keepIfInside: true);
        }
    }

    public void HideBubble()
    {
        if (IsVisible) Hide();
    }

    private void PositionNearCursor(int cursorX, int cursorY, bool keepIfInside)
    {
        UpdateLayout();
        var dpi = GetDpiScale();
        var screen = Screen.FromPoint(new System.Drawing.Point(cursorX, cursorY));
        var work = screen.WorkingArea;

        double areaLeft = work.Left / dpi;
        double areaTop = work.Top / dpi;
        double areaRight = work.Right / dpi;
        double areaBottom = work.Bottom / dpi;

        double width = ActualWidth > 0 ? ActualWidth : Width;
        double height = ActualHeight > 0 ? ActualHeight : 88;

        if (keepIfInside && IsPointerInsideBubble())
        {
            double lockedX = Math.Clamp(Left, areaLeft + MarginPx, Math.Max(areaLeft + MarginPx, areaRight - width - MarginPx));
            double lockedY = Math.Clamp(Top, areaTop + MarginPx, Math.Max(areaTop + MarginPx, areaBottom - height - MarginPx));
            Left = Math.Round(lockedX);
            Top = Math.Round(lockedY);
            return;
        }

        double cx = cursorX / dpi;
        double cy = cursorY / dpi;

        double x = Math.Clamp(cx - (width / 2.0), areaLeft + MarginPx, Math.Max(areaLeft + MarginPx, areaRight - width - MarginPx));
        // Kelimenin üstünü kapatmaması için imleçten 34px yukarıda (üstten taşarsa 34px aşağıda) aç
        double y = cy - height - CursorOffsetPx;
        if (y < areaTop + MarginPx)
        {
            y = cy + CursorOffsetPx;
        }
        if (y + height > areaBottom - MarginPx)
        {
            y = Math.Max(areaTop + MarginPx, areaBottom - height - MarginPx);
        }

        Left = Math.Round(x);
        Top = Math.Round(y);
    }

    private double GetDpiScale()
    {
        try
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null)
                return src.CompositionTarget.TransformToDevice.M11;
        }
        catch { }
        return 1.0;
    }

    private void DirectionBtn_Click(object sender, RoutedEventArgs e)
    {
        ToggleDirectionRequested?.Invoke();
    }

    private void CopyBtn_Click(object sender, RoutedEventArgs e)
    {
        CopyRequested?.Invoke();
    }
}
