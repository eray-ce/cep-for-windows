using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CEpWindows.Interop;
using CEpWindows.Models;
using CEpWindows.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Panel = System.Windows.Controls.Panel;

namespace CEpWindows.UI;

public partial class AppLauncherWindow : Window
{
    private sealed class RainDrop
    {
        public InstalledApp App { get; init; } = null!;
        public FrameworkElement Element { get; init; } = null!;
        public Border LabelPill { get; init; } = null!;
        public double BaseX { get; set; }
        public double Speed { get; init; }
        public double Phase { get; init; }
        public int Lane { get; init; }
        public int Index { get; init; }
        public bool IsHovered { get; set; }
    }

    private sealed class FloatCard
    {
        public Border Card { get; init; } = null!;
        public TranslateTransform Transform { get; init; } = null!;
        public int Index { get; init; }
    }

    private readonly AppLauncherService _launcher;
    private readonly DispatcherTimer _animTimer;
    private readonly DateTime _epoch = DateTime.UtcNow;

    private readonly List<RainDrop> _rainDrops = new();
    private readonly List<FloatCard> _floatCards = new();
    private List<InstalledApp> _matches = new();

    private int _selectedIndex;
    private bool _isClosingAnimated;
    private bool _isSearching;

    public AppLauncherWindow(AppLauncherService launcher)
    {
        InitializeComponent();
        _launcher = launcher;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            NativeMethods.SetExStyleBit(hwnd, NativeMethods.WS_EX_TOOLWINDOW, true);
            NativeMethods.ApplyDarkGlassFrame(hwnd);
        };

        _launcher.AppsUpdated += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                UpdateCountLabel();
                if (!_isSearching) RebuildRainDrops();
            });
        };

        _animTimer = new DispatcherTimer(DispatcherPriority.Render, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(22)
        };
        _animTimer.Tick += OnAnimationTick;

        RefreshHotKeyBadge();
    }

    public void RefreshHotKeyBadge()
    {
        HotKeyBadge.Text = AppSettings.Shared.LauncherHotKeyDisplay;
    }

    public void ShowAtScreen(Screen screen)
    {
        _isClosingAnimated = false;
        _launcher.RefreshApps(force: false);

        var dpi = GetDpiScale();
        var work = screen.WorkingArea;
        double areaLeft = work.Left / dpi;
        double areaTop = work.Top / dpi;
        double areaWidth = work.Width / dpi;
        double areaHeight = work.Height / dpi;

        Width = Math.Clamp(Math.Round(areaWidth * 0.48), 580, 760);
        Height = Math.Round(areaHeight / 3.0);
        Left = Math.Round(areaLeft + (areaWidth - Width) / 2.0);

        double startTop = Math.Round(areaTop - Height - 8);
        double finalTop = Math.Round(areaTop);

        // Mevcut animasyonu temizle
        BeginAnimation(TopProperty, null);
        BeginAnimation(OpacityProperty, null);

        Top = startTop;
        Opacity = 0.0;
        _selectedIndex = 0;
        _isSearching = false;
        SearchBox.Text = string.Empty;
        RainStage.Visibility = Visibility.Visible;
        MatchesStage.Visibility = Visibility.Collapsed;
        RefreshHotKeyBadge();
        UpdateCountLabel();

        Show();
        Activate();
        RebuildRainDrops();
        _animTimer.Start();
        SearchBox.Focus();

        // Yukarıdan yumuşak aşağı kayma
        var slide = new DoubleAnimation(startTop, finalTop, TimeSpan.FromMilliseconds(280))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(210));

        BeginAnimation(TopProperty, slide);
        BeginAnimation(OpacityProperty, fade);
    }

    public void HideAnimated()
    {
        if (!IsVisible || _isClosingAnimated) return;
        _isClosingAnimated = true;
        _animTimer.Stop();

        double endTop = Math.Round(Top - Height - 12);
        var slide = new DoubleAnimation(Top, endTop, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        var fade = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(160));
        slide.Completed += (_, _) =>
        {
            if (_isClosingAnimated)
            {
                BeginAnimation(TopProperty, null);
                BeginAnimation(OpacityProperty, null);
                Hide();
                Opacity = 1.0;
                _isClosingAnimated = false;
            }
        };

        BeginAnimation(TopProperty, slide);
        BeginAnimation(OpacityProperty, fade);
    }

    public void HideImmediate()
    {
        _isClosingAnimated = false;
        _animTimer.Stop();
        BeginAnimation(TopProperty, null);
        BeginAnimation(OpacityProperty, null);
        if (IsVisible) Hide();
        Opacity = 1.0;
    }

    private void UpdateCountLabel()
    {
        if (_isSearching)
        {
            CountText.Text = _matches.Count.ToString();
            CountText.Foreground = (Brush)FindResource("AccentBlueBrush");
            CountPill.Background = (Brush)FindResource("AccentBlueSoftBrush");
        }
        else
        {
            CountText.Text = $"{_launcher.AllApps.Count} uygulama";
            CountText.Foreground = (Brush)FindResource("TextMutedBrush");
            CountPill.Background = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255));
        }
    }

    private void RainCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (IsVisible && !_isSearching)
        {
            RebuildRainDrops();
        }
    }

    private void RebuildRainDrops()
    {
        RainCanvas.Children.Clear();
        _rainDrops.Clear();

        var apps = _launcher.AllApps.Take(24).ToList();
        if (apps.Count == 0) return;

        double width = RainCanvas.ActualWidth > 100 ? RainCanvas.ActualWidth : (Width - 20);
        double height = RainCanvas.ActualHeight > 80 ? RainCanvas.ActualHeight : (Height - 60);
        int laneCount = Math.Clamp((int)(width / 72), 7, 10);
        double spacing = (width - 76) / Math.Max(laneCount - 1, 1);
        double travel = height + 110;
        int rowsPerLane = Math.Max(1, (apps.Count + laneCount - 1) / laneCount);

        for (int i = 0; i < apps.Count; i++)
        {
            var app = apps[i];
            int lane = i % laneCount;
            int row = i / laneCount;
            double baseX = 38 + lane * spacing;
            double speed = 22.0 + ((i * 7 + lane * 5) % 19);
            double phase = row * (travel / rowsPerLane) + ((lane * 53 + i * 17) % 140);
            double iconSize = 36 + (i % 3) * 4;

            var container = new StackPanel
            {
                Width = 86,
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = Cursors.Hand,
                Background = System.Windows.Media.Brushes.Transparent
            };

            var iconHost = BuildAppIconElement(app, iconSize);
            iconHost.HorizontalAlignment = HorizontalAlignment.Center;
            container.Children.Add(iconHost);

            var labelPill = new Border
            {
                Margin = new Thickness(0, 3, 0, 0),
                Padding = new Thickness(6, 2, 6, 2),
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromArgb(235, 13, 25, 48)),
                BorderBrush = (Brush)FindResource("AccentBlueBorderBrush"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = new TextBlock
                {
                    Text = app.Name,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextPrimaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 76
                }
            };
            container.Children.Add(labelPill);

            var drop = new RainDrop
            {
                App = app,
                Element = container,
                LabelPill = labelPill,
                BaseX = baseX,
                Speed = speed,
                Phase = phase,
                Lane = lane,
                Index = i
            };

            container.MouseEnter += (_, _) =>
            {
                drop.IsHovered = true;
                labelPill.Visibility = Visibility.Visible;
                Panel.SetZIndex(container, 100);
                container.Opacity = 1.0;
                container.RenderTransform = new ScaleTransform(1.18, 1.18, 43, 22);
            };
            container.MouseLeave += (_, _) =>
            {
                drop.IsHovered = false;
                labelPill.Visibility = Visibility.Collapsed;
                Panel.SetZIndex(container, i % 3);
                container.RenderTransform = Transform.Identity;
            };
            container.MouseLeftButtonUp += (_, e) =>
            {
                LaunchApp(app);
                e.Handled = true;
            };

            Canvas.SetLeft(container, baseX - 43);
            Canvas.SetTop(container, -60);
            Panel.SetZIndex(container, i % 3);
            RainCanvas.Children.Add(container);
            _rainDrops.Add(drop);
        }

        UpdateRainPositions((DateTime.UtcNow - _epoch).TotalSeconds);
    }

    private void RebuildMatchCards()
    {
        MatchesGrid.Children.Clear();
        _floatCards.Clear();

        if (_matches.Count == 0)
        {
            NoMatchesText.Text = $"\"{SearchBox.Text.Trim()}\" ile eşleşen uygulama yok";
            NoMatchesText.Visibility = Visibility.Visible;
            MatchesContent.Visibility = Visibility.Collapsed;
            return;
        }

        NoMatchesText.Visibility = Visibility.Collapsed;
        MatchesContent.Visibility = Visibility.Visible;
        MatchesGrid.Columns = Math.Min(5, Math.Max(1, _matches.Count));

        for (int i = 0; i < _matches.Count; i++)
        {
            var app = _matches[i];
            int idx = i;
            bool selected = (i == _selectedIndex);

            var transform = new TranslateTransform(0, 0);
            var card = new Border
            {
                Width = 114,
                Margin = new Thickness(6),
                Padding = new Thickness(8, 10, 8, 9),
                CornerRadius = new CornerRadius(14),
                Background = selected
                    ? (Brush)FindResource("AccentBlueSoftBrush")
                    : (Brush)FindResource("CardFillBrush"),
                BorderBrush = selected
                    ? (Brush)FindResource("AccentBlueBrush")
                    : (Brush)FindResource("HairlineBrush"),
                BorderThickness = new Thickness(selected ? 1.5 : 1),
                Cursor = Cursors.Hand,
                RenderTransform = transform
            };

            var root = new Grid();

            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var icon = BuildAppIconElement(app, selected ? 46 : 42);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.Margin = new Thickness(0, 0, 0, 6);
            stack.Children.Add(icon);

            stack.Children.Add(new TextBlock
            {
                Text = app.Name,
                FontSize = 11.2,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = TextAlignment.Center,
                MaxWidth = 96
            });
            root.Children.Add(stack);

            if (selected)
            {
                var enterBadge = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -4, -2, 0),
                    Padding = new Thickness(4.5, 1, 4.5, 1),
                    CornerRadius = new CornerRadius(5),
                    Background = (Brush)FindResource("AccentBlueBrush"),
                    Child = new TextBlock
                    {
                        Text = "↵",
                        FontSize = 9.5,
                        FontWeight = FontWeights.Bold,
                        FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                        Foreground = System.Windows.Media.Brushes.White
                    }
                };
                root.Children.Add(enterBadge);
            }

            card.Child = root;

            card.MouseEnter += (_, _) =>
            {
                if (_selectedIndex != idx)
                {
                    _selectedIndex = idx;
                    RebuildMatchCards();
                }
            };
            card.MouseLeftButtonUp += (_, e) =>
            {
                LaunchApp(app);
                e.Handled = true;
            };

            MatchesGrid.Children.Add(card);
            _floatCards.Add(new FloatCard { Card = card, Transform = transform, Index = idx });
        }
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (!IsVisible) return;
        double t = (DateTime.UtcNow - _epoch).TotalSeconds;
        if (_isSearching)
        {
            foreach (var fc in _floatCards)
            {
                fc.Transform.Y = Math.Sin(t * 2.1 + fc.Index * 0.85) * 3.5;
            }
        }
        else
        {
            UpdateRainPositions(t);
        }
    }

    private void UpdateRainPositions(double t)
    {
        if (_rainDrops.Count == 0) return;
        double height = RainCanvas.ActualHeight > 80 ? RainCanvas.ActualHeight : (Height - 60);
        double travel = height + 110;

        foreach (var drop in _rainDrops)
        {
            double y = ((t * drop.Speed + drop.Phase) % travel) - 52;
            double sway = Math.Sin(t * 1.15 + drop.Index * 0.9) * 4.5;
            Canvas.SetLeft(drop.Element, drop.BaseX - 43 + sway);
            Canvas.SetTop(drop.Element, y);

            if (!drop.IsHovered)
            {
                double topFade = Math.Clamp((y + 28) / 48.0, 0.0, 1.0);
                double bottomFade = Math.Clamp((height - y + 16) / 56.0, 0.0, 1.0);
                double depth = 0.68 + (drop.Index % 3) * 0.12;
                drop.Element.Opacity = topFade * bottomFade * depth;
            }
        }
    }

    private FrameworkElement BuildAppIconElement(InstalledApp app, double size)
    {
        if (app.Icon != null)
        {
            return new Image
            {
                Source = app.Icon,
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform
            };
        }

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size * 0.25),
            Background = (Brush)FindResource("AccentBlueSoftBrush"),
            BorderBrush = (Brush)FindResource("AccentBlueBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = app.Name.Length > 0 ? app.Name[..1].ToUpperInvariant() : "A",
                FontSize = size * 0.42,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    private void LaunchApp(InstalledApp app)
    {
        HideAnimated();
        _launcher.Launch(app);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var query = SearchBox.Text ?? string.Empty;
        bool empty = string.IsNullOrWhiteSpace(query);
        SearchPlaceholder.Visibility = string.IsNullOrEmpty(query) ? Visibility.Visible : Visibility.Collapsed;
        ClearBtn.Visibility = string.IsNullOrEmpty(query) ? Visibility.Collapsed : Visibility.Visible;

        _isSearching = !empty;
        _selectedIndex = 0;

        if (_isSearching)
        {
            SearchIconText.Text = "✦";
            _matches = _launcher.Search(query).ToList();
            RainStage.Visibility = Visibility.Collapsed;
            MatchesStage.Visibility = Visibility.Visible;
            RebuildMatchCards();
        }
        else
        {
            SearchIconText.Text = "🔍";
            _matches.Clear();
            MatchesStage.Visibility = Visibility.Collapsed;
            RainStage.Visibility = Visibility.Visible;
            if (_rainDrops.Count == 0) RebuildRainDrops();
        }

        UpdateCountLabel();
    }

    private void ClearBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = string.Empty;
        SearchBox.Focus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            HideAnimated();
            e.Handled = true;
            return;
        }

        if (!_isSearching || _matches.Count == 0) return;

        if (key == Key.Right || key == Key.Down || key == Key.Tab)
        {
            _selectedIndex = (_selectedIndex + 1) % _matches.Count;
            RebuildMatchCards();
            e.Handled = true;
            return;
        }

        if (key == Key.Left || key == Key.Up)
        {
            _selectedIndex = (_selectedIndex - 1 + _matches.Count) % _matches.Count;
            RebuildMatchCards();
            e.Handled = true;
            return;
        }

        if (key == Key.Enter)
        {
            var app = _matches[Math.Clamp(_selectedIndex, 0, _matches.Count - 1)];
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                HideImmediate();
                AppLauncherService.RevealInExplorer(app);
            }
            else
            {
                LaunchApp(app);
            }
            e.Handled = true;
        }
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (IsVisible && !_isClosingAnimated)
        {
            HideAnimated();
        }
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
}
