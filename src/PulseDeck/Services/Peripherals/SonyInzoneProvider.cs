using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;
using HidSharp;
using PulseDeck.Models;

namespace PulseDeck.Services.Peripherals;

/// <summary>
/// Native Sony INZONE HCI protocol provider supporting:
/// - USB Virtual Serial (CDC-ACM, 460800 baud, RTS+DTR): INZONE H9 / H7 (VID 0x054C, PID 0x0E53)
/// - USB Vendor HID (UsagePage 0xFF04, 64-byte Report ID 0x02): INZONE Buds / H5 / H9 II
/// Uses short-lived open/close polling on COM ports so it never permanently locks out INZONE Hub.
/// </summary>
public sealed class SonyInzoneProvider : IPeripheralProvider
{
    public string ProviderName => "Sony INZONE HCI";
    private readonly List<RawDeviceDiagnostic> _diagnostics = new();
    private readonly Dictionary<string, string> _cachedModelNames = new(StringComparer.OrdinalIgnoreCase);

    private const int SonyVid = 0x054C;
    private const ushort SonyKeyId = 0xC396;

    private const byte AddrPc = 0x01;
    private const byte AddrTransmitter = 0x02;
    private const byte AddrReceiver = 0x04;

    private const byte EventConnectStatus2Ghz = 0x01;
    private const byte EventModelInfo = 0x02;
    private const byte EventBatteryInfo = 0x04;

    private const byte TypeGet = 0x01;
    private const byte TypeRet = 0x10;

    internal static readonly HashSet<int> KnownInzonePids = new()
    {
        0x0DFD, 0x0E47, 0x0E53, 0x0EBF, 0x0EC2,
        0x0F80, 0x0F81, 0x0FA8, 0x0FC0, 0x0FC1
    };

    private ushort _nextTid = 1;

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

        // 1) Serial COM port channel (INZONE H9 / H7: VID_054C & PID_0E53)
        foreach (var (comPort, pid, pnpId) in FindSonyInzoneComPorts())
        {
            if (ct.IsCancellationRequested) break;
            var info = PollSerialDongle(comPort, pid, pnpId, diag);
            if (info is not null)
                results.Add(info);
        }

        // 2) Vendor HID 0xFF04 channel (INZONE Buds / H5 / H9 II)
        PollHidDongles(results, diag, ct);

        lock (_diagnostics)
        {
            _diagnostics.Clear();
            _diagnostics.AddRange(diag);
        }

        return results;
    }

    private PeripheralInfo? PollSerialDongle(string comPort, int pid, string pnpId, List<RawDeviceDiagnostic> diag)
    {
        try
        {
            using var port = new SerialPort(comPort, 460800, Parity.None, 8, StopBits.One)
            {
                DtrEnable = true,
                RtsEnable = true,
                ReadTimeout = 450,
                WriteTimeout = 450
            };

            port.Open();
            port.DiscardInBuffer();
            port.DiscardOutBuffer();

            // Check 2.4GHz link status on transmitter
            var linkParam = TransactSerial(port, AddrTransmitter, EventConnectStatus2Ghz);
            bool linked = linkParam is not null && linkParam.Length >= 1 && linkParam[0] == 0x01;

            string cacheKey = $"{comPort}-{pid:X4}";
            string modelName = _cachedModelNames.GetValueOrDefault(cacheKey)
                               ?? (pid == 0x0E53 ? "Sony INZONE H9 / H7" : $"Sony INZONE (0x{pid:X4})");

            if (!linked)
            {
                diag.Add(new RawDeviceDiagnostic
                {
                    Source = "Sony INZONE Serial",
                    Name = modelName,
                    HardwareId = $"VID_{SonyVid:X4}&PID_{pid:X4} ({comPort})",
                    Detail = "2.4GHz 接收器在线，耳机当前未开机或休眠"
                });

                return new PeripheralInfo
                {
                    Id = $"sony-inzone-{pid:X4}",
                    Name = modelName,
                    Brand = "Sony",
                    Category = PeripheralCategory.Headset,
                    Connection = ConnectionType.UsbDongle,
                    BatteryPercent = null,
                    ChargeState = BatteryChargeState.Unknown,
                    PowerState = DevicePowerState.Sleeping,
                    ProtocolTag = $"INZONE HCI ({comPort})",
                    VendorId = SonyVid,
                    ProductId = pid,
                    DetailNote = "接收器在线 · 耳机未连接",
                    LastUpdatedUtc = DateTime.UtcNow
                };
            }

            // Query ModelInfo once per session so H9 vs H7 is named accurately
            if (!_cachedModelNames.ContainsKey(cacheKey))
            {
                var modelParam = TransactSerial(port, AddrReceiver, EventModelInfo);
                if (modelParam is not null && modelParam.Length >= 1)
                {
                    modelName = ResolveModelName(modelParam[0], modelName);
                    _cachedModelNames[cacheKey] = modelName;
                }
            }

            // Query BatteryInfo from headset receiver
            var batParam = TransactSerial(port, AddrReceiver, EventBatteryInfo);
            int? percent = null;
            var chargeState = BatteryChargeState.Discharging;
            string detailNote = "2.4GHz 串口 HCI";

            if (batParam is not null && batParam.Length >= 2)
            {
                byte rawStatus = batParam[0];
                byte rawPct = batParam[1];
                if (rawPct <= 100)
                {
                    percent = rawPct;
                    chargeState = rawStatus == 0x01
                        ? (rawPct >= 100 ? BatteryChargeState.Full : BatteryChargeState.Charging)
                        : BatteryChargeState.Discharging;
                    detailNote = $"2.4GHz · {comPort} (Status=0x{rawStatus:X2})";
                }
            }

            diag.Add(new RawDeviceDiagnostic
            {
                Source = "Sony INZONE Serial",
                Name = modelName,
                HardwareId = $"VID_{SonyVid:X4}&PID_{pid:X4} ({comPort})",
                Detail = $"Link=Connected, Battery={percent?.ToString() ?? "N/A"}%, Charge={chargeState}, PnP={pnpId}"
            });

            return new PeripheralInfo
            {
                Id = $"sony-inzone-{pid:X4}",
                Name = modelName,
                Brand = "Sony",
                Category = PeripheralCategory.Headset,
                Connection = ConnectionType.UsbDongle,
                BatteryPercent = percent,
                ChargeState = chargeState,
                PowerState = DevicePowerState.Online,
                ProtocolTag = $"INZONE HCI · {comPort}",
                VendorId = SonyVid,
                ProductId = pid,
                DetailNote = detailNote,
                LastUpdatedUtc = DateTime.UtcNow
            };
        }
        catch (UnauthorizedAccessException)
        {
            diag.Add(new RawDeviceDiagnostic
            {
                Source = "Sony INZONE Serial",
                Name = "Sony INZONE H9 / H7",
                HardwareId = $"VID_{SonyVid:X4}&PID_{pid:X4} ({comPort})",
                Detail = $"{comPort} 正被 Sony INZONE Hub 占用（关闭 INZONE Hub 后即可自动读取电量）"
            });
            return null;
        }
        catch (Exception ex)
        {
            diag.Add(new RawDeviceDiagnostic
            {
                Source = "Sony INZONE Serial",
                Name = "Sony INZONE H9 / H7",
                HardwareId = $"VID_{SonyVid:X4}&PID_{pid:X4} ({comPort})",
                Detail = $"串口读取异常: {ex.Message}"
            });
            return null;
        }
    }

    private void PollHidDongles(List<PeripheralInfo> results, List<RawDeviceDiagnostic> diag, CancellationToken ct)
    {
        IEnumerable<HidDevice> devices;
        try
        {
            devices = DeviceList.Local.GetHidDevices(SonyVid);
        }
        catch
        {
            return;
        }

        foreach (var dev in devices)
        {
            if (ct.IsCancellationRequested) break;
            if (!KnownInzonePids.Contains(dev.ProductID)) continue;
            if (dev.GetMaxInputReportLength() != 64 || dev.GetMaxOutputReportLength() != 64) continue;

            // Check UsagePage 0xFF04 (INZONE Buds / H5 control collection)
            bool isControlCollection = false;
            try
            {
                var desc = dev.GetReportDescriptor();
                isControlCollection = desc.DeviceItems.Any(di => di.Usages.GetAllValues().Any(u => (u >> 16) == 0xFF04));
            }
            catch
            {
                continue;
            }

            if (!isControlCollection) continue;

            try
            {
                using var stream = dev.Open();
                stream.ReadTimeout = 400;
                stream.WriteTimeout = 400;

                var batParam = TransactHid(stream, AddrReceiver, EventBatteryInfo);
                if (batParam is null || batParam.Length < 2) continue;

                int? percent = null;
                var chargeState = BatteryChargeState.Discharging;
                string extra = "INZONE HID";

                if (batParam.Length >= 6)
                {
                    // Earbuds: [statusL, pctL, statusR, pctR, statusCase, pctCase]
                    int? left = batParam[1] <= 100 ? batParam[1] : null;
                    int? right = batParam[3] <= 100 ? batParam[3] : null;
                    int? box = batParam[5] <= 100 ? batParam[5] : null;
                    if (left.HasValue && right.HasValue) percent = Math.Min(left.Value, right.Value);
                    else percent = left ?? right ?? box;
                    extra = $"L:{left?.ToString() ?? "--"}% R:{right?.ToString() ?? "--"}% 仓:{box?.ToString() ?? "--"}%";
                }
                else if (batParam[1] <= 100)
                {
                    percent = batParam[1];
                    chargeState = batParam[0] == 0x01 ? BatteryChargeState.Charging : BatteryChargeState.Discharging;
                }

                string name = dev.ProductID == 0x0EC2 ? "Sony INZONE Buds" : $"Sony INZONE (0x{dev.ProductID:X4})";
                results.Add(new PeripheralInfo
                {
                    Id = $"sony-inzone-hid-{dev.ProductID:X4}",
                    Name = name,
                    Brand = "Sony",
                    Category = PeripheralCategory.Headset,
                    Connection = ConnectionType.UsbDongle,
                    BatteryPercent = percent,
                    ChargeState = chargeState,
                    PowerState = DevicePowerState.Online,
                    ProtocolTag = extra,
                    VendorId = SonyVid,
                    ProductId = dev.ProductID,
                    DetailNote = "INZONE HID 0xFF04",
                    LastUpdatedUtc = DateTime.UtcNow
                });

                diag.Add(new RawDeviceDiagnostic
                {
                    Source = "Sony INZONE HID",
                    Name = name,
                    HardwareId = $"VID_{SonyVid:X4}&PID_{dev.ProductID:X4}",
                    Detail = $"Battery={percent?.ToString() ?? "N/A"}% ({extra})"
                });
            }
            catch
            {
                // Ignore busy or inactive collection
            }
        }
    }

    private byte[]? TransactSerial(SerialPort port, byte destination, byte eventId)
    {
        ushort tid = _nextTid++;
        if (_nextTid > 0x7FFF) _nextTid = 1;

        var cmd = BuildCommandPacket(destination, eventId, TypeGet, tid);
        port.Write(cmd, 0, cmd.Length);

        var rx = new List<byte>(64);
        var buf = new byte[64];
        var deadline = DateTime.UtcNow.AddMilliseconds(420);

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                int avail = port.BytesToRead;
                if (avail > 0)
                {
                    int read = port.Read(buf, 0, Math.Min(buf.Length, avail));
                    for (int i = 0; i < read; i++) rx.Add(buf[i]);

                    var parsed = TryExtractMatchingEvent(rx, eventId, tid);
                    if (parsed is not null) return parsed;
                }
                else
                {
                    Thread.Sleep(15);
                }
            }
            catch (TimeoutException)
            {
                break;
            }
        }

        return null;
    }

    private byte[]? TransactHid(HidStream stream, byte destination, byte eventId)
    {
        ushort tid = _nextTid++;
        if (_nextTid > 0x7FFF) _nextTid = 1;

        var cmd = BuildCommandPacket(destination, eventId, TypeGet, tid);
        var report = new byte[64];
        report[0] = 0x02;
        report[1] = (byte)cmd.Length;
        Array.Copy(cmd, 0, report, 2, cmd.Length);
        stream.Write(report, 0, report.Length);

        var rx = new List<byte>(64);
        var inBuf = new byte[64];
        var deadline = DateTime.UtcNow.AddMilliseconds(400);

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                int read = stream.Read(inBuf, 0, inBuf.Length);
                if (read >= 2 && inBuf[0] == 0x02)
                {
                    int payloadLen = Math.Min((int)inBuf[1], read - 2);
                    for (int i = 0; i < payloadLen; i++) rx.Add(inBuf[2 + i]);

                    var parsed = TryExtractMatchingEvent(rx, eventId, tid);
                    if (parsed is not null) return parsed;
                }
            }
            catch (TimeoutException)
            {
                break;
            }
        }

        return null;
    }

    private static byte[] BuildCommandPacket(byte destination, byte eventId, byte eventType, ushort tid)
    {
        var pkt = new byte[12];
        pkt[0] = 0x01; // HCI Command
        pkt[1] = 0x00; // Opcode 0xFC00 LE
        pkt[2] = 0xFC;
        pkt[3] = 0x08; // Data length: 8 + 0
        pkt[4] = (byte)(SonyKeyId & 0xFF);
        pkt[5] = (byte)(SonyKeyId >> 8);
        pkt[6] = (byte)((destination << 4) | AddrPc);
        pkt[7] = eventId;
        pkt[8] = eventType;
        pkt[9] = (byte)(tid & 0xFF);
        pkt[10] = (byte)(tid >> 8);

        int sum = 0;
        for (int i = 4; i < 11; i++) sum += pkt[i];
        pkt[11] = (byte)(sum & 0xFF);
        return pkt;
    }

    private static byte[]? TryExtractMatchingEvent(List<byte> buffer, byte expectedEventId, ushort expectedTid)
    {
        while (buffer.Count >= 3)
        {
            // Resync to HCI Event start byte (0x04 0xFF)
            if (buffer[0] != 0x04 || buffer[1] != 0xFF)
            {
                buffer.RemoveAt(0);
                continue;
            }

            int totalLen = 3 + buffer[2];
            if (totalLen < 12)
            {
                buffer.RemoveAt(0);
                continue;
            }
            if (buffer.Count < totalLen)
                return null; // Wait for more bytes

            var frame = buffer.GetRange(0, totalLen);
            buffer.RemoveRange(0, totalLen);

            // Verify checksum (event header length = 3)
            int sum = 0;
            for (int i = 3; i < totalLen - 1; i++) sum += frame[i];
            if ((byte)(sum & 0xFF) != frame[totalLen - 1])
                continue;

            ushort keyId = (ushort)((frame[5] << 8) | frame[4]);
            if (keyId != SonyKeyId)
                continue;

            byte evId = frame[7];
            byte evType = frame[8];
            ushort tid = (ushort)((frame[10] << 8) | frame[9]);

            if (evId == expectedEventId && evType == TypeRet && tid == expectedTid)
            {
                int paramLen = totalLen - 12;
                var param = new byte[paramLen];
                for (int i = 0; i < paramLen; i++) param[i] = frame[11 + i];
                return param;
            }
        }
        return null;
    }

    private static List<(string ComPort, int Pid, string PnpId)> FindSonyInzoneComPorts()
    {
        var list = new List<(string, int, string)>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE PNPDeviceID LIKE 'USB%VID_054C%'");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = obj["Name"]?.ToString() ?? string.Empty;
                var pnpId = obj["PNPDeviceID"]?.ToString() ?? string.Empty;

                var comMatch = Regex.Match(name, @"\((COM\d+)\)", RegexOptions.IgnoreCase);
                if (!comMatch.Success) continue;

                var pidMatch = Regex.Match(pnpId, @"PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);
                int pid = pidMatch.Success ? Convert.ToInt32(pidMatch.Groups[1].Value, 16) : 0;

                list.Add((comMatch.Groups[1].Value.ToUpperInvariant(), pid, pnpId));
            }
        }
        catch
        {
            // Ignore WMI query issues
        }
        return list;
    }

    private static string ResolveModelName(byte modelId, string fallback) => modelId switch
    {
        0 => "Sony INZONE H9",
        1 => "Sony INZONE H7",
        2 => "Sony INZONE H5",
        4 => "Sony INZONE Buds",
        5 => "Sony INZONE H9 II",
        _ => fallback
    };
}
