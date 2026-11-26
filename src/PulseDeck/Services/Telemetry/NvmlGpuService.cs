using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PulseDeck.Services.Telemetry;

public sealed record GpuMetricsSnapshot(
    bool Available,
    string Name,
    double UsagePercent,
    double? TempC,
    double? PowerWatts,
    double? VramUsedGb,
    double? VramTotalGb,
    int? ClockMhz);

/// <summary>
/// Direct native user-mode NVIDIA NVML reader (nvml.dll) — zero kernel drivers, anti-cheat safe.
/// </summary>
public sealed class NvmlGpuService : IDisposable
{
    private IntPtr _libHandle = IntPtr.Zero;
    private IntPtr _deviceHandle = IntPtr.Zero;
    private bool _initialized;
    private string _gpuName = "NVIDIA GPU";

    private delegate int NvmlInitV2Delegate();
    private delegate int NvmlShutdownDelegate();
    private delegate int NvmlGetHandleByIndexDelegate(uint index, out IntPtr device);
    private delegate int NvmlGetNameDelegate(IntPtr device, byte[] name, uint length);
    private delegate int NvmlGetUtilizationDelegate(IntPtr device, out NvmlUtilization util);
    private delegate int NvmlGetTemperatureDelegate(IntPtr device, uint sensorType, out uint temp);
    private delegate int NvmlGetMemoryInfoDelegate(IntPtr device, out NvmlMemory memory);
    private delegate int NvmlGetPowerUsageDelegate(IntPtr device, out uint powerMw);
    private delegate int NvmlGetClockInfoDelegate(IntPtr device, uint clockType, out uint clockMhz);

    private NvmlShutdownDelegate? _shutdown;
    private NvmlGetUtilizationDelegate? _getUtilization;
    private NvmlGetTemperatureDelegate? _getTemperature;
    private NvmlGetMemoryInfoDelegate? _getMemoryInfo;
    private NvmlGetPowerUsageDelegate? _getPowerUsage;
    private NvmlGetClockInfoDelegate? _getClockInfo;

    public NvmlGpuService()
    {
        TryInitialize();
    }

    private void TryInitialize()
    {
        try
        {
            string[] candidatePaths =
            {
                @"C:\Windows\System32\nvml.dll",
                @"C:\Program Files\NVIDIA Corporation\NVSMI\nvml.dll",
                "nvml.dll"
            };

            foreach (var path in candidatePaths)
            {
                if (path != "nvml.dll" && !File.Exists(path))
                    continue;
                if (NativeLibrary.TryLoad(path, out _libHandle))
                    break;
            }

            if (_libHandle == IntPtr.Zero) return;

            var init = GetProc<NvmlInitV2Delegate>("nvmlInit_v2") ?? GetProc<NvmlInitV2Delegate>("nvmlInit");
            _shutdown = GetProc<NvmlShutdownDelegate>("nvmlShutdown");
            var getHandle = GetProc<NvmlGetHandleByIndexDelegate>("nvmlDeviceGetHandleByIndex_v2")
                            ?? GetProc<NvmlGetHandleByIndexDelegate>("nvmlDeviceGetHandleByIndex");
            var getName = GetProc<NvmlGetNameDelegate>("nvmlDeviceGetName");

            _getUtilization = GetProc<NvmlGetUtilizationDelegate>("nvmlDeviceGetUtilizationRates");
            _getTemperature = GetProc<NvmlGetTemperatureDelegate>("nvmlDeviceGetTemperature");
            _getMemoryInfo = GetProc<NvmlGetMemoryInfoDelegate>("nvmlDeviceGetMemoryInfo");
            _getPowerUsage = GetProc<NvmlGetPowerUsageDelegate>("nvmlDeviceGetPowerUsage");
            _getClockInfo = GetProc<NvmlGetClockInfoDelegate>("nvmlDeviceGetClockInfo");

            if (init is null || getHandle is null) return;
            if (init() != 0) return;

            _initialized = true;

            if (getHandle(0, out _deviceHandle) != 0 || _deviceHandle == IntPtr.Zero)
                return;

            if (getName is not null)
            {
                var buf = new byte[96];
                if (getName(_deviceHandle, buf, (uint)buf.Length) == 0)
                {
                    var name = Encoding.ASCII.GetString(buf).TrimEnd('\0', ' ');
                    if (!string.IsNullOrWhiteSpace(name))
                        _gpuName = name;
                }
            }
        }
        catch
        {
            _initialized = false;
            _deviceHandle = IntPtr.Zero;
        }
    }

    public GpuMetricsSnapshot Read()
    {
        if (!_initialized || _deviceHandle == IntPtr.Zero)
            return new GpuMetricsSnapshot(false, "未检测到 NVIDIA GPU", 0, null, null, null, null, null);

        double usage = 0;
        double? tempC = null;
        double? powerW = null;
        double? vramUsedGb = null;
        double? vramTotalGb = null;
        int? clockMhz = null;

        try
        {
            if (_getUtilization is not null && _getUtilization(_deviceHandle, out var util) == 0)
                usage = Math.Clamp(util.Gpu, 0, 100);

            if (_getTemperature is not null && _getTemperature(_deviceHandle, 0, out var temp) == 0)
                tempC = temp;

            if (_getPowerUsage is not null && _getPowerUsage(_deviceHandle, out var mw) == 0)
                powerW = Math.Round(mw / 1000.0, 1);

            if (_getMemoryInfo is not null && _getMemoryInfo(_deviceHandle, out var mem) == 0 && mem.Total > 0)
            {
                vramUsedGb = Math.Round(mem.Used / (1024.0 * 1024.0 * 1024.0), 2);
                vramTotalGb = Math.Round(mem.Total / (1024.0 * 1024.0 * 1024.0), 1);
            }

            if (_getClockInfo is not null && _getClockInfo(_deviceHandle, 0, out var clk) == 0)
                clockMhz = (int)clk;
        }
        catch
        {
            // Keep partial metrics safely
        }

        return new GpuMetricsSnapshot(true, _gpuName, usage, tempC, powerW, vramUsedGb, vramTotalGb, clockMhz);
    }

    private T? GetProc<T>(string name) where T : Delegate
    {
        if (NativeLibrary.TryGetExport(_libHandle, name, out var ptr))
            return Marshal.GetDelegateForFunctionPointer<T>(ptr);
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    public void Dispose()
    {
        try
        {
            if (_initialized)
                _shutdown?.Invoke();
        }
        catch { /* ignore */ }

        if (_libHandle != IntPtr.Zero)
        {
            NativeLibrary.Free(_libHandle);
            _libHandle = IntPtr.Zero;
        }
    }
}
