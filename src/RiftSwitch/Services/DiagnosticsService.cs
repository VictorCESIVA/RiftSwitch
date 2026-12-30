using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Storage;

namespace RiftSwitch.Services;

public sealed record DiagnosticSummary(
    bool RiotClientFound,
    bool LeagueFound,
    bool RiotClientRunning,
    bool LcuRunning,
    bool ValorantRunning,
    string RiotSessionState,
    bool HotkeyRegistered,
    string HotkeyText,
    bool MainProfileCaptured,
    bool LeagueConfigReadOnly,
    int AccountCount);

/// <summary>
/// Collects installation, process, hotkey, and log diagnostics with strict scrubbing of all sensitive user identifiers.
/// </summary>
public static partial class DiagnosticsService
{
    [GeneratedRegex(@"(?i)([A-Z]:\\Users\\)[^\\/\r\n\""]+")]
    private static partial Regex WindowsUserPathRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]*\b")]
    private static partial Regex JwtTokenRegex();

    [GeneratedRegex(@"(?i)\bBasic\s+[A-Za-z0-9+/=]{8,}")]
    private static partial Regex BasicAuthRegex();

    [GeneratedRegex(@"\bRGAPI-[A-Za-z0-9-]{8,}\b", RegexOptions.IgnoreCase)]
    private static partial Regex RiotApiKeyRegex();

    public static string AnonymizeText(string? text, IEnumerable<string> sensitiveTokens)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = WindowsUserPathRegex().Replace(text, "$1<REDACTED>");
        result = JwtTokenRegex().Replace(result, "<REDACTED_JWT>");
        result = BasicAuthRegex().Replace(result, "Basic <REDACTED>");
        result = RiotApiKeyRegex().Replace(result, "RGAPI-<REDACTED>");

        var orderedTokens = sensitiveTokens
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Where(t => t.Length >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(t => t.Length);

        foreach (var token in orderedTokens)
        {
            result = result.Replace(token, "<REDACTED>", StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    public static async Task<(DiagnosticSummary Summary, string AnonymizedReport)> CollectAsync(
        AppPaths paths,
        AppSettings settings,
        IReadOnlyList<AccountRecord> accounts,
        ISecretProtector protector,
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
        var hotkeyText = string.IsNullOrWhiteSpace(settings.QuickSwitchHotkey) ? "(disabled)" : settings.QuickSwitchHotkey;

        var summary = new DiagnosticSummary(
            RiotClientFound: riotFound,
            LeagueFound: leagueFound,
            RiotClientRunning: session.IsRiotClientRunning,
            LcuRunning: lcuRunning,
            ValorantRunning: session.IsValorantRunning,
            RiotSessionState: session.SessionStateLabel,
            HotkeyRegistered: hotkeyRegistered,
            HotkeyText: hotkeyText,
            MainProfileCaptured: mainCaptured,
            LeagueConfigReadOnly: configReadOnly,
            AccountCount: accounts.Count);

        var sensitive = CollectSensitiveTokens(accounts, settings, protector, session);
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.5.0";

        var sb = new StringBuilder();
        sb.AppendLine("=== RiftSwitch Diagnostic Report (Anonymized) ===");
        sb.AppendLine($"Generated UTC     : {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine($"RiftSwitch        : v{version}");
        sb.AppendLine($"OS / Runtime      : {Environment.OSVersion.VersionString} | .NET {Environment.Version}");
        sb.AppendLine($"Language          : {settings.Language}");
        sb.AppendLine($"Custom DataDir    : {paths.IsCustomDataDirectory}");
        sb.AppendLine($"RiotClientPath    : {(riotFound ? "Found" : "Missing")} ({AnonymizeText(settings.RiotClientPath, sensitive)})");
        sb.AppendLine($"LeagueInstallPath : {(leagueFound ? "Found" : "Missing")} ({AnonymizeText(settings.LeagueInstallPath, sensitive)})");
        sb.AppendLine($"Riot Client Proc  : {summary.RiotClientRunning}");
        sb.AppendLine($"Riot Session      : {summary.RiotSessionState}");
        sb.AppendLine($"LCU Process       : {summary.LcuRunning}");
        sb.AppendLine($"VALORANT Process  : {summary.ValorantRunning}");
        sb.AppendLine($"Global Hotkey     : {hotkeyText} (Registered={hotkeyRegistered})");
        sb.AppendLine($"Main LoL Sync     : Enabled={settings.SyncLeagueMainSettings}, ProfileCaptured={mainCaptured}, ConfigReadOnly={configReadOnly}");
        sb.AppendLine($"Accounts          : Total={accounts.Count}, MultiGame={accounts.Count(a => a.IsMultiGame)}, Favorites={accounts.Count(a => a.IsFavorite)}");
        sb.AppendLine();

        AppendAnonymizedLogTail(sb, "last-login.log", paths.DiagnosticLogPath, sensitive);
        AppendAnonymizedLogTail(sb, "crash.log", paths.CrashLogPath, sensitive);

        var report = AnonymizeText(sb.ToString(), sensitive);
        return (summary, report);
    }

    private static List<string> CollectSensitiveTokens(
        IReadOnlyList<AccountRecord> accounts,
        AppSettings settings,
        ISecretProtector protector,
        ActiveRiotSessionSnapshot session)
    {
        var tokens = new List<string>
        {
            Environment.UserName,
            Environment.MachineName
        };

        if (!string.IsNullOrWhiteSpace(session.Username))
        {
            tokens.Add(session.Username);
        }

        if (!string.IsNullOrWhiteSpace(session.RiotId))
        {
            tokens.Add(session.RiotId);
            if (LoLRegionMetadata.TrySplitRiotId(session.RiotId, out var sGn, out _))
            {
                tokens.Add(sGn);
            }
        }

        if (!string.IsNullOrWhiteSpace(settings.ProtectedRiotApiKeyBase64) &&
            protector.TryUnprotect(settings.ProtectedRiotApiKeyBase64, out var apiKey, out _) &&
            !string.IsNullOrWhiteSpace(apiKey))
        {
            tokens.Add(apiKey);
        }

        foreach (var account in accounts)
        {
            if (!string.IsNullOrWhiteSpace(account.Username)) tokens.Add(account.Username);
            if (!string.IsNullOrWhiteSpace(account.Alias)) tokens.Add(account.Alias);
            if (!string.IsNullOrWhiteSpace(account.RiotId))
            {
                tokens.Add(account.RiotId);
                if (LoLRegionMetadata.TrySplitRiotId(account.RiotId, out var gn, out _))
                {
                    tokens.Add(gn);
                }
            }
            if (!string.IsNullOrWhiteSpace(account.Note)) tokens.Add(account.Note);
        }

        return tokens;
    }

    private static void AppendAnonymizedLogTail(
        StringBuilder sb,
        string label,
        string filePath,
        IReadOnlyCollection<string> sensitiveTokens)
    {
        sb.AppendLine($"--- {label} (tail) ---");
        if (!File.Exists(filePath))
        {
            sb.AppendLine("(none)");
            sb.AppendLine();
            return;
        }

        try
        {
            var lines = File.ReadLines(filePath).TakeLast(80);
            foreach (var line in lines)
            {
                sb.AppendLine(AnonymizeText(line, sensitiveTokens));
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"(error reading log: {ex.Message})");
        }

        sb.AppendLine();
    }
}
