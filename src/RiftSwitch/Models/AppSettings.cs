namespace RiftSwitch.Models;

/// <summary>
/// User application preferences persisted in %APPDATA%\RiftSwitch\settings.json.
/// </summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "auto";
    public bool StartWithWindows { get; set; }
    public bool AutoUpdateEnabled { get; set; } = true;
    public string RiotClientPath { get; set; } = string.Empty;
    public string LeagueInstallPath { get; set; } = string.Empty;
    public string ProtectedRiotApiKeyBase64 { get; set; } = string.Empty;
    public bool TrayBalloonShown { get; set; }
    public string SortMode { get; set; } = "custom";
    public double WindowWidth { get; set; } = 840;
    public double WindowHeight { get; set; } = 680;
    public bool StreamerModeEnabled { get; set; }
    public string QuickSwitchHotkey { get; set; } = "Ctrl+Alt+R";
    public bool SyncLeagueMainSettings { get; set; }

    public AppSettings Clone() => new()
    {
        Language = Language,
        StartWithWindows = StartWithWindows,
        AutoUpdateEnabled = AutoUpdateEnabled,
        RiotClientPath = RiotClientPath,
        LeagueInstallPath = LeagueInstallPath,
        ProtectedRiotApiKeyBase64 = ProtectedRiotApiKeyBase64,
        TrayBalloonShown = TrayBalloonShown,
        SortMode = SortMode,
        WindowWidth = WindowWidth,
        WindowHeight = WindowHeight,
        StreamerModeEnabled = StreamerModeEnabled,
        QuickSwitchHotkey = QuickSwitchHotkey,
        SyncLeagueMainSettings = SyncLeagueMainSettings
    };
}
