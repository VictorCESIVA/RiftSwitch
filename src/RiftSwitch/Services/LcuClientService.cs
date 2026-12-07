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

/// <summary>
/// Reads live summoner and ranked state directly from the local League Client (LCU) via its lockfile.
/// </summary>
public sealed class LcuClientService
{
    public async Task<LcuSummonerSyncResult?> TryReadActiveSummonerAsync(
        string? leagueInstallPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(leagueInstallPath))
        {
            return null;
        }

        var lockfilePath = Path.Combine(leagueInstallPath, "lockfile");
        if (!File.Exists(lockfilePath))
        {
            return null;
        }

        try
        {
            string lockfileContent;
            using (var fs = new FileStream(lockfilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(fs))
            {
                lockfileContent = await reader.ReadToEndAsync(cancellationToken);
            }

            var parts = lockfileContent.Trim().Split(':');
            if (parts.Length < 5 || !int.TryParse(parts[2], out var port))
            {
                return null;
            }

            var password = parts[3];
            var protocol = parts[4];

            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = (req, _, _, _) =>
                    req.RequestUri is { IsLoopback: true }
            };
            using var client = new HttpClient(handler)
            {
                BaseAddress = new Uri($"{protocol}://127.0.0.1:{port}"),
                Timeout = TimeSpan.FromSeconds(4)
            };

            var auth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"riot:{password}"));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", auth);

            using var summonerResp = await client.GetAsync("/lol-summoner/v1/current-summoner", cancellationToken);
            if (!summonerResp.IsSuccessStatusCode)
            {
                return null;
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

            QueueRank? solo = null;
            QueueRank? flex = null;

            using var rankedResp = await client.GetAsync("/lol-ranked/v1/current-ranked-stats", cancellationToken);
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

            return new LcuSummonerSyncResult(riotId, level, iconId, solo, flex);
        }
        catch
        {
            return null;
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
}
