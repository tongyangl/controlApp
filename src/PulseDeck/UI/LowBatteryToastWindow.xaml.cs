using System.Windows;
using System.Windows.Threading;
using PulseDeck.Models;

namespace PulseDeck.UI;

public partial class LowBatteryToastWindow : Window
{
    private readonly DispatcherTimer _hideTimer;
    private bool _placeOnRight = true;

    public LowBatteryToastWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Win32OverlayHelper.MakeClickThroughOverlay(this);
        SizeChanged += (_, _) => Reposition();

        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5.5) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            Hide();
        };
    }

    public void ShowAlert(string deviceName, int batteryPercent, OverlayAnchor mainHudAnchor)
    {
        DeviceNameText.Text = deviceName;
        BatteryText.Text = $"{batteryPercent}% 电量偏低";

        // Always appear on the opposite top corner from the main HUD
        _placeOnRight = mainHudAnchor is OverlayAnchor.TopLeft or OverlayAnchor.BottomLeft;

        Show();
        Reposition();

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void Reposition()
    {
        const double margin = 18.0;
        double screenW = SystemParameters.PrimaryScreenWidth;
        double width = ActualWidth > 0 ? ActualWidth : 260;

        Top = margin;
        Left = _placeOnRight ? Math.Max(margin, screenW - width - margin) : margin;
    }
}
