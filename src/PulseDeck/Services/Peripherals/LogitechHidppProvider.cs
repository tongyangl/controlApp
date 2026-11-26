using System.Text;
using HidSharp;
using PulseDeck.Models;

namespace PulseDeck.Services.Peripherals;

/// <summary>
/// Native Logitech HID++ 2.0 protocol implementation over Lightspeed / Bolt / Unifying receivers &amp; USB.
/// Supports Unified Battery (0x1004), Battery Voltage (0x1001 with Li-Po discharge curve), and Battery Status (0x1000).
/// </summary>
public sealed class LogitechHidppProvider : IPeripheralProvider
{
    public string ProviderName => "Logitech HID++ 2.0";
    private readonly List<RawDeviceDiagnostic> _diagnostics = new();

    private const int LogitechVid = 0x046D;
    private const byte ShortReportId = 0x10;
    private const byte LongReportId = 0x11;
    private const byte SoftwareId = 0x0A;

    private const ushort FeatureDeviceName = 0x0005;
    private const ushort FeatureBatteryStatus = 0x1000;
    private const ushort FeatureBatteryVoltage = 0x1001;
    private const ushort FeatureUnifiedBattery = 0x1004;

    // Standard Logitech Li-Po voltage (mV) to percentage curve
    private static readonly (int Mv, int Pct)[] VoltageCurve =
    {
        (4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60),
        (3811, 50), (3778, 40), (3751, 30), (3717, 20), (3671, 10),
        (3646, 5), (3500, 0)
    };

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

        IEnumerable<HidDevice> logiDevices;
        try
        {
            logiDevices = DeviceList.Local.GetHidDevices(LogitechVid);
        }
        catch
        {
            return new List<PeripheralInfo>();
        }

        foreach (var dev in logiDevices)
        {
            if (ct.IsCancellationRequested) break;

            int maxOut = dev.GetMaxOutputReportLength();
            int maxIn = dev.GetMaxInputReportLength();
            // HID++ long report interface is 20 bytes, short is 7 bytes
            if (maxOut < 7 || maxIn < 7) continue;
            if (maxOut != 20 && maxOut != 7) continue;

            bool useLong = maxOut >= 20 && maxIn >= 20;
            string productName = SafeProductName(dev);

            try
            {
                using var stream = dev.Open();
                stream.ReadTimeout = 110;
                stream.WriteTimeout = 110;

                // Try direct device (0xFF) and receiver paired slots (1..6)
                byte[] candidateSlots = useLong
                    ? new byte[] { 0xFF, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06 }
                    : new byte[] { 0xFF, 0x01, 0x02 };

                foreach (byte slot in candidateSlots)
                {
                    if (ct.IsCancellationRequested) break;

                    // Probe Unified Battery (0x1004) -> Battery Voltage (0x1001) -> Battery Status (0x1000)
                    byte? unifiedIdx = QueryFeatureIndex(stream, useLong, slot, FeatureUnifiedBattery);
                    byte? voltageIdx = unifiedIdx.HasValue ? null : QueryFeatureIndex(stream, useLong, slot, FeatureBatteryVoltage);
                    byte? statusIdx = (unifiedIdx.HasValue || voltageIdx.HasValue)
                        ? null
                        : QueryFeatureIndex(stream, useLong, slot, FeatureBatteryStatus);

                    if (!unifiedIdx.HasValue && !voltageIdx.HasValue && !statusIdx.HasValue)
                        continue;

                    int? percent = null;
                    int? voltageMv = null;
                    var chargeState = BatteryChargeState.Discharging;
                    string protoDetail = "HID++ 2.0";

                    if (unifiedIdx.HasValue)
                    {
                        var resp = SendAndReceive(stream, useLong, slot, unifiedIdx.Value, 0x01);
                        if (resp is not null && resp.Length >= 7)
                        {
                            percent = Math.Clamp((int)resp[4], 0, 100);
                            byte chg = resp[6];
                            chargeState = chg switch
                            {
                                1 or 2 => BatteryChargeState.Charging,
                                3 => BatteryChargeState.Full,
                                _ => BatteryChargeState.Discharging
                            };
                            protoDetail = "HID++ 2.0 Unified";
                        }
                    }
                    else if (voltageIdx.HasValue)
                    {
                        var resp = SendAndReceive(stream, useLong, slot, voltageIdx.Value, 0x00);
                        if (resp is not null && resp.Length >= 7)
                        {
                            int mv = (resp[4] << 8) | resp[5];
                            if (mv is >= 2500 and <= 4600)
                            {
                                voltageMv = mv;
                                percent = VoltageToPercent(mv);
                                byte flags = resp[6];
                                bool charging = (flags & 0x80) != 0;
                                bool fastCharge = (flags & 0x07) is 1 or 2;
                                bool full = (flags & 0x07) == 3;
                                chargeState = full
                                    ? BatteryChargeState.Full
                                    : ((charging || fastCharge) ? BatteryChargeState.Charging : BatteryChargeState.Discharging);
                                protoDetail = $"HID++ 2.0 ({mv}mV)";
                            }
                        }
                    }
                    else if (statusIdx.HasValue)
                    {
                        var resp = SendAndReceive(stream, useLong, slot, statusIdx.Value, 0x00);
                        if (resp is not null && resp.Length >= 7)
                        {
                            percent = Math.Clamp((int)resp[4], 0, 100);
                            chargeState = resp[6] switch
                            {
                                1 or 2 => BatteryChargeState.Charging,
                                3 => BatteryChargeState.Full,
                                _ => BatteryChargeState.Discharging
                            };
                            protoDetail = "HID++ 2.0 Status";
                        }
                    }

                    if (!percent.HasValue) continue;

                    string deviceName = QueryDeviceName(stream, useLong, slot) ?? productName;
                    if (string.IsNullOrWhiteSpace(deviceName) || deviceName.Contains("Receiver", StringComparison.OrdinalIgnoreCase))
                        deviceName = $"Logitech Wireless Device (Slot {slot})";

                    var (_, category) = PeripheralClassifier.Classify(deviceName, LogitechVid);
                    var key = $"logi-{dev.ProductID:X4}-s{slot}-{deviceName.ToLowerInvariant()}";

                    var info = new PeripheralInfo
                    {
                        Id = key,
                        Name = deviceName,
                        Brand = "Logitech",
                        Category = category,
                        Connection = slot == 0xFF && productName.Contains("USB", StringComparison.OrdinalIgnoreCase)
                            ? ConnectionType.UsbWired
                            : ConnectionType.Wireless24G,
                        BatteryPercent = percent,
                        VoltageMillivolts = voltageMv,
                        ChargeState = chargeState,
                        PowerState = DevicePowerState.Online,
                        ProtocolTag = protoDetail,
                        VendorId = LogitechVid,
                        ProductId = dev.ProductID,
                        DetailNote = slot == 0xFF ? "直连 / Lightspeed" : $"接收器通道 #{slot}",
                        LastUpdatedUtc = DateTime.UtcNow
                    };

                    results[key] = info;
                    diag.Add(new RawDeviceDiagnostic
                    {
                        Source = "Logitech HID++",
                        Name = deviceName,
                        HardwareId = $"VID_{LogitechVid:X4}&PID_{dev.ProductID:X4}",
                        Detail = $"Slot=0x{slot:X2}, Battery={percent}%, {protoDetail}, Charge={chargeState}"
                    });

                    // If 0xFF succeeded on a single-device receiver, stop scanning extra slots on same interface
                    if (slot == 0xFF) break;
                }
            }
            catch
            {
                // Device interface busy or not an active HID++ endpoint
            }
        }

        lock (_diagnostics)
        {
            _diagnostics.Clear();
            _diagnostics.AddRange(diag);
        }

        return results.Values.ToList();
    }

    private static byte? QueryFeatureIndex(HidStream stream, bool useLong, byte deviceIdx, ushort featureId)
    {
        var resp = SendAndReceive(
            stream, useLong, deviceIdx,
            featureIndex: 0x00,
            functionId: 0x00,
            p0: (byte)(featureId >> 8),
            p1: (byte)(featureId & 0xFF));

        if (resp is not null && resp.Length >= 5 && resp[4] != 0x00)
            return resp[4];

        return null;
    }

    private static string? QueryDeviceName(HidStream stream, bool useLong, byte deviceIdx)
    {
        try
        {
            var nameIdx = QueryFeatureIndex(stream, useLong, deviceIdx, FeatureDeviceName);
            if (!nameIdx.HasValue) return null;

            var lenResp = SendAndReceive(stream, useLong, deviceIdx, nameIdx.Value, 0x00);
            if (lenResp is null || lenResp.Length < 5) return null;
            int totalLen = Math.Clamp((int)lenResp[4], 1, 48);

            var sb = new StringBuilder();
            int offset = 0;
            int chunkSize = useLong ? 16 : 3;

            while (offset < totalLen)
            {
                var chunkResp = SendAndReceive(stream, useLong, deviceIdx, nameIdx.Value, 0x01, p0: (byte)offset);
                if (chunkResp is null || chunkResp.Length <= 4) break;

                int take = Math.Min(chunkSize, Math.Min(totalLen - offset, chunkResp.Length - 4));
                sb.Append(Encoding.ASCII.GetString(chunkResp, 4, take));
                offset += take;
            }

            return sb.ToString().Trim('\0', ' ');
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? SendAndReceive(
        HidStream stream,
        bool useLong,
        byte deviceIdx,
        byte featureIndex,
        byte functionId,
        byte p0 = 0,
        byte p1 = 0,
        byte p2 = 0)
    {
        int len = useLong ? 20 : 7;
        var req = new byte[len];
        req[0] = useLong ? LongReportId : ShortReportId;
        req[1] = deviceIdx;
        req[2] = featureIndex;
        req[3] = (byte)((functionId << 4) | (SoftwareId & 0x0F));
        req[4] = p0;
        req[5] = p1;
        req[6] = p2;

        try
        {
            stream.Write(req, 0, req.Length);

            var resp = new byte[len];
            for (int attempt = 0; attempt < 5; attempt++)
            {
                int read = stream.Read(resp, 0, resp.Length);
                if (read < 7) return null;

                // HID++ error frame (feature 0xFF or 0x8F)
                if (resp[2] == 0xFF || resp[2] == 0x8F)
                    return null;

                if (resp[1] == deviceIdx && resp[2] == featureIndex && (resp[3] & 0x0F) == SoftwareId)
                    return resp;
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    private static int VoltageToPercent(int mv)
    {
        if (mv >= VoltageCurve[0].Mv) return 100;
        if (mv <= VoltageCurve[^1].Mv) return 0;

        for (int i = 0; i < VoltageCurve.Length - 1; i++)
        {
            var high = VoltageCurve[i];
            var low = VoltageCurve[i + 1];
            if (mv <= high.Mv && mv >= low.Mv)
            {
                double ratio = (double)(mv - low.Mv) / (high.Mv - low.Mv);
                return (int)Math.Round(low.Pct + ratio * (high.Pct - low.Pct));
            }
        }
        return 50;
    }

    private static string SafeProductName(HidDevice dev)
    {
        try { return dev.GetProductName() ?? "Logitech Device"; }
        catch { return "Logitech Device"; }
    }
}
