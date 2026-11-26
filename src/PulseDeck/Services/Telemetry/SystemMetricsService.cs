using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace PulseDeck.Services.Telemetry;

public sealed record CpuRamSnapshot(
    string CpuName,
    double CpuUsagePercent,
    double? CpuTempC,
    double? CpuPowerWatts,
    double? CpuClockGhz,
    double RamUsedGb,
    double RamTotalGb,
    double RamUsagePercent);

public sealed class SystemMetricsService : IDisposable
{
    private readonly PerformanceCounter? _cpuCounter;
    private readonly string _cpuName;
    private readonly double _baseClockGhz;
    private readonly object _lhmLock = new();
    private Computer? _lhmComputer;
    private bool _lhmEnabled;

    public SystemMetricsService(bool enableDeepCpuSensors)
    {
        _cpuName = QueryCpuName(out _baseClockGhz);

        try
        {
            _cpuCounter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total");
            _ = _cpuCounter.NextValue();
        }
        catch
        {
            try
            {
                _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                _ = _cpuCounter.NextValue();
            }
            catch
            {
                _cpuCounter = null;
            }
        }

        SetDeepCpuSensorsEnabled(enableDeepCpuSensors);
    }

    public void SetDeepCpuSensorsEnabled(bool enabled)
    {
        lock (_lhmLock)
        {
            if (_lhmEnabled == enabled) return;
            _lhmEnabled = enabled;

            if (enabled)
            {
                try
                {
                    _lhmComputer = new Computer { IsCpuEnabled = true };
                    _lhmComputer.Open();
                }
                catch
                {
                    _lhmComputer = null;
                }
            }
            else
            {
                try { _lhmComputer?.Close(); } catch { /* ignore */ }
                _lhmComputer = null;
            }
        }
    }

    public CpuRamSnapshot Read()
    {
        double cpuUsage = 0;
        try
        {
            if (_cpuCounter is not null)
                cpuUsage = Math.Clamp(Math.Round(_cpuCounter.NextValue(), 1), 0, 100);
        }
        catch { /* ignore */ }

        double? cpuTemp = null;
        double? cpuPower = null;
        double? cpuClockGhz = _baseClockGhz > 0 ? _baseClockGhz : null;

        lock (_lhmLock)
        {
            if (_lhmComputer is not null)
            {
                try
                {
                    foreach (var hw in _lhmComputer.Hardware)
                    {
                        if (hw.HardwareType != HardwareType.Cpu) continue;
                        hw.Update();

                        var clocks = new List<float>();
                        foreach (var sensor in hw.Sensors)
                        {
                            if (!sensor.Value.HasValue) continue;

                            if (sensor.SensorType == SensorType.Temperature)
                            {
                                var n = sensor.Name.ToLowerInvariant();
                                if (n.Contains("package") || n.Contains("tctl") || n.Contains("tdie") || n.Contains("core average"))
                                    cpuTemp = Math.Round(sensor.Value.Value, 1);
                                else if (!cpuTemp.HasValue && sensor.Value.Value > 10 && sensor.Value.Value < 115)
                                    cpuTemp = Math.Round(sensor.Value.Value, 1);
                            }
                            else if (sensor.SensorType == SensorType.Power)
                            {
                                var n = sensor.Name.ToLowerInvariant();
                                if (n.Contains("package"))
                                    cpuPower = Math.Round(sensor.Value.Value, 1);
                            }
                            else if (sensor.SensorType == SensorType.Clock && sensor.Name.Contains("Core", StringComparison.OrdinalIgnoreCase))
                            {
                                if (sensor.Value.Value > 400)
                                    clocks.Add(sensor.Value.Value);
                            }
                        }

                        if (clocks.Count > 0)
                            cpuClockGhz = Math.Round(clocks.Average() / 1000.0, 2);
                    }
                }
                catch
                {
                    // Fallback gracefully if driver unavailable
                }
            }
        }

        var (ramUsed, ramTotal, ramPct) = ReadMemory();
        return new CpuRamSnapshot(_cpuName, cpuUsage, cpuTemp, cpuPower, cpuClockGhz, ramUsed, ramTotal, ramPct);
    }

    private static (double UsedGb, double TotalGb, double Percent) ReadMemory()
    {
        var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
        {
            double totalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            double availGb = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
            double usedGb = Math.Max(0, totalGb - availGb);
            double pct = Math.Clamp((usedGb / totalGb) * 100.0, 0, 100);
            return (Math.Round(usedGb, 1), Math.Round(totalGb, 1), Math.Round(pct, 1));
        }
        return (0, 0, 0);
    }

    private static string QueryCpuName(out double baseClockGhz)
    {
        baseClockGhz = 0;
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, MaxClockSpeed FROM Win32_Processor");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString()?.Trim();
                if (obj["MaxClockSpeed"] is uint mhz && mhz > 0)
                    baseClockGhz = Math.Round(mhz / 1000.0, 2);
                if (!string.IsNullOrWhiteSpace(name))
                    return name;
            }
        }
        catch { /* ignore */ }
        return "PC Processor";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    public void Dispose()
    {
        _cpuCounter?.Dispose();
        lock (_lhmLock)
        {
            try { _lhmComputer?.Close(); } catch { /* ignore */ }
            _lhmComputer = null;
        }
    }
}
