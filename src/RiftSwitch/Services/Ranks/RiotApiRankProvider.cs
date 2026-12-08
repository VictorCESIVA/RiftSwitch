using System.Net.Http;
using System.Text.Json;
using RiftSwitch.Models;

namespace RiftSwitch.Services.Ranks;

/// <summary>
/// Optional official Riot Games API provider used when the user configures an API key in Settings.
/// </summary>
public sealed class RiotApiRankProvider : IDisposable
{
    private readonly HttpClient _http;
    private string? _cachedDdragonVersion;

    public RiotApiRankProvider(HttpMessageHandler? handler = null)
    {
        _http = handler is null
            ? new HttpClient { Timeout = TimeSpan.FromSeconds(10) }
            : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<RankFetchResult> FetchRankAsync(
        LoLRegion region,
        string riotId,
        string apiKey,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new RankFetchResult(false, null, "Riot API key is empty.");
        }

        if (!LoLRegionMetadata.TrySplitRiotId(riotId, out var gameName, out var tagLine))
        {
            return new RankFetchResult(false, null, "Invalid Riot ID format.");
        }

        var regionInfo = LoLRegionMetadata.Get(region);

        try
        {
            var accountUrl = $"https://{regionInfo.RegionalHost}/riot/account/v1/accounts/by-riot-id/{Uri.EscapeDataString(gameName)}/{Uri.EscapeDataString(tagLine)}";
            using var accountDoc = await GetJsonAsync(accountUrl, apiKey, cancellationToken);
            if (accountDoc is null || !accountDoc.RootElement.TryGetProperty("puuid", out var puuidProp))
            {
                return new RankFetchResult(false, null, "Riot API: summoner not found or key unauthorized.");
            }

            var puuid = puuidProp.GetString();
            if (string.IsNullOrWhiteSpace(puuid))
            {
                return new RankFetchResult(false, null, "Riot API: empty PUUID.");
            }

            var summonerUrl = $"https://{regionInfo.PlatformHost}/lol/summoner/v4/summoners/by-puuid/{Uri.EscapeDataString(puuid)}";
            using var summonerDoc = await GetJsonAsync(summonerUrl, apiKey, cancellationToken);
            if (summonerDoc is null)
            {
                return new RankFetchResult(false, null, "Riot API: failed to load summoner profile.");
            }

            int? level = summonerDoc.RootElement.TryGetProperty("summonerLevel", out var lvlEl) && lvlEl.TryGetInt32(out var lvlVal)
                ? lvlVal
                : null;
            int? iconId = summonerDoc.RootElement.TryGetProperty("profileIconId", out var iconEl) && iconEl.TryGetInt32(out var iconVal)
                ? iconVal
                : null;

            var leagueUrl = $"https://{regionInfo.PlatformHost}/lol/league/v4/entries/by-puuid/{Uri.EscapeDataString(puuid)}";
            using var leagueDoc = await GetJsonAsync(leagueUrl, apiKey, cancellationToken);

            QueueRank? solo = null;
            QueueRank? flex = null;
            if (leagueDoc is not null && leagueDoc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in leagueDoc.RootElement.EnumerateArray())
                {
                    var queueType = entry.TryGetProperty("queueType", out var qt) ? qt.GetString() : null;
                    if (queueType == "RANKED_SOLO_5x5")
                    {
                        solo = ParseEntry(entry);
                    }
                    else if (queueType == "RANKED_FLEX_SR")
                    {
                        flex = ParseEntry(entry);
                    }
                }
            }

            var iconUrl = iconId.HasValue ? await BuildProfileIconUrlAsync(iconId.Value, cancellationToken) : null;

            return new RankFetchResult(true, new RankSnapshot
            {
                SoloQueue = solo ?? new QueueRank { Tier = "UNRANKED" },
                FlexQueue = flex ?? new QueueRank { Tier = "UNRANKED" },
                SummonerLevel = level,
                ProfileIconId = iconId,
                ProfileIconUrl = iconUrl,
                LastUpdatedUtc = DateTimeOffset.UtcNow,
                Source = RankSource.RiotApi
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new RankFetchResult(false, null, ex.Message);
        }
    }

    public async Task<string?> BuildProfileIconUrlAsync(int iconId, CancellationToken cancellationToken = default)
    {
        var version = await GetLatestDataDragonVersionAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(version)
            ? null
            : $"https://ddragon.leagueoflegends.com/cdn/{version}/img/profileicon/{iconId}.png";
    }

    private async Task<string?> GetLatestDataDragonVersionAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_cachedDdragonVersion))
        {
            return _cachedDdragonVersion;
        }

        try
        {
            using var resp = await _http.GetAsync("https://ddragon.leagueoflegends.com/api/versions.json", cancellationToken);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
            var versions = await JsonSerializer.DeserializeAsync<string[]>(stream, cancellationToken: cancellationToken);
            _cachedDdragonVersion = versions?.FirstOrDefault();
            return _cachedDdragonVersion;
        }
        catch
        {
            return null;
        }
    }

    private async Task<JsonDocument?> GetJsonAsync(string url, string apiKey, CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("X-Riot-Token", apiKey);
        using var resp = await _http.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            return null;
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static QueueRank ParseEntry(JsonElement entry) => new()
    {
        Tier = entry.TryGetProperty("tier", out var t) ? t.GetString()?.ToUpperInvariant() ?? "UNRANKED" : "UNRANKED",
        Division = entry.TryGetProperty("rank", out var r) ? r.GetString() ?? string.Empty : string.Empty,
        LeaguePoints = entry.TryGetProperty("leaguePoints", out var lp) && lp.TryGetInt32(out var lpVal) ? lpVal : 0,
        Wins = entry.TryGetProperty("wins", out var w) && w.TryGetInt32(out var wVal) ? wVal : 0,
        Losses = entry.TryGetProperty("losses", out var l) && l.TryGetInt32(out var lVal) ? lVal : 0
    };

    public void Dispose() => _http.Dispose();
}
