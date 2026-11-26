using PulseDeck.Models;

namespace PulseDeck.Services.Peripherals;

public sealed class PeripheralManager : IDisposable
{
    private readonly List<IPeripheralProvider> _providers;
    private readonly SettingsService _settings;
    private readonly Dictionary<string, PeripheralInfo> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<(DateTime TimeUtc, int Percent)>> _history = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _alertedLowBatteryIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    private CancellationTokenSource? _cts;
    private Task? _loopTask;

    public event Action<List<PeripheralInfo>>? PeripheralsUpdated;
    public event Action<PeripheralInfo>? LowBatteryTriggered;

    public PeripheralManager(SettingsService settings)
    {
        _settings = settings;
        _providers = new List<IPeripheralProvider>
        {
            new LogitechHidppProvider(),
            new SonyInzoneProvider(),
            new BluetoothBatteryProvider(),
            new DualSenseProvider(),
            new XboxGamepadProvider(),
            new VendorHidProvider()
        };
    }

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => PollLoopAsync(_cts.Token));
    }

    public async Task<List<PeripheralInfo>> RefreshNowAsync(CancellationToken ct = default)
    {
        var fresh = new List<PeripheralInfo>();

        var tasks = _providers.Select(async p =>
        {
            try
            {
                return await p.ScanAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                return new List<PeripheralInfo>();
            }
        });

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var list in results)
            fresh.AddRange(list);

        List<PeripheralInfo> snapshot;
        var alertsToFire = new List<PeripheralInfo>();
        var cfg = _settings.Current;

        lock (_lock)
        {
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var dev in DeduplicateDevices(fresh))
            {
                seenIds.Add(dev.Id);

                // Merge history & estimate remaining hours
                if (dev.BatteryPercent.HasValue)
                {
                    if (!_history.TryGetValue(dev.Id, out var hist))
                    {
                        hist = new List<(DateTime, int)>();
                        _history[dev.Id] = hist;
                    }

                    if (hist.Count == 0 || (DateTime.UtcNow - hist[^1].TimeUtc).TotalMinutes >= 1 || hist[^1].Percent != dev.BatteryPercent.Value)
                    {
                        hist.Add((DateTime.UtcNow, dev.BatteryPercent.Value));
                        if (hist.Count > 24) hist.RemoveAt(0);
                    }

                    dev.BatteryHistory = hist.Select(h => h.Percent).ToList();
                    dev.EstimatedRemaining = EstimateRemaining(hist, dev.BatteryPercent.Value, dev.ChargeState);
                }
                else if (_cache.TryGetValue(dev.Id, out var prevWithBat) && prevWithBat.BatteryPercent.HasValue)
                {
                    dev.BatteryPercent = prevWithBat.BatteryPercent;
                    dev.BatteryHistory = prevWithBat.BatteryHistory;
                }

                _cache[dev.Id] = dev;

                // Low battery alert check
                if (cfg.LowBatteryAlertEnabled &&
                    dev.BatteryPercent.HasValue &&
                    dev.ChargeState != BatteryChargeState.Charging &&
                    dev.ChargeState != BatteryChargeState.Full &&
                    dev.BatteryPercent.Value <= cfg.LowBatteryThreshold)
                {
                    if (_alertedLowBatteryIds.Add(dev.Id))
                        alertsToFire.Add(dev);
                }
                else if (dev.BatteryPercent.HasValue &&
                         (dev.BatteryPercent.Value > cfg.LowBatteryThreshold + 5 || dev.ChargeState == BatteryChargeState.Charging))
                {
                    _alertedLowBatteryIds.Remove(dev.Id);
                }
            }

            // Keep recently seen wireless devices as Sleeping for 30 minutes instead of flickering out
            var now = DateTime.UtcNow;
            var toRemove = new List<string>();
            foreach (var kv in _cache)
            {
                if (seenIds.Contains(kv.Key)) continue;

                var age = now - kv.Value.LastUpdatedUtc;
                if (age.TotalMinutes > 30)
                {
                    toRemove.Add(kv.Key);
                }
                else
                {
                    kv.Value.PowerState = DevicePowerState.Sleeping;
                }
            }
            foreach (var id in toRemove)
                _cache.Remove(id);

            snapshot = _cache.Values
                .OrderByDescending(d => d.BatteryPercent.HasValue)
                .ThenBy(d => d.PowerState)
                .ThenBy(d => d.Category)
                .ThenBy(d => d.Name)
                .ToList();
        }

        PeripheralsUpdated?.Invoke(snapshot);

        foreach (var alertDev in alertsToFire)
            LowBatteryTriggered?.Invoke(alertDev);

        return snapshot;
    }

    public List<PeripheralInfo> GetSnapshot()
    {
        lock (_lock)
        {
            return _cache.Values
                .OrderByDescending(d => d.BatteryPercent.HasValue)
                .ThenBy(d => d.PowerState)
                .ThenBy(d => d.Category)
                .ToList();
        }
    }

    public List<RawDeviceDiagnostic> GetAllDiagnostics()
    {
        var all = new List<RawDeviceDiagnostic>();
        foreach (var p in _providers)
        {
            try { all.AddRange(p.GetLastDiagnostics()); }
            catch { /* ignore */ }
        }
        return all;
    }

    private static List<PeripheralInfo> DeduplicateDevices(List<PeripheralInfo> raw)
    {
        // Prefer richer native HID/XInput reports over generic Bluetooth PnP if names match closely
        var list = new List<PeripheralInfo>();
        foreach (var item in raw.OrderByDescending(x => x.Connection != ConnectionType.Bluetooth).ThenByDescending(x => x.BatteryPercent.HasValue))
        {
            bool duplicate = list.Any(existing =>
                string.Equals(existing.Id, item.Id, StringComparison.OrdinalIgnoreCase) ||
                (existing.Category == item.Category &&
                 existing.Brand == item.Brand &&
                 existing.Brand != "Peripheral" &&
                 (existing.Name.Contains(item.Name, StringComparison.OrdinalIgnoreCase) ||
                  item.Name.Contains(existing.Name, StringComparison.OrdinalIgnoreCase))));

            if (!duplicate)
                list.Add(item);
        }
        return list;
    }

    private static string EstimateRemaining(List<(DateTime TimeUtc, int Percent)> hist, int currentPct, BatteryChargeState state)
    {
        if (state == BatteryChargeState.Charging) return "充电中";
        if (state == BatteryChargeState.Full) return "已充满";
        if (hist.Count < 2) return currentPct >= 80 ? "电量充足" : (currentPct <= 20 ? "建议充电" : "续航正常");

        var first = hist[0];
        var last = hist[^1];
        var hours = (last.TimeUtc - first.TimeUtc).TotalHours;
        var drop = first.Percent - last.Percent;
        if (hours >= 0.15 && drop > 0)
        {
            double ratePerHour = drop / hours;
            double remHours = currentPct / ratePerHour;
            if (remHours >= 48) return $"约 {(int)(remHours / 24)} 天";
            if (remHours >= 1) return $"约 {(int)Math.Round(remHours)} 小时";
            return "< 1 小时";
        }

        return currentPct >= 80 ? "电量充足" : (currentPct <= 20 ? "建议充电" : "续航正常");
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RefreshNowAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Keep polling resilient
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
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
    }
}
