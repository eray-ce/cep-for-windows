using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CEpWindows.Interop;
using CEpWindows.Models;
using CEpWindows.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;

namespace CEpWindows.UI;

public partial class DockBarWindow : Window
{
    private readonly ClipboardStore _store;
    private readonly PasteService _pasteService;

    private string _activeFilter = "Tümü";
    private Point? _dragStartPoint;
    private ClipboardItem? _dragCandidate;
    private bool _contextMenuOpen;

    public event Action<ClipboardItem>? PasteRequested;
    public event Action? OpenFullPanelRequested;
    public event Action? DragStarted;
    public event Action? DragFinished;
    public event Action? PointerEntered;
    public event Action? PointerLeft;

    public DockBarWindow(ClipboardStore store, PasteService pasteService)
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

        UpdateFilterTabVisuals();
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

    public void ShowAt(double left, double top, double width, double height)
    {
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        Opacity = 1.0;
        SetClickThroughHidden(false);
        if (!IsVisible) Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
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
        CardsPanel.Children.Clear();
        var items = _store.RecentDockItems(_activeFilter);

        EmptyStateText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in items)
        {
            CardsPanel.Children.Add(BuildDockCard(item));
        }
    }

    private UIElement BuildDockCard(ClipboardItem item)
    {
        var isImage = item.Kind == ClipboardItemKind.Image;
        var card = new Border
        {
            Width = isImage ? 148 : 174,
            Height = 116,
            Margin = new Thickness(0, 0, 9, 0),
            Padding = new Thickness(isImage ? 6 : 9),
            CornerRadius = new CornerRadius(11),
            Background = (System.Windows.Media.Brush)FindResource("CardFillBrush"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("HairlineBrush"),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
            Tag = item
        };

        if (isImage)
        {
            var stack = new Grid();
            stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(84) });
            stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var thumbBox = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)),
                ClipToBounds = true
            };
            var bmp = DatabaseService.Shared.LoadBitmap(item.ImageFilename, 260);
            if (bmp != null)
            {
                thumbBox.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
            }
            Grid.SetRow(thumbBox, 0);
            stack.Children.Add(thumbBox);

            var meta = new DockPanel { Margin = new Thickness(2, 4, 2, 0), VerticalAlignment = VerticalAlignment.Center };
            var timeTxt = new TextBlock
            {
                Text = item.RelativeTimeString,
                FontSize = 9,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush")
            };
            DockPanel.SetDock(timeTxt, Dock.Right);
            meta.Children.Add(timeTxt);

            meta.Children.Add(new TextBlock
            {
                Text = "▣ " + (item.DimensionsText ?? "Görsel"),
                FontSize = 9.5,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetRow(meta, 1);
            stack.Children.Add(meta);
            card.Child = stack;
        }
        else
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var rel = new TextBlock
            {
                Text = item.RelativeTimeString,
                FontSize = 9,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush")
            };
            DockPanel.SetDock(rel, Dock.Right);
            header.Children.Add(rel);
            header.Children.Add(new TextBlock
            {
                Text = (item.IsUrl ? "🔗 " : "≡ ") + item.SourceAppName,
                FontSize = 9.5,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetRow(header, 0);
            grid.Children.Add(header);

            var body = new TextBlock
            {
                Text = item.DisplayTitle,
                FontSize = 11.5,
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 58
            };
            Grid.SetRow(body, 1);
            grid.Children.Add(body);

            var footer = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var hint = new TextBlock
            {
                Text = "Sürükle / Çift Tık",
                FontSize = 8.5,
                Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush")
            };
            DockPanel.SetDock(hint, Dock.Right);
            footer.Children.Add(hint);
            footer.Children.Add(new TextBlock
            {
                Text = $"{(item.TextContent ?? string.Empty).Length} krk",
                FontSize = 9,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush")
            });
            Grid.SetRow(footer, 2);
            grid.Children.Add(footer);

            card.Child = grid;
        }

        // Hover vurgusu
        card.MouseEnter += (_, _) =>
        {
            card.Background = (System.Windows.Media.Brush)FindResource("AccentBlueSoftBrush");
            card.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBlueBorderBrush");
        };
        card.MouseLeave += (_, _) =>
        {
            card.Background = (System.Windows.Media.Brush)FindResource("CardFillBrush");
            card.BorderBrush = (System.Windows.Media.Brush)FindResource("HairlineBrush");
        };

        // Çift tık yapıştır & Sürükle-bırak başlat
        card.MouseLeftButtonDown += (_, e) =>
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

        card.MouseMove += (_, e) =>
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
                    DragDrop.DoDragDrop(card, data, DragDropEffects.Copy);
                }
                finally
                {
                    DragFinished?.Invoke();
                }
            }
        };

        card.MouseLeftButtonUp += (_, _) =>
        {
            _dragStartPoint = null;
            _dragCandidate = null;
        };

        card.ContextMenu = BuildCardContextMenu(item);
        return card;
    }

    private ContextMenu BuildCardContextMenu(ClipboardItem item)
    {
        var cm = new ContextMenu();
        cm.Opened += (_, _) => _contextMenuOpen = true;
        cm.Closed += (_, _) => _contextMenuOpen = false;

        var pasteMi = new MenuItem { Header = "İmlece Yapıştır (Çift Tık)" };
        pasteMi.Click += (_, _) => PasteRequested?.Invoke(item);
        cm.Items.Add(pasteMi);

        var copyMi = new MenuItem { Header = "Sadece Panoya Kopyala" };
        copyMi.Click += (_, _) =>
        {
            _pasteService.CopyToClipboard(item);
            _store.ShowToast("Panoya kopyalandı");
        };
        cm.Items.Add(copyMi);

        var pinMi = new MenuItem { Header = "Pinlere Sabitle" };
        pinMi.Click += (_, _) => _store.TogglePin(item);
        cm.Items.Add(pinMi);

        if (item.IsUrl)
        {
            var qlMi = new MenuItem { Header = "Quicklink Olarak Pinle" };
            qlMi.Click += (_, _) => _store.ConvertToQuicklink(item);
            cm.Items.Add(qlMi);
        }

        cm.Items.Add(new Separator());

        var delMi = new MenuItem { Header = "Sil" };
        delMi.Click += (_, _) => _store.DeleteItem(item);
        cm.Items.Add(delMi);

        return cm;
    }

    private void FilterTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string tag)
        {
            _activeFilter = tag;
            UpdateFilterTabVisuals();
            RefreshData();
        }
    }

    private void UpdateFilterTabVisuals()
    {
        ApplyTabStyle(TabAllBtn, _activeFilter == "Tümü");
        ApplyTabStyle(TabImgBtn, _activeFilter == "Görsel");
        ApplyTabStyle(TabTxtBtn, _activeFilter == "Yazı");
    }

    private void ApplyTabStyle(System.Windows.Controls.Button btn, bool active)
    {
        btn.Background = active ? (System.Windows.Media.Brush)FindResource("AccentBlueSoftBrush") : Brushes.Transparent;
        btn.BorderBrush = active ? (System.Windows.Media.Brush)FindResource("AccentBlueBorderBrush") : Brushes.Transparent;
        btn.Foreground = active ? (System.Windows.Media.Brush)FindResource("AccentBlueBrush") : (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
        btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void ExpandMainBtn_Click(object sender, RoutedEventArgs e) => OpenFullPanelRequested?.Invoke();

    private void CardsScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        CardsScroll.ScrollToHorizontalOffset(CardsScroll.HorizontalOffset - e.Delta * 0.75);
        e.Handled = true;
    }
}
