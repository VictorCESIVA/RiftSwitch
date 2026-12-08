using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class MainViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;

    public MainViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchVmTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_tempDir);
        _paths.EnsureDirectoriesExist();
    }

    [Fact]
    public void AccountItemViewModel_HasCachedIconRequiresExistingFileAndExposesWinRateProps()
    {
        var localization = new LocalizationService();
        var iconPath = Path.Combine(_paths.IconCacheDirectory, "1234.png");
        File.WriteAllBytes(iconPath, [1, 2, 3, 4]);

        var record = new AccountRecord
        {
            Alias = "Main",
            Username = "u",
            RiotId = "Faker#KR1",
            RankSnapshot = new RankSnapshot
            {
                CachedIconPath = iconPath,
                Source = RankSource.OpGg,
                SoloQueue = new QueueRank
                {
                    Tier = "DIAMOND",
                    Division = "II",
                    LeaguePoints = 50,
                    Wins = 55,
                    Losses = 45
                }
            }
        };

        var vm = new AccountItemViewModel(record, localization, isActive: true, isLastUsed: false, isLiveConnected: true);
        Assert.True(vm.HasCachedIcon);
        Assert.True(vm.IsLiveConnected);
        Assert.False(vm.ShowActiveBadge); // Suppressed when LIVE to avoid redundant badges
        vm.IsLiveConnected = false;
        Assert.True(vm.ShowActiveBadge);
        vm.IsLiveConnected = true;
        Assert.Equal(55, vm.WinRatePercent);
        Assert.True(vm.HasWinRate);
        Assert.Equal("55W / 45L", vm.SoloWinLossOnlyText);
        Assert.Equal("55%", vm.SoloWinRateText);
        Assert.Equal(RankSource.OpGg, vm.RankSource);
        Assert.True(vm.HasRankSource);

        File.Delete(iconPath);
        vm.RefreshBindings();
        Assert.False(vm.HasCachedIcon);
    }

    [Fact]
    public async Task SortingFilteringMoveFlagsAndClearCache_WorkEndToEnd()
    {
        var protector = new DpapiSecretProtector();
        var accountStore = new AccountStore(_paths);
        var settingsStore = new SettingsStore(_paths);
        var localization = new LocalizationService();
        using var opGg = new OpGgRankProvider();
        using var riotApi = new RiotApiRankProvider();
        using var iconCache = new IconCacheService(_paths);
        var rankSync = new RankSyncService(opGg, riotApi, iconCache, protector);
        var automation = new RiotClientAutomationService(_paths);
        using var lcu = new LcuClientService();
        var tray = NullTrayIconService.Instance;

        var iconFile = Path.Combine(_paths.IconCacheDirectory, "99.png");
        await File.WriteAllBytesAsync(iconFile, [10, 20, 30]);

        var now = DateTimeOffset.UtcNow;
        var alphaGold = new AccountRecord
        {
            Alias = "Alpha Gold",
            Username = "u1",
            RiotId = "Alpha#EUW",
            Region = LoLRegion.EUW,
            Note = "Top lane",
            SortOrder = 0,
            LastUsedUtc = now.AddDays(-2),
            RankSnapshot = new RankSnapshot
            {
                CachedIconPath = iconFile,
                SoloQueue = new QueueRank { Tier = "GOLD", Division = "I", LeaguePoints = 40, Wins = 20, Losses = 15 }
            }
        };
        var zetaChallenger = new AccountRecord
        {
            Alias = "Zeta Challenger",
            Username = "u2",
            RiotId = "Zeta#KR1",
            Region = LoLRegion.KR,
            Note = "Mid grind",
            SortOrder = 1,
            LastUsedUtc = now.AddMinutes(-5),
            RankSnapshot = new RankSnapshot
            {
                SoloQueue = new QueueRank { Tier = "CHALLENGER", LeaguePoints = 1100, Wins = 200, Losses = 150 }
            }
        };
        var betaDiamond = new AccountRecord
        {
            Alias = "Beta Diamond",
            Username = "u3",
            RiotId = "Beta#NA1",
            Region = LoLRegion.NA,
            Note = "Support",
            SortOrder = 2,
            LastUsedUtc = now.AddHours(-1),
            RankSnapshot = new RankSnapshot
            {
                SoloQueue = new QueueRank { Tier = "DIAMOND", Division = "III", LeaguePoints = 75, Wins = 40, Losses = 42 }
            }
        };

        await accountStore.SaveAllAsync([alphaGold, zetaChallenger, betaDiamond]);
        await settingsStore.SaveAsync(new AppSettings { SortMode = "custom" });

        var vm = new MainViewModel(accountStore, settingsStore, protector, automation, rankSync, lcu, localization, tray);
        vm.Settings = await settingsStore.LoadAsync();
        await vm.ReloadAccountsAsync();

        // Custom sort preserves persisted order and sets CanMoveUp/CanMoveDown accurately
        Assert.True(vm.IsCustomSort);
        Assert.Equal(["Alpha Gold", "Zeta Challenger", "Beta Diamond"], vm.FilteredAccounts.Select(a => a.Alias));
        Assert.False(vm.FilteredAccounts[0].CanMoveUp);
        Assert.True(vm.FilteredAccounts[0].CanMoveDown);
        Assert.True(vm.FilteredAccounts[1].CanMoveUp);
        Assert.True(vm.FilteredAccounts[1].CanMoveDown);
        Assert.True(vm.FilteredAccounts[2].CanMoveUp);
        Assert.False(vm.FilteredAccounts[2].CanMoveDown);

        // MoveUp in custom sort swaps and persists
        await vm.MoveUpCommand.ExecuteAsync(vm.FilteredAccounts[1]);
        Assert.Equal(["Zeta Challenger", "Alpha Gold", "Beta Diamond"], vm.FilteredAccounts.Select(a => a.Alias));

        // Rank sort: Challenger -> Diamond -> Gold, and disables CanMoveUp/CanMoveDown
        vm.SelectedSortOption = vm.SortOptions.First(o => o.Key == MainViewModel.SortModeRank);
        Assert.False(vm.IsCustomSort);
        Assert.Equal(["Zeta Challenger", "Beta Diamond", "Alpha Gold"], vm.FilteredAccounts.Select(a => a.Alias));
        Assert.All(vm.FilteredAccounts, item =>
        {
            Assert.False(item.CanMoveUp);
            Assert.False(item.CanMoveDown);
        });

        // Recent sort: -5m -> -1h -> -2d
        vm.SelectedSortOption = vm.SortOptions.First(o => o.Key == MainViewModel.SortModeRecent);
        Assert.Equal(["Zeta Challenger", "Beta Diamond", "Alpha Gold"], vm.FilteredAccounts.Select(a => a.Alias));

        // Alias sort: Alpha -> Beta -> Zeta
        vm.SelectedSortOption = vm.SortOptions.First(o => o.Key == MainViewModel.SortModeAlias);
        Assert.Equal(["Alpha Gold", "Beta Diamond", "Zeta Challenger"], vm.FilteredAccounts.Select(a => a.Alias));

        // Search filter + ClearSearchCommand
        vm.SearchQuery = "KR";
        Assert.True(vm.HasSearchQuery);
        Assert.Single(vm.FilteredAccounts);
        Assert.Equal("Zeta Challenger", vm.FilteredAccounts[0].Alias);
        Assert.Equal(1, vm.FilteredAccountCount);
        Assert.Equal(3, vm.TotalAccountCount);

        vm.ClearSearchCommand.Execute(null);
        Assert.False(vm.HasSearchQuery);
        Assert.Equal(3, vm.FilteredAccounts.Count);

        // NotifyIconCacheCleared clears CachedIconPath immediately
        var alphaVm = vm.FilteredAccounts.First(a => a.Alias == "Alpha Gold");
        Assert.True(alphaVm.HasCachedIcon);
        iconCache.ClearCache();
        vm.NotifyIconCacheCleared();
        Assert.Null(alphaVm.Record.RankSnapshot!.CachedIconPath);
        Assert.False(alphaVm.HasCachedIcon);
    }

    [Fact]
    public async Task SyncFromLcuSilentAsync_SkipsRedundantDiskWritesWhenPayloadIsUnchanged()
    {
        var leagueDir = Path.Combine(_tempDir, "LeagueClient");
        Directory.CreateDirectory(leagueDir);
        await File.WriteAllTextAsync(
            Path.Combine(leagueDir, "lockfile"),
            $"LeagueClient:{Environment.ProcessId}:29998:pw:https");

        var cachedIcon = Path.Combine(_paths.IconCacheDirectory, "588.png");
        await File.WriteAllBytesAsync(cachedIcon, [1, 2, 3, 4]);

        var protector = new DpapiSecretProtector();
        using var accountStore = new AccountStore(_paths);
        using var settingsStore = new SettingsStore(_paths);
        var localization = new LocalizationService();
        using var opGg = new OpGgRankProvider();
        using var riotApi = new RiotApiRankProvider();
        using var iconCache = new IconCacheService(_paths);
        var rankSync = new RankSyncService(opGg, riotApi, iconCache, protector);
        var automation = new RiotClientAutomationService(_paths);
        using var lcu = new LcuClientService(new ConstantLcuHandler());

        var mainAcc = new AccountRecord
        {
            Alias = "Main",
            Username = "u1",
            RiotId = "Hextech Prodigy#EUW",
            Region = LoLRegion.EUW,
            RankSnapshot = new RankSnapshot
            {
                ProfileIconId = 588,
                CachedIconPath = cachedIcon
            }
        };
        await accountStore.SaveAllAsync([mainAcc]);
        await settingsStore.SaveAsync(new AppSettings { LeagueInstallPath = leagueDir });

        var vm = new MainViewModel(accountStore, settingsStore, protector, automation, rankSync, lcu, localization, NullTrayIconService.Instance);
        await vm.InitializeAsync();

        Assert.True(vm.IsLeagueClientLive);
        Assert.True(vm.AllAccounts[0].IsLiveConnected);
        Assert.Equal(412, vm.AllAccounts[0].Record.RankSnapshot!.SummonerLevel);

        // Stamp accounts.json into the past, then poll again with identical LCU state: file must not be rewritten.
        var sentinelUtc = DateTime.UtcNow.AddMinutes(-10);
        File.SetLastWriteTimeUtc(_paths.AccountsFilePath, sentinelUtc);

        await vm.SyncFromLcuSilentAsync();

        Assert.Equal(sentinelUtc, File.GetLastWriteTimeUtc(_paths.AccountsFilePath));
    }

    private sealed class ConstantLcuHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri?.AbsolutePath == "/lol-summoner/v1/current-summoner"
                ? """{"gameName":"Hextech Prodigy","tagLine":"EUW","summonerLevel":412,"profileIconId":588}"""
                : """{"queues":[{"queueType":"RANKED_SOLO_5x5","tier":"DIAMOND","division":"I","leaguePoints":75,"wins":50,"losses":40}]}""";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }
    }

    public void Dispose()
    {
        for (var i = 0; i < 5 && Directory.Exists(_tempDir); i++)
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
                break;
            }
            catch (IOException)
            {
                Thread.Sleep(25);
            }
        }
    }
}
