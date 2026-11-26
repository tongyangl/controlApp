using HidSharp;
using PulseDeck.Models;

namespace PulseDeck.Services.Peripherals;

/// <summary>
/// Scans ASUS ROG (VID 0x0B05) keyboards/receivers and Sony INZONE / USB Audio (VID 0x054C) headsets.
/// Attempts non-destructive battery feature queries where supported and surfaces VID/PID diagnostics
/// so newly released wireless receivers can be extended cleanly.
/// </summary>
public sealed class VendorHidProvider : IPeripheralProvider
{
    public string ProviderName => "ASUS ROG & Sony USB HID";
    private readonly List<RawDeviceDiagnostic> _diagnostics = new();

    private const int AsusVid = 0x0B05;
    private const int SonyVid = 0x054C;
    private static readonly HashSet<int> SonyControllerPids = new() { 0x0CE6, 0x0DF2, 0x05C4, 0x09CC };

    public Task<List<PeripheralInfo>> ScanAsync(CancellationToken ct)
    {
        return Task.Run(() => ScanInternal(ct), ct);
    }

    public List<RawDeviceDiagnostic> GetLastDiagnostics()
    {
        lock (_diagnostics) return new List<RawDeviceDiagnostic>(_diagnostics);
    }

    private List<PeripheralInfo> ScanInternal(CancellationToken ct)
    {
        var results = new Dictionary<string, PeripheralInfo>(StringComparer.OrdinalIgnoreCase);
        var diag = new List<RawDeviceDiagnostic>();

        ScanBrandDevices(AsusVid, "ASUS ROG", results, diag, ct);
        ScanBrandDevices(SonyVid, "Sony", results, diag, ct);

        lock (_diagnostics)
        {
            _diagnostics.Clear();
            _diagnostics.AddRange(diag);
        }

        return results.Values.ToList();
    }

    private static void ScanBrandDevices(
        int vid,
        string defaultBrand,
        Dictionary<string, PeripheralInfo> results,
        List<RawDeviceDiagnostic> diag,
        CancellationToken ct)
    {
        IEnumerable<HidDevice> devices;
        try
        {
            devices = DeviceList.Local.GetHidDevices(vid);
        }
        catch
        {
            return;
        }

        var groupedByPid = devices.GroupBy(d => d.ProductID);
        foreach (var group in groupedByPid)
        {
            if (ct.IsCancellationRequested) break;
            int pid = group.Key;

            if (vid == SonyVid && (SonyControllerPids.Contains(pid) || SonyInzoneProvider.KnownInzonePids.Contains(pid)))
                continue;

            var first = group.First();
            string productName = SafeName(first);
            if (string.IsNullOrWhiteSpace(productName))
                productName = vid == AsusVid ? $"ASUS ROG Device (0x{pid:X4})" : $"Sony USB Audio (0x{pid:X4})";

            // Skip motherboard Aura / RGB controller internal HID nodes on ASUS
            var lower = productName.ToLowerInvariant();
            if (vid == AsusVid && (lower.Contains("aura led") || lower.Contains("mainboard") || lower.Contains("motherboard")))
                continue;

            int? batteryPercent = null;
            var chargeState = BatteryChargeState.Unknown;
            string protoTag = vid == AsusVid ? "ROG USB HID" : "Sony USB HID";
            string note = "USB 已连接（点击设备诊断查看 VID/PID）";

            if (vid == AsusVid)
            {
                var probe = TryProbeAsusRogBattery(group);
                if (probe.Percent.HasValue)
                {
                    batteryPercent = probe.Percent;
                    chargeState = probe.ChargeState;
                    protoTag = "ROG 2.4G HID";
                    note = "ROG 私有电量协议";
                }
            }

            var (brand, category) = PeripheralClassifier.Classify(productName, vid);
            if (vid == AsusVid && category == PeripheralCategory.Other)
                category = PeripheralCategory.Keyboard;
            if (vid == SonyVid && category == PeripheralCategory.Other)
                category = PeripheralCategory.Headset;

            bool looksWireless = lower.Contains("dongle") || lower.Contains("receiver") ||
                                 lower.Contains("2.4g") || lower.Contains("omni") ||
                                 lower.Contains("inzone") || lower.Contains("wireless") ||
                                 batteryPercent.HasValue;

            var key = $"vendor-{vid:X4}-{pid:X4}";
            results[key] = new PeripheralInfo
            {
                Id = key,
                Name = productName,
                Brand = string.IsNullOrEmpty(brand) ? defaultBrand : brand,
                Category = category,
                Connection = looksWireless ? ConnectionType.UsbDongle : ConnectionType.UsbWired,
                BatteryPercent = batteryPercent,
                ChargeState = chargeState,
                PowerState = DevicePowerState.Online,
                ProtocolTag = protoTag,
                VendorId = vid,
                ProductId = pid,
                DetailNote = note,
                LastUpdatedUtc = DateTime.UtcNow
            };

            diag.Add(new RawDeviceDiagnostic
            {
                Source = defaultBrand + " HID",
                Name = productName,
                HardwareId = $"VID_{vid:X4}&PID_{pid:X4}",
                Detail = $"Interfaces={group.Count()}, Battery={batteryPercent?.ToString() ?? "未直报(可走蓝牙或扩展协议)"}"
            });
        }
    }

    private static (int? Percent, BatteryChargeState ChargeState) TryProbeAsusRogBattery(IEnumerable<HidDevice> interfaces)
    {
        // Standard ASUS ROG wireless battery query over 65-byte vendor HID endpoint:
        // Command [ReportId=0x00, 0x12, 0x07] -> response [0x00, 0x12, 0x07, charging, level, ...]
        foreach (var dev in interfaces)
        {
            int outLen = dev.GetMaxOutputReportLength();
            int inLen = dev.GetMaxInputReportLength();
            if (outLen is < 64 or > 65 || inLen is < 64 or > 65)
                continue;

            try
            {
                using var stream = dev.Open();
                stream.ReadTimeout = 80;
                stream.WriteTimeout = 80;

                var req = new byte[outLen];
                req[0] = 0x00;
                req[1] = 0x12;
                req[2] = 0x07;
                stream.Write(req, 0, req.Length);

                var resp = new byte[inLen];
                int read = stream.Read(resp, 0, resp.Length);
                if (read >= 6 && resp[1] == 0x12 && resp[2] == 0x07)
                {
                    int pct = resp[4];
                    if (pct is >= 0 and <= 100)
                    {
                        var chg = resp[3] == 1 ? BatteryChargeState.Charging : BatteryChargeState.Discharging;
                        if (pct == 100 && chg == BatteryChargeState.Charging) chg = BatteryChargeState.Full;
                        return (pct, chg);
                    }
                }
            }
            catch
            {
                // Ignore non-matching interface
            }
        }
        return (null, BatteryChargeState.Unknown);
    }

    private static string SafeName(HidDevice dev)
    {
        try { return dev.GetProductName()?.Trim() ?? string.Empty; }
        catch { return string.Empty; }
    }
}
