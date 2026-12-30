using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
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
        editor.Alias = "Duo Practice";
        Assert.False(editor.MaskAlias);
    }
}
