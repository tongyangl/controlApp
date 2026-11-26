using System.Security.Principal;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using PulseDeck.Models;

namespace PulseDeck.Services.Telemetry;

public sealed record FpsSnapshot(
    int Fps,
    int Fps1PercentLow,
    double FrameTimeMs,
    List<double> FrameTimeHistory,
    FpsCaptureState State,
    int ActiveRenderingPid);

/// <summary>
/// Anti-cheat safe, zero-injection FPS &amp; frametime collector via Windows ETW
/// (Microsoft-Windows-DXGI &amp; Microsoft-Windows-D3D9 Present events).
/// </summary>
public sealed class EtwFpsMonitorService : IDisposable
{
    private const string SessionName = "PulseDeck-ETW-FPS";
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9ProviderGuid = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");

    private readonly object _lock = new();
    private readonly Dictionary<int, Queue<double>> _pidPresentTimestampsMs = new();
    private readonly Dictionary<int, Queue<double>> _pidFrameTimesMs = new();

    private TraceEventSession? _session;
    private Thread? _workerThread;
    private volatile int _targetPid;
    private volatile bool _disposed;

    public bool IsElevated { get; }
    public FpsCaptureState CaptureState { get; private set; } = FpsCaptureState.Idle;

    public EtwFpsMonitorService()
    {
        IsElevated = CheckIsElevated();
    }

    public static bool CheckIsElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public void Start()
    {
        if (!IsElevated)
        {
            CaptureState = FpsCaptureState.NeedsAdmin;
            return;
        }

        if (_workerThread is not null) return;

        _workerThread = new Thread(RunEtwLoop)
        {
            IsBackground = true,
            Name = "PulseDeck.ETW.FPS"
        };
        _workerThread.Start();
    }

    public void SetTargetProcessId(int pid)
    {
        _targetPid = pid;
    }

    public FpsSnapshot ReadSnapshot()
    {
        if (!IsElevated)
            return new FpsSnapshot(0, 0, 0, new List<double>(), FpsCaptureState.NeedsAdmin, 0);

        lock (_lock)
        {
            int pid = _targetPid;
            if (pid <= 0 || !_pidPresentTimestampsMs.TryGetValue(pid, out var stamps) || stamps.Count < 2)
            {
                // Also inspect if any non-system process is actively presenting right now
                var mostActive = _pidPresentTimestampsMs
                    .Where(kv => kv.Value.Count >= 5)
                    .OrderByDescending(kv => kv.Value.Count)
                    .FirstOrDefault();

                if (mostActive.Key <= 0)
                    return new FpsSnapshot(0, 0, 0, new List<double>(), CaptureState, 0);

                pid = mostActive.Key;
                stamps = mostActive.Value;
            }

            // Prune stamps older than 1.5s relative to latest stamp
            double latest = stamps.Last();
            double cutoff = latest - 1200.0;
            while (stamps.Count > 0 && stamps.Peek() < cutoff)
                stamps.Dequeue();

            if (stamps.Count < 2)
                return new FpsSnapshot(0, 0, 0, new List<double>(), CaptureState, 0);

            double spanSec = Math.Max(0.05, (stamps.Last() - stamps.Peek()) / 1000.0);
            int fps = (int)Math.Round((stamps.Count - 1) / spanSec);

            var ftQueue = _pidFrameTimesMs.GetValueOrDefault(pid);
            var ftList = ftQueue is not null ? ftQueue.ToList() : new List<double>();
            double avgFt = ftList.Count > 0 ? Math.Round(ftList.TakeLast(16).Average(), 1) : (fps > 0 ? Math.Round(1000.0 / fps, 1) : 0);

            int low1Pct = fps;
            if (ftList.Count >= 10)
            {
                var sorted = ftList.OrderByDescending(x => x).ToList();
                int take = Math.Max(1, (int)Math.Ceiling(sorted.Count * 0.01));
                double worst1PctAvgMs = sorted.Take(take).Average();
                if (worst1PctAvgMs > 0.1)
                    low1Pct = (int)Math.Round(1000.0 / worst1PctAvgMs);
            }

            var graphPoints = ftList.Count > 48 ? ftList.GetRange(ftList.Count - 48, 48) : ftList;
            return new FpsSnapshot(
                Math.Clamp(fps, 0, 999),
                Math.Clamp(Math.Min(low1Pct, fps), 0, 999),
                avgFt,
                graphPoints,
                FpsCaptureState.Active,
                pid);
        }
    }

    private void RunEtwLoop()
    {
        try
        {
            // Clean up any stale session with the same name from a previous crash
            try { using var old = new TraceEventSession(SessionName); old.Stop(true); } catch { /* ignore */ }

            _session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true
            };

            _session.EnableProvider(DxgiProviderGuid, TraceEventLevel.Informational, 0xFFFFFFFFFFFFFFFF);
            _session.EnableProvider(D3d9ProviderGuid, TraceEventLevel.Informational, 0xFFFFFFFFFFFFFFFF);

            CaptureState = FpsCaptureState.Active;

            _session.Source.Dynamic.All += OnTraceEvent;
            _session.Source.Process();
        }
        catch
        {
            if (!_disposed)
                CaptureState = FpsCaptureState.Error;
        }
    }

    private void OnTraceEvent(TraceEvent evt)
    {
        if (_disposed) return;

        // DXGI Present_Start (EventID 42) or D3D9 Present_Start (EventID 1)
        bool isDxgiPresent = evt.ProviderGuid == DxgiProviderGuid && (int)evt.ID == 42;
        bool isD3d9Present = evt.ProviderGuid == D3d9ProviderGuid && (int)evt.ID == 1;
        if (!isDxgiPresent && !isD3d9Present) return;

        int pid = evt.ProcessID;
        if (pid <= 4) return;

        double timeMs = evt.TimeStampRelativeMSec;

        lock (_lock)
        {
            if (!_pidPresentTimestampsMs.TryGetValue(pid, out var stamps))
            {
                stamps = new Queue<double>(180);
                _pidPresentTimestampsMs[pid] = stamps;
            }

            if (!_pidFrameTimesMs.TryGetValue(pid, out var fts))
            {
                fts = new Queue<double>(180);
                _pidFrameTimesMs[pid] = fts;
            }

            if (stamps.Count > 0)
            {
                double delta = timeMs - stamps.Last();
                if (delta is > 0.2 and < 500.0)
                {
                    fts.Enqueue(Math.Round(delta, 2));
                    while (fts.Count > 160) fts.Dequeue();
                }
            }

            stamps.Enqueue(timeMs);
            while (stamps.Count > 400) stamps.Dequeue();

            // Periodic cleanup of stale PIDs
            if (_pidPresentTimestampsMs.Count > 24)
            {
                var stale = _pidPresentTimestampsMs
                    .Where(kv => kv.Value.Count == 0 || timeMs - kv.Value.Last() > 5000.0)
                    .Select(kv => kv.Key)
                    .ToList();
                foreach (var oldPid in stale)
                {
                    _pidPresentTimestampsMs.Remove(oldPid);
                    _pidFrameTimesMs.Remove(oldPid);
                }
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        try
        {
            _session?.Stop(true);
            _session?.Dispose();
        }
        catch { /* ignore */ }
    }
}
