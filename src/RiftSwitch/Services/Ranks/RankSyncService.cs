using System.IO;
using RiftSwitch.Models;
using RiftSwitch.Security;

namespace RiftSwitch.Services.Ranks;

/// <summary>
/// Orchestrates rank updates: optional Riot API -> OP.GG public fallback (LoL &amp; VALORANT) -> LCU live merge + icon caching.
/// </summary>
public sealed class RankSyncService
{
    private readonly OpGgRankProvider _opGgProvider;
    private readonly RiotApiRankProvider _riotApiProvider;
    private readonly IconCacheService _iconCache;
    private readonly ISecretProtector _protector;

    public RankSyncService(
        OpGgRankProvider opGgProvider,
        RiotApiRankProvider riotApiProvider,
        IconCacheService iconCache,
        ISecretProtector protector)
    {
        _opGgProvider = opGgProvider;
        _riotApiProvider = riotApiProvider;
        _iconCache = iconCache;
        _protector = protector;
    }

    public async Task<RankFetchResult> SyncOnlineAsync(
        AccountRecord account,
        AppSettings settings,
        CancellationToken cancellationToken = default)
    {
        RankFetchResult result;
        if (account.Game == RiotGame.Valorant)
        {
            if (!LoLRegionMetadata.TrySplitRiotId(account.RiotId, out _, out _))
            {
                return new RankFetchResult(false, null, "Riot ID not configured.", "StatusValorantRankInvalidRiotId");
            }

            result = await _opGgProvider.FetchValorantRankAsync(account.RiotId, cancellationToken);
        }
        else if (account.Game == RiotGame.LeagueOfLegends)
        {
            if (!LoLRegionMetadata.TrySplitRiotId(account.RiotId, out _, out _))
            {
                return new RankFetchResult(false, null, "Riot ID not configured.");
            }

            if (!string.IsNullOrWhiteSpace(settings.ProtectedRiotApiKeyBase64) &&
                _protector.TryUnprotect(settings.ProtectedRiotApiKeyBase64, out var apiKey, out _) &&
                !string.IsNullOrWhiteSpace(apiKey))
            {
                result = await _riotApiProvider.FetchRankAsync(account.Region, account.RiotId, apiKey, cancellationToken);
                if (!result.Success)
                {
                    result = await _opGgProvider.FetchRankAsync(account.Region, account.RiotId, cancellationToken);
                }
            }
            else
            {
                result = await _opGgProvider.FetchRankAsync(account.Region, account.RiotId, cancellationToken);
            }
        }
        else
        {
            return new RankFetchResult(false, null, "This game does not support rank sync.");
        }

        if (result.Success && result.Snapshot is not null)
        {
            result.Snapshot.CachedIconPath = await _iconCache.EnsureCachedIconAsync(
                result.Snapshot.ProfileIconId,
                result.Snapshot.ProfileIconUrl,
                cancellationToken);
        }

        return result;
    }

    public async Task<RankSnapshot> BuildSnapshotFromLcuAsync(
        LcuSummonerSyncResult lcu,
        RankSnapshot? existing,
        CancellationToken cancellationToken = default)
    {
        var previousIconId = existing?.ProfileIconId;
        var snapshot = existing?.Clone() ?? new RankSnapshot();
        snapshot.SoloQueue = lcu.SoloQueue ?? snapshot.SoloQueue ?? new QueueRank { Tier = "UNRANKED" };
        snapshot.FlexQueue = lcu.FlexQueue ?? snapshot.FlexQueue ?? new QueueRank { Tier = "UNRANKED" };
        snapshot.SummonerLevel = lcu.SummonerLevel ?? snapshot.SummonerLevel;
        snapshot.ProfileIconId = lcu.ProfileIconId ?? snapshot.ProfileIconId;
        snapshot.LastUpdatedUtc = DateTimeOffset.UtcNow;
        snapshot.Source = RankSource.Lcu;

        var needsIconFetch = snapshot.ProfileIconId.HasValue &&
                             (previousIconId != snapshot.ProfileIconId ||
                              string.IsNullOrWhiteSpace(snapshot.CachedIconPath) ||
                              !File.Exists(snapshot.CachedIconPath));

        if (needsIconFetch && snapshot.ProfileIconId.HasValue)
        {
            var iconUrl = await _riotApiProvider.BuildProfileIconUrlAsync(snapshot.ProfileIconId.Value, cancellationToken);
            if (!string.IsNullOrWhiteSpace(iconUrl))
            {
                snapshot.ProfileIconUrl = iconUrl;
                snapshot.CachedIconPath = await _iconCache.EnsureCachedIconAsync(
                    snapshot.ProfileIconId,
                    iconUrl,
                    cancellationToken);
            }
        }

        return snapshot;
    }
}
