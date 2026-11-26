using PulseDeck.Models;

namespace PulseDeck.Services.Telemetry;

public sealed class TelemetryCoordinator : IDisposable
{
    private readonly SettingsService _settings;
    private readonly NvmlGpuService _gpuService;
    private readonly SystemMetricsService _sysService;
    private readonly EtwFpsMonitorService _fpsService;
    private readonly GameDetectorService _gameDetector;

    private readonly Queue<double> _cpuHistory = new(36);
    private readonly Queue<double> _gpuHistory = new(36);
    private readonly object _lock = new();

    private SystemTelemetry _latest = new();
    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public event Action<SystemTelemetry>? TelemetryUpdated;
    public event Action<GameDetectionResult>? GameStateChanged;

    public TelemetryCoordinator(SettingsService settings)
    {
        _settings = settings;
        _gpuService = new NvmlGpuService();
        _sysService = new SystemMetricsService(settings.Current.EnableDeepCpuSensors);
        _fpsService = new EtwFpsMonitorService();
        _gameDetector = new GameDetectorService(settings);

        _gameDetector.GameStateChanged += res => GameStateChanged?.Invoke(res);
        _settings.SettingsChanged += cfg => _sysService.SetDeepCpuSensorsEnabled(cfg.EnableDeepCpuSensors);
    }

    public bool IsElevated => _fpsService.IsElevated;

    public void Start()
    {
        if (_cts is not null) return;
        _fpsService.Start();
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => LoopAsync(_cts.Token));
    }

    public SystemTelemetry GetSnapshot()
    {
        lock (_lock) return _latest;
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var fpsSnap = _fpsService.ReadSnapshot();
                var gameState = _gameDetector.Poll(fpsSnap.ActiveRenderingPid);
                _fpsService.SetTargetProcessId(gameState.IsInGame ? gameState.ProcessId : 0);

                var cpuRam = _sysService.Read();
                var gpu = _gpuService.Read();

                List<double> cpuHistCopy;
                List<double> gpuHistCopy;

                lock (_lock)
                {
                    _cpuHistory.Enqueue(cpuRam.CpuUsagePercent);
                    while (_cpuHistory.Count > 32) _cpuHistory.Dequeue();

                    _gpuHistory.Enqueue(gpu.UsagePercent);
                    while (_gpuHistory.Count > 32) _gpuHistory.Dequeue();

                    cpuHistCopy = _cpuHistory.ToList();
                    gpuHistCopy = _gpuHistory.ToList();

                    _latest = new SystemTelemetry
                    {
                        CpuName = cpuRam.CpuName,
                        CpuUsagePercent = cpuRam.CpuUsagePercent,
                        CpuTempC = cpuRam.CpuTempC,
                        CpuPowerWatts = cpuRam.CpuPowerWatts,
                        CpuClockGhz = cpuRam.CpuClockGhz,

                        GpuName = gpu.Name,
                        GpuAvailable = gpu.Available,
                        GpuUsagePercent = gpu.UsagePercent,
                        GpuTempC = gpu.TempC,
                        GpuPowerWatts = gpu.PowerWatts,
                        GpuVramUsedGb = gpu.VramUsedGb,
                        GpuVramTotalGb = gpu.VramTotalGb,
                        GpuClockMhz = gpu.ClockMhz,

                        RamUsedGb = cpuRam.RamUsedGb,
                        RamTotalGb = cpuRam.RamTotalGb,
                        RamUsagePercent = cpuRam.RamUsagePercent,

                        Fps = fpsSnap.Fps,
                        Fps1PercentLow = fpsSnap.Fps1PercentLow,
                        FrameTimeMs = fpsSnap.FrameTimeMs,
                        FrameTimeHistory = fpsSnap.FrameTimeHistory,
                        FpsState = fpsSnap.State,

                        IsInGame = gameState.IsInGame,
                        ActiveGameName = gameState.GameName,
                        ActiveGamePid = gameState.ProcessId,
                        IsElevated = _fpsService.IsElevated,

                        CpuHistory = cpuHistCopy,
                        GpuHistory = gpuHistCopy,
                        TimestampUtc = DateTime.UtcNow
                    };
                }

                TelemetryUpdated?.Invoke(_latest);
            }
            catch
            {
                // Keep monitoring loop resilient
            }

            try
            {
                await Task.Delay(800, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _fpsService.Dispose();
        _gpuService.Dispose();
        _sysService.Dispose();
    }
}
