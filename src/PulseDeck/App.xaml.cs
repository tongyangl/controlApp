using System.Diagnostics;
using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using PulseDeck.Models;
using PulseDeck.Services;
using PulseDeck.Services.Peripherals;
using PulseDeck.Services.Telemetry;
using PulseDeck.UI;
using Forms = System.Windows.Forms;

namespace PulseDeck;

public partial class App : Application
{
    private const int HotkeyToggleOverlayId = 9001;
    private const int HotkeyCycleCornerId = 9002;

    private Mutex? _singleInstanceMutex;
    private Forms.NotifyIcon? _trayIcon;
    private HwndSource? _hotkeyHost;

    private MainWindow? _mainWindow;
    private OverlayWindow? _overlayWindow;
    private LowBatteryToastWindow? _toastWindow;
    private DesktopWidgetWindow? _desktopWidget;

    private bool _manualOverlayOverride;
    private bool _manualOverlayHiddenInGame;

    public SettingsService Settings { get; private set; } = null!;
    public PeripheralManager Peripherals { get; private set; } = null!;
    public TelemetryCoordinator Telemetry { get; private set; } = null!;

    public bool IsOverlayPreviewActive => _manualOverlayOverride;
    public bool IsOverlayCurrentlyVisible => _overlayWindow?.IsVisible == true;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "Global\\PulseDeck_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("PulseDeck 已在后台运行（请查看右下角系统托盘）。", "PulseDeck", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        Settings = new SettingsService();
        Peripherals = new PeripheralManager(Settings);
        Telemetry = new TelemetryCoordinator(Settings);

        _overlayWindow = new OverlayWindow();
        _overlayWindow.ApplySettings(Settings.Current);
        _toastWindow = new LowBatteryToastWindow();
        _desktopWidget = new DesktopWidgetWindow(this);
        _desktopWidget.ApplySettings(Settings.Current);
        SyncDesktopWidgetVisibility();

        InitSystemTray();
        InitGlobalHotkeys();

        Settings.SettingsChanged += OnSettingsChanged;
        Peripherals.PeripheralsUpdated += OnPeripheralsUpdated;
        Peripherals.LowBatteryTriggered += OnLowBatteryTriggered;
        Telemetry.TelemetryUpdated += OnTelemetryUpdated;
        Telemetry.GameStateChanged += OnGameStateChanged;

        Peripherals.Start();
        Telemetry.Start();

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
        {
            ShowMainWindow();
        }
    }

    public void ShowMainWindow()
    {
        Dispatcher.Invoke(() =>
        {
            if (_mainWindow is null)
            {
                _mainWindow = new MainWindow(this);
                _mainWindow.Closed += (_, _) => _mainWindow = null;
                _mainWindow.Show();
            }
            else
            {
                if (_mainWindow.WindowState == WindowState.Minimized)
                    _mainWindow.WindowState = WindowState.Normal;
                _mainWindow.Show();
                _mainWindow.Activate();
            }
        });
    }

    /// <summary>
    /// Disposes the WebView2 main window when minimizing to tray so background RAM stays minimal.
    /// </summary>
    public void HideMainWindowToTray()
    {
        Dispatcher.Invoke(() =>
        {
            if (_mainWindow is not null)
            {
                var win = _mainWindow;
                _mainWindow = null;
                win.ForceCloseWindow();
            }
        });
    }

    public void ToggleOverlayPreview()
    {
        Dispatcher.Invoke(() =>
        {
            _manualOverlayOverride = !_manualOverlayOverride;
            _manualOverlayHiddenInGame = false;
            SyncOverlayVisibility();
        });
    }

    public void CycleOverlayCorner()
    {
        Settings.Update(cfg =>
        {
            cfg.OverlayPosition = cfg.OverlayPosition switch
            {
                OverlayAnchor.TopLeft => OverlayAnchor.TopRight,
                OverlayAnchor.TopRight => OverlayAnchor.TopLeft,
                OverlayAnchor.BottomLeft => OverlayAnchor.BottomRight,
                _ => OverlayAnchor.TopLeft
            };
        });
    }

    public void ToggleDesktopWidget()
    {
        Settings.Update(cfg => cfg.ShowDesktopWidget = !cfg.ShowDesktopWidget);
    }

    public void ResetDesktopWidgetPosition()
    {
        Dispatcher.Invoke(() =>
        {
            if (_desktopWidget is null) return;
            _desktopWidget.PositionDefaultTopRight();
            Settings.Update(cfg =>
            {
                cfg.ShowDesktopWidget = true;
                cfg.WidgetLeft = Math.Round(_desktopWidget.Left);
                cfg.WidgetTop = Math.Round(_desktopWidget.Top);
            });
        });
    }

    public void ShowTestLowBatteryToast()
    {
        Dispatcher.Invoke(() =>
        {
            var sample = Peripherals.GetSnapshot().FirstOrDefault();
            var name = sample?.Name ?? "Logitech G Pro Mouse";
            var pct = sample?.BatteryPercent ?? 15;
            _toastWindow?.ShowAlert(name, Math.Min(pct, 18), Settings.Current.OverlayPosition);
        });
    }

    public void RestartAsAdministrator()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = true,
                Verb = "runas"
            };

            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;

            Process.Start(psi);
            ShutdownApplication();
        }
        catch
        {
            // User canceled UAC prompt
        }
    }

    private void OnSettingsChanged(AppSettings cfg)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _overlayWindow?.ApplySettings(cfg);
            _desktopWidget?.ApplySettings(cfg);
            SyncOverlayVisibility();
            SyncDesktopWidgetVisibility();
            _mainWindow?.PushFullState();
        });
    }

    private void OnPeripheralsUpdated(List<PeripheralInfo> list)
    {
        Dispatcher.BeginInvoke(() =>
        {
            UpdateTrayTooltip(list);
            _desktopWidget?.UpdateDevices(list);
            _mainWindow?.PushPeripherals(list);
        });
    }

    private void OnLowBatteryTriggered(PeripheralInfo device)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!Settings.Current.LowBatteryAlertEnabled) return;
            if (!device.BatteryPercent.HasValue) return;

            _toastWindow?.ShowAlert(device.Name, device.BatteryPercent.Value, Settings.Current.OverlayPosition);
        });
    }

    private void OnTelemetryUpdated(SystemTelemetry data)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _overlayWindow?.UpdateTelemetry(data);
            _mainWindow?.PushTelemetry(data);
        });
    }

    private void OnGameStateChanged(GameDetectionResult state)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!state.IsInGame)
                _manualOverlayHiddenInGame = false;

            SyncOverlayVisibility();
            SyncDesktopWidgetVisibility();
            _mainWindow?.PushFullState();
        });
    }

    private void SyncDesktopWidgetVisibility()
    {
        if (_desktopWidget is null) return;
        var cfg = Settings.Current;
        bool inGame = Telemetry.GetSnapshot().IsInGame;
        bool shouldShow = cfg.ShowDesktopWidget && !(cfg.WidgetHideInGame && inGame);

        if (shouldShow)
        {
            if (!_desktopWidget.IsVisible)
            {
                _desktopWidget.ApplySettings(cfg);
                _desktopWidget.UpdateDevices(Peripherals.GetSnapshot());
                _desktopWidget.Show();
            }
        }
        else
        {
            if (_desktopWidget.IsVisible)
                _desktopWidget.Hide();
        }
    }

    private void SyncOverlayVisibility()
    {
        if (_overlayWindow is null) return;

        var cfg = Settings.Current;
        bool inGame = Telemetry.GetSnapshot().IsInGame;
        bool shouldShow = _manualOverlayOverride || (cfg.AutoShowOverlayInGame && inGame && !_manualOverlayHiddenInGame);

        if (shouldShow)
        {
            if (!_overlayWindow.IsVisible)
            {
                _overlayWindow.ApplySettings(cfg);
                _overlayWindow.Show();
                _overlayWindow.Reposition();
            }
        }
        else
        {
            if (_overlayWindow.IsVisible)
                _overlayWindow.Hide();
        }
    }

    private void InitSystemTray()
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Text = "PulseDeck — 外设与游戏性能监控",
            Icon = CreatePulseTrayIcon(),
            Visible = true
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开 PulseDeck 主界面", null, (_, _) => ShowMainWindow());
        menu.Items.Add("显示 / 隐藏桌面电量小组件", null, (_, _) => ToggleDesktopWidget());
        menu.Items.Add("显示 / 隐藏游戏浮层 (Alt+Z)", null, (_, _) => HandleToggleHotkey());
        menu.Items.Add("切换浮层位置 左上 ↔ 右上 (Alt+Shift+O)", null, (_, _) => CycleOverlayCorner());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("立即刷新外设电量", null, async (_, _) => await Peripherals.RefreshNowAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出 PulseDeck", null, (_, _) => ShutdownApplication());

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => ShowMainWindow();
    }

    private void UpdateTrayTooltip(List<PeripheralInfo> devices)
    {
        if (_trayIcon is null) return;

        var withBat = devices.Where(d => d.BatteryPercent.HasValue).Take(3).ToList();
        if (withBat.Count == 0)
        {
            _trayIcon.Text = "PulseDeck — 正在监控外设与性能";
            return;
        }

        var summary = string.Join("\n", withBat.Select(d =>
        {
            var shortName = d.Name.Length > 14 ? d.Name[..14] : d.Name;
            return $"{shortName}: {d.BatteryPercent}%";
        }));

        // Windows NotifyIcon Text max length is 63 chars
        if (summary.Length > 63) summary = summary[..63];
        _trayIcon.Text = summary;
    }

    private static Icon CreatePulseTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var bgBrush = new SolidBrush(Color.FromArgb(255, 16, 22, 32));
        using var borderPen = new Pen(Color.FromArgb(255, 56, 189, 248), 2f);
        g.FillEllipse(bgBrush, 2, 2, 28, 28);
        g.DrawEllipse(borderPen, 2, 2, 28, 28);

        using var pulsePen = new Pen(Color.FromArgb(255, 52, 232, 184), 2.4f);
        g.DrawLines(pulsePen, new[]
        {
            new PointF(6, 17),
            new PointF(11, 17),
            new PointF(14, 9),
            new PointF(18, 23),
            new PointF(21, 15),
            new PointF(26, 15)
        });

        var hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    private void InitGlobalHotkeys()
    {
        var parameters = new HwndSourceParameters("PulseDeckHotkeyHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hotkeyHost = new HwndSource(parameters);
        _hotkeyHost.AddHook(HotkeyWndProc);

        // Alt + Z (0x5A) -> Toggle HUD
        Win32OverlayHelper.RegisterGlobalHotKey(_hotkeyHost.Handle, HotkeyToggleOverlayId, Win32OverlayHelper.MOD_ALT, 0x5A);
        // Alt + Shift + O (0x4F) -> Cycle TopLeft / TopRight
        Win32OverlayHelper.RegisterGlobalHotKey(
            _hotkeyHost.Handle,
            HotkeyCycleCornerId,
            Win32OverlayHelper.MOD_ALT | Win32OverlayHelper.MOD_SHIFT,
            0x4F);
    }

    private IntPtr HotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32OverlayHelper.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyToggleOverlayId)
            {
                HandleToggleHotkey();
                handled = true;
            }
            else if (id == HotkeyCycleCornerId)
            {
                CycleOverlayCorner();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void HandleToggleHotkey()
    {
        bool inGame = Telemetry.GetSnapshot().IsInGame;
        if (inGame && Settings.Current.AutoShowOverlayInGame && !_manualOverlayOverride)
        {
            _manualOverlayHiddenInGame = !_manualOverlayHiddenInGame;
        }
        else
        {
            _manualOverlayOverride = !_manualOverlayOverride;
        }
        SyncOverlayVisibility();
        _mainWindow?.PushFullState();
    }

    public void ShutdownApplication()
    {
        Dispatcher.Invoke(() =>
        {
            if (_hotkeyHost is not null)
            {
                Win32OverlayHelper.UnregisterGlobalHotKey(_hotkeyHost.Handle, HotkeyToggleOverlayId);
                Win32OverlayHelper.UnregisterGlobalHotKey(_hotkeyHost.Handle, HotkeyCycleCornerId);
                _hotkeyHost.Dispose();
                _hotkeyHost = null;
            }

            if (_trayIcon is not null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }

            _mainWindow?.ForceCloseWindow();
            _overlayWindow?.Close();
            _toastWindow?.Close();
            _desktopWidget?.Close();

            Peripherals.Dispose();
            Telemetry.Dispose();

            _singleInstanceMutex?.Dispose();
            Shutdown();
        });
    }
}
