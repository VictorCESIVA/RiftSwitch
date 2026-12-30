using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class RankSyncAndRiotApiTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;

    public RankSyncAndRiotApiTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchRankSyncTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_tempDir);
        _paths.EnsureDirectoriesExist();
    }

    [Fact]
    public async Task RiotApiRankProvider_FetchesAccountSummonerRanksAndDataDragonIconUrl()
    {
        var handler = new RoutingMockHandler(riotApiShouldSucceed: true);
        using var provider = new RiotApiRankProvider(handler);

        var res = await provider.FetchRankAsync(LoLRegion.EUW, "Caps#EUW", "RGAPI-test-token");

        Assert.True(res.Success);
        Assert.NotNull(res.Snapshot);
        Assert.Equal(RankSource.RiotApi, res.Snapshot!.Source);
        Assert.Equal(320, res.Snapshot.SummonerLevel);
        Assert.Equal(501, res.Snapshot.ProfileIconId);
        Assert.Equal("https://ddragon.leagueoflegends.com/cdn/15.24.1/img/profileicon/501.png", res.Snapshot.ProfileIconUrl);
        Assert.Equal("CHALLENGER", res.Snapshot.SoloQueue!.Tier);
        Assert.Equal(1250, res.Snapshot.SoloQueue.LeaguePoints);
        Assert.Equal("DIAMOND", res.Snapshot.FlexQueue!.Tier);
        Assert.Equal("I", res.Snapshot.FlexQueue.Division);
    }

    [Fact]
    public async Task RankSyncService_FallsBackToOpGgWhenRiotApiFails_AndCachesProfileIcon()
    {
        var handler = new RoutingMockHandler(riotApiShouldSucceed: false);
        var protector = new DpapiSecretProtector();
        using var opGg = new OpGgRankProvider(handler);
        using var riotApi = new RiotApiRankProvider(handler);
        using var iconCache = new IconCacheService(_paths, handler);
        var sync = new RankSyncService(opGg, riotApi, iconCache, protector);

        var account = new AccountRecord
        {
            Alias = "Smurf",
            Username = "u",
            RiotId = "Player#EUW",
            Region = LoLRegion.EUW
        };
        var settings = new AppSettings
        {
            ProtectedRiotApiKeyBase64 = protector.Protect("RGAPI-expired-key")
        };

        var result = await sync.SyncOnlineAsync(account, settings);

        Assert.True(result.Success);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(RankSource.OpGg, result.Snapshot!.Source);
        Assert.Equal("EMERALD", result.Snapshot.SoloQueue!.Tier);
        Assert.Equal("II", result.Snapshot.SoloQueue.Division);
        Assert.NotNull(result.Snapshot.CachedIconPath);
        Assert.True(File.Exists(result.Snapshot.CachedIconPath));

        // Second EnsureCachedIconAsync call uses disk cache without issuing another HTTP download
        var downloadsBefore = handler.IconDownloadCount;
        var cachedAgain = await iconCache.EnsureCachedIconAsync(result.Snapshot.ProfileIconId, result.Snapshot.ProfileIconUrl);
        Assert.Equal(result.Snapshot.CachedIconPath, cachedAgain);
        Assert.Equal(downloadsBefore, handler.IconDownloadCount);

        // BuildSnapshotFromLcuAsync skips DataDragon when ProfileIconId is unchanged and cached icon exists on disk
        var ddragonCallsBefore = handler.DdragonVersionCallCount;
        var lcuResult = new LcuSummonerSyncResult(
            "Player#EUW",
            150,
            result.Snapshot.ProfileIconId,
            new QueueRank { Tier = "DIAMOND", Division = "IV", LeaguePoints = 10, Wins = 40, Losses = 35 },
            null);

        var merged = await sync.BuildSnapshotFromLcuAsync(lcuResult, result.Snapshot);
        Assert.Equal(RankSource.Lcu, merged.Source);
        Assert.Equal("DIAMOND", merged.SoloQueue!.Tier);
        Assert.Equal(ddragonCallsBefore, handler.DdragonVersionCallCount);
    }

    [Fact]
    public async Task RankSyncService_SyncsValorantViaOpGgAndCachesPlayerCardDeterministically()
    {
        using var handler = new RoutingMockHandler(riotApiShouldSucceed: true);
        var protector = new DpapiSecretProtector();
        using var opGg = new OpGgRankProvider(handler);
        using var riotApi = new RiotApiRankProvider(handler);
        using var iconCache = new IconCacheService(_paths, handler);
        var sync = new RankSyncService(opGg, riotApi, iconCache, protector);
        var account = new AccountRecord
        {
            Game = RiotGame.Valorant,
            RiotId = "Demon1#0501",
            Region = LoLRegion.KR
        };

        var result = await sync.SyncOnlineAsync(account, new AppSettings
        {
            ProtectedRiotApiKeyBase64 = protector.Protect("RGAPI-ignored-for-valorant")
        });

        Assert.True(result.Success);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(RankSource.OpGg, result.Snapshot!.Source);
        Assert.Equal(new ValorantRank(27, "Radiant", null), result.Snapshot.ValorantRank);
        Assert.Equal(465, result.Snapshot.SummonerLevel);
        Assert.Equal(
            "https://c-valorant-api.op.gg/Assets/PlayerCards/47B06F7B-4D29-49EF-30D5-C1A601A7AF5C_small.png",
            result.Snapshot.ProfileIconUrl);
        Assert.NotNull(result.Snapshot.CachedIconPath);
        Assert.True(File.Exists(result.Snapshot.CachedIconPath));
        Assert.Equal(1, handler.ValorantOpGgCallCount);
        Assert.Equal(0, handler.RiotApiCallCount);
        Assert.Equal(1, handler.IconDownloadCount);

        // Second EnsureCachedIconAsync call hits deterministic SHA-256 disk cache without downloading again
        var cachedAgain = await iconCache.EnsureCachedIconAsync(null, result.Snapshot.ProfileIconUrl);
        Assert.Equal(result.Snapshot.CachedIconPath, cachedAgain);
        Assert.Equal(1, handler.IconDownloadCount);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "StatusValorantRankNotFound")]
    [InlineData(HttpStatusCode.TooManyRequests, "StatusValorantRankRateLimited")]
    public async Task OpGgRankProvider_FetchValorantRankAsync_TranslatesHttpFailures(
        HttpStatusCode statusCode,
        string expectedResourceKey)
    {
        using var handler = new StaticStatusHandler(statusCode);
        using var provider = new OpGgRankProvider(handler);

        var result = await provider.FetchValorantRankAsync("Player#TAG");

        Assert.False(result.Success);
        Assert.Null(result.Snapshot);
        Assert.Equal(expectedResourceKey, result.ErrorResourceKey);
    }

    [Theory]
    [InlineData("Player")]
    [InlineData("..#TAG")]
    [InlineData("Name#..")]
    public async Task OpGgRankProvider_FetchValorantRankAsync_RejectsInvalidRiotIdBeforeSending(string riotId)
    {
        using var handler = new StaticStatusHandler(_ => throw new InvalidOperationException("HTTP request should not be sent."));
        using var provider = new OpGgRankProvider(handler);

        var result = await provider.FetchValorantRankAsync(riotId);

        Assert.False(result.Success);
        Assert.Equal("StatusValorantRankInvalidRiotId", result.ErrorResourceKey);
    }

    [Fact]
    public async Task MissingLeagueRankResponse_IsNotAnUnrankedPlayer()
    {
        using var handler = new StaticStatusHandler(request =>
            request.RequestUri!.AbsolutePath.StartsWith("/lol/league/", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"puuid":"test"}""") });
        using var provider = new RiotApiRankProvider(handler);
        var result = await provider.FetchRankAsync(LoLRegion.EUW, "Test#EUW", "test");
        Assert.False(result.Success);
        Assert.Null(result.Snapshot);
    }

    [Fact]
    public async Task LeagueTimeout_IsRecoverable_AndExplicitCancellationStillPropagates()
    {
        using var handler = new StaticStatusHandler(_ => throw new TaskCanceledException("timeout"));
        using var provider = new OpGgRankProvider(handler);
        var result = await provider.FetchRankAsync(LoLRegion.EUW, "Test#EUW");
        Assert.False(result.Success);
        Assert.Null(result.Snapshot);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.FetchRankAsync(LoLRegion.EUW, "Test#EUW", cts.Token));
    }

    [Fact]
    public async Task LiveIconLookup_CancelledRefreshDoesNotPublishAReplacement()
    {
        using var cts = new CancellationTokenSource();
        using var handler = new StaticStatusHandler(_ =>
        {
            cts.Cancel();
            throw new TaskCanceledException();
        });
        using var opGg = new OpGgRankProvider(handler);
        using var riotApi = new RiotApiRankProvider(handler);
        using var icons = new IconCacheService(_paths, handler);
        var sync = new RankSyncService(opGg, riotApi, icons, new DpapiSecretProtector());
        var profile = new LcuSummonerSyncResult("Test#EUW", 123, 123, new QueueRank { Tier = "GOLD" }, null);
        var existing = new RankSnapshot { SoloQueue = new QueueRank { Tier = "SILVER" } };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sync.BuildSnapshotFromLcuAsync(profile, existing, cts.Token));
        Assert.Equal("SILVER", existing.SoloQueue.Tier);
    }

    [Fact]
    public async Task ProfileWithoutRanks_CannotInventOrRedateRanks()
    {
        using var opGg = new OpGgRankProvider();
        using var riotApi = new RiotApiRankProvider();
        using var icons = new IconCacheService(_paths);
        var sync = new RankSyncService(opGg, riotApi, icons, new DpapiSecretProtector());
        var profile = new LcuSummonerSyncResult("Test#EUW", 123, null, null, null);

        var fresh = await sync.BuildSnapshotFromLcuAsync(profile, null);
        Assert.Null(fresh.SoloQueue);
        Assert.Null(fresh.LastUpdatedUtc);
        Assert.False(OpGgRankParser.Parse("""<div class="mt-[-11px] text-center"><span>123</span></div>""").Success);

        var old = new RankSnapshot { SoloQueue = new QueueRank { Tier = "GOLD" },
            LastUpdatedUtc = DateTimeOffset.UtcNow.AddDays(-1), Source = RankSource.OpGg };
        var merged = await sync.BuildSnapshotFromLcuAsync(profile, old);
        Assert.Equal("GOLD", merged.SoloQueue?.Tier);
        Assert.Equal(old.LastUpdatedUtc, merged.LastUpdatedUtc);
        Assert.Equal(old.Source, merged.Source);
        Assert.Equal(123, merged.SummonerLevel);
    }

    [Theory]
    [InlineData("Ranked Solo/Duo", "UNRANKED", "SILVER", null)]
    [InlineData("Ranked Flex", "GOLD", "UNRANKED", 12)]
    public async Task PartialLeaguePage_OnlyReplacesTheObservedQueue(
        string queue, string expectedSolo, string expectedFlex, int? expectedDelta)
    {
        using var handler = new StaticStatusHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"<section><span>{queue}</span><strong>Unranked</strong></section>")
        });
        using var opGg = new OpGgRankProvider(handler);
        using var riotApi = new RiotApiRankProvider(handler);
        using var icons = new IconCacheService(_paths, handler);
        var sync = new RankSyncService(opGg, riotApi, icons, new DpapiSecretProtector());
        var account = new AccountRecord
        {
            RiotId = "Test#EUW",
            RankSnapshot = new RankSnapshot
            {
                SoloQueue = new QueueRank { Tier = "GOLD" },
                SoloLpDelta = 12,
                LastUpdatedUtc = DateTimeOffset.UnixEpoch, Source = RankSource.Lcu,
                FlexQueue = new QueueRank { Tier = "SILVER" }
            }
        };

        var result = await sync.SyncOnlineAsync(account, new AppSettings());

        Assert.True(result.Success);
        Assert.Equal(expectedSolo, result.Snapshot.SoloQueue?.Tier);
        Assert.Equal(expectedFlex, result.Snapshot.FlexQueue?.Tier);
        Assert.Equal(expectedDelta, result.Snapshot.SoloLpDelta);
        if (queue == "Ranked Flex")
        {
            Assert.Equal(DateTimeOffset.UnixEpoch, result.Snapshot.LastUpdatedUtc);
            Assert.Equal(RankSource.Lcu, result.Snapshot.Source);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class RoutingMockHandler(bool riotApiShouldSucceed) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }
        public int IconDownloadCount { get; private set; }
        public int DdragonVersionCallCount { get; private set; }
        public int RiotApiCallCount { get; private set; }
        public int ValorantOpGgCallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            var uri = request.RequestUri!;

            if (uri.Host == "ddragon.leagueoflegends.com" && uri.AbsolutePath == "/api/versions.json")
            {
                DdragonVersionCallCount++;
                return Task.FromResult(Json("""["15.24.1","15.23.1"]"""));
            }

            if (uri.AbsolutePath.Contains("profileicon", StringComparison.OrdinalIgnoreCase) ||
                uri.AbsolutePath.Contains("profileIcon", StringComparison.OrdinalIgnoreCase) ||
                uri.AbsolutePath.Contains("PlayerCards", StringComparison.OrdinalIgnoreCase))
            {
                IconDownloadCount++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
                });
            }

            if (uri.Host.EndsWith("api.riotgames.com", StringComparison.OrdinalIgnoreCase))
            {
                RiotApiCallCount++;
                if (!riotApiShouldSucceed)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                }

                Assert.True(request.Headers.Contains("X-Riot-Token"));

                if (uri.AbsolutePath.StartsWith("/riot/account/v1/accounts/by-riot-id/", StringComparison.Ordinal))
                {
                    return Task.FromResult(Json("""{"puuid":"puuid-12345","gameName":"Caps","tagLine":"EUW"}"""));
                }

                if (uri.AbsolutePath.StartsWith("/lol/summoner/v4/summoners/by-puuid/", StringComparison.Ordinal))
                {
                    return Task.FromResult(Json("""{"puuid":"puuid-12345","profileIconId":501,"summonerLevel":320}"""));
                }

                if (uri.AbsolutePath.StartsWith("/lol/league/v4/entries/by-puuid/", StringComparison.Ordinal))
                {
                    return Task.FromResult(Json("""
                    [
                      {"queueType":"RANKED_SOLO_5x5","tier":"CHALLENGER","rank":"I","leaguePoints":1250,"wins":210,"losses":165},
                      {"queueType":"RANKED_FLEX_SR","tier":"DIAMOND","rank":"I","leaguePoints":60,"wins":25,"losses":15}
                    ]
                    """));
                }
            }

            if (uri.Host == "op.gg" && uri.AbsolutePath.StartsWith("/valorant/profile/", StringComparison.Ordinal))
            {
                ValorantOpGgCallCount++;
                const string valorantHtml = """
                <html><body>
                <script>self.__next_f.push([1,"{\"profile\":{\"gameName\":\"Demon1\",\"tagLine\":\"0501\",\"level\":465,\"playerCardId\":\"47B06F7B-4D29-49EF-30D5-C1A601A7AF5C\",\"policy\":\"PUBLIC\",\"competitiveTier\":27}}"])</script>
                </body></html>
                """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(valorantHtml, Encoding.UTF8, "text/html")
                });
            }

            if (uri.Host == "op.gg")
            {
                const string opGgHtml = """
                <html>
                <head>
                    <meta name="description" content="Player#EUW / Emerald 2 55 LP / 60Win 45Lose Win rate 57%" />
                </head>
                <body>
                    <script type="application/ld+json">
                    {"@context":"https://schema.org","@graph":[{"@type":"Person","image":"https://opgg-static.akamaized.net/meta/images/profile_icons/profileIcon29.jpg"}]}
                    </script>
                </body>
                </html>
                """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(opGgHtml, Encoding.UTF8, "text/html")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
    }

    private sealed class StaticStatusHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StaticStatusHandler(HttpStatusCode statusCode)
            : this(_ => new HttpResponseMessage(statusCode))
        {
        }

        public StaticStatusHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_respond(request));
    }
}
