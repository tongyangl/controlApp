using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PulseDeck.Models;
using MediaColor = System.Windows.Media.Color;
using MediaBrushes = System.Windows.Media.Brushes;

namespace PulseDeck.UI;

public partial class DesktopWidgetWindow : Window
{
    private readonly App _app;
    private bool _locked;
    private bool _compactHorizontal;
    private List<PeripheralInfo> _latestDevices = new();

    public DesktopWidgetWindow(App app)
    {
        _app = app;
        InitializeComponent();
        SourceInitialized += (_, _) => Win32OverlayHelper.MakeDesktopWidgetStyle(this);
        SizeChanged += (_, _) => EnsureWithinScreenBounds();
    }

    public void ApplySettings(AppSettings settings)
    {
        _locked = settings.WidgetLocked;
        _compactHorizontal = settings.WidgetCompactHorizontal;

        Topmost = settings.WidgetTopmost;
        Opacity = Math.Clamp(settings.WidgetOpacity, 0.35, 1.0);

        MenuTopmostToggle.IsChecked = settings.WidgetTopmost;
        MenuLockToggle.IsChecked = settings.WidgetLocked;

        BtnLock.Content = _locked ? "🔒" : "🔓";
        BtnLock.Foreground = _locked ? BrushFromHex("#F59E0B") : BrushFromHex("#8E9BAE");
        BtnPin.Foreground = settings.WidgetTopmost ? BrushFromHex("#38BDF8") : BrushFromHex("#8E9BAE");

        VerticalView.Visibility = _compactHorizontal ? Visibility.Collapsed : Visibility.Visible;
        HorizontalView.Visibility = _compactHorizontal ? Visibility.Visible : Visibility.Collapsed;

        if (settings.WidgetLeft.HasValue && settings.WidgetTop.HasValue)
        {
            Left = settings.WidgetLeft.Value;
            Top = settings.WidgetTop.Value;
        }
        else
        {
            PositionDefaultTopRight();
        }

        RenderDevices(_latestDevices);
    }

    public void UpdateDevices(List<PeripheralInfo> devices)
    {
        _latestDevices = devices ?? new List<PeripheralInfo>();
        RenderDevices(_latestDevices);
    }

    public void PositionDefaultTopRight()
    {
        var workArea = SystemParameters.WorkArea;
        double estWidth = ActualWidth > 0 ? ActualWidth : 280;
        Left = Math.Max(workArea.Left + 16, workArea.Right - estWidth - 24);
        Top = workArea.Top + 24;
    }

    private void EnsureWithinScreenBounds()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var workArea = SystemParameters.WorkArea;
        if (Left + ActualWidth > workArea.Right)
            Left = Math.Max(workArea.Left, workArea.Right - ActualWidth - 12);
        if (Top + ActualHeight > workArea.Bottom)
            Top = Math.Max(workArea.Top, workArea.Bottom - ActualHeight - 12);
        if (Left < workArea.Left) Left = workArea.Left + 8;
        if (Top < workArea.Top) Top = workArea.Top + 8;
    }

    private void RenderDevices(List<PeripheralInfo> devices)
    {
        VerticalDeviceList.Children.Clear();
        HorizontalDeviceList.Children.Clear();

        // Prioritize devices that report battery, then other connected devices (up to 6 items)
        var ordered = devices
            .Where(d => d.PowerState != DevicePowerState.Offline)
            .OrderByDescending(d => d.BatteryPercent.HasValue)
            .ThenBy(d => d.PowerState)
            .ThenBy(d => d.Category)
            .Take(6)
            .ToList();

        HeaderCountText.Text = ordered.Count > 0 ? $"({ordered.Count})" : string.Empty;

        if (ordered.Count == 0)
        {
            EmptyStateText.Visibility = Visibility.Visible;
            HorizontalEmptyText.Visibility = Visibility.Visible;
            return;
        }

        EmptyStateText.Visibility = Visibility.Collapsed;
        HorizontalEmptyText.Visibility = Visibility.Collapsed;

        int lowThreshold = _app.Settings.Current.LowBatteryThreshold;

        foreach (var dev in ordered)
        {
            VerticalDeviceList.Children.Add(BuildVerticalRow(dev, lowThreshold));
            HorizontalDeviceList.Children.Add(BuildHorizontalChip(dev, lowThreshold));
        }
    }

    private UIElement BuildVerticalRow(PeripheralInfo dev, int lowThreshold)
    {
        bool hasBat = dev.BatteryPercent.HasValue;
        int pct = dev.BatteryPercent ?? 0;
        bool charging = dev.ChargeState == BatteryChargeState.Charging;
        bool sleeping = dev.PowerState == DevicePowerState.Sleeping;
        var accent = GetBatteryBrush(dev.BatteryPercent, dev.ChargeState, lowThreshold);

        var container = new Border
        {
            Background = BrushFromHex("#18FFFFFF"),
            BorderBrush = BrushFromHex("#1AFFFFFF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 6),
            Opacity = sleeping ? 0.68 : 1.0
        };

        var outer = new StackPanel();

        // Top row: Icon + Name + Status + Percent
        var rowGrid = new Grid();
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = CreateCategoryIcon(dev.Category, BrushFromHex("#CBD5E1"), 15);
        icon.HorizontalAlignment = HorizontalAlignment.Left;
        icon.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(icon, 0);
        rowGrid.Children.Add(icon);

        var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) };
        var shortName = ShortenName(dev.Name, 20);
        nameStack.Children.Add(new TextBlock
        {
            Text = shortName,
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = BrushFromHex("#F1F5F9"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        string subText = charging ? "⚡ 充电中" : (sleeping ? "休眠中" : FormatConnShort(dev.Connection));
        nameStack.Children.Add(new TextBlock
        {
            Text = subText,
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 10.5,
            Foreground = charging ? BrushFromHex("#FCD34D") : BrushFromHex("#94A3B8")
        });
        Grid.SetColumn(nameStack, 1);
        rowGrid.Children.Add(nameStack);

        var pctText = new TextBlock
        {
            Text = hasBat ? $"{pct}%" : "在线",
            FontFamily = new FontFamily("Consolas"),
            FontSize = hasBat ? 16 : 11.5,
            FontWeight = FontWeights.Bold,
            Foreground = accent,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(pctText, 2);
        rowGrid.Children.Add(pctText);

        outer.Children.Add(rowGrid);

        // Sleek battery bar
        if (hasBat)
        {
            var barTrack = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = BrushFromHex("#24FFFFFF"),
                Margin = new Thickness(0, 6, 0, 0)
            };

            var barFill = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = accent,
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = Math.Clamp(pct / 100.0, 0.03, 1.0) * 224.0
            };

            barTrack.Child = barFill;
            outer.Children.Add(barTrack);
        }

        container.Child = outer;
        return container;
    }

    private UIElement BuildHorizontalChip(PeripheralInfo dev, int lowThreshold)
    {
        bool hasBat = dev.BatteryPercent.HasValue;
        bool charging = dev.ChargeState == BatteryChargeState.Charging;
        var accent = GetBatteryBrush(dev.BatteryPercent, dev.ChargeState, lowThreshold);

        var chip = new Border
        {
            Background = BrushFromHex("#1AFFFFFF"),
            BorderBrush = BrushFromHex("#1EFFFFFF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(0, 0, 7, 0),
            ToolTip = $"{dev.Name} ({(hasBat ? $"{dev.BatteryPercent}%" : "已连接")})"
        };

        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var icon = CreateCategoryIcon(dev.Category, BrushFromHex("#CBD5E1"), 13);
        icon.Margin = new Thickness(0, 0, 5, 0);
        sp.Children.Add(icon);

        sp.Children.Add(new TextBlock
        {
            Text = ShortenName(dev.Name, 11),
            FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"),
            FontSize = 11.5,
            Foreground = BrushFromHex("#E2E8F0"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        });

        sp.Children.Add(new TextBlock
        {
            Text = hasBat ? $"{(charging ? "⚡" : "")}{dev.BatteryPercent}%" : "在线",
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12.5,
            FontWeight = FontWeights.Bold,
            Foreground = accent,
            VerticalAlignment = VerticalAlignment.Center
        });

        chip.Child = sp;
        return chip;
    }

    private static FrameworkElement CreateCategoryIcon(PeripheralCategory category, SolidColorBrush stroke, double size)
    {
        string pathData = category switch
        {
            PeripheralCategory.Mouse => "M7,2 C4.2,2 2,4.2 2,7 L2,17 C2,19.8 4.2,22 7,22 L17,22 C19.8,22 22,19.8 22,17 L22,7 C22,4.2 19.8,2 17,2 Z M12,5 L12,10",
            PeripheralCategory.Keyboard => "M2,6 L22,6 L22,18 L2,18 Z M5,10 L7,10 M10,10 L12,10 M15,10 L17,10 M6,14 L18,14",
            PeripheralCategory.Headset => "M4,14 L4,12 A8,8 0 0 1 20,12 L20,14 M3,13 L7,13 L7,20 L3,20 Z M17,13 L21,13 L21,20 L17,20 Z",
            PeripheralCategory.Gamepad => "M5,9 L19,9 L21,16 C21,18 19,19 17,18 L15,16 L9,16 L7,18 C5,19 3,18 3,16 Z M7,11 L7,14 M5.5,12.5 L8.5,12.5",
            _ => "M4,4 L20,4 L20,20 L4,20 Z M10,10 L14,10 L14,14 L10,14 Z"
        };

        return new Viewbox
        {
            Width = size,
            Height = size,
            Child = new Path
            {
                Data = Geometry.Parse(pathData),
                Stroke = stroke,
                StrokeThickness = 1.7,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = MediaBrushes.Transparent,
                Width = 24,
                Height = 24
            }
        };
    }

    private static SolidColorBrush GetBatteryBrush(int? pct, BatteryChargeState state, int lowThreshold)
    {
        if (!pct.HasValue) return BrushFromHex("#94A3B8");
        if (state == BatteryChargeState.Charging) return BrushFromHex("#F59E0B");
        if (pct.Value <= lowThreshold) return BrushFromHex("#EF4444");
        if (pct.Value <= 45) return BrushFromHex("#38BDF8");
        return BrushFromHex("#22C55E");
    }

    private static string FormatConnShort(ConnectionType conn) => conn switch
    {
        ConnectionType.Wireless24G => "2.4GHz",
        ConnectionType.Bluetooth => "蓝牙",
        ConnectionType.UsbDongle => "2.4G 接收器",
        ConnectionType.UsbWired => "USB 有线",
        _ => "已连接"
    };

    private static string ShortenName(string name, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(name)) return "未知外设";
        var cleaned = name
            .Replace("PlayStation 5 ", "PS5 ", StringComparison.OrdinalIgnoreCase)
            .Replace("Wireless Controller", "手柄", StringComparison.OrdinalIgnoreCase)
            .Replace("Sony ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("ASUS ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("Logitech ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();
        return cleaned.Length > maxLen ? cleaned[..maxLen] + "…" : cleaned;
    }

    private static SolidColorBrush BrushFromHex(string hex)
        => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private void OnWidgetMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_locked) return;
        if (e.OriginalSource is DependencyObject dep && FindParentButton(dep) is not null)
            return;

        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
                _app.Settings.Update(cfg =>
                {
                    cfg.WidgetLeft = Math.Round(Left);
                    cfg.WidgetTop = Math.Round(Top);
                });
            }
            catch
            {
                // Ignore if mouse released before DragMove
            }
        }
    }

    private void OnWidgetDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindParentButton(dep) is not null)
            return;
        _app.ShowMainWindow();
    }

    private static Button? FindParentButton(DependencyObject? current)
    {
        while (current is not null)
        {
            if (current is Button b) return b;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void MenuOpenMain_Click(object sender, RoutedEventArgs e) => _app.ShowMainWindow();
    private async void MenuRefresh_Click(object sender, RoutedEventArgs e) => await _app.Peripherals.RefreshNowAsync();

    private void MenuToggleLayout_Click(object sender, RoutedEventArgs e)
        => _app.Settings.Update(cfg => cfg.WidgetCompactHorizontal = !cfg.WidgetCompactHorizontal);

    private void MenuToggleTopmost_Click(object sender, RoutedEventArgs e)
        => _app.Settings.Update(cfg => cfg.WidgetTopmost = !cfg.WidgetTopmost);

    private void MenuToggleLock_Click(object sender, RoutedEventArgs e)
        => _app.Settings.Update(cfg => cfg.WidgetLocked = !cfg.WidgetLocked);

    private void MenuResetPos_Click(object sender, RoutedEventArgs e)
    {
        PositionDefaultTopRight();
        _app.Settings.Update(cfg =>
        {
            cfg.WidgetLeft = Math.Round(Left);
            cfg.WidgetTop = Math.Round(Top);
        });
    }

    private void MenuHideWidget_Click(object sender, RoutedEventArgs e)
        => _app.Settings.Update(cfg => cfg.ShowDesktopWidget = false);
}
