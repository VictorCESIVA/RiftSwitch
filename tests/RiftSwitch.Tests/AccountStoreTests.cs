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
