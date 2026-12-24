using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CEpWindows.Interop;
using CEpWindows.Models;
using CEpWindows.Services;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;

namespace CEpWindows.UI;

public partial class MainWindow : Window
{
    private readonly ClipboardStore _store;
    private readonly PasteService _pasteService;
    private readonly DispatcherTimer _toastTimer;

    private ClipboardItem? _selectedItem;
    private int _activeColumnIndex; // 0: Pins, 1: Images, 2: Texts

    private Point? _dragStartPoint;
    private ClipboardItem? _dragCandidate;

    // Modal state
    private bool _recordingMainHotKey;
    private bool _recordingLauncherHotKey;
    private bool _recordingPinHotKey;
    private ClipboardItem? _editingPinItem;
    private bool _isAddingQuicklink;
    private string? _pendingPinShortcutLabel;
    private uint? _pendingPinShortcutMods;
    private uint? _pendingPinShortcutVk;

    public event Action<ClipboardItem>? PasteRequested;
    public event Action? DragStarted;
    public event Action? DragFinished;
    public event Action? CloseRequested;

    public MainWindow(ClipboardStore store, PasteService pasteService)
    {
        InitializeComponent();
        _store = store;
        _pasteService = pasteService;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.SetExStyleBit(hwnd, NativeMethods.WS_EX_TOOLWINDOW, true);
            NativeMethods.ApplyDarkGlassFrame(hwnd);
        };

        _toastTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1.8)
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBanner.Visibility = Visibility.Collapsed;
        };

        _store.ToastRequested += ShowToast;
        RefreshSettingsUI();
    }

    public void ShowCenteredNoActivate()
    {
        NativeMethods.GetCursorPos(out var pt);
        var screen = Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
        var dpi = GetDpiScale();
        var work = screen.WorkingArea;
        Left = (work.Left / dpi) + ((work.Width / dpi) - Width) / 2.0;
        Top = (work.Top / dpi) + ((work.Height / dpi) - Height) / 2.0;

        Opacity = 1.0;
        SetClickThroughHidden(false);
        SearchBox.Text = string.Empty;
        Show();
        Activate();
        SearchBox.Focus();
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

    public void CloseModalIfOpen()
    {
        _recordingMainHotKey = false;
        _recordingLauncherHotKey = false;
        _recordingPinHotKey = false;
        ModalBackdrop.Visibility = Visibility.Collapsed;
        SettingsModal.Visibility = Visibility.Collapsed;
        PinEditModal.Visibility = Visibility.Collapsed;
        SnippetsModal.Visibility = Visibility.Collapsed;
    }

    public void OpenSettingsModal()
    {
        CloseModalIfOpen();
        RefreshSettingsUI();
        ModalBackdrop.Visibility = Visibility.Visible;
        SettingsModal.Visibility = Visibility.Visible;
    }

    public void OpenSnippetsModal()
    {
        CloseModalIfOpen();
        RefreshSnippets();
        SnippetsEnabledCheck.IsChecked = AppSettings.Shared.SnippetsEnabled;
        ModalBackdrop.Visibility = Visibility.Visible;
        SnippetsModal.Visibility = Visibility.Visible;
    }

    public void RefreshSettingsUI()
    {
        MainHotKeyPill.Text = AppSettings.Shared.MainHotKeyDisplay;
        MainHotKeyRecorderBtn.Content = _recordingMainHotKey
            ? "Kısayol tuşlarına bas (ör. Ctrl+P, Alt+V)..."
            : AppSettings.Shared.MainHotKeyDisplay;
        LauncherHotKeyRecorderBtn.Content = _recordingLauncherHotKey
            ? "Kısayol tuşlarına bas (ör. Ctrl+Space, Alt+Space)..."
            : AppSettings.Shared.LauncherHotKeyDisplay;

        var pos = AppSettings.Shared.HotCornerPosition;
        StyleCornerBtn(CornerBLBtn, pos == HotCornerPosition.BottomLeft);
        StyleCornerBtn(CornerBRBtn, pos == HotCornerPosition.BottomRight);
        StyleCornerBtn(CornerTLBtn, pos == HotCornerPosition.TopLeft);
        StyleCornerBtn(CornerTRBtn, pos == HotCornerPosition.TopRight);
        StyleCornerBtn(CornerOffBtn, pos == HotCornerPosition.Disabled);

        StartupCheckBox.IsChecked = StartupService.IsEnabled;
        SnippetsEnabledCheck.IsChecked = AppSettings.Shared.SnippetsEnabled;

        HoverTranslateCheckBox.IsChecked = AppSettings.Shared.HoverTranslateEnabled;
        var dir = AppSettings.Shared.TranslateDirection;
        StyleCornerBtn(TranslateEnTrBtn, dir == TranslateDirection.EnToTr);
        StyleCornerBtn(TranslateTrEnBtn, dir == TranslateDirection.TrToEn);
        var trig = AppSettings.Shared.TranslateTrigger;
        StyleCornerBtn(TriggerCtrlAltBtn, trig == TranslateTriggerModifier.CtrlAlt);
        StyleCornerBtn(TriggerAltShiftBtn, trig == TranslateTriggerModifier.AltShift);
        StyleCornerBtn(TriggerCtrlShiftBtn, trig == TranslateTriggerModifier.CtrlShift);
    }

    public void RefreshData()
    {
        var q = SearchBox.Text ?? string.Empty;
        var pins = _store.PinnedItems(q);
        var images = _store.RecentImages(q);
        var texts = _store.RecentTexts(q);

        LimitCounterText.Text = $"{_store.UnpinnedCount}/{DatabaseService.MaxUnpinnedItems}";
        SnippetsCountBadge.Text = _store.Snippets.Count > 0 ? _store.Snippets.Count.ToString() : string.Empty;

        // Seçili öğeyi koru veya ilk geçerli öğeyi seç
        if (_selectedItem != null)
        {
            _selectedItem = _store.FindById(_selectedItem.Id);
        }
        _selectedItem ??= texts.FirstOrDefault() ?? images.FirstOrDefault() ?? pins.FirstOrDefault();

        // 1. Pinler
        PinsGrid.Children.Clear();
        PinsCountText.Text = pins.Count.ToString();
        EmptyPinsPanel.Visibility = pins.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < pins.Count; i++)
        {
            PinsGrid.Children.Add(BuildPinCard(pins[i], i));
        }

        // 2. Görseller
        ImagesGrid.Children.Clear();
        ImagesCountText.Text = images.Count.ToString();
        EmptyImagesText.Visibility = images.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var img in images)
        {
            ImagesGrid.Children.Add(BuildImageCard(img));
        }

        // 3. Yazılar
        TextsListPanel.Children.Clear();
        TextsCountText.Text = texts.Count.ToString();
        EmptyTextsText.Visibility = texts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var txt in texts)
        {
            TextsListPanel.Children.Add(BuildTextRow(txt));
        }

        RenderPreview();
    }

    public void RefreshSnippets()
    {
        SnippetsCountBadge.Text = _store.Snippets.Count > 0 ? _store.Snippets.Count.ToString() : string.Empty;
        SnippetsListPanel.Children.Clear();

        if (_store.Snippets.Count == 0)
        {
            SnippetsListPanel.Children.Add(new TextBlock
            {
                Text = "Henüz snippet yok. Yukarıdan ;mail veya ;iban gibi bir kısaltma ekleyebilirsin.",
                Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush"),
                FontSize = 11.5,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 18, 0, 12)
            });
            return;
        }

        foreach (var snip in _store.Snippets)
        {
            var card = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("CardFillBrush"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("HairlineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6)
            };

            var dock = new DockPanel();
            var rightStack = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var toggleBtn = new System.Windows.Controls.Button
            {
                Content = snip.IsEnabled ? "Açık" : "Pasif",
                Style = (Style)FindResource("PillButtonStyle"),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 0),
                Foreground = snip.IsEnabled
                    ? (System.Windows.Media.Brush)FindResource("SuccessBrush")
                    : (System.Windows.Media.Brush)FindResource("TextMutedBrush")
            };
            toggleBtn.Click += (_, _) => _store.ToggleSnippet(snip);
            rightStack.Children.Add(toggleBtn);

            var delBtn = new System.Windows.Controls.Button
            {
                Content = "🗑",
                Style = (Style)FindResource("PillButtonStyle"),
                Padding = new Thickness(7, 3, 7, 3)
            };
            delBtn.Click += (_, _) => _store.DeleteSnippet(snip);
            rightStack.Children.Add(delBtn);

            DockPanel.SetDock(rightStack, Dock.Right);
            dock.Children.Add(rightStack);

            var left = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            var topLine = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            topLine.Children.Add(new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("AccentBlueSoftBrush"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 8, 0),
                Child = new TextBlock
                {
                    Text = snip.Keyword,
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 11,
                    Foreground = (System.Windows.Media.Brush)FindResource("AccentBlueBrush")
                }
            });
            topLine.Children.Add(new TextBlock
            {
                Text = snip.Title,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });
            left.Children.Add(topLine);
            left.Children.Add(new TextBlock
            {
                Text = snip.Content.Replace("\r", " ").Replace("\n", " "),
                FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 4, 0, 0)
            });

            dock.Children.Add(left);
            card.Child = dock;
            SnippetsListPanel.Children.Add(card);
        }
    }

    private UIElement BuildPinCard(ClipboardItem item, int index)
    {
        bool selected = _selectedItem?.Id == item.Id;
        var badge = !string.IsNullOrWhiteSpace(item.ShortcutKey)
            ? item.ShortcutKey
            : (index < 9 ? $"Ctrl+{index + 1}" : null);

        var card = new Border
        {
            Height = 44,
            Margin = new Thickness(3),
            Padding = new Thickness(8, 4, 7, 4),
            CornerRadius = new CornerRadius(9),
            Background = selected ? (System.Windows.Media.Brush)FindResource("AccentBlueSoftBrush") : (System.Windows.Media.Brush)FindResource("CardFillBrush"),
            BorderBrush = selected ? (System.Windows.Media.Brush)FindResource("AccentBlueBorderBrush") : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };

        var dock = new DockPanel();

        if (item.Kind == ClipboardItemKind.Image)
        {
            var thumb = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)),
                ClipToBounds = true,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var bmp = DatabaseService.Shared.LoadBitmap(item.ImageFilename, 72);
            if (bmp != null) thumb.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
            DockPanel.SetDock(thumb, Dock.Left);
            dock.Children.Add(thumb);
        }
        else
        {
            var icon = new TextBlock
            {
                Text = item.Kind == ClipboardItemKind.Quicklink ? (item.IsLocalPath ? "📁" : "🌐") : (item.IsUrl ? "🔗" : "📌"),
                FontSize = 10.5,
                Foreground = item.Kind == ClipboardItemKind.Quicklink ? (System.Windows.Media.Brush)FindResource("AccentBlueBrush") : (System.Windows.Media.Brush)FindResource("TextMutedBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 5, 0)
            };
            DockPanel.SetDock(icon, Dock.Left);
            dock.Children.Add(icon);
        }

        if (!string.IsNullOrWhiteSpace(badge))
        {
            var b = new Border
            {
                Background = item.HasGlobalShortcut ? (System.Windows.Media.Brush)FindResource("AccentBlueSoftBrush") : new SolidColorBrush(Color.FromArgb(16, 255, 255, 255)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 1.5, 4, 1.5),
                Margin = new Thickness(5, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = badge,
                    FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                    FontSize = 8.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = item.HasGlobalShortcut ? (System.Windows.Media.Brush)FindResource("AccentBlueBrush") : (System.Windows.Media.Brush)FindResource("TextMutedBrush")
                }
            };
            DockPanel.SetDock(b, Dock.Right);
            dock.Children.Add(b);
        }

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

        card.Child = dock;
        AttachItemInteractions(card, item, 0);
        return card;
    }

    private UIElement BuildImageCard(ClipboardItem item)
    {
        bool selected = _selectedItem?.Id == item.Id;
        var card = new Border
        {
            Margin = new Thickness(3),
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(9),
            Background = selected ? (System.Windows.Media.Brush)FindResource("AccentBlueSoftBrush") : (System.Windows.Media.Brush)FindResource("CardFillBrush"),
            BorderBrush = selected ? (System.Windows.Media.Brush)FindResource("AccentBlueBorderBrush") : (System.Windows.Media.Brush)FindResource("HairlineBrush"),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };

        var stack = new StackPanel();
        var thumb = new Border
        {
            Height = 56,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)),
            ClipToBounds = true
        };
        var bmp = DatabaseService.Shared.LoadBitmap(item.ImageFilename, 200);
        if (bmp != null) thumb.Child = new Image { Source = bmp, Stretch = Stretch.UniformToFill };
        stack.Children.Add(thumb);

        stack.Children.Add(new TextBlock
        {
            Text = item.DimensionsText ?? "Görsel",
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 9,
            Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0)
        });

        card.Child = stack;
        AttachItemInteractions(card, item, 1);
        return card;
    }

    private UIElement BuildTextRow(ClipboardItem item)
    {
        bool selected = _selectedItem?.Id == item.Id;
        var card = new Border
        {
            Margin = new Thickness(0, 0, 0, 6),
            Padding = new Thickness(9, 7, 9, 7),
            CornerRadius = new CornerRadius(9),
            Background = selected ? (System.Windows.Media.Brush)FindResource("AccentBlueSoftBrush") : (System.Windows.Media.Brush)FindResource("CardFillBrush"),
            BorderBrush = selected ? (System.Windows.Media.Brush)FindResource("AccentBlueBorderBrush") : Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = item.DisplayTitle,
            FontSize = 11.8,
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxHeight = 34
        });

        var meta = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var rel = new TextBlock
        {
            Text = item.RelativeTimeString,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 9.5,
            Foreground = (System.Windows.Media.Brush)FindResource("TextMutedBrush")
        };
        DockPanel.SetDock(rel, Dock.Right);
        meta.Children.Add(rel);

        meta.Children.Add(new TextBlock
        {
            Text = (item.IsUrl ? "🔗 " : "") + item.SourceAppName,
            FontSize = 10,
            Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(meta);

        card.Child = stack;
        AttachItemInteractions(card, item, 2);
        return card;
    }

    private void AttachItemInteractions(Border card, ClipboardItem item, int columnIndex)
    {
        card.MouseEnter += (_, _) =>
        {
            if (_selectedItem?.Id != item.Id)
                card.Background = (System.Windows.Media.Brush)FindResource("CardHoverBrush");
        };
        card.MouseLeave += (_, _) =>
        {
            if (_selectedItem?.Id != item.Id)
                card.Background = (System.Windows.Media.Brush)FindResource("CardFillBrush");
        };

        card.MouseLeftButtonDown += (_, e) =>
        {
            _activeColumnIndex = columnIndex;
            if (_selectedItem?.Id != item.Id)
            {
                _selectedItem = item;
                RefreshData();
            }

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

        card.ContextMenu = BuildContextMenu(item);
    }

    private ContextMenu BuildContextMenu(ClipboardItem item)
    {
        var cm = new ContextMenu();

        var pasteMi = new MenuItem { Header = item.Kind == ClipboardItemKind.Quicklink ? "Hemen Aç (Çift Tık)" : "İmlece Yapıştır (Çift Tık)" };
        pasteMi.Click += (_, _) => PasteRequested?.Invoke(item);
        cm.Items.Add(pasteMi);

        var copyMi = new MenuItem { Header = "Sadece Panoya Kopyala (Ctrl+C)" };
        copyMi.Click += (_, _) =>
        {
            _pasteService.CopyToClipboard(item);
            _store.ShowToast("Panoya kopyalandı");
        };
        cm.Items.Add(copyMi);

        var pinMi = new MenuItem { Header = item.IsPinned ? "Pinden Çıkar" : "Pinlere Sabitle" };
        pinMi.Click += (_, _) => _store.TogglePin(item);
        cm.Items.Add(pinMi);

        if (item.IsPinned)
        {
            var editMi = new MenuItem { Header = "Başlık & Global Kısayol Düzenle..." };
            editMi.Click += (_, _) => OpenEditPinModal(item);
            cm.Items.Add(editMi);
        }
        else if (item.IsUrl)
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

    private void RenderPreview()
    {
        if (_selectedItem == null)
        {
            PreviewActionsPanel.Visibility = Visibility.Collapsed;
            PreviewEmptyText.Visibility = Visibility.Visible;
            PreviewImageContainer.Visibility = Visibility.Collapsed;
            PreviewTextScroll.Visibility = Visibility.Collapsed;
            PreviewKindIcon.Text = "≡";
            PreviewKindLabel.Text = "Önizleme";
            PreviewSourceText.Text = string.Empty;
            PreviewMetaText.Text = string.Empty;
            PreviewTimeText.Text = string.Empty;
            return;
        }

        var item = _selectedItem;
        PreviewActionsPanel.Visibility = Visibility.Visible;
        PreviewEmptyText.Visibility = Visibility.Collapsed;

        PreviewPasteBtn.Content = item.Kind == ClipboardItemKind.Quicklink ? "↗ Aç" : "↵ Yapıştır";
        PreviewPinBtn.Content = item.IsPinned ? "Pinden Çıkar" : "Pinle";
        PreviewEditPinBtn.Visibility = item.IsPinned ? Visibility.Visible : Visibility.Collapsed;

        if (item.Kind == ClipboardItemKind.Image)
        {
            PreviewKindIcon.Text = "▣";
            PreviewKindLabel.Text = "Görsel";
            PreviewImageContainer.Visibility = Visibility.Visible;
            PreviewTextScroll.Visibility = Visibility.Collapsed;
            PreviewImage.Source = DatabaseService.Shared.LoadBitmap(item.ImageFilename);
        }
        else
        {
            PreviewKindIcon.Text = item.Kind == ClipboardItemKind.Quicklink ? "🌐" : (item.IsUrl ? "🔗" : "≡");
            PreviewKindLabel.Text = item.Kind == ClipboardItemKind.Quicklink ? "Quicklink" : (item.IsUrl ? "Bağlantı" : "Metin");
            PreviewImageContainer.Visibility = Visibility.Collapsed;
            PreviewTextScroll.Visibility = Visibility.Visible;
            PreviewTextBox.Text = item.TextContent ?? string.Empty;
        }

        PreviewSourceText.Text = item.SourceAppName;
        PreviewMetaText.Text = item.MetaSummary;
        PreviewTimeText.Text = item.FullTimestampString;
    }

    // ---- Modal Açma / Kaydetme ----

    private void OpenEditPinModal(ClipboardItem item)
    {
        CloseModalIfOpen();
        _isAddingQuicklink = false;
        _editingPinItem = item;
        _pendingPinShortcutLabel = item.ShortcutKey;
        _pendingPinShortcutMods = item.ShortcutModifiers;
        _pendingPinShortcutVk = item.ShortcutKeyCode;

        PinModalTitle.Text = item.Kind == ClipboardItemKind.Quicklink ? "Quicklink Düzenle" : "Pin & Kısayol Düzenle";
        PinTitleBox.Text = item.CustomTitle ?? string.Empty;
        PinTargetSection.Visibility = item.Kind == ClipboardItemKind.Quicklink ? Visibility.Visible : Visibility.Collapsed;
        PinTargetBox.Text = item.TextContent ?? string.Empty;
        UpdatePinShortcutRecorderLabel();

        ModalBackdrop.Visibility = Visibility.Visible;
        PinEditModal.Visibility = Visibility.Visible;
        PinTitleBox.Focus();
    }

    private void OpenAddQuicklinkModal()
    {
        CloseModalIfOpen();
        _isAddingQuicklink = true;
        _editingPinItem = null;
        _pendingPinShortcutLabel = null;
        _pendingPinShortcutMods = null;
        _pendingPinShortcutVk = null;

        PinModalTitle.Text = "Yeni Quicklink Ekle";
        PinTitleBox.Text = string.Empty;
        PinTargetSection.Visibility = Visibility.Visible;
        PinTargetBox.Text = string.Empty;
        UpdatePinShortcutRecorderLabel();

        ModalBackdrop.Visibility = Visibility.Visible;
        PinEditModal.Visibility = Visibility.Visible;
        PinTitleBox.Focus();
    }

    private void UpdatePinShortcutRecorderLabel()
    {
        if (_recordingPinHotKey)
        {
            PinShortcutRecorderBtn.Content = "Kısayol tuşlarına bas (ör. Alt+Shift+1)...";
            PinShortcutRecorderBtn.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBlueBrush");
        }
        else if (!string.IsNullOrWhiteSpace(_pendingPinShortcutLabel))
        {
            PinShortcutRecorderBtn.Content = _pendingPinShortcutLabel;
            PinShortcutRecorderBtn.BorderBrush = (System.Windows.Media.Brush)FindResource("AccentBlueBorderBrush");
        }
        else
        {
            PinShortcutRecorderBtn.Content = "Global kısayol ata (isteğe bağlı)";
            PinShortcutRecorderBtn.BorderBrush = (System.Windows.Media.Brush)FindResource("HairlineBrush");
        }
        ClearPinShortcutBtn.Visibility = string.IsNullOrWhiteSpace(_pendingPinShortcutLabel) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- Klavye Gezintisi & Kısayol Kaydedici ----

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var realKey = e.Key == Key.System ? e.SystemKey : e.Key;

        // Global kısayol kaydı aktifse yakala
        if (_recordingMainHotKey || _recordingLauncherHotKey || _recordingPinHotKey)
        {
            if (realKey == Key.Escape)
            {
                _recordingMainHotKey = false;
                _recordingLauncherHotKey = false;
                _recordingPinHotKey = false;
                RefreshSettingsUI();
                UpdatePinShortcutRecorderLabel();
                e.Handled = true;
                return;
            }

            if (IsModifierOnlyKey(realKey))
            {
                e.Handled = true;
                return;
            }

            var mods = HotKeyService.ToWin32Modifiers(Keyboard.Modifiers);
            if ((mods & (NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_WIN)) == 0)
            {
                ShowToast("En az bir Ctrl, Alt veya Win tuşu kullanın");
                e.Handled = true;
                return;
            }

            var vk = (uint)KeyInterop.VirtualKeyFromKey(realKey);
            var label = HotKeyService.FormatShortcut(mods, vk);

            if (_recordingMainHotKey)
            {
                _recordingMainHotKey = false;
                AppSettings.Shared.UpdateMainHotKey(vk, mods);
                ShowToast($"Pano kısayolu: {label}");
            }
            else if (_recordingLauncherHotKey)
            {
                _recordingLauncherHotKey = false;
                AppSettings.Shared.UpdateLauncherHotKey(vk, mods);
                ShowToast($"Başlatıcı kısayolu: {label}");
            }
            else
            {
                _recordingPinHotKey = false;
                _pendingPinShortcutLabel = label;
                _pendingPinShortcutMods = mods;
                _pendingPinShortcutVk = vk;
                UpdatePinShortcutRecorderLabel();
            }

            e.Handled = true;
            return;
        }

        if (realKey == Key.Escape)
        {
            if (ModalBackdrop.Visibility == Visibility.Visible)
                CloseModalIfOpen();
            else
                CloseRequested?.Invoke();
            e.Handled = true;
            return;
        }

        // Modal açıkken ana pencere kısayollarını çalıştırma
        if (ModalBackdrop.Visibility == Visibility.Visible) return;

        // Ctrl+1..9 ile ilk 9 pini tetikle
        if (Keyboard.Modifiers == ModifierKeys.Control && realKey >= Key.D1 && realKey <= Key.D9)
        {
            int idx = realKey - Key.D1;
            var pins = _store.PinnedItems();
            if (idx < pins.Count)
            {
                PasteRequested?.Invoke(pins[idx]);
                e.Handled = true;
                return;
            }
        }

        // Ctrl+C -> Arama kutusunda seçili metin yoksa seçili öğeyi panoya kopyala
        if (Keyboard.Modifiers == ModifierKeys.Control && realKey == Key.C && _selectedItem != null)
        {
            if (!(Keyboard.FocusedElement is System.Windows.Controls.TextBox tb && tb.SelectionLength > 0))
            {
                _pasteService.CopyToClipboard(_selectedItem);
                ShowToast("Panoya kopyalandı");
                e.Handled = true;
                return;
            }
        }

        if (realKey == Key.Tab)
        {
            _activeColumnIndex = (_activeColumnIndex + 1) % 3;
            SelectFirstInActiveColumn();
            e.Handled = true;
            return;
        }

        if (realKey == Key.Down || realKey == Key.Up)
        {
            MoveSelection(realKey == Key.Down ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (realKey == Key.Enter && _selectedItem != null)
        {
            PasteRequested?.Invoke(_selectedItem);
            e.Handled = true;
        }
    }

    private void SelectFirstInActiveColumn()
    {
        var list = GetActiveColumnItems();
        if (list.Count > 0)
        {
            _selectedItem = list[0];
            RefreshData();
        }
    }

    private void MoveSelection(int delta)
    {
        var list = GetActiveColumnItems();
        if (list.Count == 0) return;

        int currentIdx = _selectedItem == null ? -1 : list.ToList().FindIndex(i => i.Id == _selectedItem.Id);
        int nextIdx = currentIdx < 0 ? 0 : Math.Clamp(currentIdx + delta, 0, list.Count - 1);
        _selectedItem = list[nextIdx];
        RefreshData();
    }

    private IReadOnlyList<ClipboardItem> GetActiveColumnItems()
    {
        var q = SearchBox.Text ?? string.Empty;
        return _activeColumnIndex switch
        {
            0 => _store.PinnedItems(q),
            1 => _store.RecentImages(q),
            _ => _store.RecentTexts(q)
        };
    }

    private static bool IsModifierOnlyKey(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin;

    private void ShowToast(string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            ToastText.Text = message;
            ToastBanner.Visibility = Visibility.Visible;
            _toastTimer.Stop();
            _toastTimer.Start();
        });
    }

    private void StyleCornerBtn(System.Windows.Controls.Button btn, bool active)
    {
        btn.Background = active ? (System.Windows.Media.Brush)FindResource("AccentBlueSoftBrush") : new SolidColorBrush(Color.FromArgb(14, 255, 255, 255));
        btn.BorderBrush = active ? (System.Windows.Media.Brush)FindResource("AccentBlueBorderBrush") : (System.Windows.Media.Brush)FindResource("HairlineBrush");
        btn.Foreground = active ? (System.Windows.Media.Brush)FindResource("AccentBlueBrush") : (System.Windows.Media.Brush)FindResource("TextSecondaryBrush");
        btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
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

    // ---- UI Olay İşleyicileri ----

    private void TopBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && e.OriginalSource is not System.Windows.Controls.TextBox)
        {
            try { DragMove(); } catch { }
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ClearSearchBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        RefreshData();
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (Opacity > 0.5 && ModalBackdrop.Visibility != Visibility.Visible)
        {
            Hide();
        }
    }

    private void SnippetsBtn_Click(object sender, RoutedEventArgs e) => OpenSnippetsModal();
    private void SettingsBtn_Click(object sender, RoutedEventArgs e) => OpenSettingsModal();
    private void AddQuicklinkBtn_Click(object sender, RoutedEventArgs e) => OpenAddQuicklinkModal();
    private void CloseModalBtn_Click(object sender, RoutedEventArgs e) => CloseModalIfOpen();
    private void ModalBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseModalIfOpen();
    private void ModalCard_SwallowClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void PreviewPasteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem != null) PasteRequested?.Invoke(_selectedItem);
    }

    private void PreviewCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null) return;
        _pasteService.CopyToClipboard(_selectedItem);
        ShowToast("Panoya kopyalandı");
    }

    private void PreviewPinBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem != null) _store.TogglePin(_selectedItem);
    }

    private void PreviewEditPinBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem != null && _selectedItem.IsPinned) OpenEditPinModal(_selectedItem);
    }

    private void PreviewDeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null) return;
        var toDelete = _selectedItem;
        _selectedItem = null;
        _store.DeleteItem(toDelete);
    }

    private void CornerOption_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn &&
            btn.Tag is string raw &&
            Enum.TryParse<HotCornerPosition>(raw, out var pos))
        {
            AppSettings.Shared.HotCornerPosition = pos;
            RefreshSettingsUI();
            ShowToast($"Dock köşesi: {AppSettings.ShortLabel(pos)}");
        }
    }

    private void MainHotKeyRecorderBtn_Click(object sender, RoutedEventArgs e)
    {
        _recordingLauncherHotKey = false;
        _recordingMainHotKey = !_recordingMainHotKey;
        RefreshSettingsUI();
    }

    private void ResetMainHotKey_Click(object sender, RoutedEventArgs e)
    {
        _recordingMainHotKey = false;
        AppSettings.Shared.ResetMainHotKeyToDefault();
        ShowToast("Pano kısayolu sıfırlandı (Ctrl+P)");
    }

    private void LauncherHotKeyRecorderBtn_Click(object sender, RoutedEventArgs e)
    {
        _recordingMainHotKey = false;
        _recordingLauncherHotKey = !_recordingLauncherHotKey;
        RefreshSettingsUI();
    }

    private void ResetLauncherHotKey_Click(object sender, RoutedEventArgs e)
    {
        _recordingLauncherHotKey = false;
        AppSettings.Shared.ResetLauncherHotKeyToDefault();
        ShowToast("Başlatıcı kısayolu sıfırlandı (Ctrl+Space)");
    }

    private void StartupCheckBox_Click(object sender, RoutedEventArgs e)
    {
        bool enable = StartupCheckBox.IsChecked == true;
        StartupService.SetEnabled(enable);
        ShowToast(enable ? "Windows açılışında başlatılacak" : "Otomatik başlatma kapatıldı");
    }

    private void HoverTranslateCheckBox_Click(object sender, RoutedEventArgs e)
    {
        bool enable = HoverTranslateCheckBox.IsChecked == true;
        AppSettings.Shared.HoverTranslateEnabled = enable;
        ShowToast(enable ? "Anlık çeviri aktif" : "Anlık çeviri kapatıldı");
    }

    private void TranslateDirection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn &&
            btn.Tag is string raw &&
            Enum.TryParse<TranslateDirection>(raw, out var dir))
        {
            AppSettings.Shared.TranslateDirection = dir;
            RefreshSettingsUI();
            ShowToast($"Çeviri yönü: {AppSettings.TranslateDirectionLabel(dir)}");
        }
    }

    private void TranslateTrigger_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn &&
            btn.Tag is string raw &&
            Enum.TryParse<TranslateTriggerModifier>(raw, out var trig))
        {
            AppSettings.Shared.TranslateTrigger = trig;
            RefreshSettingsUI();
            ShowToast($"Çeviri tetikleyicisi: {AppSettings.TranslateTriggerLabel(trig)}");
        }
    }

    private void ClearHistoryBtn_Click(object sender, RoutedEventArgs e)
    {
        _store.ClearUnpinned();
    }

    private void PinShortcutRecorderBtn_Click(object sender, RoutedEventArgs e)
    {
        _recordingPinHotKey = !_recordingPinHotKey;
        UpdatePinShortcutRecorderLabel();
    }

    private void ClearPinShortcutBtn_Click(object sender, RoutedEventArgs e)
    {
        _recordingPinHotKey = false;
        _pendingPinShortcutLabel = null;
        _pendingPinShortcutMods = null;
        _pendingPinShortcutVk = null;
        UpdatePinShortcutRecorderLabel();
    }

    private void SavePinModalBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isAddingQuicklink)
        {
            if (string.IsNullOrWhiteSpace(PinTargetBox.Text))
            {
                ShowToast("Hedef URL veya klasör yolu gerekli");
                return;
            }
            _store.CreateQuicklink(
                PinTitleBox.Text,
                PinTargetBox.Text,
                _pendingPinShortcutLabel,
                _pendingPinShortcutMods,
                _pendingPinShortcutVk);
        }
        else if (_editingPinItem != null)
        {
            string? updatedTarget = _editingPinItem.Kind == ClipboardItemKind.Quicklink ? PinTargetBox.Text : null;
            _store.UpdatePinMetadata(
                _editingPinItem.Id,
                PinTitleBox.Text,
                updatedTarget,
                _pendingPinShortcutLabel,
                _pendingPinShortcutMods,
                _pendingPinShortcutVk);
        }

        CloseModalIfOpen();
    }

    private void SnippetsEnabledCheck_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Shared.SnippetsEnabled = SnippetsEnabledCheck.IsChecked == true;
        ShowToast(AppSettings.Shared.SnippetsEnabled ? "Snippets aktif" : "Snippets durduruldu");
    }

    private void AddSnippetBtn_Click(object sender, RoutedEventArgs e)
    {
        var kw = SnippetKeywordBox.Text.Trim();
        var content = SnippetContentBox.Text;
        if (kw.Length < 2 || string.IsNullOrWhiteSpace(content))
        {
            ShowToast("Kısaltma (en az 2 karakter) ve metin gerekli");
            return;
        }
        _store.SaveSnippet(null, kw, SnippetTitleBox.Text, content);
        SnippetKeywordBox.Text = string.Empty;
        SnippetTitleBox.Text = string.Empty;
        SnippetContentBox.Text = string.Empty;
        RefreshSnippets();
    }
}
