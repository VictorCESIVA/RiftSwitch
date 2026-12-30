using System.IO;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class StreamerModeTests
{
    [Theory]
    [InlineData("  LOGIN42 ")]
    [InlineData("Game Name")]
    [InlineData("game name#tag")]
    [InlineData("")]
    public void StreamerMode_MasksIdentityAndProfileActionsWithoutAffectingSelectionOrRanks(string alias)
    {
        var account = new AccountRecord
        {
            Alias = alias,
            Username = "login42",
            RiotId = "Game Name#TAG",
            Note = "private note",
            Tags = ["Duo"]
        };
        account.SetEnabledGames(true, true, RiotGame.Valorant);
        var localization = new LocalizationService();
        var item = new AccountItemViewModel(account, localization);
        var changes = new List<string?>();
        item.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        var initials = item.Initials;

        item.IsStreamerMode = true;

        Assert.False(item.HasOpGgProfile);
        Assert.Empty(item.LeagueOpGgUrl);
        Assert.Empty(item.ValorantOpGgUrl);
        Assert.Empty(item.OpGgUrl);
        Assert.NotEqual(initials, item.Initials);
        Assert.Equal("••••#•••", item.QuickSwitchDetail);
        Assert.Equal("••••#•••", item.RiotIdTooltip);
        Assert.Empty(item.NoteDisplay);
        Assert.Contains(nameof(item.Initials), changes);
        Assert.Contains(nameof(item.HasOpGgProfile), changes);
        Assert.Contains(nameof(item.AliasDisplay), changes);
        Assert.Equal(localization.GetString("LabelStreamerAccount", 1), item.AliasDisplay);
        Assert.True(item.CanRefreshRank);
        Assert.True(item.Matches("Game Name"));
        Assert.Equal(account.Id, item.Id);
        Assert.Equal(alias, item.Alias);
        Assert.Equal("Game Name#TAG", item.RiotId);
        Assert.Equal(["Duo"], item.Tags);

        item.IsStreamerMode = false;

        Assert.Equal(alias, item.AliasDisplay);
        Assert.Equal(initials, item.Initials);
        Assert.True(item.HasOpGgProfile);
        Assert.NotEmpty(item.LeagueOpGgUrl);
        Assert.NotEmpty(item.ValorantOpGgUrl);
        Assert.Equal("private note", item.NoteDisplay);
    }

    [Fact]
    public void CustomAlias_RemainsVisibleInTheListAndEditor()
    {
        var account = new AccountRecord { Alias = "Duo Practice", Username = "login42", RiotId = "Game Name#TAG" };
        var localization = new LocalizationService();
        var item = new AccountItemViewModel(account, localization) { IsStreamerMode = true };
        var editor = new AccountEditorViewModel(localization, new DpapiSecretProtector(), account, isStreamerMode: true);

        Assert.Equal("Duo Practice", item.AliasDisplay);
        Assert.Equal("DP", item.Initials);
        Assert.False(editor.MaskAlias);
        editor.Alias = "LOGIN42";
        Assert.True(editor.MaskAlias);
    }

    [Theory]
    [InlineData("Game Name#TAG", "Game Name")]
    [InlineData(null, "login42")]
    public async Task Prefill_HidesGeneratedAliasEvenWhenEditingItsSource(string? riotId, string expectedAlias)
    {
        var editor = new AccountEditorViewModel(new LocalizationService(), new DpapiSecretProtector(),
            probeActiveSession: _ => Task.FromResult<ActiveSessionPrefill?>(
                new ActiveSessionPrefill("login42", riotId, true, false)), isStreamerMode: true);
        Assert.False(editor.MaskAlias);

        await editor.PrefillFromActiveSessionCommand.ExecuteAsync(null);

        Assert.Equal(expectedAlias, editor.Alias);
        Assert.True(editor.MaskAlias);
        editor.Username = "newlogin";
        editor.RiotId = "Other#TAG";
        Assert.True(editor.MaskAlias);
        editor.Password = "fixture";
        var saved = Assert.IsType<AccountRecord>(editor.TryBuildRecord());
        Assert.Equal(expectedAlias, saved.Alias);
        Assert.True(new AccountEditorViewModel(new LocalizationService(), new DpapiSecretProtector(), saved,
            isStreamerMode: true).MaskAlias);
        editor.Alias = "Duo Practice";
        Assert.False(editor.MaskAlias);
    }

    [Fact]
    public async Task ChangedLogin_PreservesThePrivateAliasAcrossStorageAndBackupUntilRenamed()
    {
        var localization = new LocalizationService();
        var protector = new DpapiSecretProtector();
        var original = new AccountRecord { Alias = "Login42", Username = "login42" };
        var editor = new AccountEditorViewModel(localization, protector, original, isStreamerMode: true)
        {
            Username = "newlogin"
        };
        var edited = Assert.IsType<AccountRecord>(editor.TryBuildRecord());
        var temp = Directory.CreateTempSubdirectory("RiftSwitchStreamer_");
        try
        {
            using var store = new AccountStore(new AppPaths(temp.FullName));
            await store.UpsertAsync(edited);
            var saved = Assert.Single(await store.LoadAsync());
            Assert.Equal(original.Alias, saved.Alias);
            var item = new AccountItemViewModel(saved, localization) { IsStreamerMode = true };
            Assert.Equal(localization.GetString("LabelStreamerAccount", 1), item.AliasDisplay);

            var archive = EncryptedBackupService.ExportToJson([saved], null, "fixture", protector);
            var restored = Assert.Single(EncryptedBackupService.ImportFromJson(archive, "fixture", protector).Accounts);
            Assert.Equal(original.Alias, restored.Alias);
            var reopened = new AccountEditorViewModel(localization, protector, restored, isStreamerMode: true);
            Assert.True(reopened.MaskAlias);
            reopened.Alias = "Practice";
            var renamed = Assert.IsType<AccountRecord>(reopened.TryBuildRecord());
            Assert.Equal("Practice", new AccountItemViewModel(renamed, localization) { IsStreamerMode = true }.AliasDisplay);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
