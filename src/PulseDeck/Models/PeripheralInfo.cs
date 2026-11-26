using System.Text.Json.Serialization;

namespace PulseDeck.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PeripheralCategory
{
    Mouse,
    Keyboard,
    Headset,
    Gamepad,
    Other
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConnectionType
{
    Wireless24G,
    Bluetooth,
    UsbWired,
    UsbDongle,
    Unknown
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BatteryChargeState
{
    Unknown,
    Discharging,
    Charging,
    Full
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DevicePowerState
{
    Online,
    Sleeping,
    Offline
}

public sealed class PeripheralInfo
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Brand { get; set; } = "Generic";
    public PeripheralCategory Category { get; set; } = PeripheralCategory.Other;
    public ConnectionType Connection { get; set; } = ConnectionType.Unknown;
    public int? BatteryPercent { get; set; }
    public int? VoltageMillivolts { get; set; }
    public BatteryChargeState ChargeState { get; set; } = BatteryChargeState.Unknown;
    public DevicePowerState PowerState { get; set; } = DevicePowerState.Online;
    public string ProtocolTag { get; set; } = string.Empty;
    public string EstimatedRemaining { get; set; } = string.Empty;
    public string DetailNote { get; set; } = string.Empty;
    public int? VendorId { get; set; }
    public int? ProductId { get; set; }
    public List<int> BatteryHistory { get; set; } = new();
    public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class RawDeviceDiagnostic
{
    public string Source { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string HardwareId { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
}
