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
    public async Task BulkImport_ProtectsTheEntirePasswordWhenItContainsOtherSeparators()
    {
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var opGg = new OpGgRankProvider();
        using var api = new RiotApiRankProvider();
        using var icons = new IconCacheService(_paths);
        using var lcu = new LcuClientService();
        var protector = new DpapiSecretProtector();
        var vm = new MainViewModel(store, settings, protector, new RiotClientAutomationService(_paths),
            new RankSyncService(opGg, api, icons, protector), lcu, new LocalizationService(), NullTrayIconService.Instance);
        var rows = BulkImportParser.Parse("user:opaque-part;tail\nUSER:opaque-new;end\n:ignored", []);

        var counts = await vm.ApplyBulkImportAsync(rows, true, false, RiotGame.LeagueOfLegends,
            LoLRegion.EUW, null, BulkDuplicatePolicy.UpdatePassword);

        Assert.DoesNotContain("opaque-", await File.ReadAllTextAsync(_paths.AccountsFilePath));
        Assert.Equal((1, 1, 1), counts);
        var account = Assert.Single(await store.LoadAsync());
        Assert.Equal("user", account.Username);
        Assert.Equal("user", account.Alias);
        Assert.True(protector.TryUnprotect(account.ProtectedPasswordBase64, out var password, out _));
        Assert.Equal("opaque-new;end", password);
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

        var vm = new AccountItemViewModel(record, localization) { Status = AccountStatus.Live };
        Assert.True(vm.HasCachedIcon);
        Assert.True(vm.IsLiveConnected);
        Assert.False(vm.IsLastUsed);
        vm.Status = AccountStatus.LastUsed;
        Assert.False(vm.IsLiveConnected);
        Assert.True(vm.IsLastUsed);
        Assert.True(vm.HasWinRate);
        Assert.Equal("55W / 45L", vm.SoloWinLossOnlyText);
        Assert.Equal("55%", vm.SoloWinRateText);
        Assert.Equal(RankSource.OpGg, vm.RankSource);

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
        var automation = OfflineClients.Riot(_paths);
        using var lcu = OfflineClients.League();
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
        Assert.Equal(MainViewModel.SortModeAlias, (await settingsStore.LoadAsync()).SortMode);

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
        Assert.Null((await accountStore.LoadAsync()).Single(a => a.Id == alphaVm.Id).RankSnapshot!.CachedIconPath);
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
        var automation = OfflineClients.Riot(_paths);
        using var lcu = OfflineClients.League(new ConstantLcuHandler());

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
        var valorant = new AccountRecord
        {
            Alias = "Agent",
            Username = "u1",
            RiotId = mainAcc.RiotId,
            Game = RiotGame.Valorant
        };
        await accountStore.SaveAllAsync([valorant, mainAcc]);
        await settingsStore.SaveAsync(new AppSettings
        {
            RiotClientPath = Path.Combine(_tempDir, "RiotClientServices.exe"),
            LeagueInstallPath = leagueDir
        });

        var vm = new MainViewModel(accountStore, settingsStore, protector, automation, rankSync, lcu, localization, NullTrayIconService.Instance);
        await vm.InitializeAsync();

        Assert.False(vm.IsLeagueClientLive);
        Assert.Null(vm.AllAccounts[1].Record.LastUsedUtc);
        await vm.SyncFromLcuSilentAsync();
        Assert.True(vm.IsLeagueClientLive);
        Assert.False(vm.AllAccounts[0].IsLiveConnected);
        Assert.Null(vm.AllAccounts[0].Record.RankSnapshot);
        Assert.True(vm.AllAccounts[1].IsLiveConnected);
        Assert.Equal(412, vm.AllAccounts[1].Record.RankSnapshot!.SummonerLevel);
        Assert.NotNull(vm.AllAccounts[1].Record.LastUsedUtc);

        // Stamp accounts.json into the past, then poll again with identical LCU state: file must not be rewritten.
        var sentinelUtc = DateTime.UtcNow.AddMinutes(-10);
        File.SetLastWriteTimeUtc(_paths.AccountsFilePath, sentinelUtc);

        await vm.SyncFromLcuSilentAsync();

        Assert.Equal(sentinelUtc, File.GetLastWriteTimeUtc(_paths.AccountsFilePath));

        valorant.RiotId = string.Empty;
        await accountStore.SaveAllAsync([valorant]);
        await vm.ReloadAccountsAsync();
        await vm.SyncFromLcuSilentAsync();

        var valorantItem = Assert.Single(vm.AllAccounts);
        Assert.Empty(valorantItem.Record.RiotId);
        Assert.Null(valorantItem.Record.RankSnapshot);
        Assert.False(valorantItem.IsLiveConnected);
        Assert.False(vm.RefreshAllCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Hextech Prodigy#EUW")]
    public async Task LeaguePoll_DoesNotGuessBetweenMissingOrDuplicateIdentities(string riotId)
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "lockfile"),
            $"LeagueClient:{Environment.ProcessId}:29998:pw:https");
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var opGg = new OpGgRankProvider();
        using var api = new RiotApiRankProvider(new ConstantLcuHandler());
        using var icons = new IconCacheService(_paths);
        using var lcu = OfflineClients.League(new ConstantLcuHandler());
        var protector = new DpapiSecretProtector();
        var vm = new MainViewModel(store, settings, protector, OfflineClients.Riot(_paths),
            new RankSyncService(opGg, api, icons, protector), lcu, new LocalizationService(), NullTrayIconService.Instance);
        var first = new AccountRecord { Alias = "A", RiotId = riotId, LastUsedUtc = DateTimeOffset.UtcNow };
        await store.SaveAllAsync([first, new AccountRecord { Alias = "B", RiotId = riotId }]);
        await File.WriteAllTextAsync(_paths.SettingsFilePath, $$"""{"activeAccountId":"{{first.Id}}"}""");
        vm.Settings = await settings.LoadAsync();
        vm.Settings.LeagueInstallPath = _tempDir;
        await vm.ReloadAccountsAsync();
        var before = await File.ReadAllTextAsync(_paths.AccountsFilePath);

        await vm.SyncFromLcuSilentAsync();

        Assert.True(vm.IsLeagueClientLive);
        Assert.DoesNotContain(vm.AllAccounts, a => a.IsLiveConnected);
        Assert.Equal(before, await File.ReadAllTextAsync(_paths.AccountsFilePath));
        Assert.Equal(riotId.Length > 0, vm.RefreshAllCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshAll_SyncsAndPersistsValorantAccountsWithRiotIdViaOpGg(bool streamerMode)
    {
        var protector = new DpapiSecretProtector();
        using var accountStore = new AccountStore(_paths);
        using var settingsStore = new SettingsStore(_paths);
        using var handler = new ValorantOpGgHandler();
        using var opGg = new OpGgRankProvider(handler);
        using var riotApi = new RiotApiRankProvider();
        using var iconCache = new IconCacheService(_paths);
        using var lcu = OfflineClients.League();
        var rankSync = new RankSyncService(opGg, riotApi, iconCache, protector);
        var vm = new MainViewModel(accountStore, settingsStore, protector, OfflineClients.Riot(_paths),
            rankSync, lcu, new LocalizationService(), NullTrayIconService.Instance)
        {
            Settings = new AppSettings
            {
                ProtectedRiotApiKeyBase64 = protector.Protect("riot-only-key"),
                StreamerModeEnabled = streamerMode
            }
        };
        var account = new AccountRecord
        {
            Alias = "Agent",
            Game = RiotGame.Valorant,
            RiotId = "Agent#TAG"
        };
        var withoutRiotId = new AccountRecord
        {
            Alias = "NoTag",
            Game = RiotGame.Valorant,
            RiotId = string.Empty
        };

        await accountStore.SaveAllAsync([account, withoutRiotId]);
        await vm.ReloadAccountsAsync();
        vm.SetGameFilterCommand.Execute(MainViewModel.GameFilterValorant);
        Assert.True(vm.FilteredAccounts[0].CanRefreshRank);
        Assert.True(vm.RefreshAllCommand.CanExecute(null));
        await vm.RefreshAllCommand.ExecuteAsync(null);

        var accounts = await accountStore.LoadAsync();
        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(new ValorantRank(18, "Diamond 1", null), accounts[0].RankSnapshot?.ValorantRank);
        Assert.Equal(184, accounts[0].RankSnapshot?.SummonerLevel);
        Assert.Equal(RankSource.OpGg, accounts[0].RankSnapshot?.Source);
        Assert.Null(accounts[1].RankSnapshot);
        Assert.Equal("Diamond 1", vm.AllAccounts[0].PrimaryRankText);
        Assert.Equal(!streamerMode, vm.AllAccounts[0].HasOpGgProfile);
        Assert.Equal(streamerMode ? string.Empty : "https://op.gg/valorant/profile/Agent-TAG", vm.AllAccounts[0].OpGgUrl);
        Assert.False(vm.AllAccounts[1].CanRefreshRank);
    }

    [Theory]
    [InlineData(RiotGame.LeagueOfLegends)]
    [InlineData(RiotGame.Valorant)]
    public async Task Launch_OnlySuccessChangesHistory(RiotGame game)
    {
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var opGg = new OpGgRankProvider();
        using var api = new RiotApiRankProvider();
        using var icons = new IconCacheService(_paths);
        using var lcu = OfflineClients.League();
        var protector = new DpapiSecretProtector();
        var vm = new MainViewModel(store, settings, protector, OfflineClients.Riot(_paths),
            new RankSyncService(opGg, api, icons, protector), lcu, new LocalizationService(), NullTrayIconService.Instance);
        await store.SaveAllAsync([new AccountRecord { Alias = "A", LastUsedUtc = DateTimeOffset.UtcNow.AddDays(-1) },
            new AccountRecord { Alias = "B", Game = game }]);
        await vm.ReloadAccountsAsync();
        var target = vm.AllAccounts[1];
        var original = await File.ReadAllTextAsync(_paths.AccountsFilePath);

        foreach (var outcome in Enum.GetValues<LoginOutcome>().Where(o => o != LoginOutcome.Success))
        {
            await vm.HandleLaunchResultAsync(target, new LoginResult(outcome));
            Assert.NotEqual(StatusBannerKind.Success, vm.StatusKind);
            Assert.True(vm.AllAccounts[0].IsLastUsed);
            Assert.Null(target.Record.LastUsedUtc);
            Assert.Equal(original, await File.ReadAllTextAsync(_paths.AccountsFilePath));
        }

        await vm.HandleLaunchResultAsync(target, new LoginResult(LoginOutcome.Success));
        await vm.ReloadAccountsAsync();
        Assert.Equal(target.Id, Assert.Single(vm.AllAccounts, a => a.IsLastUsed).Id);
        Assert.DoesNotContain(vm.AllAccounts, a => a.IsLiveConnected);
    }

    [Theory]
    [InlineData(RiotGame.LeagueOfLegends)]
    [InlineData(RiotGame.Valorant)]
    public async Task RefreshAll_PartialFailureWarnsAndPersistsOnlyTheSuccessfulGame(RiotGame failedGame)
    {
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var handler = new DualGameHandler(failedGame);
        using var opGg = new OpGgRankProvider(handler);
        using var api = new RiotApiRankProvider(handler);
        using var icons = new IconCacheService(_paths, handler);
        using var lcu = new LcuClientService(handler, () => false);
        var protector = new DpapiSecretProtector();
        var localization = new LocalizationService();
        var vm = new MainViewModel(store, settings, protector, new RiotClientAutomationService(_paths),
            new RankSyncService(opGg, api, icons, protector), lcu, localization, NullTrayIconService.Instance);
        var previous = DateTimeOffset.UtcNow.AddDays(-3);
        var account = new AccountRecord
        {
            Alias = "Dual", RiotId = "Test#EUW",
            RankSnapshot = new RankSnapshot
            {
                SoloQueue = new QueueRank { Tier = "GOLD" }, LastUpdatedUtc = previous, Source = RankSource.Lcu,
                ValorantRank = new ValorantRank(21, "Ascendant 1", 10), ValorantRatingDelta = 5,
                ValorantLastUpdatedUtc = previous, ValorantSource = RankSource.HenrikDev
            }
        };
        account.SetEnabledGames(true, true, failedGame);
        await store.SaveAllAsync([account]);
        await vm.ReloadAccountsAsync();

        await vm.RefreshAllCommand.ExecuteAsync(null);

        var cached = Assert.Single(await store.LoadAsync()).RankSnapshot!;
        if (failedGame == RiotGame.LeagueOfLegends)
        {
            Assert.Equal("GOLD", cached.SoloQueue?.Tier);
            Assert.Equal(previous, cached.LastUpdatedUtc);
            Assert.Equal(RankSource.Lcu, cached.Source);
            Assert.Equal(18, cached.ValorantRank?.TierId);
            Assert.True(cached.ValorantLastUpdatedUtc > previous);
            Assert.Equal(RankSource.OpGg, cached.ValorantSource);
            Assert.Null(cached.ValorantRatingDelta);
        }
        else
        {
            Assert.Equal("PLATINUM", cached.SoloQueue?.Tier);
            Assert.True(cached.LastUpdatedUtc > previous);
            Assert.Equal(RankSource.OpGg, cached.Source);
            Assert.Equal(21, cached.ValorantRank?.TierId);
            Assert.Equal(previous, cached.ValorantLastUpdatedUtc);
            Assert.Equal(RankSource.HenrikDev, cached.ValorantSource);
            Assert.Equal(5, cached.ValorantRatingDelta);
        }

        var row = Assert.Single(vm.AllAccounts);
        Assert.Equal(failedGame == RiotGame.LeagueOfLegends ? RankSource.Lcu : RankSource.HenrikDev, row.RankSource);
        Assert.Equal(localization.GetString("LabelUpdatedDays", 3), row.LastUpdatedText);
        Assert.Equal(StatusBannerKind.Warning, vm.StatusKind);
        Assert.Equal(localization.GetString("StatusRankSyncPartial", 1,
            $"Dual · {(failedGame == RiotGame.Valorant ? "VALORANT" : "League of Legends")} · OP.GG HTTP 503"),
            vm.StatusMessage);
        Assert.False(row.IsRefreshing);
        Assert.False(vm.IsRefreshingAll);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OverlappingRefresh_PreservesLiveSoloAndOnlineFlexAndValorant(bool delayLiveIcon)
    {
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var handler = new DualGameHandler(pausePath: delayLiveIcon ? "/api/versions.json" : "/valorant/");
        using var opGg = new OpGgRankProvider(handler);
        using var api = new RiotApiRankProvider(handler);
        using var icons = new IconCacheService(_paths, handler);
        using var lcu = new LcuClientService(new ConstantLcuHandler(), () => true);
        var protector = new DpapiSecretProtector();
        var vm = new MainViewModel(store, settings, protector, new RiotClientAutomationService(_paths),
            new RankSyncService(opGg, api, icons, protector), lcu, new LocalizationService(), NullTrayIconService.Instance);
        var account = new AccountRecord
        {
            Alias = "Dual", RiotId = "Hextech Prodigy#EUW",
            RankSnapshot = new RankSnapshot { FlexQueue = new QueueRank { Tier = "BRONZE" } }
        };
        account.SetEnabledGames(true, true, RiotGame.LeagueOfLegends);
        await store.SaveAllAsync([account]);
        await vm.ReloadAccountsAsync();
        vm.Settings.LeagueInstallPath = _tempDir;
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "lockfile"),
            $"LeagueClient:{Environment.ProcessId}:29998:pw:https");

        var pending = delayLiveIcon ? vm.SyncFromLcuSilentAsync() : vm.RefreshAllCommand.ExecuteAsync(null);
        try
        {
            await handler.Paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await (delayLiveIcon ? vm.RefreshAllCommand.ExecuteAsync(null) : vm.SyncFromLcuSilentAsync());
        }
        finally
        {
            handler.Resume.TrySetResult();
            await pending;
        }

        var snapshot = Assert.Single(await store.LoadAsync()).RankSnapshot!;
        Assert.Equal("DIAMOND", snapshot.SoloQueue?.Tier);
        Assert.Null(snapshot.SoloLpDelta);
        Assert.Equal(RankSource.Lcu, snapshot.Source);
        Assert.Equal("SILVER", snapshot.FlexQueue?.Tier);
        Assert.Equal(18, snapshot.ValorantRank?.TierId);
        Assert.Equal(412, snapshot.SummonerLevel);
    }

    private sealed class DualGameHandler(RiotGame? failedGame = null, string? pausePath = null) : HttpMessageHandler
    {
        public TaskCompletionSource Paused { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (pausePath is not null && path.StartsWith(pausePath, StringComparison.Ordinal))
            {
                Paused.TrySetResult();
                await Resume.Task.WaitAsync(token);
            }

            var game = path.StartsWith("/valorant/", StringComparison.Ordinal)
                ? RiotGame.Valorant : RiotGame.LeagueOfLegends;
            if (game == failedGame || path == "/api/versions.json")
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            var html = game == RiotGame.Valorant
                ? """{"profile":{"policy":"PUBLIC","competitiveTier":18}}"""
                : """
                  <section><span>Ranked Solo/Duo</span><strong>Platinum 1</strong>35 LP</section>
                  <section><span>Ranked Flex</span><strong>Silver 2</strong>22 LP</section>
                  """;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html) };
        }
    }

    private sealed class ValorantOpGgHandler : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            Assert.Equal("https://op.gg/valorant/profile/Agent-TAG", request.RequestUri?.AbsoluteUri);
            const string html = """
                <html><body>
                <script>self.__next_f.push([1,"{\"profile\":{\"gameName\":\"Agent\",\"tagLine\":\"TAG\",\"level\":184,\"playerCardId\":null,\"policy\":\"PUBLIC\",\"competitiveTier\":18}}"])</script>
                </body></html>
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            });
        }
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
