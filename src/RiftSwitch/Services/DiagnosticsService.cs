using System.IO;
using System.Reflection;
using RiftSwitch.Models;
using RiftSwitch.Storage;

namespace RiftSwitch.Services;

public sealed record DiagnosticSummary(
    bool IsCustomDataDirectory,
    bool RiotClientFound,
    bool LeagueFound,
    bool RiotClientRunning,
    bool LcuRunning,
    bool ValorantRunning,
    string RiotSessionState,
    bool HotkeyConfigured,
    bool HotkeyRegistered,
    bool MainProfileEnabled,
    bool MainProfileCaptured,
    bool LeagueConfigReadOnly,
    int AccountCount);

public static class DiagnosticsService
{
    public static async Task<(DiagnosticSummary Summary, string AnonymizedReport)> CollectAsync(
        AppPaths paths,
        AppSettings settings,
        IReadOnlyList<AccountRecord> accounts,
        RiotClientAutomationService automation,
        LcuClientService lcuClient,
        LeagueSettingsSyncService leagueSettingsSync,
        GlobalHotkeyService? hotkeyService,
        CancellationToken cancellationToken = default)
    {
        var riotFound = !string.IsNullOrWhiteSpace(settings.RiotClientPath) && File.Exists(settings.RiotClientPath);
        var leagueFound = !string.IsNullOrWhiteSpace(settings.LeagueInstallPath) && Directory.Exists(settings.LeagueInstallPath);
        var lcuRunning = lcuClient.IsLeagueClientProcessRunning();
        var session = await automation.ProbeActiveSessionAsync(cancellationToken);
        var mainCaptured = leagueSettingsSync.HasCapturedMainProfile(accounts.FirstOrDefault(a => a.IsLeagueMain)?.Id);
        var configReadOnly = leagueSettingsSync.IsLeagueConfigReadOnly(settings.LeagueInstallPath);
        var hotkeyRegistered = hotkeyService?.IsRegistered ?? false;

        var summary = new DiagnosticSummary(
            IsCustomDataDirectory: paths.IsCustomDataDirectory,
            RiotClientFound: riotFound,
            LeagueFound: leagueFound,
            RiotClientRunning: session.IsRiotClientRunning,
            LcuRunning: lcuRunning,
            ValorantRunning: session.IsValorantRunning,
            RiotSessionState: session.SessionStateLabel,
            HotkeyConfigured: !string.IsNullOrWhiteSpace(settings.QuickSwitchHotkey),
            HotkeyRegistered: hotkeyRegistered,
            MainProfileEnabled: settings.SyncLeagueMainSettings,
            MainProfileCaptured: mainCaptured,
            LeagueConfigReadOnly: configReadOnly,
            AccountCount: accounts.Count);

        return (summary, BuildReport(summary));
    }

    // Only fixed labels, versions, flags and counts cross the clipboard/file boundary.
    internal static string BuildReport(DiagnosticSummary summary)
    {
        var session = summary.RiotSessionState switch
        {
            "NotRunning" or nameof(RiotSessionState.SignedOut) or
                nameof(RiotSessionState.SignedInKnown) or nameof(RiotSessionState.SignedInUnknown)
                => summary.RiotSessionState,
            _ => nameof(RiotSessionState.Unknown)
        };
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "unknown";

        return FormattableString.Invariant($"""
            === RiftSwitch Diagnostic Report ===
            RiftSwitch        : v{version}
            OS / Runtime      : Windows {Environment.OSVersion.Version} | .NET {Environment.Version}
            Custom DataDir    : {summary.IsCustomDataDirectory}
            Riot Client found : {summary.RiotClientFound}
            League found      : {summary.LeagueFound}
            Riot Client Proc  : {summary.RiotClientRunning}
            Riot Session      : {session}
            LCU Process       : {summary.LcuRunning}
            VALORANT Process  : {summary.ValorantRunning}
            Global Hotkey     : Configured={summary.HotkeyConfigured}, Registered={summary.HotkeyRegistered}
            Main LoL Sync     : Enabled={summary.MainProfileEnabled}, ProfileCaptured={summary.MainProfileCaptured}, ConfigReadOnly={summary.LeagueConfigReadOnly}
            Accounts          : Total={summary.AccountCount}
            """);
    }
}
