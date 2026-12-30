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

// WPF shares Application.Current and its language dictionaries across the entire test process.
[CollectionDefinition("WPF", DisableParallelization = true)]
public sealed class WpfCollection;

[Collection("WPF")]
[Trait("Category", "Visual")]
public sealed class VisualCaptureTests
{
    [VisualFact]
    public void CaptureMainPopulatedFr_RendersLeagueAndValorantAccounts()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "main-populated-fr.png");
        CaptureMainWindowScenario(
            outputPath,
            language: "fr",
            populateAccounts: true,
            isClientLive: true,
            markFirstAccountLive: true,
            searchQuery: string.Empty,
            sortMode: MainViewModel.SortModeCustom,
            statusKind: StatusBannerKind.None,
            statusMessage: string.Empty);
    }

    [VisualFact]
    public void CaptureMainPopulatedEn_RendersLeagueAndValorantAccounts()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "main-populated-en.png");
        CaptureMainWindowScenario(
            outputPath,
            language: "en",
            populateAccounts: true,
            isClientLive: true,
            markFirstAccountLive: true,
            searchQuery: string.Empty,
            sortMode: MainViewModel.SortModeCustom,
            statusKind: StatusBannerKind.None,
            statusMessage: string.Empty);
    }

    [VisualFact]
    public void MainWindow_CompactAndWide()
    {
        foreach (var (width, height) in new[] { (660, 480), (1280, 800) })
        {
            var path = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), $"main-{width}.png");
            CaptureMainWindowScenario(path, "fr", true, true, true, "", MainViewModel.SortModeRank,
                StatusBannerKind.None, width: width, height: height);
        }
    }

    [VisualFact]
    public void CaptureMainStatusEn_RendersWarningBannerAndFilteredAccounts()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "main-status-en.png");
        CaptureMainWindowScenario(
            outputPath,
            language: "en",
            populateAccounts: true,
            isClientLive: false,
            markFirstAccountLive: false,
            searchQuery: "EUW",
            sortMode: MainViewModel.SortModeCustom,
            statusKind: StatusBannerKind.Warning,
            statusMessageKey: "StatusManualVerification");
    }

    [VisualFact]
    public void CaptureMainEmptyFr_RendersEmptyState()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "main-empty-fr.png");
        CaptureMainWindowScenario(
            outputPath,
            language: "fr",
            populateAccounts: false,
            isClientLive: false,
            markFirstAccountLive: false,
            searchQuery: string.Empty,
            sortMode: MainViewModel.SortModeCustom,
            statusKind: StatusBannerKind.None,
            statusMessage: string.Empty);
    }

    [VisualFact]
    public void StreamerSettings_UsesTheSameMainAccountLabelAsTheDashboard()
    {
        WpfVisualHarness.RunOnSta(() =>
        {
            var localization = new LocalizationService();
            var main = new AccountRecord { Alias = "Login42", Username = "login42", IsLeagueMain = true, SortOrder = 2 };
            using var icons = new IconCacheService(new AppPaths(WpfVisualHarness.ResolveOutputDirectory()));
            foreach (var language in new[] { "en", "fr" })
            {
                WpfVisualHarness.ApplyCleanLanguage(localization, language);
                var options = new AppSettings { StartWithWindows = true, StreamerModeEnabled = true };
                var settings = new SettingsViewModel(options, localization, new DpapiSecretProtector(), icons, accounts: [main]);
                var item = new AccountItemViewModel(main, localization) { IsStreamerMode = true };
                Assert.Contains(item.AliasDisplay, settings.MainLeagueAccountStatusText);
                Assert.DoesNotContain(main.Alias, settings.MainLeagueAccountStatusText);

                options.StreamerModeEnabled = false;
                var masking = false;
                var normal = new SettingsViewModel(options, localization, new DpapiSecretProtector(), icons,
                    accounts: [main], isStreamerModeEnabled: () => masking);
                Assert.Contains(main.Alias, normal.MainLeagueAccountStatusText);

                // During restore the dashboard can mask incoming accounts before Settings is saved.
                masking = true;
                Assert.Contains(item.AliasDisplay, normal.MainLeagueAccountStatusText);
                Assert.DoesNotContain(main.Alias, normal.MainLeagueAccountStatusText);
            }
        });
    }

    [VisualFact]
    public void StreamerEditor_MasksExistingAndPrefilledIdentitiesInBothLanguages()
    {
        WpfVisualHarness.RunOnStaAsync(async () =>
        {
            foreach (var language in new[] { "en", "fr" })
            {
                var localization = new LocalizationService();
                WpfVisualHarness.ApplyCleanLanguage(localization, language);
                var record = new AccountRecord
                {
                    Alias = "Login42",
                    Username = "login42",
                    RiotId = "Game Name#TAG",
                    Note = "private note",
                    Tags = ["Duo"]
                };
                var editor = new AccountEditorViewModel(localization, new DpapiSecretProtector(), record, isStreamerMode: true);
                var item = new AccountItemViewModel(record, localization) { IsStreamerMode = true };
                Assert.Equal(language == "en" ? "Account 1" : "Compte 1", item.AliasDisplay);
                var window = new AccountEditorWindow(editor);
                var path = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), $"editor-streamer-{language}.png");
                WpfVisualHarness.CaptureWindow(window, path, inspect: () =>
                {
                    Assert.False(window.RiotIdBox.IsVisible);
                    Assert.False(window.NoteBox.IsVisible);
                    Assert.False(window.UsernameBox.IsVisible);
                    Assert.False(window.AliasBox.IsVisible);
                    Assert.True(window.TagsBox.IsVisible);
                    var saved = Assert.IsType<AccountRecord>(editor.TryBuildRecord());
                    Assert.Equal(record.Alias, saved.Alias);
                    Assert.Equal(record.Username, saved.Username);
                    Assert.Equal(record.RiotId, saved.RiotId);
                    Assert.Equal(record.Note, saved.Note);

                    window.RevealRiotId.IsChecked = true;
                    Assert.True(window.RiotIdBox.IsVisible);
                    Assert.False(window.NoteBox.IsVisible);
                    Assert.False(window.UsernameBox.IsVisible);
                    Assert.False(window.AliasBox.IsVisible);
                    window.RiotIdBox.Text = "Updated#TAG";
                    window.RevealRiotId.IsChecked = false;
                    Assert.False(window.RiotIdBox.IsVisible);
                    window.RevealNote.IsChecked = true;
                    Assert.True(window.NoteBox.IsVisible);
                    window.NoteBox.Text = "updated note";
                    window.RevealNote.IsChecked = false;
                    Assert.False(window.NoteBox.IsVisible);
                    window.RevealAlias.IsChecked = true;
                    Assert.True(window.AliasBox.IsVisible);
                    window.AliasBox.Text = "Duo Practice";
                    Assert.True(window.AliasBox.IsVisible);
                    var edited = Assert.IsType<AccountRecord>(editor.TryBuildRecord());
                    Assert.Equal("Duo Practice", edited.Alias);
                    Assert.Equal("Updated#TAG", edited.RiotId);
                    Assert.Equal("updated note", edited.Note);
                });

                var prefill = new AccountEditorViewModel(localization, new DpapiSecretProtector(),
                    probeActiveSession: _ => Task.FromResult<ActiveSessionPrefill?>(
                        new ActiveSessionPrefill("login42", "Game Name#TAG", true, false)), isStreamerMode: true);
                var add = new AccountEditorWindow(prefill);
                await prefill.PrefillFromActiveSessionCommand.ExecuteAsync(null);
                var prefillPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), $"editor-prefill-streamer-{language}.png");
                WpfVisualHarness.CaptureWindow(add, prefillPath, inspect: () =>
                {
                    Assert.False(add.AliasBox.IsVisible);
                    Assert.False(add.UsernameBox.IsVisible);
                    Assert.False(add.RiotIdBox.IsVisible);
                });
            }
        });
    }

    [VisualFact]
    public void CaptureAccountEditorFr_RendersCleanlyWithoutClipping()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "editor-fr.png");
        CaptureEditorScenario(outputPath, "fr");
    }

    [VisualFact]
    public void CaptureAccountEditorEn_RendersCleanlyWithoutClipping()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "editor-en.png");
        CaptureEditorScenario(outputPath, "en", RiotGame.Valorant);
    }

    [VisualFact]
    public void CaptureSettingsFr_RendersPathValidityBadgesAndControlsCleanly()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "settings-fr.png");
        CaptureSettingsScenario(outputPath, "fr");
    }

    [VisualFact]
    public void CaptureSettingsEn_RendersPathValidityBadgesAndControlsCleanly()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "settings-en.png");
        CaptureSettingsScenario(outputPath, "en");
    }

    [VisualFact]
    public void SettingsImport_BlocksSaveAndClosesTheDraftOnlyWhenPreferencesWereRestored()
    {
        var root = Directory.CreateTempSubdirectory("RiftSwitchSettingsImport_");
        try
        {
            WpfVisualHarness.RunOnStaAsync(async () =>
            {
                var protector = new DpapiSecretProtector();
                using var icons = new IconCacheService(new AppPaths(root.FullName));
                var settings = new AppSettings { StartWithWindows = true };
                var draft = new SettingsViewModel(settings, new LocalizationService(), protector, icons);
                var window = new SettingsWindow(draft)
                {
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
                    Left = -32000, Top = -32000, ShowActivated = false, ShowInTaskbar = false
                };
                try
                {
                    window.Show();
                    window.ApiKeyBox.Password = "unsaved-key";
                    draft.AutoUpdateEnabled = false;
                    await Assert.ThrowsAsync<InvalidBackupPasswordException>(() =>
                        window.RunBackupImportAsync(() => throw new InvalidBackupPasswordException("Test failure")));
                    Assert.True(window.SaveButton.IsEnabled);

                    await window.RunBackupImportAsync(async () =>
                    {
                        await Task.Yield();
                        Assert.False(window.SaveButton.IsEnabled);
                        window.SaveButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        window.Close();
                        Assert.True(window.IsVisible);
                        return new BackupImportResult(1, 0, 0, SettingsRestored: false);
                    });
                    Assert.True(window.IsVisible);
                    Assert.True(window.SaveButton.IsEnabled);
                    Assert.False(draft.BuildUpdatedSettings().AutoUpdateEnabled);
                    Assert.Equal("unsaved-key", draft.RiotApiKey);

                    await window.RunBackupImportAsync(() =>
                        Task.FromResult(new BackupImportResult(1, 0, 0, SettingsRestored: true)));
                    Assert.False(window.IsVisible);
                    Assert.Null(window.ResultSettings);
                }
                finally
                {
                    if (window.IsVisible) window.Close();
                }
            });
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [VisualFact]
    public void CaptureConfirmDangerFr_RendersDarkDangerDialog()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "confirm-fr.png");
        CapturedImageInfo? captured = null;

        WpfVisualHarness.RunOnSta(() =>
        {
            var localization = new LocalizationService();
            WpfVisualHarness.ApplyCleanLanguage(localization, "fr");

            var window = new ConfirmDialogWindow(
                localization.GetString("ConfirmDeleteTitle"),
                localization.GetString("ConfirmDeleteMessage", "Main Challenger"),
                localization.GetString("BtnDelete"),
                localization.GetString("BtnCancel"),
                isDanger: true);

            captured = WpfVisualHarness.CaptureWindow(window, outputPath);
        });

        AssertCapturedImageValid(captured, minWidth: 380, minHeight: 150);
    }

    [VisualFact]
    public void CaptureTrayQuickSwitchFr_RendersSpotlightAndQuickSwitchAccounts()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "tray-quickswitch-fr.png");
        CaptureTrayQuickSwitchScenario(outputPath, language: "fr", openSearch: false, searchQuery: string.Empty, spotlightGame: RiotGame.Valorant);
    }

    [VisualFact]
    public void CaptureTrayQuickSwitchSpotlightHotkeyFr_RendersCenteredKeyboardMode()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "tray-quickswitch-spotlight-fr.png");
        CaptureTrayQuickSwitchScenario(outputPath, language: "fr", openSearch: true, searchQuery: string.Empty, spotlightMode: true);
    }

    [VisualFact]
    public void CaptureTrayQuickSwitchSpotlightHotkeyEn_RendersCenteredKeyboardMode()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "tray-quickswitch-spotlight-en.png");
        CaptureTrayQuickSwitchScenario(outputPath, language: "en", openSearch: true, searchQuery: string.Empty, spotlightMode: true);
    }

    [VisualFact]
    public void CaptureMainStreamerModeFr_RendersMaskedSensitiveFields()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "main-streamer-fr.png");
        CaptureMainWindowScenario(
            outputPath,
            language: "fr",
            populateAccounts: true,
            isClientLive: true,
            markFirstAccountLive: true,
            searchQuery: string.Empty,
            sortMode: MainViewModel.SortModeCustom,
            statusKind: StatusBannerKind.None,
            streamerMode: true);
    }

    [VisualFact]
    public void CaptureBulkImportFr_RendersPreviewAndOptionsCleanly()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "bulk-import-fr.png");
        CaptureBulkImportScenario(outputPath, "fr");
    }

    [VisualFact]
    public void CaptureBulkImportEn_RendersPreviewAndOptionsCleanly()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "bulk-import-en.png");
        CaptureBulkImportScenario(outputPath, "en");
    }

    private static void CaptureBulkImportScenario(string outputPath, string language)
    {
        CapturedImageInfo? captured = null;

        WpfVisualHarness.RunOnSta(() =>
        {
            var localization = new LocalizationService();
            WpfVisualHarness.ApplyCleanLanguage(localization, language);

            var existing = new List<AccountRecord>
            {
                new() { Alias = "Main Challenger", Username = "rift_main_euw" }
            };
            var vm = new BulkImportViewModel(localization, existing)
            {
                RawText = "smurf_one:Pass123!:EUW Smurf:Smurf#EUW\nrift_main_euw:NewPass999\nbadline\nsmurf_two:Pass456!",
                BatchTag = "Smurf"
            };

            var window = new BulkImportWindow(vm);
            captured = WpfVisualHarness.CaptureWindow(window, outputPath);
        });

        AssertCapturedImageValid(captured, minWidth: 580, minHeight: 450);
    }

    [VisualFact]
    public void CaptureTrayQuickSwitchEnSearch_RendersFilterAndCompactList()
    {
        var outputPath = Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), "tray-quickswitch-en.png");
        CaptureTrayQuickSwitchScenario(outputPath, language: "en", openSearch: true, searchQuery: "EUW");
    }

    private static void CaptureMainWindowScenario(
        string outputPath,
        string language,
        bool populateAccounts,
        bool isClientLive,
        bool markFirstAccountLive,
        string searchQuery,
        string sortMode,
        StatusBannerKind statusKind,
        string? statusMessage = null,
        string? statusMessageKey = null, int width = 840, int height = 680, bool streamerMode = false)
    {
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
                WpfVisualHarness.ApplyCleanLanguage(localization, language);

                if (populateAccounts)
                {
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
                    if (streamerMode)
                    {
                        accounts[0].Alias = accounts[0].Username;
                        accounts[1].Alias = accounts[1].RiotId.Split('#')[0];
                    }
                    accounts[0].LastUsedUtc = now;
                    await accountStore.SaveAllAsync(accounts);
                }

                await settingsStore.SaveAsync(new AppSettings
                {
                    Language = language,
                    SortMode = sortMode,
                    WindowWidth = 840,
                    WindowHeight = 680,
                    StreamerModeEnabled = streamerMode
                });

                using var opGg = new OpGgRankProvider();
                using var riotApi = new RiotApiRankProvider();
                using var iconCache = new IconCacheService(paths);
                var rankSync = new RankSyncService(opGg, riotApi, iconCache, protector);
                var automation = OfflineClients.Riot(paths);
                using var lcu = OfflineClients.League();
                var tray = NullTrayIconService.Instance;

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
                vm.SelectedSortOption = vm.SortOptions.FirstOrDefault(o => o.Key == sortMode) ?? vm.SortOptions[0];
                await vm.ReloadAccountsAsync();

                vm.IsLeagueClientLive = isClientLive;
                if (markFirstAccountLive && vm.FilteredAccounts.Count > 0)
                {
                    vm.FilteredAccounts[0].Status = AccountStatus.Live;
                }

                if (!string.IsNullOrEmpty(searchQuery))
                {
                    vm.SearchQuery = searchQuery;
                }

                if (statusKind != StatusBannerKind.None)
                {
                    vm.StatusKind = statusKind;
                    vm.StatusMessage = !string.IsNullOrEmpty(statusMessageKey)
                        ? localization.GetString(statusMessageKey)
                        : statusMessage ?? string.Empty;
                }

                var window = new MainWindow(
                    vm,
                    localization,
                    protector,
                    iconCache,
                    settingsStore,
                    tray);

                captured = WpfVisualHarness.CaptureWindow(window, outputPath, width, height, inspect: () =>
                {
                    Assert.Equal(populateAccounts, window.SearchBox.IsVisible);
                    Assert.Equal(populateAccounts, window.SortComboBox.IsVisible);
                    if (!populateAccounts) return;
                    if (streamerMode)
                    {
                        Assert.True(vm.IsStreamerModeEnabled);
                        Assert.True(vm.RefreshAllCommand.CanExecute(null));
                        Assert.Equal("••••#•••", vm.FilteredAccounts[0].RiotIdDisplay);
                    }
                    window.SearchBox.Text = "  valoRant ";
                    Assert.Equal(2, vm.FilteredAccounts.Count);
                    Assert.Contains(vm.FilteredAccounts, a => a.IsMultiGame);
                    Assert.Contains(vm.FilteredAccounts, a => !a.IsLeague);
                    window.SearchBox.Text = "no such account";
                    Assert.True(vm.IsEmptyFiltered);
                    vm.ClearSearchCommand.Execute(null);
                    Assert.Equal(vm.AllAccounts.Count, vm.FilteredAccounts.Count);
                });

                if (streamerMode)
                {
                    var quick = new TrayQuickSwitchWindow(vm, localization, enableAutoHide: false);
                    vm.IsStreamerModeEnabled = false;
                    quick.ViewModel.MoveSelection(1);
                    var selected = quick.ViewModel.SelectedAccount;
                    vm.StatusMessage = vm.AllAccounts[0].Alias;
                    quick.ViewModel.ShowToast(vm.AllAccounts[0].RiotId, autoDismissMs: 0);
                    vm.IsStreamerModeEnabled = true;
                    Assert.Same(selected, quick.ViewModel.SelectedAccount);
                    Assert.True(quick.ViewModel.HasRankRefreshAccounts);
                    Assert.Empty(vm.StatusMessage);
                    Assert.Empty(quick.ViewModel.ToastMessage);
                    Assert.Equal(localization.GetString("LabelStreamerAccount", 1), quick.ViewModel.SpotlightAccount!.AliasDisplay);
                    Assert.Equal(localization.GetString("LabelStreamerAccount", 2), quick.ViewModel.OtherAccounts[0].AliasDisplay);
                    WpfVisualHarness.CaptureWindow(quick, Path.Combine(WpfVisualHarness.ResolveOutputDirectory(), $"tray-streamer-{language}.png"));
                }
            });

            AssertCapturedImageValid(captured, minWidth: width - 32, minHeight: height - 64);
        }
        finally
        {
            DeleteTempDirectorySafe(tempRoot);
        }
    }

    private static void CaptureTrayQuickSwitchScenario(
        string outputPath,
        string language,
        bool openSearch,
        string searchQuery,
        RiotGame spotlightGame = RiotGame.LeagueOfLegends,
        bool spotlightMode = false)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "RiftSwitchTrayVisual_" + Guid.NewGuid().ToString("N"));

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
                WpfVisualHarness.ApplyCleanLanguage(localization, language);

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

                var accounts = BuildSampleAccounts(protector, challengerIcon, diamondIcon, emeraldIcon, DateTimeOffset.UtcNow);
                accounts.First(account => account.Game == spotlightGame).LastUsedUtc = DateTimeOffset.UtcNow;
                await accountStore.SaveAllAsync(accounts);

                await settingsStore.SaveAsync(new AppSettings
                {
                    Language = language,
                    SortMode = MainViewModel.SortModeRank
                });

                using var opGg = new OpGgRankProvider();
                using var riotApi = new RiotApiRankProvider();
                using var iconCache = new IconCacheService(paths);
                var rankSync = new RankSyncService(opGg, riotApi, iconCache, protector);
                var automation = OfflineClients.Riot(paths);
                using var lcu = OfflineClients.League();
                var tray = NullTrayIconService.Instance;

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
                vm.SelectedSortOption = vm.SortOptions.FirstOrDefault(o => o.Key == MainViewModel.SortModeRank) ?? vm.SortOptions[0];
                await vm.ReloadAccountsAsync();

                var window = new TrayQuickSwitchWindow(vm, localization, isGameRunning: () => false, enableAutoHide: false);
                window.ViewModel.IsSpotlightMode = spotlightMode;
                if (openSearch)
                {
                    window.ViewModel.IsSearchOpen = true;
                    window.ViewModel.SearchQuery = searchQuery;
                }
                window.ViewModel.EnsureValidSelection();

                captured = WpfVisualHarness.CaptureWindow(window, outputPath);
            });

            AssertCapturedImageValid(captured, minWidth: 350, minHeight: 250);
        }
        finally
        {
            DeleteTempDirectorySafe(tempRoot);
        }
    }

    private static void CaptureEditorScenario(string outputPath, string language, RiotGame game = RiotGame.LeagueOfLegends)
    {
        CapturedImageInfo? captured = null;

        WpfVisualHarness.RunOnSta(() =>
        {
            var localization = new LocalizationService();
            WpfVisualHarness.ApplyCleanLanguage(localization, language);
            var protector = new DpapiSecretProtector();

            var editorVm = new AccountEditorViewModel(localization, protector)
            {
                Alias = game == RiotGame.Valorant ? "Evening scrims" : "Main Challenger",
                Username = game == RiotGame.Valorant ? "evening_scrims" : "rift_main_euw",
                RiotId = game == RiotGame.Valorant ? "Late Shift#VLR" : "Hextech Prodigy#EUW",
                SelectedGame = game,
                SelectedRegion = LoLRegionMetadata.Get(LoLRegion.EUW)
            };

            var window = new AccountEditorWindow(editorVm);
            window.PasswordBoxControl.Password = "SuperSecret!123";

            captured = WpfVisualHarness.CaptureWindow(window, outputPath, inspect: () =>
            {
                Assert.True(window.AliasBox.IsVisible);
                Assert.True(window.UsernameBox.IsVisible);
                Assert.True(window.RiotIdBox.IsVisible);
                Assert.True(window.NoteBox.IsVisible);
                Assert.False(window.RevealRiotId.IsVisible);
            });
        });

        AssertCapturedImageValid(captured, minWidth: 500, minHeight: 450);
    }

    private static void CaptureSettingsScenario(string outputPath, string language)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "RiftSwitchSettingsVisual_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(tempRoot);
            paths.EnsureDirectoriesExist();
            var dummyRiotExe = Path.Combine(tempRoot, "RiotClientServices.exe");
            File.WriteAllText(dummyRiotExe, "stub");
            var missingLeagueDir = Path.Combine(tempRoot, "League of Legends");

            CapturedImageInfo? captured = null;

            WpfVisualHarness.RunOnSta(() =>
            {
                var localization = new LocalizationService();
                WpfVisualHarness.ApplyCleanLanguage(localization, language);
                var protector = new DpapiSecretProtector();
                using var iconCache = new IconCacheService(paths);

                var settings = new AppSettings
                {
                    Language = language,
                    StartWithWindows = true,
                    RiotClientPath = dummyRiotExe,
                    LeagueInstallPath = missingLeagueDir,
                    ProtectedRiotApiKeyBase64 = protector.Protect("RGAPI-demo-sample-key-1234")
                };

                var vm = new SettingsViewModel(settings, localization, protector, iconCache)
                {
                    FeedbackMessage = localization.GetString("SettingsCacheCleared")
                };

                var window = new SettingsWindow(vm);
                captured = WpfVisualHarness.CaptureWindow(window, outputPath);
            });

            AssertCapturedImageValid(captured, minWidth: 500, minHeight: 450);
        }
        finally
        {
            DeleteTempDirectorySafe(tempRoot);
        }
    }

    private static void AssertCapturedImageValid(CapturedImageInfo? captured, int minWidth, int minHeight)
    {
        Assert.NotNull(captured);
        Assert.True(File.Exists(captured.FilePath), $"Expected screenshot at {captured.FilePath}");
        Assert.True(captured.PixelWidth >= minWidth, $"Expected width >= {minWidth}, got {captured.PixelWidth}");
        Assert.True(captured.PixelHeight >= minHeight, $"Expected height >= {minHeight}, got {captured.PixelHeight}");
        Assert.True(captured.DistinctSampledColors >= 12, $"Expected rich rendered UI, got only {captured.DistinctSampledColors} distinct colors.");
    }

    private static void DeleteTempDirectorySafe(string path)
    {
        for (var i = 0; i < 5 && Directory.Exists(path); i++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                break;
            }
            catch (IOException)
            {
                Thread.Sleep(25);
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

        var mainAcc = new AccountRecord
        {
            Alias = "Main Challenger",
            Username = "rift_main_euw",
            ProtectedPasswordBase64 = encrypted,
            RiotId = "Hextech Prodigy#EUW",
            Region = LoLRegion.EUW,
            Note = "Mid / Control Mages — Peak 1,142 LP",
            Tags = ["Main", "Tryhard"],
            IsFavorite = true,
            IsLeagueMain = true,
            SortOrder = 0,
            LastUsedUtc = now.AddHours(-1),
            RankSnapshot = new RankSnapshot
            {
                SummonerLevel = 412,
                CachedIconPath = challengerIcon,
                LastUpdatedUtc = now.AddMinutes(-4),
                Source = RankSource.Lcu,
                SoloLpDelta = 24,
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
                },
                ValorantRank = new ValorantRank(22, "Ascendant 2", 45),
                ValorantRatingDelta = 18
            }
        };
        mainAcc.SetEnabledGames(true, true, RiotGame.LeagueOfLegends);
        return
        [
            mainAcc,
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
                Game = RiotGame.Valorant,
                Alias = "Evening scrims with the squad",
                Username = "evening_scrims",
                ProtectedPasswordBase64 = encrypted,
                RiotId = "Late Shift#VLR",
                Note = "Controller",
                SortOrder = 3,
                LastUsedUtc = now.AddDays(-2),
                RankSnapshot = new RankSnapshot
                {
                    SummonerLevel = 184,
                    ValorantRank = new ValorantRank(22, "Ascendant 2", null),
                    LastUpdatedUtc = now.AddMinutes(-42),
                    Source = RankSource.OpGg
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
                SortOrder = 4,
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
                SortOrder = 5,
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
