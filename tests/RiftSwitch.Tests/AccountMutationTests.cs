using System.IO;
using System.Net;
using System.Net.Http;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class AccountMutationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("RiftSwitchMutation_");
    private readonly AppPaths _paths;
    private readonly AccountStore _store;
    private readonly SettingsStore _settings;
    private readonly PausedRankHandler _handler = new();
    private readonly OpGgRankProvider _opGg;
    private readonly RiotApiRankProvider _api;
    private readonly IconCacheService _icons;
    private readonly LcuClientService _lcu;
    private readonly MainViewModel _vm;

    public AccountMutationTests()
    {
        _paths = new AppPaths(_root.FullName);
        _store = new AccountStore(_paths);
        _settings = new SettingsStore(_paths);
        _opGg = new OpGgRankProvider(_handler);
        _api = new RiotApiRankProvider(_handler);
        _icons = new IconCacheService(_paths, _handler);
        _lcu = new LcuClientService(_handler, () => false);
        _vm = CreateDashboard(new DpapiSecretProtector());
    }

    private MainViewModel CreateDashboard(ISecretProtector protector) =>
        new(_store, _settings, protector, new RiotClientAutomationService(_paths),
            new RankSyncService(_opGg, _api, _icons, protector), _lcu, new LocalizationService(),
            NullTrayIconService.Instance);

    [Theory]
    [InlineData("edit")]
    [InlineData("delete")]
    [InlineData("change-profile")]
    public async Task Refresh_FinishingBeforeUiReload_CannotUndoCommittedChanges(string action)
    {
        var account = new AccountRecord
        {
            Alias = "A", Username = "login", RiotId = "Player#EUW", Game = RiotGame.Valorant,
            ProtectedPasswordBase64 = "before"
        };
        await _store.SaveAllAsync([account]);
        await _vm.ReloadAccountsAsync();
        var refresh = _vm.RefreshAllCommand.ExecuteAsync(null);
        try
        {
            await _handler.Requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // Model a command that has committed but whose dispatcher continuation hasn't reloaded the list.
            if (action == "delete")
            {
                await _store.DeleteAsync(account.Id);
            }
            else
            {
                if (action == "change-profile") account.RiotId = "Other#EUW";
                account.ProtectedPasswordBase64 = "replacement";
                account.Note = "edited";
                await _store.UpsertAsync(account);
            }
        }
        finally
        {
            _handler.Resume.TrySetResult();
            await refresh;
        }

        var saved = await _store.LoadAsync();
        if (action == "delete")
        {
            Assert.Empty(saved);
            return;
        }

        var updated = Assert.Single(saved);
        Assert.Equal("replacement", updated.ProtectedPasswordBase64);
        Assert.Equal("edited", updated.Note);
        Assert.Equal(account.RiotId, updated.RiotId);
        if (action == "edit") Assert.Equal(18, updated.RankSnapshot?.ValorantRank?.TierId);
        else Assert.Null(updated.RankSnapshot);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("delete")]
    [InlineData("rename-login")]
    public async Task LaunchHistory_OnlyTouchesTheMatchingLogin(string action)
    {
        var account = new AccountRecord { Username = "login", ProtectedPasswordBase64 = "before" };
        await _store.UpsertAsync(account);
        await _vm.ReloadAccountsAsync();
        var displayed = Assert.Single(_vm.AllAccounts);

        if (action == "delete")
        {
            await _store.DeleteAsync(account.Id);
        }
        else
        {
            if (action == "rename-login") account.Username = "other";
            account.ProtectedPasswordBase64 = "replacement";
            account.RankSnapshot = new RankSnapshot { SummonerLevel = 42 };
            await _store.UpsertAsync(account);
        }

        await _vm.HandleLaunchResultAsync(displayed, new LoginResult(LoginOutcome.Success));

        var saved = await _store.LoadAsync();
        if (action == "delete")
        {
            Assert.Empty(saved);
            return;
        }
        var updated = Assert.Single(saved);
        Assert.Equal("replacement", updated.ProtectedPasswordBase64);
        Assert.Equal(account.Username, updated.Username);
        Assert.Equal(42, updated.RankSnapshot?.SummonerLevel);
        Assert.Equal(action == "edit", updated.LastUsedUtc.HasValue);
    }

    [Theory]
    [InlineData("favorite")]
    [InlineData("main")]
    [InlineData("reorder")]
    [InlineData("clear-icons")]
    public async Task DashboardCommands_DoNotReplaceOtherAccountsWithStaleCopies(string action)
    {
        var first = new AccountRecord { Alias = "First", Username = "abc" };
        var other = new AccountRecord { Alias = "Second", Username = "xyz" };
        await _store.SaveAllAsync([first, other]);
        await _vm.ReloadAccountsAsync();
        var item = _vm.AllAccounts[0];
        other.Note = "newer";
        await _store.UpsertAsync(other);

        switch (action)
        {
            case "favorite": await _vm.ToggleFavoriteCommand.ExecuteAsync(item); break;
            case "main": await _vm.SetLeagueMainCommand.ExecuteAsync(item); break;
            case "reorder": await _vm.ReorderAccountAsync(item, _vm.AllAccounts[1]); break;
            case "clear-icons": _vm.NotifyIconCacheCleared(); break;
        }

        var saved = await _store.LoadAsync();
        Assert.Equal("newer", saved.Single(a => a.Id == other.Id).Note);
        var changed = saved.Single(a => a.Id == first.Id);
        Assert.Equal(action == "favorite", changed.IsFavorite);
        Assert.Equal(action == "main", changed.IsLeagueMain);
        Assert.Equal(action == "reorder" ? 1 : 0, changed.SortOrder);
    }

    [Fact]
    public async Task BulkImport_AnAccountAddedAfterPreviewCannotBeDuplicatedOrOverwritten()
    {
        var rows = BulkImportParser.Parse("new-user:batch-password", []);
        var addedMeanwhile = new AccountRecord { Username = "NEW-USER", ProtectedPasswordBase64 = "keep" };
        await _store.UpsertAsync(addedMeanwhile);

        var counts = await _vm.ApplyBulkImportAsync(rows, true, false, RiotGame.LeagueOfLegends,
            LoLRegion.EUW, null, BulkDuplicatePolicy.Skip);

        Assert.Equal((0, 0, 1), counts);
        Assert.Equal("keep", Assert.Single(await _store.LoadAsync()).ProtectedPasswordBase64);
    }

    [Fact]
    public async Task SavingANewLeagueMainDemotesThePreviousMainInTheSameWrite()
    {
        var old = new AccountRecord { Alias = "First", IsLeagueMain = true };
        var next = new AccountRecord { Alias = "Second", IsLeagueMain = true };
        await _store.UpsertAsync(old);
        await _store.UpsertAsync(next);

        Assert.Equal(next.Id, Assert.Single(await _store.LoadAsync(), a => a.IsLeagueMain).Id);
    }

    [Fact]
    public async Task TwoPendingMoves_PreserveBothChangesInTheDashboardAndOnDisk()
    {
        await _store.SaveAllAsync("ABCD".Select(letter => new AccountRecord { Alias = letter.ToString() }));
        await _vm.ReloadAccountsAsync();
        var items = _vm.AllAccounts.ToArray();

        await QueueWhileSavingAsync(() => Task.WhenAll(
            _vm.ReorderAccountAsync(items[0], items[1]),
            _vm.ReorderAccountAsync(items[2], items[3])));

        Assert.Equal("BADC", string.Concat(_vm.AllAccounts.Select(a => a.Alias)));
        Assert.Equal("BADC", string.Concat((await _store.LoadAsync()).Select(a => a.Alias)));
        Assert.Equal([0, 1, 2, 3], _vm.AllAccounts.Select(a => a.Record.SortOrder));
    }

    [Fact]
    public async Task EditorOpenedDuringAFlagChange_UsesTheCommittedFlags()
    {
        await _store.SaveAllAsync([new AccountRecord { Alias = "A", IsLeagueMain = true }, new AccountRecord { Alias = "B" }]);
        await _vm.ReloadAccountsAsync();
        var a = _vm.AllAccounts[0];
        var b = _vm.AllAccounts[1];
        AccountRecord? edited = null;
        await QueueWhileSavingAsync(async () =>
        {
            var favorite = _vm.ToggleFavoriteCommand.ExecuteAsync(a);
            var main = _vm.SetLeagueMainCommand.ExecuteAsync(b);
            edited = (await _vm.GetAccountForEditingAsync(a.Id))?.Clone();
            await Task.WhenAll(favorite, main);
        });

        Assert.NotNull(edited);
        edited.Note = "Only change";
        await _vm.SaveAccountAsync(edited);
        var rows = await _store.LoadAsync();
        Assert.True(rows[0].IsFavorite);
        Assert.Equal(b.Id, Assert.Single(rows, row => row.IsLeagueMain).Id);
    }

    [Fact]
    public async Task ClearingTheOldMain_DoesNotHideTheNewOne()
    {
        await _store.SaveAllAsync([new AccountRecord { IsLeagueMain = true }, new AccountRecord()]);
        await _vm.ReloadAccountsAsync();
        var a = _vm.AllAccounts[0];
        var b = _vm.AllAccounts[1];
        await QueueWhileSavingAsync(() => Task.WhenAll(
            _vm.SetLeagueMainCommand.ExecuteAsync(b),
            _vm.SetLeagueMainCommand.ExecuteAsync(a)));

        Assert.Equal(b.Id, Assert.Single(await _store.LoadAsync(), row => row.IsLeagueMain).Id);
        Assert.Equal(b.Id, Assert.Single(_vm.AllAccounts, row => row.IsLeagueMain).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Restore_DoesNotPublishPrivateDataWhileChangingStreamerMode(bool enable)
    {
        var original = new AccountRecord { Username = "old", RiotId = "Original#EUW", Note = "old note" };
        var replacement = new AccountRecord { Username = "new", RiotId = "Imported#EUW", Note = "new note" };
        await _store.UpsertAsync(original);
        _vm.Settings = new AppSettings { StreamerModeEnabled = !enable, StartWithWindows = true };
        await _vm.ReloadAccountsAsync();
        var hiddenId = enable ? replacement.Id : original.Id;
        var unmasked = false;
        _vm.AccountsChanged += (_, _) => unmasked |= _vm.AllAccounts.Any(a => a.Id == hiddenId &&
            (a.RiotIdDisplay == a.RiotId || a.NoteDisplay.Length > 0));

        var bundle = new DecryptedBackupBundle([replacement], new BackupSettingsPayload { StreamerModeEnabled = enable });
        var result = await _vm.ImportEncryptedBackupAsync(bundle, BackupImportMode.Replace, restoreSettings: true);

        Assert.True(result.SettingsRestored);
        Assert.True((await _settings.LoadAsync()).StartWithWindows);
        Assert.False(unmasked);
        Assert.Equal(enable, Assert.Single(_vm.AllAccounts).IsStreamerMode);
    }

    private async Task QueueWhileSavingAsync(Func<Task> actions)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var gate = Task.Run(() => _store.UpdateAsync(_ =>
        {
            entered.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
            return false;
        }));
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task pending;
        try { pending = actions(); }
        finally { release.Set(); }
        await Task.WhenAll(gate, pending);
    }

    [Fact]
    public async Task LockedSettingsDuringRestore_ShowsCommittedAccountsAndKeepsPreviousPreferences()
    {
        await _store.UpsertAsync(new AccountRecord { Username = "old" });
        await _vm.ReloadAccountsAsync();
        await _settings.SaveAsync(_vm.Settings);
        var bundle = new DecryptedBackupBundle([new AccountRecord { Username = "new" }],
            new BackupSettingsPayload { StreamerModeEnabled = true });

        using var locked = File.OpenRead(_paths.SettingsFilePath);
        var result = await _vm.ImportEncryptedBackupAsync(bundle, BackupImportMode.Replace, restoreSettings: true);

        Assert.False(result.SettingsRestored);
        Assert.Equal(StatusBannerKind.Warning, _vm.StatusKind);
        Assert.False(_vm.Settings.StreamerModeEnabled);
        Assert.False(_vm.IsStreamerModeEnabled);
        Assert.Equal("new", Assert.Single(_vm.AllAccounts).Record.Username);
        Assert.Equal("new", Assert.Single(await _store.LoadAsync()).Username);
    }

    [Fact]
    public async Task CannotProtectImportedKey_DoesNotStartReplacingAccounts()
    {
        var vm = CreateDashboard(new FailingProtector());
        await _store.UpsertAsync(new AccountRecord { Username = "original" });
        var bundle = new DecryptedBackupBundle([new AccountRecord { Username = "replacement" }],
            new BackupSettingsPayload { RiotApiKey = "fixture" });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vm.ImportEncryptedBackupAsync(bundle, BackupImportMode.Replace, restoreSettings: true));

        Assert.Equal("original", Assert.Single(await _store.LoadAsync()).Username);
    }

    private sealed class FailingProtector : ISecretProtector
    {
        public string Protect(string plainText) => throw new InvalidOperationException();
        public bool TryUnprotect(string value, out string text, out string? error) => throw new NotSupportedException();
    }

    private sealed class PausedRankHandler : HttpMessageHandler
    {
        public TaskCompletionSource Requested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requested.TrySetResult();
            await Resume.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"profile":{"policy":"PUBLIC","competitiveTier":18}}""")
            };
        }
    }

    public void Dispose()
    {
        _store.Dispose();
        _settings.Dispose();
        _opGg.Dispose();
        _api.Dispose();
        _icons.Dispose();
        _lcu.Dispose();
        _handler.Dispose();
        _root.Delete(recursive: true);
    }
}
