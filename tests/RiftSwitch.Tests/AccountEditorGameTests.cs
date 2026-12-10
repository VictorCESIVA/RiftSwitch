using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.ViewModels;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class AccountEditorGameTests
{
    [Fact]
    public void AddAccount_CanSelectValorantWithoutChoosingLeagueRegion()
    {
        var editor = new AccountEditorViewModel(new LocalizationService(), new DpapiSecretProtector())
        {
            Alias = "Duelist",
            Username = "riot-login",
            Password = "test-password",
            RiotId = "Duelist#EU"
        };

        Assert.Equal(RiotGame.LeagueOfLegends, editor.SelectedGame);
        Assert.True(editor.ShowLeagueRegion);

        editor.SelectedGame = RiotGame.Valorant;

        Assert.False(editor.ShowLeagueRegion);
        var account = Assert.IsType<AccountRecord>(editor.TryBuildRecord());
        Assert.Equal(RiotGame.Valorant, account.Game);
        Assert.Equal("Duelist#EU", account.RiotId);
    }

    [Fact]
    public void ValorantAccount_AllowsOptionalRiotId_RejectsMalformedRiotId_AndClearsRankOnRiotIdChange()
    {
        var localization = new LocalizationService();
        var protector = new DpapiSecretProtector();
        var editor = new AccountEditorViewModel(localization, protector)
        {
            Alias = "Duelist",
            Username = "riot-login",
            Password = "test-password",
            SelectedGame = RiotGame.Valorant
        };

        var withoutRiotId = Assert.IsType<AccountRecord>(editor.TryBuildRecord());
        Assert.Equal(string.Empty, withoutRiotId.RiotId);

        editor.RiotId = "MissingTag";
        Assert.Null(editor.TryBuildRecord());

        editor.RiotId = "Duelist#KR1";
        var account = Assert.IsType<AccountRecord>(editor.TryBuildRecord());
        account.RankSnapshot = new RankSnapshot { ValorantRank = new ValorantRank(18, "Diamond 1", null) };

        var reopened = new AccountEditorViewModel(localization, protector, account);
        reopened.RiotId = "Duelist#EUW";

        var updated = Assert.IsType<AccountRecord>(reopened.TryBuildRecord());
        Assert.Equal("Duelist#EUW", updated.RiotId);
        Assert.Null(updated.RankSnapshot);
    }

    [Fact]
    public void EditAccount_ChangingGameDiscardsRankAndPreservesCredentials()
    {
        var localization = new LocalizationService();
        var protector = new DpapiSecretProtector();
        var account = new AccountRecord
        {
            Alias = "Main",
            Username = "riot-login",
            ProtectedPasswordBase64 = protector.Protect("test-password"),
            Region = LoLRegion.KR,
            RankSnapshot = new RankSnapshot { SummonerLevel = 42 }
        };
        var editor = new AccountEditorViewModel(localization, protector, account)
        {
            SelectedGame = RiotGame.Valorant
        };

        var edited = Assert.IsType<AccountRecord>(editor.TryBuildRecord());
        Assert.Equal(account.Id, edited.Id);
        Assert.Equal(account.ProtectedPasswordBase64, edited.ProtectedPasswordBase64);
        Assert.Equal(account.Region, edited.Region);
        Assert.Null(edited.RankSnapshot);
        Assert.NotNull(account.RankSnapshot);

        var reopened = new AccountEditorViewModel(localization, protector, edited);
        Assert.Equal(RiotGame.Valorant, reopened.SelectedGame);
        Assert.False(reopened.ShowLeagueRegion);
    }
}
