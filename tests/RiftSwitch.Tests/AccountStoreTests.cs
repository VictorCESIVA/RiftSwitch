using System.IO;
using RiftSwitch.Models;
using RiftSwitch.Storage;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class AccountStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AccountStore _store;

    public AccountStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchTests_" + Guid.NewGuid().ToString("N"));
        _store = new AccountStore(new AppPaths(_tempDir));
    }

    [Fact]
    public async Task UpsertLoadUpdateReorderDelete_WorksEndToEnd()
    {
        var acc1 = new AccountRecord
        {
            Alias = "Main",
            Username = "user1",
            ProtectedPasswordBase64 = "enc1",
            RiotId = "PlayerOne#EUW",
            Region = LoLRegion.EUW,
            Note = "Mid lane"
        };
        var acc2 = new AccountRecord
        {
            Alias = "Smurf",
            Username = "user2",
            ProtectedPasswordBase64 = "enc2",
            RiotId = "PlayerTwo#NA1",
            Game = RiotGame.Valorant,
            Region = LoLRegion.NA
        };

        await _store.UpsertAsync(acc1);
        await _store.UpsertAsync(acc2);

        var loaded = await _store.LoadAsync();
        Assert.Equal(2, loaded.Count);
        Assert.Equal("Main", loaded[0].Alias);
        Assert.Equal("Smurf", loaded[1].Alias);
        Assert.Equal(RiotGame.Valorant, loaded[1].Game);

        // Update existing
        acc1.Note = "Jungle";
        await _store.UpsertAsync(acc1);
        var updated = await _store.LoadAsync();
        Assert.Equal("Jungle", updated[0].Note);

        // Reorder via SaveAllAsync
        await _store.SaveAllAsync([updated[1], updated[0]]);
        var reordered = await _store.LoadAsync();
        Assert.Equal("Smurf", reordered[0].Alias);
        Assert.Equal(RiotGame.Valorant, reordered[0].Game);
        Assert.Equal(0, reordered[0].SortOrder);
        Assert.Equal("Main", reordered[1].Alias);
        Assert.Equal(1, reordered[1].SortOrder);

        // Delete
        await _store.DeleteAsync(acc2.Id);
        var remaining = await _store.LoadAsync();
        Assert.Single(remaining);
        Assert.Equal("Main", remaining[0].Alias);
        Assert.Equal(0, remaining[0].SortOrder);
    }

    [Fact]
    public async Task LoadAsync_WithoutGame_DefaultsToLeagueOfLegends()
    {
        var paths = new AppPaths(_tempDir);
        paths.EnsureDirectoriesExist();
        await File.WriteAllTextAsync(paths.AccountsFilePath, """[{"alias":"Main","region":"NA"}]""");

        var account = Assert.Single(await _store.LoadAsync());

        Assert.Equal(RiotGame.LeagueOfLegends, account.Game);
        Assert.Equal(LoLRegion.NA, account.Region);
    }

    [Theory]
    [InlineData("""{"source":"NewProvider"}""")]
    [InlineData("""{"lastUpdatedUtc":"bad-date"}""")]
    [InlineData("""{"soloQueue":{"division":null}}""")]
    [InlineData("""{"valorantRank":{"tierId":15}}""")]
    [InlineData("""{"valorantRank":{"tierName":"Gold"}}""")]
    [InlineData("[1,2,3]")]
    public async Task LoadAsync_IncompatibleRankOnlyDiscardsThatAccountsCache(string invalidCache)
    {
        var paths = new AppPaths(_tempDir);
        paths.EnsureDirectoriesExist();
        var json = $$"""
            [
              {"alias":"A","rankSnapshot":{{invalidCache}},"protectedPasswordBase64":"first","note":"kept"},
              {"alias":"B","protectedPasswordBase64":"second","rankSnapshot":{"source":"HenrikDev"} }
            ]
            """;
        await File.WriteAllTextAsync(paths.AccountsFilePath, json);
        await File.WriteAllTextAsync(paths.AccountsBackupFilePath, """[{"alias":"Stale"}]""");

        var accounts = await _store.LoadAsync();

        Assert.Equal(AccountLoadStatus.Ok, _store.LastLoadStatus);
        Assert.Null(_store.LastCorruptArchivePath);
        Assert.Equal(["first", "second"], accounts.Select(a => a.ProtectedPasswordBase64));
        Assert.Null(accounts[0].RankSnapshot);
        Assert.Equal("kept", accounts[0].Note);
        Assert.Equal(RankSource.HenrikDev, accounts[1].RankSnapshot?.Source);
        Assert.Equal(json, await File.ReadAllTextAsync(paths.AccountsFilePath));
        await _store.SaveAllAsync(accounts);
        Assert.Equal(2, (await _store.LoadAsync()).Count);
    }

    [Fact]
    public async Task LoadAsync_ValorantRatingRemainsOptional()
    {
        var paths = new AppPaths(_tempDir);
        paths.EnsureDirectoriesExist();
        await File.WriteAllTextAsync(paths.AccountsFilePath,
            """[{"alias":"A","rankSnapshot":{"valorantRank":{"tierId":18,"tierName":"Diamond 1"}}}]""");
        var accounts = await _store.LoadAsync();
        await _store.SaveAllAsync(accounts);
        Assert.Equal(new ValorantRank(18, "Diamond 1"), Assert.Single(await _store.LoadAsync()).RankSnapshot?.ValorantRank);
    }

    [Fact]
    public async Task SaveAllAsync_LockedPrimaryKeepsLastCommitAndCleansUpTemporaryFile()
    {
        var paths = new AppPaths(_tempDir);
        await _store.SaveAllAsync([new AccountRecord { Alias = "Before" }]);
        var before = await File.ReadAllBytesAsync(paths.AccountsFilePath);
        await using (File.Open(paths.AccountsFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var failure = await Record.ExceptionAsync(() => _store.SaveAllAsync([new AccountRecord { Alias = "After" }]));
            Assert.True(failure is IOException or UnauthorizedAccessException);
        }

        Assert.Equal(before, await File.ReadAllBytesAsync(paths.AccountsFilePath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task LoadAsync_TruncatedRankObjectStillTriggersFileRecovery()
    {
        var paths = new AppPaths(_tempDir);
        paths.EnsureDirectoriesExist();
        await File.WriteAllTextAsync(paths.AccountsFilePath, """[{"alias":"A","rankSnapshot":{"source":""");
        await File.WriteAllTextAsync(paths.AccountsBackupFilePath, """[{"alias":"Saved"}]""");

        Assert.Equal("Saved", Assert.Single(await _store.LoadAsync()).Alias);
        Assert.Equal(AccountLoadStatus.RecoveredFromBackup, _store.LastLoadStatus);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task LoadAsync_LockedBackupLeavesBrokenPrimaryAvailableForRetry()
    {
        var paths = new AppPaths(_tempDir);
        paths.EnsureDirectoriesExist();
        await File.WriteAllTextAsync(paths.AccountsFilePath, "{broken");
        await File.WriteAllTextAsync(paths.AccountsBackupFilePath, """[{"alias":"My Account"}]""");
        await using (File.Open(paths.AccountsBackupFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => _store.LoadAsync());
            Assert.Equal("{broken", await File.ReadAllTextAsync(paths.AccountsFilePath));
            Assert.Null(_store.LastCorruptArchivePath);
        }

        var recovered = Assert.Single(await _store.LoadAsync());
        Assert.Equal("My Account", recovered.Alias);
        Assert.Equal("{broken", await File.ReadAllTextAsync(_store.LastCorruptArchivePath!));
        Assert.Equal(await File.ReadAllTextAsync(paths.AccountsBackupFilePath),
            await File.ReadAllTextAsync(paths.AccountsFilePath));
    }

    [Fact]
    public async Task LoadAsync_WhenLastCommittedListWasEmptyDoesNotReviveAnOlderGeneration()
    {
        var paths = new AppPaths(_tempDir);
        var deleted = new AccountRecord { Alias = "Deleted" };
        await _store.UpsertAsync(deleted);
        await _store.DeleteAsync(deleted.Id);
        await _store.UpsertAsync(new AccountRecord { Alias = "Later" });
        await File.WriteAllTextAsync(paths.AccountsFilePath, "{broken");

        Assert.Empty(await _store.LoadAsync());
        Assert.Equal(AccountLoadStatus.RecoveredFromBackup, _store.LastLoadStatus);
    }

    [Fact]
    public async Task LoadAsync_CannotArchive_DoesNotReportASuccessfulReset()
    {
        var paths = new AppPaths(_tempDir);
        paths.EnsureDirectoriesExist();
        await File.WriteAllTextAsync(paths.AccountsFilePath, "{broken");
        await using var locked = File.Open(paths.AccountsFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);

        await Assert.ThrowsAnyAsync<IOException>(() => _store.LoadAsync());
        Assert.Null(_store.LastCorruptArchivePath);
        Assert.Equal("{broken", await File.ReadAllTextAsync(paths.AccountsFilePath));
    }

    [Fact]
    public async Task LoadAsync_CorruptAccountsJson_RecoversFromBackupAndArchivesCorruptFile()
    {
        var paths = new AppPaths(_tempDir);
        var acc1 = new AccountRecord { Alias = "Main", Username = "u1", RiotId = "One#EUW" };
        var acc2 = new AccountRecord { Alias = "Smurf", Username = "u2", RiotId = "Two#EUW" };

        // First save writes accounts.json; second save creates accounts.json.bak from the valid previous file.
        await _store.SaveAllAsync([acc1, acc2]);
        acc2.Note = "Updated note";
        await _store.SaveAllAsync([acc1, acc2]);
        Assert.True(File.Exists(paths.AccountsBackupFilePath));

        await File.WriteAllTextAsync(paths.AccountsFilePath, "{ truncated corrupt json");

        var recovered = await _store.LoadAsync();
        Assert.Equal(AccountLoadStatus.RecoveredFromBackup, _store.LastLoadStatus);
        Assert.NotNull(_store.LastCorruptArchivePath);
        Assert.True(File.Exists(_store.LastCorruptArchivePath));
        Assert.Equal(2, recovered.Count);
        Assert.Equal("Main", recovered[0].Alias);
        Assert.Equal("Smurf", recovered[1].Alias);
    }

    [Fact]
    public async Task LoadAsync_CorruptAccountsJsonWithoutBackup_ResetsCleanlyWithoutThrowing()
    {
        var paths = new AppPaths(_tempDir);
        paths.EnsureDirectoriesExist();
        await File.WriteAllTextAsync(paths.AccountsFilePath, "{ broken json without backup");

        var loaded = await _store.LoadAsync();
        Assert.Empty(loaded);
        Assert.Equal(AccountLoadStatus.ResetCorruptFile, _store.LastLoadStatus);
        Assert.NotNull(_store.LastCorruptArchivePath);
        Assert.True(File.Exists(_store.LastCorruptArchivePath));
    }

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
