using System.IO;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using RiftSwitch.Views;
using Xunit;
using WpfColor = System.Windows.Media.Color;

namespace RiftSwitch.Tests.Visual;

[Trait("Category", "Visual")]
public sealed class VisualCaptureTests
{
    [VisualFact]
    public void CaptureBaselineMainWindow_RendersPopulatedAccountsCleanly()
    {
        var outDir = WpfVisualHarness.ResolveOutputDirectory();
        var screenshotName = Environment.GetEnvironmentVariable("RIFTSWITCH_MAIN_SCREENSHOT_NAME");
        if (string.IsNullOrWhiteSpace(screenshotName))
        {
            screenshotName = "baseline-main.png";
        }

        var outputPath = Path.Combine(outDir, screenshotName);
        var tempRoot = Path.Combine(Path.GetTempPath(), "RiftSwitchVisual_" + Guid.NewGuid().ToString("N"));

        try
        {
            CapturedImageInfo? captured = null;

            WpfVisualHarness.RunOnStaAsync(async () =>
            {
                var paths = new AppPaths(tempRoot);
                paths.EnsureDirectoriesExist();

                var protector = new DpapiSecretProtector();
                var accountStore = new AccountStore(paths);
                var settingsStore = new SettingsStore(paths);
                var localization = new LocalizationService();
                localization.ApplyLanguage("en");

                var challengerIcon = WpfVisualHarness.CreateSampleEmblemPng(
                    Path.Combine(paths.IconCacheDirectory, "sample_challenger.png"),
                    WpfColor.FromRgb(25, 36, 58),
                    WpfColor.FromRgb(244, 200, 116));
                var diamondIcon = WpfVisualHarness.CreateSampleEmblemPng(
                    Path.Combine(paths.IconCacheDirectory, "sample_diamond.png"),
                    WpfColor.FromRgb(18, 35, 66),
                    WpfColor.FromRgb(91, 164, 245));
                var emeraldIcon = WpfVisualHarness.CreateSampleEmblemPng(
                    Path.Combine(paths.IconCacheDirectory, "sample_emerald.png"),
                    WpfColor.FromRgb(14, 48, 34),
                    WpfColor.FromRgb(46, 204, 113));

                var now = DateTimeOffset.UtcNow;
                var accounts = BuildSampleAccounts(protector, challengerIcon, diamondIcon, emeraldIcon, now);
                await accountStore.SaveAllAsync(accounts);

                await settingsStore.SaveAsync(new AppSettings
                {
                    Language = "en",
                    ActiveAccountId = accounts[0].Id
                });

                using var opGg = new OpGgRankProvider();
                using var riotApi = new RiotApiRankProvider();
                using var iconCache = new IconCacheService(paths);
                var rankSync = new RankSyncService(opGg, riotApi, iconCache, protector);
                var automation = new RiotClientAutomationService();
                var lcu = new LcuClientService();
                using var tray = new TrayIconService(localization);

                var vm = new MainViewModel(
                    accountStore,
                    settingsStore,
                    protector,
                    automation,
                    rankSync,
                    lcu,
                    localization,
                    tray);

                vm.Settings = await settingsStore.LoadAsync();
                await vm.ReloadAccountsAsync();

                var window = new MainWindow(
                    vm,
                    localization,
                    protector,
                    iconCache,
                    settingsStore,
                    tray);

                captured = WpfVisualHarness.CaptureWindow(window, outputPath, width: 840, height: 680);
            });

            Assert.NotNull(captured);
            Assert.True(File.Exists(captured.FilePath), $"Expected screenshot at {captured.FilePath}");
            Assert.InRange(captured.PixelWidth, 800, 860);
            Assert.InRange(captured.PixelHeight, 620, 700);
            Assert.True(captured.DistinctSampledColors >= 15, $"Expected rich rendered UI, got only {captured.DistinctSampledColors} distinct colors.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    private static List<AccountRecord> BuildSampleAccounts(
        ISecretProtector protector,
        string challengerIcon,
        string diamondIcon,
        string emeraldIcon,
        DateTimeOffset now)
    {
        var encrypted = protector.Protect("SampleSecret!123");

        return
        [
            new AccountRecord
            {
                Alias = "Main Challenger",
                Username = "rift_main_euw",
                ProtectedPasswordBase64 = encrypted,
                RiotId = "Hextech Prodigy#EUW",
                Region = LoLRegion.EUW,
                Note = "Mid / Control Mages — Peak 1,142 LP",
                SortOrder = 0,
                LastUsedUtc = now.AddHours(-1),
                RankSnapshot = new RankSnapshot
                {
                    SummonerLevel = 412,
                    CachedIconPath = challengerIcon,
                    LastUpdatedUtc = now.AddMinutes(-4),
                    Source = RankSource.Lcu,
                    SoloQueue = new QueueRank
                    {
                        Tier = "CHALLENGER",
                        LeaguePoints = 1084,
                        Wins = 312,
                        Losses = 241
                    },
                    FlexQueue = new QueueRank
                    {
                        Tier = "MASTER",
                        LeaguePoints = 215,
                        Wins = 48,
                        Losses = 31
                    }
                }
            },
            new AccountRecord
            {
                Alias = "KR Bootcamp",
                Username = "bootcamp_kr_01",
                ProtectedPasswordBase64 = encrypted,
                RiotId = "Azir Enjoyer#KR1",
                Region = LoLRegion.KR,
                Note = "Solo queue grind — Azir / Orianna",
                SortOrder = 1,
                LastUsedUtc = now.AddMinutes(-18),
                RankSnapshot = new RankSnapshot
                {
                    SummonerLevel = 238,
                    CachedIconPath = diamondIcon,
                    LastUpdatedUtc = now.AddMinutes(-27),
                    Source = RankSource.OpGg,
                    SoloQueue = new QueueRank
                    {
                        Tier = "DIAMOND",
                        Division = "II",
                        LeaguePoints = 64,
                        Wins = 142,
                        Losses = 138
                    },
                    FlexQueue = new QueueRank
                    {
                        Tier = "EMERALD",
                        Division = "I",
                        LeaguePoints = 40,
                        Wins = 19,
                        Losses = 14
                    }
                }
            },
            new AccountRecord
            {
                Alias = "NA Chill Duo",
                Username = "na_duo_acc",
                ProtectedPasswordBase64 = encrypted,
                RiotId = "Thresh Lantern#NA1",
                Region = LoLRegion.NA,
                Note = "Support flex & clash with friends",
                SortOrder = 2,
                LastUsedUtc = now.AddDays(-1),
                RankSnapshot = new RankSnapshot
                {
                    SummonerLevel = 167,
                    CachedIconPath = emeraldIcon,
                    LastUpdatedUtc = now.AddHours(-3),
                    Source = RankSource.OpGg,
                    SoloQueue = new QueueRank
                    {
                        Tier = "EMERALD",
                        Division = "III",
                        LeaguePoints = 81,
                        Wins = 63,
                        Losses = 74
                    }
                }
            },
            new AccountRecord
            {
                Alias = "EUNE Decay",
                Username = "eune_gold_smurf",
                ProtectedPasswordBase64 = encrypted,
                RiotId = "Arcane Jayce#EUNE",
                Region = LoLRegion.EUNE,
                Note = string.Empty,
                SortOrder = 3,
                LastUsedUtc = now.AddDays(-5),
                RankSnapshot = new RankSnapshot
                {
                    SummonerLevel = 94,
                    LastUpdatedUtc = now.AddDays(-2),
                    Source = RankSource.RiotApi,
                    SoloQueue = new QueueRank
                    {
                        Tier = "GOLD",
                        Division = "I",
                        LeaguePoints = 47,
                        Wins = 28,
                        Losses = 21
                    },
                    FlexQueue = new QueueRank
                    {
                        Tier = "SILVER",
                        Division = "II",
                        LeaguePoints = 18,
                        Wins = 10,
                        Losses = 12
                    }
                }
            },
            new AccountRecord
            {
                Alias = "Fresh Handleveled",
                Username = "fresh_unranked",
                ProtectedPasswordBase64 = encrypted,
                RiotId = "Poro Snack#EUW",
                Region = LoLRegion.EUW,
                Note = "Placements 0/5 — Top lane",
                SortOrder = 4,
                RankSnapshot = new RankSnapshot
                {
                    SummonerLevel = 31,
                    Source = RankSource.None,
                    SoloQueue = new QueueRank
                    {
                        Tier = "UNRANKED"
                    }
                }
            }
        ];
    }
}
