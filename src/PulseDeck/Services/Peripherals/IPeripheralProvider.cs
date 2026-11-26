using PulseDeck.Models;

namespace PulseDeck.Services.Peripherals;

public interface IPeripheralProvider
{
    string ProviderName { get; }
    Task<List<PeripheralInfo>> ScanAsync(CancellationToken ct);
    List<RawDeviceDiagnostic> GetLastDiagnostics();
}

internal static class PeripheralClassifier
{
    public static (string Brand, PeripheralCategory Category) Classify(string name, int? vid = null)
    {
        var lower = (name ?? string.Empty).ToLowerInvariant();

        string brand = vid switch
        {
            0x046D => "Logitech",
            0x0B05 => "ASUS ROG",
            0x054C => "Sony",
            0x045E => "Xbox",
            0x1532 => "Razer",
            0x1038 => "SteelSeries",
            _ => DetectBrandFromName(lower)
        };

        var category = DetectCategoryFromName(lower, brand);
        return (brand, category);
    }

    private static string DetectBrandFromName(string lower)
    {
        if (lower.Contains("logi") || lower.Contains("g pro") || lower.Contains("superlight") ||
            lower.Contains("g502") || lower.Contains("g304") || lower.Contains("g915") || lower.Contains("mx master"))
            return "Logitech";
        if (lower.Contains("rog") || lower.Contains("asus") || lower.Contains("azoth") ||
            lower.Contains("falchion") || lower.Contains("strix") || lower.Contains("scope"))
            return "ASUS ROG";
        if (lower.Contains("sony") || lower.Contains("wh-1000") || lower.Contains("wf-1000") ||
            lower.Contains("inzone") || lower.Contains("dualsense") || lower.Contains("dualshock"))
            return "Sony";
        if (lower.Contains("xbox"))
            return "Xbox";
        if (lower.Contains("razer") || lower.Contains("viper") || lower.Contains("deathadder"))
            return "Razer";
        if (lower.Contains("steelseries") || lower.Contains("arctis"))
            return "SteelSeries";
        if (lower.Contains("keychron") || lower.Contains("wooting"))
            return "Custom KB";
        return "Peripheral";
    }

    private static PeripheralCategory DetectCategoryFromName(string lower, string brand)
    {
        if (lower.Contains("dualsense") || lower.Contains("dualshock") || lower.Contains("xbox") ||
            lower.Contains("controller") || lower.Contains("gamepad") || lower.Contains("手柄"))
            return PeripheralCategory.Gamepad;

        if (lower.Contains("headset") || lower.Contains("headphone") || lower.Contains("wh-1000") ||
            lower.Contains("wf-1000") || lower.Contains("inzone") || lower.Contains("arctis") ||
            lower.Contains("airpods") || lower.Contains("buds") || lower.Contains("audio") ||
            lower.Contains("耳机") || lower.Contains("earbud"))
            return PeripheralCategory.Headset;

        if (lower.Contains("keyboard") || lower.Contains("azoth") || lower.Contains("falchion") ||
            lower.Contains("scope") || lower.Contains("claymore") || lower.Contains("keychron") ||
            lower.Contains("g915") || lower.Contains("键盘") || lower.Contains("kb"))
            return PeripheralCategory.Keyboard;

        if (lower.Contains("mouse") || lower.Contains("superlight") || lower.Contains("g pro") ||
            lower.Contains("g502") || lower.Contains("g304") || lower.Contains("mx master") ||
            lower.Contains("mx anywhere") || lower.Contains("viper") || lower.Contains("deathadder") ||
            lower.Contains("鼠标"))
            return PeripheralCategory.Mouse;

        if (brand == "Xbox") return PeripheralCategory.Gamepad;
        if (brand == "Sony") return PeripheralCategory.Headset;
        if (brand == "ASUS ROG") return PeripheralCategory.Keyboard;
        if (brand == "Logitech") return PeripheralCategory.Mouse;

        return PeripheralCategory.Other;
    }
}
