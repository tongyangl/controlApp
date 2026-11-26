using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using PulseDeck.Models;
using PulseDeck.Services;

namespace PulseDeck.UI;

public partial class MainWindow : Window
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly App _app;
    private bool _webReady;
    private bool _forceClose;

    public MainWindow(App app)
    {
        _app = app;
        InitializeComponent();

        SourceInitialized += (_, _) => Win32OverlayHelper.ApplyWindows11RoundedCorners(this);
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    public void ForceCloseWindow()
    {
        _forceClose = true;
        Close();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PulseDeck",
                "WebView2");
            Directory.CreateDirectory(userDataFolder);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await WebView.EnsureCoreWebView2Async(env);

            var settings = WebView.CoreWebView2.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;

            var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "app.pulsedeck.local",
                wwwroot,
                CoreWebView2HostResourceAccessKind.Allow);

            WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            WebView.CoreWebView2.NavigationCompleted += (_, _) =>
            {
                _webReady = true;
                PushFullState();
            };

            WebView.CoreWebView2.Navigate("https://app.pulsedeck.local/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"WebView2 初始化失败：{ex.Message}", "PulseDeck", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_forceClose && _app.Settings.Current.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            _app.HideMainWindowToTray();
        }
    }

    public void PushFullState()
    {
        if (!_webReady || WebView.CoreWebView2 is null) return;

        var payload = new
        {
            type = "fullState",
            peripherals = _app.Peripherals.GetSnapshot(),
            diagnostics = _app.Peripherals.GetAllDiagnostics(),
            telemetry = _app.Telemetry.GetSnapshot(),
            settings = _app.Settings.Current,
            overlayPreviewActive = _app.IsOverlayPreviewActive,
            overlayVisible = _app.IsOverlayCurrentlyVisible,
            isElevated = _app.Telemetry.IsElevated
        };

        PostJson(payload);
    }

    public void PushTelemetry(SystemTelemetry telemetry)
    {
        if (!_webReady || WebView.CoreWebView2 is null) return;
        PostJson(new
        {
            type = "telemetry",
            telemetry,
            overlayVisible = _app.IsOverlayCurrentlyVisible,
            overlayPreviewActive = _app.IsOverlayPreviewActive
        });
    }

    public void PushPeripherals(List<PeripheralInfo> peripherals)
    {
        if (!_webReady || WebView.CoreWebView2 is null) return;
        PostJson(new
        {
            type = "peripherals",
            peripherals,
            diagnostics = _app.Peripherals.GetAllDiagnostics()
        });
    }

    private void PostJson(object obj)
    {
        try
        {
            var json = JsonSerializer.Serialize(obj, JsonOptions);
            Dispatcher.BeginInvoke(() =>
            {
                try { WebView.CoreWebView2?.PostWebMessageAsJson(json); }
                catch { /* ignore during teardown */ }
            });
        }
        catch { /* ignore */ }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            if (!root.TryGetProperty("action", out var actionProp)) return;
            var action = actionProp.GetString();

            switch (action)
            {
                case "ready":
                    PushFullState();
                    break;

                case "refreshPeripherals":
                    await _app.Peripherals.RefreshNowAsync();
                    PushFullState();
                    break;

                case "updateSettings":
                    if (root.TryGetProperty("settings", out var settingsEl))
                    {
                        var updated = JsonSerializer.Deserialize<AppSettings>(settingsEl.GetRawText(), JsonOptions);
                        if (updated is not null)
                        {
                            _app.Settings.Replace(updated);
                            PushFullState();
                        }
                    }
                    break;

                case "toggleOverlayPreview":
                    _app.ToggleOverlayPreview();
                    PushFullState();
                    break;

                case "cycleOverlayCorner":
                    _app.CycleOverlayCorner();
                    PushFullState();
                    break;

                case "testLowBatteryToast":
                    _app.ShowTestLowBatteryToast();
                    break;

                case "toggleDesktopWidget":
                    _app.ToggleDesktopWidget();
                    PushFullState();
                    break;

                case "resetWidgetPosition":
                    _app.ResetDesktopWidgetPosition();
                    PushFullState();
                    break;

                case "restartAsAdmin":
                    _app.RestartAsAdministrator();
                    break;

                case "windowMinimize":
                    WindowState = WindowState.Minimized;
                    break;

                case "windowMaximize":
                    WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
                    break;

                case "windowClose":
                    Close();
                    break;

                case "windowDrag":
                    Win32OverlayHelper.BeginWindowDrag(this);
                    break;
            }
        }
        catch
        {
            // Ignore malformed messages
        }
    }
}
