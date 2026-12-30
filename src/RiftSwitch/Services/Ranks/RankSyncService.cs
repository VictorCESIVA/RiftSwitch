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

        var initial = account.RankSnapshot;
        var leagueResult = hasLeague ? await FetchLeagueOnlineAsync(account, settings, cancellationToken) : null;
        var valorantResult = hasValorant ? await _opGgProvider.FetchValorantRankAsync(account.RiotId, cancellationToken) : null;
        var league = leagueResult?.Snapshot;
        var valorant = valorantResult?.Snapshot;
        if (league is null && valorant is null)
        {
            return (account.Game == RiotGame.Valorant ? valorantResult ?? leagueResult : leagueResult ?? valorantResult)
                ?? new RankFetchResult("Rank sync failed.", "StatusRankSyncFailed");
        }

        // Prefer the League icon on a shared account, falling back to the VALORANT player card.
        var iconId = league?.ProfileIconId ?? initial?.ProfileIconId;
        var iconUrl = league?.ProfileIconUrl ?? (iconId == initial?.ProfileIconId ? initial?.ProfileIconUrl : null);
        var usePlayerCard = !string.IsNullOrWhiteSpace(valorant?.ProfileIconUrl) &&
                            (!hasLeague || (iconId is null && string.IsNullOrWhiteSpace(league?.ProfileIconUrl)
                                                          && string.IsNullOrWhiteSpace(initial?.CachedIconPath)));
        if (usePlayerCard)
        {
            iconId = null;
            iconUrl = valorant?.ProfileIconUrl;
        }

        var updateIcon = usePlayerCard || (league is not null && (iconId.HasValue || !string.IsNullOrWhiteSpace(iconUrl)));
        var cachedPath = updateIcon
            ? await _iconCache.EnsureCachedIconAsync(iconId, iconUrl, cancellationToken)
            : null;

        // A live poll can finish while the public pages or icons are loading. Keep its observations.
        cancellationToken.ThrowIfCancellationRequested();
        var current = account.RankSnapshot;
        var merged = current?.Clone() ?? new RankSnapshot();
        if (updateIcon && current?.ProfileIconId == initial?.ProfileIconId && current?.ProfileIconUrl == initial?.ProfileIconUrl)
        {
            merged.ProfileIconId = iconId;
            merged.ProfileIconUrl = iconUrl;
            merged.CachedIconPath = cachedPath;
        }

        if (league is not null)
        {
            var solo = ReferenceEquals(initial?.SoloQueue, current?.SoloQueue) ? league.SoloQueue : null;
            var flex = ReferenceEquals(initial?.FlexQueue, current?.FlexQueue) ? league.FlexQueue : null;
            ApplyLeagueQueues(merged, initial, solo, flex, league.Source, league.LastUpdatedUtc);
            if (current?.SummonerLevel == initial?.SummonerLevel)
            {
                merged.SummonerLevel = league.SummonerLevel ?? merged.SummonerLevel;
            }
        }

        if (valorant is not null)
        {
            var delta = RankSnapshot.ComputeValorantDelta(merged.ValorantRank, valorant.ValorantRank);
            // A zero change keeps the last delta. Missing RR clears a delta we can no longer verify.
            if (delta != 0)
            {
                merged.ValorantRatingDelta = delta;
            }

            merged.ValorantRank = valorant.ValorantRank;
            merged.ValorantLastUpdatedUtc = valorant.LastUpdatedUtc ?? DateTimeOffset.UtcNow;
            merged.ValorantSource = valorant.Source;
            if (!hasLeague)
            {
                // Older VALORANT-only snapshots use these shared fields.
                merged.LastUpdatedUtc = merged.ValorantLastUpdatedUtc;
                merged.Source = merged.ValorantSource;
            }

            if (!hasLeague || merged.SummonerLevel is null or <= 0)
            {
                merged.SummonerLevel = valorant.SummonerLevel ?? merged.SummonerLevel;
            }
        }

        if (leagueResult is { Success: false })
        {
            return new RankFetchResult(merged, RiotGame.LeagueOfLegends, leagueResult);
        }

        return valorantResult is { Success: false }
            ? new RankFetchResult(merged, RiotGame.Valorant, valorantResult)
            : new RankFetchResult(merged);
    }

    private static void ApplyLeagueQueues(
        RankSnapshot snapshot, RankSnapshot? previous, QueueRank? solo, QueueRank? flex,
        RankSource source, DateTimeOffset? updatedUtc)
    {
        if (solo is null && flex is null)
        {
            return;
        }

        // A missing queue is unknown. An explicit unranked queue replaces the cached rank.
        if (solo is not null)
        {
            // Compare against the rank at observation time. An intervening response
            // during icon download must not manufacture a gain or loss.
            var delta = QueueRank.ComputeLpDelta(previous?.SoloQueue, solo);
            snapshot.SoloLpDelta = delta == 0 ? previous?.SoloLpDelta : delta;
            snapshot.SoloQueue = solo;
        }

        snapshot.FlexQueue = flex ?? snapshot.FlexQueue;
        // The shared League timestamp describes Solo when it exists, otherwise Flex.
        if (solo is not null || snapshot.SoloQueue is null)
        {
            snapshot.Source = source;
            snapshot.LastUpdatedUtc = updatedUtc ?? DateTimeOffset.UtcNow;
        }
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

    public Task<RankSnapshot> BuildSnapshotFromLcuAsync(
        LcuSummonerSyncResult lcu,
        RankSnapshot? existing,
        CancellationToken cancellationToken = default) =>
        BuildLiveSnapshotAsync(lcu, () => existing, cancellationToken);

    internal async Task<RankSnapshot> BuildLiveSnapshotAsync(
        LcuSummonerSyncResult lcu,
        Func<RankSnapshot?> readCurrent,
        CancellationToken cancellationToken = default)
    {
        var observedAt = DateTimeOffset.UtcNow;
        var before = readCurrent();
        var iconId = lcu.ProfileIconId ?? before?.ProfileIconId;
        string? iconUrl = null;
        string? cachedPath = null;
        if (iconId.HasValue && (before?.ProfileIconId != iconId || !File.Exists(before?.CachedIconPath)))
        {
            iconUrl = await _riotApiProvider.BuildProfileIconUrlAsync(iconId.Value, cancellationToken);
            if (!string.IsNullOrWhiteSpace(iconUrl))
            {
                cachedPath = await _iconCache.EnsureCachedIconAsync(iconId, iconUrl, cancellationToken);
            }
        }

        // Apply only what the client observed, after any concurrent online refresh.
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = readCurrent()?.Clone() ?? new RankSnapshot();
        ApplyLeagueQueues(snapshot, before, lcu.SoloQueue, lcu.FlexQueue, RankSource.Lcu, observedAt);
        snapshot.SummonerLevel = lcu.SummonerLevel ?? snapshot.SummonerLevel;
        var iconChanged = lcu.ProfileIconId.HasValue && lcu.ProfileIconId != snapshot.ProfileIconId;
        if (iconChanged || (iconUrl is not null && iconId == snapshot.ProfileIconId))
        {
            snapshot.ProfileIconId = iconId;
            snapshot.ProfileIconUrl = iconUrl;
            snapshot.CachedIconPath = cachedPath;
        }

        return snapshot;
    }
}
