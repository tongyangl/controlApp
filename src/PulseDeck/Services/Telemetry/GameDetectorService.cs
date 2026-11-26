using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PulseDeck.Services.Telemetry;

public sealed record GameDetectionResult(bool IsInGame, string GameName, int ProcessId);

/// <summary>
/// Detects when the user enters or leaves a fullscreen / borderless-fullscreen game
/// using foreground window bounds, monitor geometry, whitelist/blacklist rules, and debounce.
/// </summary>
public sealed class GameDetectorService
{
    private readonly SettingsService _settings;
    private bool _lastConfirmedInGame;
    private string _lastGameName = string.Empty;
    private int _lastGamePid;
    private DateTime _candidateStartUtc = DateTime.MinValue;
    private DateTime _leaveStartUtc = DateTime.MinValue;
    private int _candidatePid;

    public event Action<GameDetectionResult>? GameStateChanged;

    public GameDetectorService(SettingsService settings)
    {
        _settings = settings;
    }

    public GameDetectionResult Poll(int activeEtwPid)
    {
        var raw = InspectForegroundWindow(activeEtwPid);
        var now = DateTime.UtcNow;

        if (raw.IsInGame)
        {
            _leaveStartUtc = DateTime.MinValue;

            if (_lastConfirmedInGame && _lastGamePid == raw.ProcessId)
                return new GameDetectionResult(true, _lastGameName, _lastGamePid);

            if (_candidatePid != raw.ProcessId)
            {
                _candidatePid = raw.ProcessId;
                _candidateStartUtc = now;
            }

            if ((now - _candidateStartUtc).TotalSeconds >= 1.2)
            {
                _lastConfirmedInGame = true;
                _lastGameName = raw.GameName;
                _lastGamePid = raw.ProcessId;
                var result = new GameDetectionResult(true, _lastGameName, _lastGamePid);
                GameStateChanged?.Invoke(result);
                return result;
            }
        }
        else
        {
            _candidatePid = 0;
            _candidateStartUtc = DateTime.MinValue;

            if (_lastConfirmedInGame)
            {
                if (_leaveStartUtc == DateTime.MinValue)
                    _leaveStartUtc = now;

                if ((now - _leaveStartUtc).TotalSeconds >= 2.2)
                {
                    _lastConfirmedInGame = false;
                    _lastGameName = string.Empty;
                    _lastGamePid = 0;
                    var result = new GameDetectionResult(false, string.Empty, 0);
                    GameStateChanged?.Invoke(result);
                    return result;
                }

                return new GameDetectionResult(true, _lastGameName, _lastGamePid);
            }
        }

        return new GameDetectionResult(_lastConfirmedInGame, _lastGameName, _lastGamePid);
    }

    private GameDetectionResult InspectForegroundWindow(int activeEtwPid)
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return new GameDetectionResult(false, string.Empty, 0);

        _ = GetWindowThreadProcessId(hwnd, out uint pidUint);
        int pid = (int)pidUint;
        if (pid <= 4 || pid == Environment.ProcessId)
            return new GameDetectionResult(false, string.Empty, 0);

        string procName;
        string windowTitle = GetWindowTitle(hwnd);
        try
        {
            using var proc = Process.GetProcessById(pid);
            procName = proc.ProcessName;
        }
        catch
        {
            return new GameDetectionResult(false, string.Empty, 0);
        }

        var cfg = _settings.Current;

        if (cfg.ProcessBlacklist.Any(b => string.Equals(b, procName, StringComparison.OrdinalIgnoreCase)))
            return new GameDetectionResult(false, string.Empty, 0);

        bool whitelisted = cfg.GameWhitelist.Any(w =>
            procName.Contains(w, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(windowTitle) && windowTitle.Contains(w, StringComparison.OrdinalIgnoreCase)));

        bool isFullscreen = IsWindowCoveringMonitor(hwnd);
        bool hasGraphicsStream = activeEtwPid == pid;

        // Consider in-game if:
        // 1) Whitelisted process is foreground (fullscreen or windowed)
        // 2) Any non-blacklisted fullscreen/borderless window that is actively rendering or has a non-empty game title
        bool isGame = whitelisted || (isFullscreen && (hasGraphicsStream || !string.IsNullOrWhiteSpace(windowTitle)));

        if (!isGame)
            return new GameDetectionResult(false, string.Empty, 0);

        string displayName = !string.IsNullOrWhiteSpace(windowTitle) ? windowTitle : procName;
        if (displayName.Length > 36) displayName = displayName[..36] + "…";

        return new GameDetectionResult(true, displayName, pid);
    }

    private static bool IsWindowCoveringMonitor(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect))
            return false;

        int w = rect.Right - rect.Left;
        int h = rect.Bottom - rect.Top;
        if (w < 800 || h < 600)
            return false;

        IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
            return false;

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info))
            return false;

        int monW = info.rcMonitor.Right - info.rcMonitor.Left;
        int monH = info.rcMonitor.Bottom - info.rcMonitor.Top;

        return w >= monW - 8 && h >= monH - 8;
    }

    private static string GetWindowTitle(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        _ = GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString().Trim();
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
}
