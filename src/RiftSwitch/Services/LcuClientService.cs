using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using RiftSwitch.Models;

namespace RiftSwitch.Services;

public sealed record LcuSummonerSyncResult(
    string? RiotId,
    int? SummonerLevel,
    int? ProfileIconId,
    QueueRank? SoloQueue,
    QueueRank? FlexQueue);

public sealed record LcuPollResult(
    bool IsClientRunning,
    LcuSummonerSyncResult? Summoner);

/// <summary>
/// Reads live summoner and ranked state directly from the local League Client (LCU) via its lockfile.
/// Reuses a single pooled HttpClient across periodic polls to avoid socket churn.
/// </summary>
public sealed class LcuClientService : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly Func<bool> _isLeagueClientProcessRunning;

    public LcuClientService(HttpMessageHandler? messageHandler = null)
        : this(messageHandler, () => Win32InputHelper.IsAnyProcessRunning("LeagueClient", "LeagueClientUx"))
    {
    }

    internal LcuClientService(HttpMessageHandler? messageHandler, Func<bool> isLeagueClientProcessRunning)
    {
        _isLeagueClientProcessRunning = isLeagueClientProcessRunning;
        if (messageHandler is not null)
        {
            _httpClient = new HttpClient(messageHandler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(4)
            };
            _ownsHttpClient = true;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                SslOptions =
                {
                    RemoteCertificateValidationCallback = (_, cert, _, _) =>
                        cert is not null &&
                        Win32InputHelper.IsTrustedRiotLoopbackCertificate(
                            new Uri("https://127.0.0.1"),
                            cert as System.Security.Cryptography.X509Certificates.X509Certificate2
                                ?? new System.Security.Cryptography.X509Certificates.X509Certificate2(cert))
                }
            };
            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(4)
            };
            _ownsHttpClient = true;
        }
    }

    public bool IsLeagueClientProcessRunning() =>
        _isLeagueClientProcessRunning();

    public bool IsLeagueRunning() =>
        Win32InputHelper.IsAnyProcessRunning("LeagueClient", "LeagueClientUx", "League of Legends");

    public async Task<LcuPollResult> PollAsync(
        string? leagueInstallPath,
        CancellationToken cancellationToken = default,
        bool includeRanks = true)
    {
        var processRunning = IsLeagueClientProcessRunning();

        if (string.IsNullOrWhiteSpace(leagueInstallPath))
        {
            return new LcuPollResult(processRunning, null);
        }

        var lockfilePath = Path.Combine(leagueInstallPath, "lockfile");
        if (!File.Exists(lockfilePath))
        {
            return new LcuPollResult(processRunning, null);
        }

        try
        {
            string lockfileContent;
            await using (var fs = new FileStream(lockfilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs))
            {
                lockfileContent = await reader.ReadToEndAsync(cancellationToken);
            }

            var parts = lockfileContent.Trim().Split(':');
            if (parts.Length < 5 || !int.TryParse(parts[2], out var port) || port is <= 0 or > 65535)
            {
                return new LcuPollResult(processRunning, null);
            }

            var lockfilePidAlive = int.TryParse(parts[1], out var pid) && IsProcessAlive(pid);
            var isRunning = processRunning || lockfilePidAlive;
            if (!isRunning)
            {
                // Stale lockfile left behind after a crash/unclean exit.
                return new LcuPollResult(false, null);
            }

            var password = parts[3];
            var protocol = string.Equals(parts[4], "http", StringComparison.OrdinalIgnoreCase) ? "http" : "https";
            var baseUrl = $"{protocol}://127.0.0.1:{port}";
            var auth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{password}"));

            using var summonerReq = CreateAuthenticatedGet($"{baseUrl}/lol-summoner/v1/current-summoner", auth);
            using var summonerResp = await _httpClient.SendAsync(summonerReq, cancellationToken);
            if (!summonerResp.IsSuccessStatusCode)
            {
                return new LcuPollResult(true, null);
            }

            await using var summonerStream = await summonerResp.Content.ReadAsStreamAsync(cancellationToken);
            using var summonerDoc = await JsonDocument.ParseAsync(summonerStream, cancellationToken: cancellationToken);
            var sRoot = summonerDoc.RootElement;

            var gameName = sRoot.TryGetProperty("gameName", out var gn) ? gn.GetString() : null;
            var tagLine = sRoot.TryGetProperty("tagLine", out var tl) ? tl.GetString() : null;
            var riotId = !string.IsNullOrWhiteSpace(gameName) && !string.IsNullOrWhiteSpace(tagLine)
                ? $"{gameName}#{tagLine}"
                : null;

            int? level = sRoot.TryGetProperty("summonerLevel", out var lvl) && lvl.TryGetInt32(out var lvlVal) ? lvlVal : null;
            int? iconId = sRoot.TryGetProperty("profileIconId", out var icon) && icon.TryGetInt32(out var iconVal) ? iconVal : null;

            if (riotId is null && (level is null or <= 0) && (iconId is null or <= 0))
            {
                // LCU summoner service is still initializing.
                return new LcuPollResult(true, null);
            }

            if (!includeRanks)
                return new LcuPollResult(true, new LcuSummonerSyncResult(riotId, level, iconId, null, null));

            QueueRank? solo = null;
            QueueRank? flex = null;

            try
            {
                using var rankedReq = CreateAuthenticatedGet($"{baseUrl}/lol-ranked/v1/current-ranked-stats", auth);
                using var rankedResp = await _httpClient.SendAsync(rankedReq, cancellationToken);
                if (rankedResp.IsSuccessStatusCode)
                {
                    await using var rankedStream = await rankedResp.Content.ReadAsStreamAsync(cancellationToken);
                    using var rankedDoc = await JsonDocument.ParseAsync(rankedStream, cancellationToken: cancellationToken);
                    if (rankedDoc.RootElement.TryGetProperty("queues", out var queues) && queues.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var q in queues.EnumerateArray())
                        {
                            var queueType = q.TryGetProperty("queueType", out var qt) ? qt.GetString() : null;
                            if (queueType == "RANKED_SOLO_5x5")
                            {
                                solo = ParseLcuQueue(q);
                            }
                            else if (queueType == "RANKED_FLEX_SR")
                            {
                                flex = ParseLcuQueue(q);
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ranked endpoint may still be booting while summoner profile is already available.
            }

            return new LcuPollResult(true, new LcuSummonerSyncResult(riotId, level, iconId, solo, flex));
        }
        catch
        {
            return new LcuPollResult(processRunning, null);
        }
    }

    private static HttpRequestMessage CreateAuthenticatedGet(string url, string base64BasicAuth)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", base64BasicAuth);
        return req;
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
        {
            return false;
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            return !proc.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch
        {
            // Process exists but access to HasExited may be restricted (e.g. elevated process).
            return true;
        }
    }

    private static QueueRank ParseLcuQueue(JsonElement q)
    {
        var tier = q.TryGetProperty("tier", out var t) ? t.GetString() ?? "UNRANKED" : "UNRANKED";
        if (string.IsNullOrWhiteSpace(tier) || string.Equals(tier, "NONE", StringComparison.OrdinalIgnoreCase))
        {
            tier = "UNRANKED";
        }

        var division = q.TryGetProperty("division", out var d) ? d.GetString() ?? string.Empty : string.Empty;
        if (string.Equals(division, "NA", StringComparison.OrdinalIgnoreCase))
        {
            division = string.Empty;
        }

        var lp = q.TryGetProperty("leaguePoints", out var lpEl) && lpEl.TryGetInt32(out var lpVal) ? lpVal : 0;
        var wins = q.TryGetProperty("wins", out var wEl) && wEl.TryGetInt32(out var wVal) ? wVal : 0;
        var losses = q.TryGetProperty("losses", out var lEl) && lEl.TryGetInt32(out var lVal) ? lVal : 0;

        return new QueueRank
        {
            Tier = tier.ToUpperInvariant(),
            Division = division,
            LeaguePoints = lp,
            Wins = wins,
            Losses = losses
        };
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
