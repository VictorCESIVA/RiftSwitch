using RiftSwitch.Models;
using RiftSwitch.Services.Ranks;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class OpGgRankParserTests
{
    [Fact]
    public void Parse_SoloRankedWithTopTierAndUnrankedFlex_ExtractsCurrentRankNotTopTier()
    {
        const string html = """
        <html>
        <head>
        <meta name="description" content="Hide on bush#KR1 / Diamond 1 75 LP / 448Win 371Lose Win rate 55% / Yone" />
        </head>
        <body>
        <img src="https://opgg-static.akamaized.net/meta/images/profile_icons/profileIcon6.jpg?image=q_auto" />
        <div class="mt-[-11px] text-center"><span>946</span></div>
        <section>
            <div><div><span>Ranked Solo/Duo</span></div></div>
            <div><div>
                <img src="https://opgg-static.akamaized.net/images/medals_new/diamond.png" />
                <div><strong>Diamond 1</strong><span>75<!-- --> LP</span></div>
                <div><span>448<!-- -->W<!-- --> <!-- -->371<!-- -->L</span><span>Win rate 55%</span></div>
            </div></div>
            <div><div><strong>Challenger</strong><span>2,259<!-- --> LP</span></div><span>Top tier</span></div>
        </section>
        <section>
            <div><div><span>Ranked Flex</span></div><strong>Unranked</strong></div>
        </section>
        <script type="application/ld+json">
        {
          "@context":"https://schema.org",
          "@graph":[
            {"@type":"Person","name":"Hide on bush#KR1","image":"https://opgg-static.akamaized.net/meta/images/profile_icons/profileIcon6.jpg"}
          ]
        }
        </script>
        </body>
        </html>
        """;

        var result = OpGgRankParser.Parse(html);

        Assert.True(result.Success);
        Assert.NotNull(result.Snapshot);
        Assert.Equal(946, result.Snapshot!.SummonerLevel);
        Assert.Equal(6, result.Snapshot.ProfileIconId);
        Assert.Equal("https://opgg-static.akamaized.net/meta/images/profile_icons/profileIcon6.jpg", result.Snapshot.ProfileIconUrl);

        Assert.NotNull(result.Snapshot.SoloQueue);
        Assert.Equal("DIAMOND", result.Snapshot.SoloQueue!.Tier);
        Assert.Equal("I", result.Snapshot.SoloQueue.Division);
        Assert.Equal(75, result.Snapshot.SoloQueue.LeaguePoints);
        Assert.Equal(448, result.Snapshot.SoloQueue.Wins);
        Assert.Equal(371, result.Snapshot.SoloQueue.Losses);
        Assert.Equal(55, result.Snapshot.SoloQueue.WinRatePercent);

        Assert.NotNull(result.Snapshot.FlexQueue);
        Assert.False(result.Snapshot.FlexQueue!.IsRanked);
        Assert.Equal("UNRANKED", result.Snapshot.FlexQueue.Tier);
    }

    [Fact]
    public void Parse_ApexTierWithCommaLpAndFlexRanked_ParsesBothQueues()
    {
        const string html = """
        <html>
        <body>
        <section>
            <div><div><span>Ranked Solo/Duo</span></div></div>
            <div><strong>Challenger</strong><span>2,259<!-- --> LP</span></div>
            <div><span>512<!-- -->W<!-- --> <!-- -->410<!-- -->L</span></div>
        </section>
        <section>
            <div><div><span>Ranked Flex</span></div></div>
            <div><strong>Emerald 2</strong><span>42<!-- --> LP</span></div>
            <div><span>18<!-- -->W<!-- --> <!-- -->12<!-- -->L</span></div>
        </section>
        </body>
        </html>
        """;

        var result = OpGgRankParser.Parse(html);

        Assert.True(result.Success);
        Assert.Equal("CHALLENGER", result.Snapshot!.SoloQueue!.Tier);
        Assert.Equal(string.Empty, result.Snapshot.SoloQueue.Division);
        Assert.Equal(2259, result.Snapshot.SoloQueue.LeaguePoints);
        Assert.Equal("Challenger (2259 LP)", result.Snapshot.SoloQueue.FormattedRank);

        Assert.Equal("EMERALD", result.Snapshot.FlexQueue!.Tier);
        Assert.Equal("II", result.Snapshot.FlexQueue.Division);
        Assert.Equal(42, result.Snapshot.FlexQueue.LeaguePoints);
        Assert.Equal(18, result.Snapshot.FlexQueue.Wins);
        Assert.Equal(12, result.Snapshot.FlexQueue.Losses);
    }

    [Fact]
    public void Parse_MetaDescriptionFallback_ParsesWhenSectionsMissing()
    {
        const string html = """
        <html>
        <head>
            <meta name="description" content="Player#EUW / Gold 4 88 LP / 30Win 20Lose Win rate 60% / Ahri" />
        </head>
        <body></body>
        </html>
        """;

        var result = OpGgRankParser.Parse(html);

        Assert.True(result.Success);
        Assert.Equal("GOLD", result.Snapshot!.SoloQueue!.Tier);
        Assert.Equal("IV", result.Snapshot.SoloQueue.Division);
        Assert.Equal(88, result.Snapshot.SoloQueue.LeaguePoints);
        Assert.Equal(30, result.Snapshot.SoloQueue.Wins);
        Assert.Equal(20, result.Snapshot.SoloQueue.Losses);
    }

    [Fact]
    public void Parse_CloudflareChallenge_DetectsSingleUnderscoreMarkerEvenWithPageMarkup()
    {
        const string html = """
        <html>
        <head>
            <meta name="description" content="Player#EUW / Gold 4 88 LP / 30Win 20Lose Win rate 60%" />
        </head>
        <body>
            <script>window._cf_chl_opt = { cvId: '3' };</script>
        </body>
        </html>
        """;

        var result = OpGgRankParser.Parse(html);

        Assert.False(result.Success);
        Assert.Null(result.Snapshot);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("bot/rate-limit challenge", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }
}
