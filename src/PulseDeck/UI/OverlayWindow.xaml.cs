using System.Windows;
using System.Windows.Media;
using PulseDeck.Models;

namespace PulseDeck.UI;

public partial class OverlayWindow : Window
{
    private OverlayAnchor _anchor = OverlayAnchor.TopLeft;
    private const double ScreenMargin = 18.0;

    public OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Win32OverlayHelper.MakeClickThroughOverlay(this);
        SizeChanged += (_, _) => Reposition();
    }

    public void ApplySettings(AppSettings settings)
    {
        _anchor = settings.OverlayPosition;
        Opacity = Math.Clamp(settings.OverlayOpacity, 0.35, 1.0);
        HudScaleTransform.ScaleX = Math.Clamp(settings.OverlayScale, 0.75, 1.4);
        HudScaleTransform.ScaleY = Math.Clamp(settings.OverlayScale, 0.75, 1.4);

        bool compact = settings.OverlayLayout == OverlayLayoutMode.Compact;
        DetailedCard.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactPill.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;

        FpsRow.Visibility = settings.ShowFps ? Visibility.Visible : Visibility.Collapsed;
        FrametimeCanvas.Visibility = settings.ShowFrametimeGraph ? Visibility.Visible : Visibility.Collapsed;
        CpuRow.Visibility = settings.ShowCpu ? Visibility.Visible : Visibility.Collapsed;
        GpuRow.Visibility = settings.ShowGpu ? Visibility.Visible : Visibility.Collapsed;
        RamRow.Visibility = settings.ShowRam ? Visibility.Visible : Visibility.Collapsed;

        CompactFpsText.Visibility = settings.ShowFps ? Visibility.Visible : Visibility.Collapsed;
        CompactCpuText.Visibility = settings.ShowCpu ? Visibility.Visible : Visibility.Collapsed;
        CompactGpuText.Visibility = settings.ShowGpu ? Visibility.Visible : Visibility.Collapsed;
        CompactRamText.Visibility = settings.ShowRam ? Visibility.Visible : Visibility.Collapsed;

        Reposition();
    }

    public void UpdateTelemetry(SystemTelemetry data)
    {
        // FPS
        if (data.Fps > 0)
        {
            FpsValueText.Text = data.Fps.ToString();
            Low1Text.Text = $"1% LOW {data.Fps1PercentLow}";
            FrameTimeText.Text = $"{data.FrameTimeMs:0.0} ms";
            FpsHintText.Visibility = Visibility.Collapsed;
            CompactFpsText.Text = $"{data.Fps} FPS";
        }
        else if (data.FpsState == FpsCaptureState.NeedsAdmin)
        {
            FpsValueText.Text = "--";
            Low1Text.Text = "ETW 待提权";
            FrameTimeText.Text = "-- ms";
            FpsHintText.Visibility = Visibility.Visible;
            CompactFpsText.Text = "FPS (需管理员)";
        }
        else
        {
            FpsValueText.Text = "--";
            Low1Text.Text = "1% LOW --";
            FrameTimeText.Text = "-- ms";
            FpsHintText.Visibility = Visibility.Collapsed;
            CompactFpsText.Text = "FPS --";
        }

        // Frametime sparkline
        UpdateFrametimeGraph(data.FrameTimeHistory);

        // CPU
        CpuUsageText.Text = $"{Math.Round(data.CpuUsagePercent)}%";
        CpuTempText.Text = data.CpuTempC.HasValue ? $"{Math.Round(data.CpuTempC.Value)}°C" : "--°C";
        CpuExtraText.Text = data.CpuPowerWatts.HasValue
            ? $"{Math.Round(data.CpuPowerWatts.Value)}W"
            : (data.CpuClockGhz.HasValue ? $"{data.CpuClockGhz.Value:0.0}GHz" : string.Empty);
        CpuBarFill.Width = Math.Clamp(data.CpuUsagePercent / 100.0, 0, 1) * 290.0;

        // GPU
        GpuUsageText.Text = $"{Math.Round(data.GpuUsagePercent)}%";
        GpuTempText.Text = data.GpuTempC.HasValue ? $"{Math.Round(data.GpuTempC.Value)}°C" : "--°C";
        GpuPowerText.Text = data.GpuPowerWatts.HasValue ? $"{Math.Round(data.GpuPowerWatts.Value)}W" : "--W";
        GpuVramText.Text = data.GpuVramUsedGb.HasValue ? $"VRAM {data.GpuVramUsedGb.Value:0.0}G" : "VRAM --";
        GpuBarFill.Width = Math.Clamp(data.GpuUsagePercent / 100.0, 0, 1) * 290.0;

        // RAM
        RamUsedText.Text = $"{data.RamUsedGb:0.0} / {data.RamTotalGb:0} GB";
        RamPercentText.Text = $"{Math.Round(data.RamUsagePercent)}%";

        // Compact Pill
        var cpuT = data.CpuTempC.HasValue ? $" {Math.Round(data.CpuTempC.Value)}°C" : string.Empty;
        var gpuT = data.GpuTempC.HasValue ? $" {Math.Round(data.GpuTempC.Value)}°C" : string.Empty;
        CompactCpuText.Text = $"CPU {Math.Round(data.CpuUsagePercent)}%{cpuT}";
        CompactGpuText.Text = $"GPU {Math.Round(data.GpuUsagePercent)}%{gpuT}";
        CompactRamText.Text = $"RAM {data.RamUsedGb:0.0}G";
    }

    private void UpdateFrametimeGraph(List<double> history)
    {
        var points = new PointCollection();
        double w = FrametimeCanvas.Width;
        double h = FrametimeCanvas.Height;

        if (history is null || history.Count < 2)
        {
            // Flat subtle baseline when idle
            points.Add(new Point(0, h * 0.72));
            points.Add(new Point(w, h * 0.72));
            FrametimeLine.Points = points;
            return;
        }

        double maxVal = Math.Max(20.0, history.Max() * 1.15);
        double minVal = Math.Max(0.0, history.Min() * 0.8);
        double range = Math.Max(4.0, maxVal - minVal);
        double stepX = w / Math.Max(1, history.Count - 1);

        for (int i = 0; i < history.Count; i++)
        {
            double x = i * stepX;
            double norm = Math.Clamp((history[i] - minVal) / range, 0, 1);
            double y = h - 2 - norm * (h - 4);
            points.Add(new Point(x, y));
        }
        FrametimeLine.Points = points;
    }

    public void Reposition()
    {
        double screenW = SystemParameters.PrimaryScreenWidth;
        double screenH = SystemParameters.PrimaryScreenHeight;
        double width = ActualWidth > 0 ? ActualWidth : 340;
        double height = ActualHeight > 0 ? ActualHeight : 165;

        switch (_anchor)
        {
            case OverlayAnchor.TopLeft:
                Left = ScreenMargin;
                Top = ScreenMargin;
                break;
            case OverlayAnchor.TopRight:
                Left = Math.Max(ScreenMargin, screenW - width - ScreenMargin);
                Top = ScreenMargin;
                break;
            case OverlayAnchor.BottomLeft:
                Left = ScreenMargin;
                Top = Math.Max(ScreenMargin, screenH - height - ScreenMargin - 42);
                break;
            case OverlayAnchor.BottomRight:
                Left = Math.Max(ScreenMargin, screenW - width - ScreenMargin);
                Top = Math.Max(ScreenMargin, screenH - height - ScreenMargin - 42);
                break;
        }
    }
}
