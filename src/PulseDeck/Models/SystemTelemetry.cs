using System.Text.Json.Serialization;

namespace PulseDeck.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FpsCaptureState
{
    Idle,
    Active,
    NeedsAdmin,
    Error
}

public sealed class SystemTelemetry
{
    public string CpuName { get; set; } = "CPU";
    public double CpuUsagePercent { get; set; }
    public double? CpuTempC { get; set; }
    public double? CpuPowerWatts { get; set; }
    public double? CpuClockGhz { get; set; }

    public string GpuName { get; set; } = "NVIDIA GPU";
    public bool GpuAvailable { get; set; }
    public double GpuUsagePercent { get; set; }
    public double? GpuTempC { get; set; }
    public double? GpuPowerWatts { get; set; }
    public double? GpuVramUsedGb { get; set; }
    public double? GpuVramTotalGb { get; set; }
    public int? GpuClockMhz { get; set; }

    public double RamUsedGb { get; set; }
    public double RamTotalGb { get; set; }
    public double RamUsagePercent { get; set; }

    public int Fps { get; set; }
    public int Fps1PercentLow { get; set; }
    public double FrameTimeMs { get; set; }
    public List<double> FrameTimeHistory { get; set; } = new();
    public FpsCaptureState FpsState { get; set; } = FpsCaptureState.Idle;

    public bool IsInGame { get; set; }
    public string ActiveGameName { get; set; } = string.Empty;
    public int ActiveGamePid { get; set; }
    public bool IsElevated { get; set; }

    public List<double> CpuHistory { get; set; } = new();
    public List<double> GpuHistory { get; set; } = new();

    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}
