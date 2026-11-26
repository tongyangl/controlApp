using System.Text.Json.Serialization;

namespace PulseDeck.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OverlayAnchor
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OverlayLayoutMode
{
    Detailed,
    Compact
}

public sealed class AppSettings
{
    public bool AutoShowOverlayInGame { get; set; } = true;
    public OverlayAnchor OverlayPosition { get; set; } = OverlayAnchor.TopLeft;
    public OverlayLayoutMode OverlayLayout { get; set; } = OverlayLayoutMode.Detailed;
    public double OverlayOpacity { get; set; } = 0.88;
    public double OverlayScale { get; set; } = 1.0;

    public bool ShowFps { get; set; } = true;
    public bool ShowFrametimeGraph { get; set; } = true;
    public bool ShowCpu { get; set; } = true;
    public bool ShowGpu { get; set; } = true;
    public bool ShowRam { get; set; } = true;

    public bool LowBatteryAlertEnabled { get; set; } = true;
    public int LowBatteryThreshold { get; set; } = 20;

    public bool EnableDeepCpuSensors { get; set; } = false;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool LaunchOnStartup { get; set; } = false;

    // Desktop peripheral battery widget settings
    public bool ShowDesktopWidget { get; set; } = true;
    public bool WidgetTopmost { get; set; } = false;
    public bool WidgetLocked { get; set; } = false;
    public bool WidgetCompactHorizontal { get; set; } = false;
    public bool WidgetHideInGame { get; set; } = true;
    public double WidgetOpacity { get; set; } = 0.88;
    public double? WidgetLeft { get; set; }
    public double? WidgetTop { get; set; }

    public List<string> GameWhitelist { get; set; } = new()
    {
        "Cyberpunk2077", "eldenring", "cs2", "VALORANT-Win64-Shipping",
        "League of Legends", "YuanShen", "StarRail", "BlackMythWukong",
        "GTA5", "RDR2", "NarakaBladepoint", "DeltaForceClient-Win64-Shipping",
        "b1-Win64-Shipping", "Wuthering Waves"
    };

    public List<string> ProcessBlacklist { get; set; } = new()
    {
        "explorer", "chrome", "msedge", "firefox", "Code", "devenv",
        "PulseDeck", "Taskmgr", "ApplicationFrameHost", "SearchHost",
        "ShellExperienceHost", "StartMenuExperienceHost", "LockApp",
        "PotPlayerMini64", "vlc", "Weixin", "QQ", "WindowsTerminal",
        "powershell", "pwsh", "cmd", "msiexec", "Antigravity"
    };
}
