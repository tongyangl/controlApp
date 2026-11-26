using System.Runtime.InteropServices;
using System.Text;
using PulseDeck.Models;

namespace PulseDeck.Services.Peripherals;

/// <summary>
/// Reads battery percentage for Bluetooth Classic (HFP/Hands-Free) and BLE devices
/// directly via Windows SetupAPI DEVPKEY_Bluetooth_Battery.
/// Covers Sony WH/WF headsets, ROG Bluetooth keyboards, Logitech Bluetooth mice, and BT controllers.
/// </summary>
public sealed class BluetoothBatteryProvider : IPeripheralProvider
{
    public string ProviderName => "Windows Bluetooth PnP";

    private readonly List<RawDeviceDiagnostic> _diagnostics = new();

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_ALLCLASSES = 0x00000004;

    private static readonly DEVPROPKEY DEVPKEY_Device_DeviceDesc = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 2);
    private static readonly DEVPROPKEY DEVPKEY_Device_FriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
    private static readonly DEVPROPKEY DEVPKEY_Device_InstanceId = new(new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"), 256);
    private static readonly DEVPROPKEY DEVPKEY_Device_ContainerId = new(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);
    private static readonly DEVPROPKEY DEVPKEY_Device_IsConnected = new(new Guid("83DA6326-97A6-4088-9453-A1923F573B29"), 15);
    private static readonly DEVPROPKEY DEVPKEY_Bluetooth_Battery = new(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);

    public Task<List<PeripheralInfo>> ScanAsync(CancellationToken ct)
    {
        return Task.Run(() => ScanInternal(ct), ct);
    }

    public List<RawDeviceDiagnostic> GetLastDiagnostics()
    {
        lock (_diagnostics)
        {
            return new List<RawDeviceDiagnostic>(_diagnostics);
        }
    }

    private List<PeripheralInfo> ScanInternal(CancellationToken ct)
    {
        var results = new Dictionary<string, PeripheralInfo>(StringComparer.OrdinalIgnoreCase);
        var diag = new List<RawDeviceDiagnostic>();

        IntPtr devInfoSet = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (devInfoSet == IntPtr.Zero || devInfoSet == new IntPtr(-1))
            return new List<PeripheralInfo>();

        try
        {
            var devInfoData = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            uint index = 0;

            while (!ct.IsCancellationRequested && SetupDiEnumDeviceInfo(devInfoSet, index, ref devInfoData))
            {
                index++;

                var instanceId = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_InstanceId);
                if (string.IsNullOrEmpty(instanceId))
                    continue;

                bool isBluetoothNode =
                    instanceId.StartsWith("BTH", StringComparison.OrdinalIgnoreCase) ||
                    instanceId.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase) ||
                    instanceId.Contains("BTHLE", StringComparison.OrdinalIgnoreCase);

                if (!isBluetoothNode)
                    continue;

                var battery = GetByteProperty(devInfoSet, ref devInfoData, DEVPKEY_Bluetooth_Battery);
                var friendlyName = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_FriendlyName);
                var desc = GetStringProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_DeviceDesc);
                var displayName = CleanBluetoothName(!string.IsNullOrWhiteSpace(friendlyName) ? friendlyName : desc);
                var isConnected = GetBoolProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_IsConnected) ?? true;

                if (battery.HasValue)
                {
                    diag.Add(new RawDeviceDiagnostic
                    {
                        Source = "Bluetooth PnP",
                        Name = displayName,
                        HardwareId = instanceId,
                        Detail = $"Battery={battery.Value}% | Connected={isConnected}"
                    });

                    if (battery.Value <= 100 && !string.IsNullOrWhiteSpace(displayName))
                    {
                        var containerId = GetGuidProperty(devInfoSet, ref devInfoData, DEVPKEY_Device_ContainerId);
                        var dedupKey = containerId.HasValue
                            ? $"bt-{containerId.Value:N}"
                            : $"bt-{displayName.ToLowerInvariant()}";

                        var (brand, category) = PeripheralClassifier.Classify(displayName);
                        var info = new PeripheralInfo
                        {
                            Id = dedupKey,
                            Name = displayName,
                            Brand = brand,
                            Category = category,
                            Connection = ConnectionType.Bluetooth,
                            BatteryPercent = battery.Value,
                            ChargeState = BatteryChargeState.Discharging,
                            PowerState = isConnected ? DevicePowerState.Online : DevicePowerState.Sleeping,
                            ProtocolTag = instanceId.Contains("BTHLE", StringComparison.OrdinalIgnoreCase)
                                ? "Bluetooth LE"
                                : "Bluetooth",
                            DetailNote = isConnected ? "Windows BT 电池服务" : "休眠 / 上次上报电量",
                            LastUpdatedUtc = DateTime.UtcNow
                        };

                        if (!results.TryGetValue(dedupKey, out var existing) ||
                            (info.PowerState == DevicePowerState.Online && existing.PowerState != DevicePowerState.Online))
                        {
                            results[dedupKey] = info;
                        }
                    }
                }
            }
        }
        catch
        {
            // Swallow SetupAPI edge cases safely
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfoSet);
        }

        lock (_diagnostics)
        {
            _diagnostics.Clear();
            _diagnostics.AddRange(diag);
        }

        return results.Values.ToList();
    }

    private static string CleanBluetoothName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var name = raw.Trim();
        string[] suffixes =
        {
            " Hands-Free AG", " Hands-Free", " Stereo", " Avrcp Transport",
            " Audio", " GATT Battery Service", " Battery Service", " LE"
        };
        foreach (var suffix in suffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                name = name[..^suffix.Length].Trim();
        }
        return name;
    }

    private static byte? GetByteProperty(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        var buffer = new byte[4];
        if (SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buffer, (uint)buffer.Length, out var required, 0) &&
            required >= 1)
        {
            return buffer[0];
        }
        return null;
    }

    private static bool? GetBoolProperty(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        var buffer = new byte[4];
        if (SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buffer, (uint)buffer.Length, out var required, 0) &&
            required >= 1)
        {
            return buffer[0] != 0;
        }
        return null;
    }

    private static Guid? GetGuidProperty(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        var buffer = new byte[16];
        if (SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buffer, (uint)buffer.Length, out var required, 0) &&
            required == 16)
        {
            return new Guid(buffer);
        }
        return null;
    }

    private static string? GetStringProperty(IntPtr set, ref SP_DEVINFO_DATA data, DEVPROPKEY key)
    {
        var buffer = new byte[512];
        if (SetupDiGetDevicePropertyW(set, ref data, ref key, out _, buffer, (uint)buffer.Length, out var required, 0) &&
            required > 2)
        {
            var len = (int)Math.Min(required, buffer.Length);
            return Encoding.Unicode.GetString(buffer, 0, len).TrimEnd('\0');
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;

        public DEVPROPKEY(Guid guid, uint propId)
        {
            fmtid = guid;
            pid = propId;
        }
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        IntPtr classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(
        IntPtr deviceInfoSet,
        uint memberIndex,
        ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDevicePropertyW(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        ref DEVPROPKEY propertyKey,
        out uint propertyType,
        byte[] propertyBuffer,
        uint propertyBufferSize,
        out uint requiredSize,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
}
