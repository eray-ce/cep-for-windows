using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CEpWindows.Interop;
using CEpWindows.Models;
using CEpWindows.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;

namespace CEpWindows.UI;

public partial class DockPinsWindow : Window
{
    private const double ExpandedWidth = 438;
    private const double ExpandedHeight = 336;

    private readonly ClipboardStore _store;
    private readonly PasteService _pasteService;

    private double _collapsedLeft;
    private double _collapsedTop;
    private double _collapsedWidth;
    private double _collapsedHeight;
    private bool _isExpanded;
    private bool _contextMenuOpen;

    private Point? _dragStartPoint;
    private ClipboardItem? _dragCandidate;

    public event Action<ClipboardItem>? PasteRequested;
    public event Action? DragStarted;
    public event Action? DragFinished;
    public event Action? PointerEntered;
    public event Action? PointerLeft;

    public DockPinsWindow(ClipboardStore store, PasteService pasteService)
    {
        InitializeComponent();
        _store = store;
        _pasteService = pasteService;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.SetExStyleBit(hwnd, NativeMethods.WS_EX_TOOLWINDOW, true);
            NativeMethods.SetExStyleBit(hwnd, NativeMethods.WS_EX_NOACTIVATE, true);
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        };

        MouseEnter += (_, _) => PointerEntered?.Invoke();
        MouseLeave += (_, _) => PointerLeft?.Invoke();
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

    public void ShowCollapsedAt(double left, double top, double width, double height, Screen screen, HotCornerPosition pos)
    {
        _collapsedLeft = left;
        _collapsedTop = top;
        _collapsedWidth = width;
        _collapsedHeight = height;
        _isExpanded = false;

        Left = left;
        Top = top;
        Width = width;
        Height = height;
        PinsGrid.Columns = 1;
        ExpandedHintText.Visibility = Visibility.Collapsed;
        RootBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("OuterBorderBrush");
        Opacity = 1.0;
        SetClickThroughHidden(false);

        if (!IsVisible) Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
    }

    public void SetExpanded(bool expanded, Screen screen, HotCornerPosition pos)
    {
        if (_isExpanded == expanded) return;
        _isExpanded = expanded;

        var dpiScale = GetDpiScale();
        var work = screen.WorkingArea;
        double areaLeft = work.Left / dpiScale;
        double areaRight = work.Right / dpiScale;

        if (expanded)
        {
            double newWidth = ExpandedWidth;
            double newHeight = ExpandedHeight;

            // Sağ taraftaysa sola doğru büyü, sol taraftaysa sağa doğru büyü
            double newLeft = AppSettings.PinsOnLeft(pos)
                ? _collapsedLeft
                : Math.Max(areaLeft + 12, (_collapsedLeft + _collapsedWidth) - newWidth);
            if (newLeft + newWidth > areaRight - 12)
                newLeft = areaRight - 12 - newWidth;

            // Alt kenardaysa yukarı doğru büyü, üst kenardaysa aşağı doğru büyü
            double newTop = AppSettings.OpensAtTop(pos)
                ? _collapsedTop
                : (_collapsedTop + _collapsedHeight) - newHeight;

            Left = newLeft;
            Top = newTop;
            Width = newWidth;
            Height = newHeight;
            PinsGrid.Columns = 2;
            ExpandedHintText.Visibility = Visibility.Visible;
            RootBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBlueBorderBrush");
        }
        else
        {
            Left = _collapsedLeft;
            Top = _collapsedTop;
            Width = _collapsedWidth;
            Height = _collapsedHeight;
            PinsGrid.Columns = 1;
            ExpandedHintText.Visibility = Visibility.Collapsed;
            RootBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("OuterBorderBrush");
        }
    }

    public void SetClickThroughHidden(bool hidden)
    {
        Opacity = hidden ? 0.0 : 1.0;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetExStyleBit(hwnd, NativeMethods.WS_EX_TRANSPARENT, hidden);
        }
    }

    public bool IsPointerInsideOrMenuOpen() => IsMouseOver || _contextMenuOpen;

    public void RefreshData()
    {
        PinsGrid.Children.Clear();
        var pins = _store.PinnedItems();
        PinCountText.Text = pins.Count.ToString();
        EmptyPinsText.Visibility = pins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < pins.Count; i++)
        {
            PinsGrid.Children.Add(BuildPinRow(pins[i], i));
        }
    }

    private UIElement BuildPinRow(ClipboardItem item, int index)
    {
        var badgeText = !string.IsNullOrWhiteSpace(item.ShortcutKey)
            ? item.ShortcutKey
            : (index < 9 ? $"Ctrl+{index + 1}" : null);

        var row = new Border
        {
            Height = 42,
            Margin = new Thickness(3),
            Padding = new Thickness(8, 4, 8, 4),
            CornerRadius = new CornerRadius(8),
            Background = (System.Windows.Media.Brush)FindResource("CardFillBrush"),
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };

        var dock = new DockPanel { LastChildFill = true };

        // Sol ikon veya küçük görsel
        if (item.Kind == ClipboardItemKind.Image)
        {
            var thumb = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var bmp = DatabaseService.Shared.LoadBitmap(item.ImageFilename, 72);
            if (bmp != null) thumb.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
            DockPanel.SetDock(thumb, Dock.Left);
            dock.Children.Add(thumb);
        }
        else
        {
            var iconTxt = new TextBlock
            {
                Text = item.Kind == ClipboardItemKind.Quicklink
                    ? (item.IsLocalPath ? "📁" : "🌐")
                    : (item.IsUrl ? "🔗" : "📌"),
                FontSize = 11,
                Foreground = item.Kind == ClipboardItemKind.Quicklink
                    ? (System.Windows.Media.Brush)FindResource("AccentBlueBrush")
                    : (System.Windows.Media.Brush)FindResource("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            DockPanel.SetDock(iconTxt, Dock.Left);
            dock.Children.Add(iconTxt);
        }

        // Sağ kısayol rozeti
        if (!string.IsNullOrWhiteSpace(badgeText))
        {
            var badge = new Border
            {
                Background = item.HasGlobalShortcut
                    ? (System.Windows.Media.Brush)FindResource("AccentBlueSoftBrush")
                    : new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 2, 4, 2),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = badgeText,
                    FontSize = 9,
                    FontWeight = FontWeights.SemiBold,
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    Foreground = item.HasGlobalShortcut
                        ? (System.Windows.Media.Brush)FindResource("AccentBlueBrush")
                        : (System.Windows.Media.Brush)FindResource("TextMutedBrush")
                }
            };
            DockPanel.SetDock(badge, Dock.Right);
            dock.Children.Add(badge);
        }

        // 2 satır başlık
        dock.Children.Add(new TextBlock
        {
            Text = item.DisplayTitle,
            FontSize = 11.2,
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            MaxHeight = 32
        });

        row.Child = dock;

        row.MouseEnter += (_, _) =>
        {
            row.Background = (System.Windows.Media.Brush)FindResource("AccentBlueSoftBrush");
            row.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBlueBorderBrush");
        };
        row.MouseLeave += (_, _) =>
        {
            row.Background = (System.Windows.Media.Brush)FindResource("CardFillBrush");
            row.BorderBrush = Brushes.Transparent;
        };

        row.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2)
            {
                _dragStartPoint = null;
                _dragCandidate = null;
                PasteRequested?.Invoke(item);
                e.Handled = true;
                return;
            }
            _dragStartPoint = e.GetPosition(this);
            _dragCandidate = item;
        };

        row.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragStartPoint == null || _dragCandidate != item)
                return;

            var delta = e.GetPosition(this) - _dragStartPoint.Value;
            if (Math.Abs(delta.X) > 6 || Math.Abs(delta.Y) > 6)
            {
                _dragStartPoint = null;
                _dragCandidate = null;
                var data = _pasteService.CreateDragDataObject(item);
                DragStarted?.Invoke();
                try
                {
                    DragDrop.DoDragDrop(row, data, DragDropEffects.Copy);
                }
                finally
                {
                    DragFinished?.Invoke();
                }
            }
        };

        row.MouseLeftButtonUp += (_, _) =>
        {
            _dragStartPoint = null;
            _dragCandidate = null;
        };

        row.ContextMenu = BuildPinContextMenu(item);
        return row;
    }

    private ContextMenu BuildPinContextMenu(ClipboardItem item)
    {
        var cm = new ContextMenu();
        cm.Opened += (_, _) => _contextMenuOpen = true;
        cm.Closed += (_, _) => _contextMenuOpen = false;

        var pasteMi = new MenuItem { Header = item.Kind == ClipboardItemKind.Quicklink ? "Hemen Aç (Çift Tık)" : "İmlece Yapıştır (Çift Tık)" };
        pasteMi.Click += (_, _) => PasteRequested?.Invoke(item);
        cm.Items.Add(pasteMi);

        var copyMi = new MenuItem { Header = "Sadece Panoya Kopyala" };
        copyMi.Click += (_, _) =>
        {
            _pasteService.CopyToClipboard(item);
            _store.ShowToast("Panoya kopyalandı");
        };
        cm.Items.Add(copyMi);

        var unpinMi = new MenuItem { Header = "Pinden Çıkar" };
        unpinMi.Click += (_, _) => _store.TogglePin(item);
        cm.Items.Add(unpinMi);

        cm.Items.Add(new Separator());

        var delMi = new MenuItem { Header = "Sil" };
        delMi.Click += (_, _) => _store.DeleteItem(item);
        cm.Items.Add(delMi);

        return cm;
    }

    private double GetDpiScale()
    {
        try
        {
            var src = PresentationSource.FromVisual(this);
            if (src?.CompositionTarget != null) return src.CompositionTarget.TransformToDevice.M11;
        }
        catch { }
        return 1.0;
    }
}
