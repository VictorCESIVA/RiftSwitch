using System.IO;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class TrayQuickSwitchViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;

    public TrayQuickSwitchViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchTrayVmTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_tempDir);
        _paths.EnsureDirectoriesExist();
    }

    [Fact]
    public void PopoverPolicy_BlocksOpenOnlyWhenGameMatchRunning_AndAutoClosesWhenMatchStarts()
    {
        Assert.True(TrayQuickSwitchViewModel.ShouldAllowOpen(isGameMatchRunning: false));
        Assert.False(TrayQuickSwitchViewModel.ShouldAllowOpen(isGameMatchRunning: true));

        Assert.True(TrayQuickSwitchViewModel.ShouldAutoClose(isPopoverOpen: true, isGameMatchRunning: true));
        Assert.False(TrayQuickSwitchViewModel.ShouldAutoClose(isPopoverOpen: false, isGameMatchRunning: true));
        Assert.False(TrayQuickSwitchViewModel.ShouldAutoClose(isPopoverOpen: true, isGameMatchRunning: false));
    }

    [Fact]
    public async Task SpotlightAndSearch_PrioritizeLiveThenLastUsed_ExcludeFromList_AndFilter()
    {
        var protector = new DpapiSecretProtector();
        var accountStore = new AccountStore(_paths);
        var settingsStore = new SettingsStore(_paths);
        var localization = new LocalizationService();
        localization.ApplyLanguage("en");

        using var opGg = new OpGgRankProvider();
        using var riotApi = new RiotApiRankProvider();
        using var iconCache = new IconCacheService(_paths);
        var rankSync = new RankSyncService(opGg, riotApi, iconCache, protector);
        var automation = new RiotClientAutomationService(_paths);
        using var lcu = new LcuClientService();
        var tray = NullTrayIconService.Instance;

        var now = DateTimeOffset.UtcNow;
        var activeAcc = new AccountRecord
        {
            Alias = "Main Challenger",
            Username = "main_u",
            RiotId = "Hextech Prodigy#EUW",
            Region = LoLRegion.EUW,
            SortOrder = 0,
            LastUsedUtc = now.AddMinutes(-5),
            RankSnapshot = new RankSnapshot
            {
                SoloQueue = new QueueRank { Tier = "CHALLENGER", LeaguePoints = 1084, Wins = 100, Losses = 80 }
            }
        };
        var krAcc = new AccountRecord
        {
            Alias = "KR Bootcamp",
            Username = "kr_u",
            RiotId = "Azir Enjoyer#KR1",
            Region = LoLRegion.KR,
            SortOrder = 1,
            LastUsedUtc = now.AddHours(-1),
            RankSnapshot = new RankSnapshot
            {
                SoloQueue = new QueueRank { Tier = "DIAMOND", Division = "II", LeaguePoints = 64 }
            }
        };
        var valorant = new AccountRecord
        {
            Alias = "Chill Duo",
            Username = "agent_u",
            RiotId = "SagePlayer#NA1",
            Game = RiotGame.Valorant,
            SortOrder = 2
        };

        await accountStore.SaveAllAsync([activeAcc, krAcc, valorant]);
        await settingsStore.SaveAsync(new AppSettings
        {
            Language = "en",
            SortMode = MainViewModel.SortModeCustom
        });

        var mainVm = new MainViewModel(accountStore, settingsStore, protector, automation, rankSync, lcu, localization, tray);
        mainVm.Settings = await settingsStore.LoadAsync();
        await mainVm.ReloadAccountsAsync();

        using var quickVm = new TrayQuickSwitchViewModel(mainVm, localization);

        // Last used account becomes spotlight and does not duplicate in OtherAccounts
        Assert.NotNull(quickVm.SpotlightAccount);
        Assert.Equal("Main Challenger", quickVm.SpotlightAccount!.Alias);
        Assert.Equal(["KR Bootcamp", "Chill Duo"], quickVm.OtherAccounts.Select(a => a.Alias));
        Assert.Equal(localization.GetString("LabelAccountCountMany", 2), quickVm.OtherAccountsCountText);

        // Live-connected account takes priority over last used when present
        mainVm.AllAccounts[1].Status = AccountStatus.Live;
        quickVm.RefreshFromMain();
        Assert.Equal("KR Bootcamp", quickVm.SpotlightAccount!.Alias);
        Assert.Equal(localization.GetString("BadgeLive"), quickVm.SpotlightAccount.StatusLabel);
        Assert.Equal(["Main Challenger", "Chill Duo"], quickVm.OtherAccounts.Select(a => a.Alias));

        // Filtering hides non-matching spotlight and lists matching rows cleanly
        quickVm.IsSearchOpen = true;
        quickVm.SearchQuery = "EUW";
        Assert.Null(quickVm.SpotlightAccount);
        Assert.Single(quickVm.OtherAccounts);
        Assert.Equal("Main Challenger", quickVm.OtherAccounts[0].Alias);

        quickVm.SearchQuery = "valorant";
        mainVm.SearchQuery = "valorant";
        Assert.Equal(valorant.Id, Assert.Single(quickVm.OtherAccounts).Id);
        Assert.Equal(valorant.Id, Assert.Single(mainVm.FilteredAccounts).Id);

        foreach (var query in new[] { "lol", " LeAGue ", "VALO", "azir", "#na1", "NoMatch", "" })
        {
            quickVm.SearchQuery = mainVm.SearchQuery = query;
            var shown = quickVm.OtherAccounts.Select(a => a.Id).ToList();
            if (quickVm.SpotlightAccount is { } primary) shown.Add(primary.Id);
            Assert.Equal(mainVm.FilteredAccounts.Select(a => a.Id).Order(), shown.Order());
        }
        quickVm.SearchQuery = "valo";

        // Closing search clears query and restores spotlight + full list
        quickVm.ToggleSearchCommand.Execute(null);
        Assert.False(quickVm.IsSearchOpen);
        Assert.Equal(string.Empty, quickVm.SearchQuery);
        Assert.NotNull(quickVm.SpotlightAccount);
        Assert.Equal(2, quickVm.OtherAccounts.Count);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
