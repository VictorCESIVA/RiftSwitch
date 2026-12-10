using System.IO;
using System.Text.Json;

namespace RiftSwitch.Services;

public sealed record RiotInstallPaths(string? RiotClientServicesPath, string? LeagueInstallDirectory);

/// <summary>
/// Auto-detects RiotClientServices.exe and League of Legends install folders.
/// </summary>
public static class RiotInstallLocator
{
    public const string DefaultInstallsJsonPath = @"C:\ProgramData\Riot Games\RiotClientInstalls.json";

    public static RiotInstallPaths Detect(string? installsJsonPath = null)
    {
        string? riotClientPath = null;
        string? leagueDir = null;

        var jsonPath = string.IsNullOrWhiteSpace(installsJsonPath) ? DefaultInstallsJsonPath : installsJsonPath;
        if (File.Exists(jsonPath))
        {
            try
            {
                var json = File.ReadAllText(jsonPath);
                (riotClientPath, leagueDir) = ParseInstallsJson(json, File.Exists);
            }
            catch
            {
                // Ignore malformed JSON and fall back to standard directories.
            }
        }

        if (string.IsNullOrWhiteSpace(riotClientPath) || !File.Exists(riotClientPath))
        {
            riotClientPath = FindFirstExistingFile(
            [
                @"C:\Riot Games\Riot Client\RiotClientServices.exe",
                @"D:\Riot Games\Riot Client\RiotClientServices.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Riot Games", "Riot Client", "RiotClientServices.exe")
            ]);
        }

        if (string.IsNullOrWhiteSpace(leagueDir) || !Directory.Exists(leagueDir))
        {
            leagueDir = FindFirstExistingDirectory(
            [
                @"C:\Riot Games\League of Legends",
                @"D:\Riot Games\League of Legends",
                @"C:\Program Files\Riot Games\League of Legends"
            ]);
        }

        return new RiotInstallPaths(riotClientPath, leagueDir);
    }

    public static RiotInstallPaths ParseInstallsJson(string json) => ParseInstallsJson(json, _ => true);

    private static RiotInstallPaths ParseInstallsJson(string json, Func<string, bool> isClientPathValid)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new RiotInstallPaths(null, null);
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string? GetClientPath(JsonElement value)
        {
            var path = value.ValueKind == JsonValueKind.String ? NormalizePath(value.GetString()) : null;
            return path is not null && isClientPathValid(path) ? path : null;
        }

        root.TryGetProperty("rc_live", out var rcLive);
        root.TryGetProperty("rc_default", out var rcDefault);
        var riotClient = GetClientPath(rcLive) ?? GetClientPath(rcDefault);

        string? leagueDir = null;
        string? associatedLeagueClient = null;
        string? associatedValorantClient = null;
        if (root.TryGetProperty("associated_client", out var assoc) && assoc.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in assoc.EnumerateObject())
            {
                if (prop.Name.Contains("League of Legends", StringComparison.OrdinalIgnoreCase))
                {
                    leagueDir ??= NormalizeDirectory(prop.Name);
                    associatedLeagueClient ??= GetClientPath(prop.Value);
                }
                else if (prop.Name.Contains("VALORANT", StringComparison.OrdinalIgnoreCase))
                {
                    associatedValorantClient ??= GetClientPath(prop.Value);
                }
            }
        }

        return new RiotInstallPaths(riotClient ?? associatedLeagueClient ?? associatedValorantClient, leagueDir);
    }

    private static string? NormalizePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return raw.Replace('/', Path.DirectorySeparatorChar).Trim();
    }

    private static string? NormalizeDirectory(string? raw)
    {
        var normalized = NormalizePath(raw);
        return normalized?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static string? FindFirstExistingFile(IEnumerable<string> candidates) =>
        candidates.FirstOrDefault(File.Exists);

    private static string? FindFirstExistingDirectory(IEnumerable<string> candidates) =>
        candidates.FirstOrDefault(Directory.Exists);
}
