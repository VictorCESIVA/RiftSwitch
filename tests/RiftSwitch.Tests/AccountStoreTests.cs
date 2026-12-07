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
            Region = LoLRegion.NA
        };

        await _store.UpsertAsync(acc1);
        await _store.UpsertAsync(acc2);

        var loaded = await _store.LoadAsync();
        Assert.Equal(2, loaded.Count);
        Assert.Equal("Main", loaded[0].Alias);
        Assert.Equal("Smurf", loaded[1].Alias);

        // Update existing
        acc1.Note = "Jungle";
        await _store.UpsertAsync(acc1);
        var updated = await _store.LoadAsync();
        Assert.Equal("Jungle", updated[0].Note);

        // Reorder via SaveAllAsync
        await _store.SaveAllAsync([updated[1], updated[0]]);
        var reordered = await _store.LoadAsync();
        Assert.Equal("Smurf", reordered[0].Alias);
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

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
