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
        var hasLeague = account.HasGame(RiotGame.LeagueOfLegends);
        var hasValorant = account.HasGame(RiotGame.Valorant);
        if (!hasLeague && !hasValorant)
        {
            return new RankFetchResult("This game does not support rank sync.");
        }

        var existing = account.RankSnapshot;
        var merged = existing?.Clone() ?? new RankSnapshot();
        RankFetchResult? lolResult = null;
        RankFetchResult? valResult = null;
        var anySuccess = false;

        if (hasLeague)
        {
            lolResult = await FetchLeagueOnlineAsync(account, settings, cancellationToken);
            if (lolResult.Success)
            {
                anySuccess = true;
                var fetched = lolResult.Snapshot;
                var lpDelta = QueueRank.ComputeLpDelta(existing?.SoloQueue, fetched.SoloQueue);
                if (fetched.SoloQueue is { IsRanked: false })
                {
                    merged.SoloLpDelta = null;
                }
                else if (lpDelta is int d && d != 0)
                {
                    merged.SoloLpDelta = d;
                }

                merged.SoloQueue = fetched.SoloQueue;
                merged.FlexQueue = fetched.FlexQueue;
                merged.SummonerLevel = fetched.SummonerLevel ?? merged.SummonerLevel;
                merged.ProfileIconId = fetched.ProfileIconId ?? merged.ProfileIconId;
                merged.ProfileIconUrl = fetched.ProfileIconUrl ?? merged.ProfileIconUrl;
                merged.LastUpdatedUtc = fetched.LastUpdatedUtc ?? DateTimeOffset.UtcNow;
                merged.Source = fetched.Source;

                if (merged.ProfileIconId.HasValue || !string.IsNullOrWhiteSpace(merged.ProfileIconUrl))
                {
                    merged.CachedIconPath = await _iconCache.EnsureCachedIconAsync(
                        merged.ProfileIconId,
                        merged.ProfileIconUrl,
                        cancellationToken);
                }
            }
        }

        if (hasValorant)
        {
            valResult = await _opGgProvider.FetchValorantRankAsync(account.RiotId, cancellationToken);
            if (valResult.Success)
            {
                anySuccess = true;
                var fetched = valResult.Snapshot;
                var valDelta = RankSnapshot.ComputeValorantDelta(existing?.ValorantRank, fetched.ValorantRank);
                if (fetched.ValorantRank is { TierId: 0 })
                {
                    merged.ValorantRatingDelta = null;
                }
                else if (valDelta is int vd && vd != 0)
                {
                    merged.ValorantRatingDelta = vd;
                }

                merged.ValorantRank = fetched.ValorantRank;
                merged.ValorantLastUpdatedUtc = fetched.LastUpdatedUtc ?? DateTimeOffset.UtcNow;
                merged.ValorantSource = fetched.Source;

                if (!hasLeague || lolResult is not { Success: true })
                {
                    merged.LastUpdatedUtc = merged.ValorantLastUpdatedUtc;
                    merged.Source = fetched.Source;
                }

                if (!hasLeague || merged.SummonerLevel is null or <= 0)
                {
                    merged.SummonerLevel = fetched.SummonerLevel ?? merged.SummonerLevel;
                }

                if (!hasLeague || (merged.ProfileIconId is null && string.IsNullOrWhiteSpace(merged.CachedIconPath)))
                {
                    if (!string.IsNullOrWhiteSpace(fetched.ProfileIconUrl))
                    {
                        merged.ProfileIconUrl = fetched.ProfileIconUrl;
                        merged.CachedIconPath = await _iconCache.EnsureCachedIconAsync(
                            null,
                            merged.ProfileIconUrl,
                            cancellationToken);
                    }
                }
            }
        }

        if (anySuccess)
        {
            return new RankFetchResult(merged);
        }

        return (account.Game == RiotGame.Valorant ? valResult ?? lolResult : lolResult ?? valResult)
            ?? new RankFetchResult("Rank sync failed.", "StatusRankSyncFailed");
    }

    private async Task<RankFetchResult> FetchLeagueOnlineAsync(
        AccountRecord account,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(settings.ProtectedRiotApiKeyBase64) &&
            _protector.TryUnprotect(settings.ProtectedRiotApiKeyBase64, out var apiKey, out _) &&
            !string.IsNullOrWhiteSpace(apiKey))
        {
            var result = await _riotApiProvider.FetchRankAsync(account.Region, account.RiotId, apiKey, cancellationToken);
            if (result.Success)
            {
                return result;
            }
        }

        return await _opGgProvider.FetchRankAsync(account.Region, account.RiotId, cancellationToken);
    }

    public async Task<RankSnapshot> BuildSnapshotFromLcuAsync(
        LcuSummonerSyncResult lcu,
        RankSnapshot? existing,
        CancellationToken cancellationToken = default)
    {
        var previousIconId = existing?.ProfileIconId;
        var snapshot = existing?.Clone() ?? new RankSnapshot();
        if (lcu.SoloQueue is not null)
        {
            var lpDelta = QueueRank.ComputeLpDelta(existing?.SoloQueue, lcu.SoloQueue);
            if (!lcu.SoloQueue.IsRanked)
            {
                snapshot.SoloLpDelta = null;
            }
            else if (lpDelta is int d && d != 0)
            {
                snapshot.SoloLpDelta = d;
            }

            snapshot.SoloQueue = lcu.SoloQueue;
        }

        snapshot.FlexQueue = lcu.FlexQueue ?? snapshot.FlexQueue;
        snapshot.SummonerLevel = lcu.SummonerLevel ?? snapshot.SummonerLevel;
        snapshot.ProfileIconId = lcu.ProfileIconId ?? snapshot.ProfileIconId;
        if (lcu.SoloQueue is not null || lcu.FlexQueue is not null)
        {
            snapshot.LastUpdatedUtc = DateTimeOffset.UtcNow;
            snapshot.Source = RankSource.Lcu;
        }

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
