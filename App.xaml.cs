using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Threading;
using CEpWindows.Interop;
using CEpWindows.Models;
using CEpWindows.Services;
using CEpWindows.UI;
using Application = System.Windows.Application;

namespace CEpWindows;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private ClipboardStore _store = null!;
    private ClipboardMonitorService _monitor = null!;
    private PasteService _pasteService = null!;
    private HotKeyService _hotKeyService = null!;
    private HotCornerService _hotCornerService = null!;
    private SnippetService _snippetService = null!;
    private HoverTranslateService _hoverTranslateService = null!;

    private MainWindow _mainWindow = null!;
    private AppLauncherWindow _launcherWindow = null!;
    private TranslateBubbleWindow _translateBubbleWindow = null!;
    private DockBarWindow _dockBarWindow = null!;
    private DockPinsWindow _dockPinsWindow = null!;

    private NotifyIcon? _trayIcon;
    private ToolStripMenuItem? _mainMenuItem;
    private ToolStripMenuItem? _launcherMenuItem;
    private ToolStripMenuItem? _startupMenuItem;
    private DispatcherTimer _dockHideTimer = null!;
    private IntPtr _lastExternalForegroundHwnd = IntPtr.Zero;
    private bool _isDraggingOut;
    private Screen? _activeDockScreen;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "CEpWindows_SingleInstance_Mutex_v1", out var isNew);
        if (!isNew)
        {
            Shutdown();
            return;
        }

        _store = new ClipboardStore();
        _monitor = new ClipboardMonitorService(Dispatcher);
        _pasteService = new PasteService(_monitor);
        _hotKeyService = new HotKeyService();
        _hotCornerService = new HotCornerService(Dispatcher);
        _snippetService = new SnippetService(Dispatcher, _pasteService);
        _hoverTranslateService = new HoverTranslateService(Dispatcher);

        _store.ReloadAll();

        // Ana pencere, Uygulama Başlatıcı, Anlık Çeviri ve Dock pencereleri
        _mainWindow = new MainWindow(_store, _pasteService);
        _launcherWindow = new AppLauncherWindow(AppLauncherService.Shared);
        _translateBubbleWindow = new TranslateBubbleWindow();
        _dockBarWindow = new DockBarWindow(_store, _pasteService);
        _dockPinsWindow = new DockPinsWindow(_store, _pasteService);

        WireEvents();
        SetupTrayIcon();

        _monitor.Start();
        _hotKeyService.Start();
        _hotKeyService.SyncPinHotKeys(_store.AllItems);
        _hotCornerService.Start();
        _hoverTranslateService.Start();
        _snippetService.SnippetsProvider = () => _store.Snippets;
        _snippetService.Start();

        // İlk açılışta sistem tepsisinden kısa bilgi göster (veya doğrudan hazır bekle)
        _trayIcon?.ShowBalloonTip(
            2800,
            "CEp for Windows hazır",
            $"Pano: {AppSettings.Shared.MainHotKeyDisplay} • Başlatıcı: {AppSettings.Shared.LauncherHotKeyDisplay} • Dock: {AppSettings.ShortLabel(AppSettings.Shared.HotCornerPosition)}",
            ToolTipIcon.None);
    }

    private void WireEvents()
    {
        _monitor.ItemCaptured += _ =>
        {
            Dispatcher.BeginInvoke(() => _store.ReloadItems());
        };

        _store.ItemsChanged += () =>
        {
            _hotKeyService.SyncPinHotKeys(_store.AllItems);
            _mainWindow.RefreshData();
            _dockBarWindow.RefreshData();
            _dockPinsWindow.RefreshData();
        };

        _store.SnippetsChanged += () =>
        {
            _mainWindow.RefreshSnippets();
        };

        AppSettings.Shared.MainHotKeyChanged += () =>
        {
            _hotKeyService.RegisterMainHotKey();
            _mainWindow.RefreshSettingsUI();
            UpdateTrayTooltip();
        };

        AppSettings.Shared.LauncherHotKeyChanged += () =>
        {
            _hotKeyService.RegisterLauncherHotKey();
            _launcherWindow.RefreshHotKeyBadge();
            _mainWindow.RefreshSettingsUI();
            UpdateTrayTooltip();
        };

        AppSettings.Shared.SettingsChanged += () =>
        {
            _hotCornerService.Start();
            _hoverTranslateService.Restart();
            if (AppSettings.Shared.SnippetsEnabled) _snippetService.Start();
            else _snippetService.Stop();
            _mainWindow.RefreshSettingsUI();
            UpdateTrayTooltip();
        };

        _hoverTranslateService.IsPointerInsideBubble = () => _translateBubbleWindow.IsPointerInsideBubble();
        _hoverTranslateService.ShowOrUpdateRequested += (snap, x, y) => _translateBubbleWindow.ShowOrUpdate(snap, x, y);
        _hoverTranslateService.HideRequested += () => _translateBubbleWindow.HideBubble();
        _translateBubbleWindow.ToggleDirectionRequested += () =>
        {
            AppSettings.Shared.ToggleTranslateDirection();
            _hoverTranslateService.RetranslateCurrent();
        };
        _translateBubbleWindow.CopyRequested += () => _hoverTranslateService.CopyCurrentTranslation();

        _hotKeyService.MainHotKeyPressed += ToggleMainWindow;
        _hotKeyService.LauncherHotKeyPressed += ToggleLauncherWindow;
        _hotKeyService.PinHotKeyPressed += OnPinGlobalHotKey;

        _hotCornerService.IsDockVisible = () => _dockBarWindow.IsVisible || _dockPinsWindow.IsVisible;
        _hotCornerService.CornerTriggered += ShowDockAtScreen;

        // MainWindow olayları
        _mainWindow.PasteRequested += item => _ = ExecutePasteFromMainAsync(item);
        _mainWindow.DragStarted += () => BeginDragHide(fromDock: false);
        _mainWindow.DragFinished += () => EndDragRestore(fromDock: false);
        _mainWindow.CloseRequested += HideMainWindow;

        // Dock Bar & Pins olayları
        _dockBarWindow.PasteRequested += item => _ = ExecutePasteFromDockAsync(item);
        _dockBarWindow.OpenFullPanelRequested += () =>
        {
            HideDockImmediate();
            ShowMainWindow();
        };
        _dockBarWindow.DragStarted += () => BeginDragHide(fromDock: true);
        _dockBarWindow.DragFinished += () => EndDragRestore(fromDock: true);
        _dockBarWindow.PointerEntered += CancelDockHide;
        _dockBarWindow.PointerLeft += ScheduleDockHide;

        _dockPinsWindow.PasteRequested += item => _ = ExecutePasteFromDockAsync(item);
        _dockPinsWindow.DragStarted += () => BeginDragHide(fromDock: true);
        _dockPinsWindow.DragFinished += () => EndDragRestore(fromDock: true);
        _dockPinsWindow.PointerEntered += () =>
        {
            CancelDockHide();
            if (_activeDockScreen != null)
                _dockPinsWindow.SetExpanded(true, _activeDockScreen, AppSettings.Shared.HotCornerPosition);
        };
        _dockPinsWindow.PointerLeft += () =>
        {
            if (_activeDockScreen != null)
                _dockPinsWindow.SetExpanded(false, _activeDockScreen, AppSettings.Shared.HotCornerPosition);
            ScheduleDockHide();
        };

        _dockHideTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(260)
        };
        _dockHideTimer.Tick += (_, _) =>
        {
            _dockHideTimer.Stop();
            if (_isDraggingOut) return;
            if (!_dockBarWindow.IsPointerInsideOrMenuOpen() && !_dockPinsWindow.IsPointerInsideOrMenuOpen())
            {
                HideDockImmediate();
            }
        };
    }

    private void CaptureExternalForegroundWindow()
    {
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero) return;

        var mainHandle = new WindowInteropHelper(_mainWindow).Handle;
        var launcherHandle = new WindowInteropHelper(_launcherWindow).Handle;
        var translateHandle = new WindowInteropHelper(_translateBubbleWindow).Handle;
        var dockHandle = new WindowInteropHelper(_dockBarWindow).Handle;
        var pinsHandle = new WindowInteropHelper(_dockPinsWindow).Handle;

        if (fg != mainHandle && fg != launcherHandle && fg != translateHandle && fg != dockHandle && fg != pinsHandle)
        {
            _lastExternalForegroundHwnd = fg;
        }
    }

    private void ToggleMainWindow()
    {
        if (_mainWindow.IsVisible)
        {
            HideMainWindow();
        }
        else
        {
            ShowMainWindow();
        }
    }

    private void ToggleLauncherWindow()
    {
        if (_launcherWindow.IsVisible)
        {
            _launcherWindow.HideAnimated();
        }
        else
        {
            ShowLauncherWindow();
        }
    }

    private void ShowLauncherWindow()
    {
        CaptureExternalForegroundWindow();
        HideDockImmediate();
        HideMainWindow();
        NativeMethods.GetCursorPos(out var pt);
        var screen = Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
        _launcherWindow.ShowAtScreen(screen);
    }

    private void ShowMainWindow()
    {
        CaptureExternalForegroundWindow();
        _launcherWindow.HideImmediate();
        HideDockImmediate();
        _mainWindow.RefreshData();
        _mainWindow.ShowCenteredNoActivate();
    }

    private void HideMainWindow()
    {
        _mainWindow.CloseModalIfOpen();
        _mainWindow.Hide();
    }

    private void ShowDockAtScreen(Screen screen)
    {
        if (_mainWindow.IsVisible || _launcherWindow.IsVisible) return;
        CaptureExternalForegroundWindow();
        _activeDockScreen = screen;

        var pos = AppSettings.Shared.HotCornerPosition;
        if (pos == HotCornerPosition.Disabled) pos = HotCornerPosition.BottomLeft;

        _dockBarWindow.RefreshData();
        _dockPinsWindow.RefreshData();

        var workArea = screen.WorkingArea;
        var dpiScale = GetDpiScale();
        double areaLeft = workArea.Left / dpiScale;
        double areaTop = workArea.Top / dpiScale;
        double areaWidth = workArea.Width / dpiScale;
        double areaHeight = workArea.Height / dpiScale;

        double margin = 12;
        double gap = 10;
        double dockHeight = 140;
        double pinsCollapsedWidth = 220;
        double maxTotalWidth = Math.Max(680, areaWidth - margin * 2);
        double barWidth = Math.Min(Math.Max(520, areaWidth * 0.72), maxTotalWidth - pinsCollapsedWidth - gap);

        double y = AppSettings.OpensAtTop(pos)
            ? areaTop + margin
            : areaTop + areaHeight - dockHeight - margin;

        double barX;
        double pinsX;
        if (AppSettings.PinsOnLeft(pos))
        {
            pinsX = areaLeft + margin;
            barX = pinsX + pinsCollapsedWidth + gap;
        }
        else
        {
            barX = areaLeft + margin;
            pinsX = barX + barWidth + gap;
        }

        _dockBarWindow.ShowAt(barX, y, barWidth, dockHeight);
        _dockPinsWindow.ShowCollapsedAt(pinsX, y, pinsCollapsedWidth, dockHeight, screen, pos);
    }

    private void CancelDockHide() => _dockHideTimer.Stop();

    private void ScheduleDockHide()
    {
        if (_isDraggingOut) return;
        _dockHideTimer.Stop();
        _dockHideTimer.Start();
    }

    private void HideDockImmediate()
    {
        _dockHideTimer.Stop();
        if (_dockBarWindow.IsVisible) _dockBarWindow.Hide();
        if (_dockPinsWindow.IsVisible) _dockPinsWindow.Hide();
    }

    private void BeginDragHide(bool fromDock)
    {
        _isDraggingOut = true;
        _dockHideTimer.Stop();

        if (fromDock)
        {
            _dockBarWindow.SetClickThroughHidden(true);
            _dockPinsWindow.SetClickThroughHidden(true);
        }
        else
        {
            _mainWindow.SetClickThroughHidden(true);
        }
    }

    private void EndDragRestore(bool fromDock)
    {
        _isDraggingOut = false;

        if (fromDock)
        {
            _dockBarWindow.SetClickThroughHidden(false);
            _dockPinsWindow.SetClickThroughHidden(false);
            HideDockImmediate();
        }
        else
        {
            _mainWindow.SetClickThroughHidden(false);
            HideMainWindow();
        }
    }

    private async System.Threading.Tasks.Task ExecutePasteFromMainAsync(ClipboardItem item)
    {
        var target = _lastExternalForegroundHwnd;
        await _pasteService.ExecuteOrPasteAsync(item, target, HideMainWindow);
        _store.ReloadItems();
    }

    private async System.Threading.Tasks.Task ExecutePasteFromDockAsync(ClipboardItem item)
    {
        var target = _lastExternalForegroundHwnd;
        await _pasteService.ExecuteOrPasteAsync(item, target, HideDockImmediate);
        _store.ReloadItems();
    }

    private void OnPinGlobalHotKey(string itemId)
    {
        var item = _store.FindById(itemId);
        if (item == null) return;
        CaptureExternalForegroundWindow();
        var target = _lastExternalForegroundHwnd;
        _ = _pasteService.ExecuteOrPasteAsync(item, target, () =>
        {
            if (_mainWindow.IsVisible) HideMainWindow();
            HideDockImmediate();
        });
    }

    private void SetupTrayIcon()
    {
        Icon appIcon;
        try
        {
            var streamInfo = GetResourceStream(new Uri("pack://application:,,,/Assets/cep.ico"));
            appIcon = streamInfo != null ? new Icon(streamInfo.Stream) : SystemIcons.Application;
        }
        catch
        {
            appIcon = SystemIcons.Application;
        }

        var menu = new ContextMenuStrip();
        _mainMenuItem = new ToolStripMenuItem($"Pano Penceresini Aç ({AppSettings.Shared.MainHotKeyDisplay})", null, (_, _) => ShowMainWindow());
        menu.Items.Add(_mainMenuItem);
        _launcherMenuItem = new ToolStripMenuItem($"Uygulama Başlatıcı ({AppSettings.Shared.LauncherHotKeyDisplay})", null, (_, _) => ShowLauncherWindow());
        menu.Items.Add(_launcherMenuItem);
        menu.Items.Add("Hızlı Dock Barını Aç", null, (_, _) =>
        {
            NativeMethods.GetCursorPos(out var pt);
            ShowDockAtScreen(Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y)));
        });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Snippets Yönet...", null, (_, _) =>
        {
            ShowMainWindow();
            _mainWindow.OpenSnippetsModal();
        });
        menu.Items.Add("Ayarlar...", null, (_, _) =>
        {
            ShowMainWindow();
            _mainWindow.OpenSettingsModal();
        });
        menu.Items.Add(new ToolStripSeparator());

        _startupMenuItem = new ToolStripMenuItem("Windows Başlangıçta Çalıştır")
        {
            CheckOnClick = true,
            Checked = StartupService.IsEnabled
        };
        _startupMenuItem.Click += (_, _) =>
        {
            StartupService.SetEnabled(_startupMenuItem.Checked);
        };
        menu.Items.Add(_startupMenuItem);

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("CEp'ten Çık", null, (_, _) => Shutdown());

        _trayIcon = new NotifyIcon
        {
            Icon = appIcon,
            Visible = true,
            ContextMenuStrip = menu
        };
        UpdateTrayTooltip();
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left)
            {
                Dispatcher.BeginInvoke(ToggleMainWindow);
            }
        };
    }

    private void UpdateTrayTooltip()
    {
        if (_trayIcon == null) return;
        var tip = $"CEp ({AppSettings.Shared.MainHotKeyDisplay} • {AppSettings.Shared.LauncherHotKeyDisplay})";
        _trayIcon.Text = tip.Length > 63 ? tip[..63] : tip;
        if (_mainMenuItem != null) _mainMenuItem.Text = $"Pano Penceresini Aç ({AppSettings.Shared.MainHotKeyDisplay})";
        if (_launcherMenuItem != null) _launcherMenuItem.Text = $"Uygulama Başlatıcı ({AppSettings.Shared.LauncherHotKeyDisplay})";
        if (_startupMenuItem != null) _startupMenuItem.Checked = StartupService.IsEnabled;
    }

    private double GetDpiScale()
    {
        try
        {
            var source = PresentationSource.FromVisual(_mainWindow);
            if (source?.CompositionTarget != null)
                return source.CompositionTarget.TransformToDevice.M11;
        }
        catch { }
        return 1.0;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayIcon?.Dispose();
        _hoverTranslateService?.Dispose();
        _translateBubbleWindow?.Close();
        _snippetService?.Dispose();
        _hotCornerService?.Dispose();
        _hotKeyService?.Dispose();
        _monitor?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
