using System.Runtime.InteropServices;
using PulseDeck.Models;

namespace PulseDeck.Services.Peripherals;

/// <summary>
/// Reads Xbox Wireless / Wired / Bluetooth controller battery via native Windows XInput API.
/// </summary>
public sealed class XboxGamepadProvider : IPeripheralProvider
{
    public string ProviderName => "Xbox XInput";
    private readonly List<RawDeviceDiagnostic> _diagnostics = new();

    private const byte BATTERY_DEVTYPE_GAMEPAD = 0x00;
    private const byte BATTERY_TYPE_DISCONNECTED = 0x00;
    private const byte BATTERY_TYPE_WIRED = 0x01;
    private const byte BATTERY_TYPE_ALKALINE = 0x02;
    private const byte BATTERY_TYPE_NIMH = 0x03;

    private const byte BATTERY_LEVEL_EMPTY = 0x00;
    private const byte BATTERY_LEVEL_LOW = 0x01;
    private const byte BATTERY_LEVEL_MEDIUM = 0x02;
    private const byte BATTERY_LEVEL_FULL = 0x03;

    public Task<List<PeripheralInfo>> ScanAsync(CancellationToken ct)
    {
        return Task.Run(ScanInternal, ct);
    }

    public List<RawDeviceDiagnostic> GetLastDiagnostics()
    {
        lock (_diagnostics) return new List<RawDeviceDiagnostic>(_diagnostics);
    }

    private List<PeripheralInfo> ScanInternal()
    {
        var results = new List<PeripheralInfo>();
        var diag = new List<RawDeviceDiagnostic>();

        for (uint slot = 0; slot < 4; slot++)
        {
            try
            {
                if (XInputGetState(slot, out _) != 0)
                    continue;

                if (XInputGetBatteryInformation(slot, BATTERY_DEVTYPE_GAMEPAD, out var info) != 0)
                    continue;

                if (info.BatteryType == BATTERY_TYPE_DISCONNECTED)
                    continue;

                int percent;
                BatteryChargeState chargeState;
                ConnectionType conn;
                string tag;

                if (info.BatteryType == BATTERY_TYPE_WIRED)
                {
                    percent = 100;
                    chargeState = BatteryChargeState.Full;
                    conn = ConnectionType.UsbWired;
                    tag = "USB 有线供电";
                }
                else
                {
                    percent = info.BatteryLevel switch
                    {
                        BATTERY_LEVEL_EMPTY => 5,
                        BATTERY_LEVEL_LOW => 25,
                        BATTERY_LEVEL_MEDIUM => 65,
                        BATTERY_LEVEL_FULL => 95,
                        _ => 50
                    };
                    chargeState = BatteryChargeState.Discharging;
                    conn = ConnectionType.Wireless24G;
                    tag = info.BatteryType switch
                    {
                        BATTERY_TYPE_ALKALINE => "XInput · 碱性电池",
                        BATTERY_TYPE_NIMH => "XInput · 充电电池",
                        _ => "XInput Wireless"
                    };
                }

                var name = slot == 0 ? "Xbox Wireless Controller" : $"Xbox Controller #{slot + 1}";
                results.Add(new PeripheralInfo
                {
                    Id = $"xbox-xinput-{slot}",
                    Name = name,
                    Brand = "Xbox",
                    Category = PeripheralCategory.Gamepad,
                    Connection = conn,
                    BatteryPercent = percent,
                    ChargeState = chargeState,
                    PowerState = DevicePowerState.Online,
                    ProtocolTag = tag,
                    DetailNote = $"XInput Slot #{slot + 1}",
                    LastUpdatedUtc = DateTime.UtcNow
                });

                diag.Add(new RawDeviceDiagnostic
                {
                    Source = "XInput",
                    Name = name,
                    HardwareId = $"XINPUT_SLOT_{slot}",
                    Detail = $"Type={info.BatteryType}, Level={info.BatteryLevel} ({percent}%)"
                });
            }
            catch
            {
                // xinput1_4 unavailable
                break;
            }
        }

        lock (_diagnostics)
        {
            _diagnostics.Clear();
            _diagnostics.AddRange(diag);
        }

        return results;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_BATTERY_INFORMATION
    {
        public byte BatteryType;
        public byte BatteryLevel;
    }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetState(uint dwUserIndex, out XINPUT_STATE pState);

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetBatteryInformation(
        uint dwUserIndex,
        byte devType,
        out XINPUT_BATTERY_INFORMATION pBatteryInformation);
}
