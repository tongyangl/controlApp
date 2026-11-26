using HidSharp;
using PulseDeck.Models;

namespace PulseDeck.Services.Peripherals;

/// <summary>
/// Reads Sony PlayStation 5 DualSense / DualSense Edge / DualShock 4 battery level
/// over both USB wired and Bluetooth HID input reports.
/// </summary>
public sealed class DualSenseProvider : IPeripheralProvider
{
    public string ProviderName => "Sony DualSense HID";
    private readonly List<RawDeviceDiagnostic> _diagnostics = new();

    private const int SonyVid = 0x054C;
    private static readonly Dictionary<int, string> KnownPids = new()
    {
        [0x0CE6] = "PlayStation 5 DualSense",
        [0x0DF2] = "PlayStation 5 DualSense Edge",
        [0x05C4] = "PlayStation DualShock 4",
        [0x09CC] = "PlayStation DualShock 4 v2"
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
        var results = new List<PeripheralInfo>();
        var diag = new List<RawDeviceDiagnostic>();

        IEnumerable<HidDevice> devices;
        try
        {
            devices = DeviceList.Local.GetHidDevices(SonyVid);
        }
        catch
        {
            return results;
        }

        foreach (var dev in devices)
        {
            if (ct.IsCancellationRequested) break;
            if (!KnownPids.TryGetValue(dev.ProductID, out var friendlyName))
                continue;

            bool isDualSense = dev.ProductID is 0x0CE6 or 0x0DF2;
            int maxInput = dev.GetMaxInputReportLength();
            if (maxInput < 64) continue;

            try
            {
                using var stream = dev.Open();
                stream.ReadTimeout = 280;

                bool isBluetooth = maxInput >= 78;
                if (isBluetooth && isDualSense)
                {
                    // Reading Feature Report 0x05 prompts DualSense over BT to switch to full 0x31 report
                    try
                    {
                        var feat = new byte[41];
                        feat[0] = 0x05;
                        stream.GetFeature(feat);
                    }
                    catch
                    {
                        // Ignore if already in full mode
                    }
                }

                var buf = new byte[maxInput];
                int read = stream.Read(buf, 0, buf.Length);
                if (read <= 0) continue;

                int? percent = null;
                var chargeState = BatteryChargeState.Discharging;
                var conn = isBluetooth ? ConnectionType.Bluetooth : ConnectionType.UsbWired;

                if (isDualSense)
                {
                    int batteryByteIndex = buf[0] switch
                    {
                        0x01 when read > 53 => 53,
                        0x31 when read > 54 => 54,
                        _ => -1
                    };

                    if (batteryByteIndex >= 0)
                    {
                        byte statusByte = buf[batteryByteIndex];
                        int rawLevel = statusByte & 0x0F;
                        int rawState = (statusByte >> 4) & 0x0F;

                        percent = Math.Clamp(rawLevel * 10 + 5, 5, 100);
                        chargeState = rawState switch
                        {
                            0x01 => BatteryChargeState.Charging,
                            0x02 => BatteryChargeState.Full,
                            _ => BatteryChargeState.Discharging
                        };
                        if (chargeState == BatteryChargeState.Full) percent = 100;
                    }
                }
                else
                {
                    // DualShock 4
                    int idx = buf[0] == 0x11 && read > 32 ? 32 : (buf[0] == 0x01 && read > 30 ? 30 : -1);
                    if (idx >= 0)
                    {
                        byte b = buf[idx];
                        bool cable = (b & 0x10) != 0;
                        int level = b & 0x0F;
                        percent = Math.Clamp(cable ? level * 10 : level * 10 + 5, 0, 100);
                        chargeState = cable
                            ? (level >= 10 ? BatteryChargeState.Full : BatteryChargeState.Charging)
                            : BatteryChargeState.Discharging;
                    }
                }

                var info = new PeripheralInfo
                {
                    Id = $"sony-pad-{dev.ProductID:X4}-{Math.Abs(dev.DevicePath.GetHashCode()):X}",
                    Name = friendlyName,
                    Brand = "Sony",
                    Category = PeripheralCategory.Gamepad,
                    Connection = conn,
                    BatteryPercent = percent,
                    ChargeState = chargeState,
                    PowerState = DevicePowerState.Online,
                    ProtocolTag = isBluetooth ? "BT HID 0x31" : "USB HID",
                    VendorId = SonyVid,
                    ProductId = dev.ProductID,
                    DetailNote = percent.HasValue ? "PS5 原生 HID 报告" : "已连接（等待完整报告）",
                    LastUpdatedUtc = DateTime.UtcNow
                };

                results.Add(info);
                diag.Add(new RawDeviceDiagnostic
                {
                    Source = "DualSense HID",
                    Name = friendlyName,
                    HardwareId = $"VID_{SonyVid:X4}&PID_{dev.ProductID:X4}",
                    Detail = $"ReportId=0x{buf[0]:X2}, Len={read}, Battery={percent?.ToString() ?? "N/A"}%, Charge={chargeState}"
                });
            }
            catch (Exception ex)
            {
                diag.Add(new RawDeviceDiagnostic
                {
                    Source = "DualSense HID",
                    Name = friendlyName,
                    HardwareId = $"VID_{SonyVid:X4}&PID_{dev.ProductID:X4}",
                    Detail = $"Read skipped: {ex.Message}"
                });
            }
        }

        lock (_diagnostics)
        {
            _diagnostics.Clear();
            _diagnostics.AddRange(diag);
        }

        return results;
    }
}
