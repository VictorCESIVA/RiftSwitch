using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows.Automation;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class MultiGameAndV15ViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;

    public MultiGameAndV15ViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchV15Tests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_tempDir);
        _paths.EnsureDirectoriesExist();
    }

    [Theory]
    [InlineData("last-used")]
    [InlineData("valorant")]
    [InlineData("no-main")]
    [InlineData("disabled")]
    [InlineData("cold-main")]
    [InlineData("exited-main")]
    [InlineData("cancelled-identity")]
    public async Task LeagueLaunch_DoesNotGuessWhoOwnsTheLiveConfig(string state)
    {
        var protector = new DpapiSecretProtector();
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        var running = state is "last-used" or "cold-main" or "exited-main" or "cancelled-identity";
        using var handler = new LeaguePollHandler();
        using var op = new OpGgRankProvider(handler);
        using var api = new RiotApiRankProvider(handler);
        using var icons = new IconCacheService(_paths, handler);
        using var lcu = new LcuClientService(handler, () => running);
        var backend = new FakeSessionBackend
        {
            RiotRunning = true,
            ValorantBootstrapping = state == "valorant",
            Session = new RiotSessionProbe(RiotSessionState.SignedInKnown, "dual")
        };
        var sync = new LeagueSettingsSyncService(_paths);
        var vm = new MainViewModel(store, settings, protector, new RiotClientAutomationService(_paths, backend),
            new RankSyncService(op, api, icons, protector), lcu, new LocalizationService(), NullTrayIconService.Instance,
            leagueSettingsSync: sync)
        {
            Settings = new AppSettings
            {
                RiotClientPath = Path.Combine(_tempDir, "RiotClientServices.exe"),
                LeagueInstallPath = _tempDir,
                SyncLeagueMainSettings = state != "disabled"
            }
        };
        File.WriteAllText(vm.Settings.RiotClientPath, "test double");
        var main = new AccountRecord { Username = "dual", RiotId = "B#EUW", IsLeagueMain = state != "no-main" };
        main.SetEnabledGames(true, true, RiotGame.Valorant);
        if (state == "last-used") main.LastUsedUtc = DateTimeOffset.UtcNow;
        var alt = new AccountRecord { Username = "alt", ProtectedPasswordBase64 = protector.Protect("fixture") };
        await store.SaveAllAsync([main, alt]);
        await vm.ReloadAccountsAsync();
        if (state == "valorant") await vm.SyncFromLcuSilentAsync();

        Directory.CreateDirectory(Path.Combine(_tempDir, "Config"));
        var live = sync.GetLeaguePersistedSettingsPath(_tempDir);
        File.WriteAllText(live, """{"account":"main"}""");
        Assert.True(sync.CaptureFromLeague(_tempDir, main.Id));
        if (state is "cold-main" or "exited-main" or "cancelled-identity")
            File.WriteAllText(Path.Combine(_tempDir, "lockfile"), "LeagueClient:fake:12345:fixture:https");
        if (state == "exited-main")
        {
            File.WriteAllText(_paths.LeagueOriginalBackupPath, """{"first":true}""");
            await vm.SyncFromLcuSilentAsync();
        }
        File.WriteAllText(live, """{"account":"other"}""");
        if (state == "exited-main")
        {
            // The Main changed a binding and closed the client between two polls.
            running = false;
            await vm.SyncFromLcuSilentAsync();
        }
        if (state == "cancelled-identity")
            handler.BeforeReply = () => { vm.CancelSwitchCommand.Execute(null); return Task.CompletedTask; };
        if (state == "disabled") File.SetAttributes(live, FileAttributes.ReadOnly);
        try
        {
            await vm.SwitchAccountByIdAsync(alt.Id);
            Assert.False(vm.IsSwitching);
            if (state == "cold-main")
            {
                Assert.Equal(["/lol-summoner/v1/current-summoner"], handler.Requests);
                Assert.Equal("""{"account":"other"}""", File.ReadAllText(_paths.GetLeagueProfilePath(main.Id)));
                Assert.True(sync.IsLeagueConfigReadOnly(_tempDir));
                return;
            }
            Assert.Equal("""{"account":"main"}""", File.ReadAllText(_paths.GetLeagueProfilePath(main.Id)));
            if (state == "exited-main")
            {
                Assert.Equal("""{"first":true}""", File.ReadAllText(_paths.LeagueOriginalBackupPath));
                Assert.Equal("""{"account":"other"}""", File.ReadAllText(_paths.LeaguePreviousBackupPath));
                Assert.True(sync.IsLeagueConfigReadOnly(_tempDir));
            }
            if (state == "cancelled-identity") Assert.Single(handler.Requests);
            if (state is "no-main" or "last-used" or "cancelled-identity")
            {
                Assert.Equal("""{"account":"other"}""", File.ReadAllText(live));
                Assert.False(sync.IsLeagueConfigReadOnly(_tempDir));
            }
            if (state == "disabled") Assert.True(sync.IsLeagueConfigReadOnly(_tempDir));
        }
        finally
        {
            File.SetAttributes(live, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task DisablingSyncAndChangingFolders_ReleasesOnlyThePreviousInstallation()
    {
        var sync = new LeagueSettingsSyncService(_paths);
        var second = Path.Combine(_tempDir, "other");
        var oldFile = sync.GetLeaguePersistedSettingsPath(_tempDir);
        var nextFile = sync.GetLeaguePersistedSettingsPath(second);
        var protector = new DpapiSecretProtector();
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var op = new OpGgRankProvider();
        using var api = new RiotApiRankProvider();
        using var icons = new IconCacheService(_paths);
        using var lcu = new LcuClientService(null, () => false);
        var vm = new MainViewModel(store, settings, protector, new RiotClientAutomationService(_paths, new FakeSessionBackend()),
            new RankSyncService(op, api, icons, protector), lcu, new LocalizationService(), NullTrayIconService.Instance,
            leagueSettingsSync: sync)
        {
            Settings = new AppSettings { LeagueInstallPath = _tempDir, SyncLeagueMainSettings = true }
        };
        foreach (var path in new[] { oldFile, nextFile })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{}");
            File.SetAttributes(path, FileAttributes.ReadOnly);
        }

        try
        {
            await vm.ApplySettingsAsync(new AppSettings { LeagueInstallPath = second, SyncLeagueMainSettings = false });
            Assert.False(sync.IsLeagueConfigReadOnly(_tempDir));
            Assert.True(sync.IsLeagueConfigReadOnly(second));
        }
        finally
        {
            File.SetAttributes(oldFile, FileAttributes.Normal);
            File.SetAttributes(nextFile, FileAttributes.Normal);
        }
    }

    [Theory]
    [InlineData("promote")]
    [InlineData("change-during-poll")]
    [InlineData("change-during-icon")]
    [InlineData("change-before-promotion")]
    public async Task AutomaticCapture_RequiresTheSameInstallationAndAnUnambiguousProfile(string action)
    {
        var sync = new LeagueSettingsSyncService(_paths);
        var next = action == "promote" ? _tempDir : Path.Combine(_tempDir, "other");
        Directory.CreateDirectory(Path.Combine(next, "Config"));
        File.WriteAllText(Path.Combine(_tempDir, "lockfile"), "LeagueClient:fake:12345:fixture:https");
        var live = sync.GetLeaguePersistedSettingsPath(next);
        var a = new AccountRecord { RiotId = "A#EUW", IsLeagueMain = action != "change-during-poll" };
        var b = new AccountRecord { RiotId = "B#EUW", IsLeagueMain = !a.IsLeagueMain };
        File.WriteAllText(live, """{"owner":"B"}""");
        Assert.True(sync.CaptureFromLeague(next, b.Id));
        File.WriteAllText(live, """{"owner":"A"}""");
        Assert.True(sync.CaptureFromLeague(next, a.Id));

        var protector = new DpapiSecretProtector();
        using var store = new AccountStore(_paths);
        using var settings = new SettingsStore(_paths);
        using var handler = new LeaguePollHandler();
        using var op = new OpGgRankProvider(handler);
        using var api = new RiotApiRankProvider(handler);
        using var icons = new IconCacheService(_paths, handler);
        using var lcu = new LcuClientService(handler, () => true);
        var vm = new MainViewModel(store, settings, protector, new RiotClientAutomationService(_paths, new FakeSessionBackend()),
            new RankSyncService(op, api, icons, protector), lcu, new LocalizationService(), NullTrayIconService.Instance,
            leagueSettingsSync: sync)
        {
            Settings = new AppSettings { LeagueInstallPath = _tempDir, SyncLeagueMainSettings = action != "change-before-promotion" }
        };
        await store.SaveAllAsync([a, b]);
        await vm.ReloadAccountsAsync();
        Task ChangePath() => vm.ApplySettingsAsync(new AppSettings { LeagueInstallPath = next, SyncLeagueMainSettings = true });
        if (action == "change-during-poll") handler.BeforeReply = ChangePath;
        if (action == "change-during-icon") handler.BeforeIconReply = ChangePath;
        try
        {
            if (action == "promote") Assert.True(sync.ApplyMainProfileReadOnly(next, a.Id));
            await vm.SyncFromLcuSilentAsync();
            if (action is "change-during-poll" or "change-during-icon")
            {
                Assert.Equal(next, vm.Settings.LeagueInstallPath);
                Assert.False(vm.AllAccounts[1].IsLiveConnected);
                Assert.Null(vm.AllAccounts[1].Record.RankSnapshot);
                Assert.Null(vm.AllAccounts[1].Record.LastUsedUtc);
            }
            else
            {
                Assert.True(vm.AllAccounts[1].IsLiveConnected);
                if (action == "change-before-promotion") await ChangePath();
                await vm.SetLeagueMainCommand.ExecuteAsync(vm.AllAccounts[1]);
                if (action == "promote") await vm.SyncFromLcuSilentAsync();
            }
            Assert.Equal("""{"owner":"B"}""", File.ReadAllText(_paths.GetLeagueProfilePath(b.Id)));
            Assert.Equal(action == "promote", sync.IsLeagueConfigReadOnly(next));
        }
        finally
        {
            File.SetAttributes(live, FileAttributes.Normal);
        }
    }

    private sealed class LeaguePollHandler : HttpMessageHandler
    {
        public Func<Task>? BeforeReply { get; set; }
        public Func<Task>? BeforeIconReply { get; set; }
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(request.RequestUri!.AbsolutePath);
            if (request.RequestUri.AbsolutePath == "/api/versions.json" && BeforeIconReply is not null)
                await BeforeIconReply();
            if (request.RequestUri?.AbsolutePath != "/lol-summoner/v1/current-summoner")
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (BeforeReply is not null) await BeforeReply();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"gameName":"B","tagLine":"EUW","profileIconId":123}""")
            };
        }
    }

    [Fact]
    public async Task V14AccountsJson_DeserializesCleanlyWithBackwardCompatibleDefaults()
    {
        const string legacyJson = """
        [
          {
            "id": "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
            "alias": "Legacy LoL",
            "username": "legacy_user",
            "protectedPasswordBase64": "cipher",
            "riotId": "Legacy#EUW",
            "game": "LeagueOfLegends",
            "region": "EUW",
            "note": "Old note",
            "sortOrder": 0
          }
        ]
        """;

        await File.WriteAllTextAsync(_paths.AccountsFilePath, legacyJson);
        using var store = new AccountStore(_paths);
        var loaded = await store.LoadAsync();

        var acc = Assert.Single(loaded);
        Assert.Equal("Legacy LoL", acc.Alias);
        Assert.False(acc.IsFavorite);
        Assert.False(acc.IsLeagueMain);
        Assert.Empty(acc.Tags);
        Assert.False(acc.IsMultiGame);
        Assert.Equal([RiotGame.LeagueOfLegends], acc.GetEnabledGames());
    }

    [Fact]
    public async Task MultiGameRankSync_UpdatesBothGamesIndependentlyAndComputesDeltas()
    {
        var protector = new DpapiSecretProtector();
        using var handler = new MultiGameMockHandler();
        using var opGg = new OpGgRankProvider(handler);
        using var riotApi = new RiotApiRankProvider(handler);
        using var icons = new IconCacheService(_paths, handler);
        var sync = new RankSyncService(opGg, riotApi, icons, protector);

        var account = new AccountRecord
        {
            Alias = "Dual Main",
            Username = "dual_u",
            RiotId = "Caps#EUW",
            Region = LoLRegion.EUW,
            RankSnapshot = new RankSnapshot
            {
                SoloQueue = new QueueRank { Tier = "DIAMOND", Division = "II", LeaguePoints = 85, Wins = 30, Losses = 20 },
                ValorantRank = new ValorantRank(21, "Ascendant 1", 75)
            }
        };
        account.SetEnabledGames(league: true, valorant: true, preferred: RiotGame.LeagueOfLegends);

        var result = await sync.SyncOnlineAsync(account, new AppSettings());
        Assert.True(result.Success);

        // Diamond II 85 LP -> Diamond I 15 LP = +30 LP continuous delta
        Assert.Equal("DIAMOND", result.Snapshot.SoloQueue?.Tier);
        Assert.Equal("I", result.Snapshot.SoloQueue?.Division);
        Assert.Equal(15, result.Snapshot.SoloQueue?.LeaguePoints);
        Assert.Equal(30, result.Snapshot.SoloLpDelta);

        // Valorant rank also synced independently on the same account
        Assert.Equal(new ValorantRank(27, "Radiant", null), result.Snapshot.ValorantRank);

        // Continuous LP delta check across Master boundary & RR delta check
        var d1 = new QueueRank { Tier = "DIAMOND", Division = "I", LeaguePoints = 90 };
        var master = new QueueRank { Tier = "MASTER", LeaguePoints = 15 };
        Assert.Equal(25, QueueRank.ComputeLpDelta(d1, master));

        var prevVal = new ValorantRank(21, "Ascendant 1", 80);
        var currVal = new ValorantRank(22, "Ascendant 2", 5);
        Assert.Equal(25, RankSnapshot.ComputeValorantDelta(prevVal, currVal));
    }

    [Fact]
    public async Task FavoritesPinningGameFiltersTagFiltersDragDropDuplicatesAndStreamerMode_WorkTogether()
    {
        var protector = new DpapiSecretProtector();
        using var store = new AccountStore(_paths);
        using var settingsStore = new SettingsStore(_paths);
        var localization = new LocalizationService();
        localization.ApplyLanguage("en");

        using var opGg = new OpGgRankProvider();
        using var riotApi = new RiotApiRankProvider();
        using var icons = new IconCacheService(_paths);
        using var lcu = OfflineClients.League();
        var sync = new RankSyncService(opGg, riotApi, icons, protector);
        var automation = OfflineClients.Riot(_paths);

        var accA = new AccountRecord
        {
            Alias = "Alpha LoL",
            Username = "shared_login",
            RiotId = "Alpha#EUW",
            Region = LoLRegion.EUW,
            Note = "Secret coaching note",
            Tags = ["Main", "Clash"],
            IsFavorite = false,
            SortOrder = 0,
            RankSnapshot = new RankSnapshot { SoloQueue = new QueueRank { Tier = "GOLD", Division = "I", LeaguePoints = 50 } }
        };
        var accB = new AccountRecord
        {
            Alias = "Beta Dual",
            Username = "beta_u",
            RiotId = "Beta#EUW",
            Region = LoLRegion.EUW,
            Tags = ["Smurf"],
            IsFavorite = true,
            SortOrder = 1
        };
        accB.SetEnabledGames(true, true, RiotGame.Valorant);

        var accC = new AccountRecord
        {
            Alias = "Gamma Valo",
            Username = "gamma_u",
            RiotId = "Gamma#NA1",
            Game = RiotGame.Valorant,
            Tags = ["Clash"],
            IsFavorite = false,
            SortOrder = 2
        };

        await store.SaveAllAsync([accA, accB, accC]);
        await settingsStore.SaveAsync(new AppSettings
        {
            SortMode = MainViewModel.SortModeRank,
            StreamerModeEnabled = true,
            RiotClientPath = Path.Combine(_tempDir, "RiotClientServices.exe"),
            LeagueInstallPath = _tempDir
        });

        var vm = new MainViewModel(store, settingsStore, protector, automation, sync, lcu, localization, NullTrayIconService.Instance);
        await vm.InitializeAsync();
        Assert.False(vm.IsLeagueClientLive);
        Assert.Equal(_tempDir, vm.Settings.LeagueInstallPath);

        // Streamer Mode masks Riot ID and hides note while keeping Alias and tags visible
        Assert.True(vm.IsStreamerModeEnabled);
        Assert.Equal("••••#•••", vm.FilteredAccounts[0].RiotIdDisplay);
        Assert.Equal(string.Empty, vm.FilteredAccounts.First(a => a.Alias == "Alpha LoL").NoteDisplay);

        // Favorites are always pinned first even in Rank sort
        Assert.Equal("Beta Dual", vm.FilteredAccounts[0].Alias);

        // Game filters
        vm.SetGameFilterCommand.Execute("valorant");
        Assert.Equal(["Beta Dual", "Gamma Valo"], vm.FilteredAccounts.Select(a => a.Alias));

        vm.SetGameFilterCommand.Execute("lol");
        Assert.Equal(["Beta Dual", "Alpha LoL"], vm.FilteredAccounts.Select(a => a.Alias));

        vm.SetGameFilterCommand.Execute("all");
        vm.FilterByTagCommand.Execute("Clash");
        Assert.Equal(["Alpha LoL", "Gamma Valo"], vm.FilteredAccounts.Select(a => a.Alias));
        vm.ClearTagFilterCommand.Execute(null);

        // Drag-and-drop reorder works in Custom sort within same IsFavorite group, blocks crossing favorite boundary
        vm.SelectedSortOption = vm.SortOptions.First(o => o.Key == MainViewModel.SortModeCustom);
        // The property setter starts an asynchronous save. Read through the same store before teardown.
        Assert.Equal(MainViewModel.SortModeCustom, (await settingsStore.LoadAsync()).SortMode);
        var favItem = vm.FilteredAccounts[0];
        var alphaItem = vm.FilteredAccounts[1];
        var gammaItem = vm.FilteredAccounts[2];

        await vm.ReorderAccountAsync(favItem, alphaItem);
        Assert.Equal("Beta Dual", vm.FilteredAccounts[0].Alias);

        await vm.ReorderAccountAsync(gammaItem, alphaItem);
        Assert.Equal(["Beta Dual", "Gamma Valo", "Alpha LoL"], vm.FilteredAccounts.Select(a => a.Alias));

        // Duplicate detection flags shared Username and RiotId (excluding self)
        var dup = vm.FindDuplicates(new AccountRecord { Username = "SHARED_LOGIN", RiotId = "gamma#na1" });
        Assert.True(dup.HasDuplicates);
        Assert.Single(dup.UsernameMatches);
        Assert.Single(dup.RiotIdMatches);

        // TrayQuickSwitchViewModel keyboard navigation
        using var quickVm = new TrayQuickSwitchViewModel(vm, localization);
        quickVm.EnsureValidSelection();
        Assert.NotNull(quickVm.SelectedAccount);
        var firstSel = quickVm.SelectedAccount!;
        quickVm.MoveSelection(1);
        Assert.NotEqual(firstSel.Id, quickVm.SelectedAccount!.Id);
        quickVm.MoveSelection(-1);
        Assert.Equal(firstSel.Id, quickVm.SelectedAccount!.Id);
    }

    [Fact]
    public async Task SyncFromLcuSilentAsync_MarksValorantAccountLiveViaRiotClientSession()
    {
        var protector = new DpapiSecretProtector();
        using var store = new AccountStore(_paths);
        using var settingsStore = new SettingsStore(_paths);
        using var opGg = new OpGgRankProvider();
        using var riotApi = new RiotApiRankProvider();
        using var icons = new IconCacheService(_paths);
        using var lcu = OfflineClients.League();
        var sync = new RankSyncService(opGg, riotApi, icons, protector);

        var backend = new FakeSessionBackend
        {
            RiotRunning = true,
            ValorantBootstrapping = true,
            Session = new RiotSessionProbe(RiotSessionState.SignedInKnown, "valo_login", "Jett#EUW")
        };
        var automation = new RiotClientAutomationService(_paths, backend);

        var lolAcc = new AccountRecord { Alias = "LoL", Username = "lol_login", RiotId = "Mid#EUW" };
        var valAcc = new AccountRecord { Alias = "Valo", Username = "VALO_LOGIN", RiotId = "Jett#EUW", Game = RiotGame.Valorant };
        await store.SaveAllAsync([lolAcc, valAcc]);

        await settingsStore.SaveAsync(new AppSettings
        {
            LeagueInstallPath = _tempDir,
            RiotClientPath = Path.Combine(_tempDir, "RiotClientServices.exe"),
            StreamerModeEnabled = true
        });
        var vm = new MainViewModel(store, settingsStore, protector, automation, sync, lcu, new LocalizationService(), NullTrayIconService.Instance);
        await vm.InitializeAsync();
        Assert.True(vm.IsStreamerModeEnabled);
        Assert.Equal(2, vm.AllAccounts.Count);
        Assert.All(vm.AllAccounts, a => Assert.False(a.IsLiveConnected));
        Assert.All(await store.LoadAsync(), a => Assert.Null(a.LastUsedUtc));

        await vm.SyncFromLcuSilentAsync();

        var live = Assert.Single(vm.AllAccounts, a => a.IsLiveConnected);
        Assert.Equal(valAcc.Id, live.Id);
        Assert.NotNull(live.Record.LastUsedUtc);
    }

    [Fact]
    public void AccountEditor_MultiGameSelectionAndSessionPrefill_WorkCleanly()
    {
        var localization = new LocalizationService();
        var protector = new DpapiSecretProtector();

        var editor = new AccountEditorViewModel(
            localization,
            protector,
            existing: null,
            probeActiveSession: _ => Task.FromResult<ActiveSessionPrefill?>(
                new ActiveSessionPrefill("detected_user", "TenZ#NA1", IsLeagueRunning: true, IsValorantRunning: true)),
            isStreamerMode: true);

        Assert.False(editor.ShowUsername);
        editor.PrefillFromActiveSessionCommand.Execute(null);

        Assert.Equal("detected_user", editor.Username);
        Assert.Equal("TenZ#NA1", editor.RiotId);
        Assert.Equal("TenZ", editor.Alias);
        Assert.True(editor.IsLeagueEnabled);
        Assert.True(editor.IsValorantEnabled);
        Assert.True(editor.ShowDefaultGameSelector);

        editor.Password = "MySecret!1";
        editor.DefaultGame = RiotGame.Valorant;
        editor.TagsText = "Main, Duo, main,  ";
        editor.IsFavorite = true;
        editor.IsLeagueMain = true;

        var built = editor.TryBuildRecord();
        Assert.NotNull(built);
        Assert.True(built!.IsMultiGame);
        Assert.Equal(RiotGame.Valorant, built.Game);
        Assert.Equal(["Main", "Duo"], built.Tags);
        Assert.True(built.IsFavorite);
        Assert.True(built.IsLeagueMain);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class MultiGameMockHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "ddragon.leagueoflegends.com")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""["15.24.1"]""", Encoding.UTF8, "application/json")
                });
            }

            if (uri.AbsolutePath.Contains("profileicon", StringComparison.OrdinalIgnoreCase) ||
                uri.AbsolutePath.Contains("profile_icons", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([0x89, 0x50, 0x4E, 0x47])
                });
            }

            if (uri.AbsolutePath.StartsWith("/valorant/profile/", StringComparison.Ordinal))
            {
                const string valHtml = """
                <html><body>
                <script>self.__next_f.push([1,"{\"profile\":{\"gameName\":\"Caps\",\"tagLine\":\"EUW\",\"level\":210,\"playerCardId\":null,\"policy\":\"PUBLIC\",\"competitiveTier\":27}}"])</script>
                </body></html>
                """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(valHtml, Encoding.UTF8, "text/html")
                });
            }

            const string lolHtml = """
            <html>
            <head><meta name="description" content="Caps#EUW / Diamond 1 15 LP / 50Win 30Lose Win rate 63%" /></head>
            <body></body>
            </html>
            """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(lolHtml, Encoding.UTF8, "text/html")
            });
        }
    }

    internal sealed class FakeSessionBackend : IRiotAutomationBackend
    {
        public bool RiotRunning { get; init; }
        public bool ValorantBootstrapping { get; init; }
        public RiotSessionProbe Session { get; init; } = new(RiotSessionState.Unknown);
        public DateTime UtcNow => DateTime.UtcNow;

        public IReadOnlyList<GameProcessIdentity> GetRunningMatches() => [];
        public bool IsGameStarted(RiotGame game) => false;
        public bool IsGameBootstrapping(RiotGame game) => game == RiotGame.Valorant && ValorantBootstrapping;
        public bool IsAnyRiotClientProcessRunning() => RiotRunning;
        public Task<RiotSessionProbe> ProbeSessionAsync(CancellationToken cancellationToken) => Task.FromResult(Session);
        public Task<RiotSignOutResponse> SendSignOutAsync(CancellationToken cancellationToken) => Task.FromResult(new RiotSignOutResponse(false, null));
        public Task TerminateGameProcessesAsync(IReadOnlyList<GameProcessIdentity> approvedMatches, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task TerminateRiotClientAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public void StartRiotClient(System.Diagnostics.ProcessStartInfo startInfo) { }
        public IntPtr FindRiotClientWindow() => IntPtr.Zero;
        public void BringWindowToFront(IntPtr hwnd) { }
        public void WakeAccessibility(IntPtr hwnd) { }
        public CredentialFieldProbe ProbeLoginFields(IntPtr hwnd, bool checkManualChallenge) => new(IntPtr.Zero, null, null, false, false, false);
        public Task FillAndSubmitAsync(IntPtr hwnd, AutomationElement? usernameBox, AutomationElement? passwordBox, string username, string password, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<LoginResult> MonitorPostSubmitAsync(RiotGame game, IntPtr hwnd, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult(new LoginResult(LoginOutcome.Success));
        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
