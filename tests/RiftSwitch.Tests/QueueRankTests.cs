using RiftSwitch.Models;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class QueueRankTests
{
    [Fact]
    public void RankScore_OrdersAllTiersDivisionsAndLpDescending()
    {
        var ranks = new[]
        {
            new QueueRank { Tier = "CHALLENGER", LeaguePoints = 1240 },
            new QueueRank { Tier = "CHALLENGER", LeaguePoints = 910 },
            new QueueRank { Tier = "GRANDMASTER", LeaguePoints = 620 },
            new QueueRank { Tier = "MASTER", LeaguePoints = 145 },
            new QueueRank { Tier = "DIAMOND", Division = "I", LeaguePoints = 88 },
            new QueueRank { Tier = "DIAMOND", Division = "II", LeaguePoints = 99 },
            new QueueRank { Tier = "DIAMOND", Division = "IV", LeaguePoints = 10 },
            new QueueRank { Tier = "EMERALD", Division = "I", LeaguePoints = 75 },
            new QueueRank { Tier = "PLATINUM", Division = "II", LeaguePoints = 50 },
            new QueueRank { Tier = "GOLD", Division = "I", LeaguePoints = 90 },
            new QueueRank { Tier = "SILVER", Division = "III", LeaguePoints = 40 },
            new QueueRank { Tier = "BRONZE", Division = "I", LeaguePoints = 20 },
            new QueueRank { Tier = "IRON", Division = "IV", LeaguePoints = 0 },
            new QueueRank { Tier = "UNRANKED" }
        };

        for (var i = 0; i < ranks.Length - 1; i++)
        {
            Assert.True(
                ranks[i].RankScore > ranks[i + 1].RankScore,
                $"Expected {ranks[i].FormattedRank} ({ranks[i].RankScore}) > {ranks[i + 1].FormattedRank} ({ranks[i + 1].RankScore}).");
        }

        Assert.Equal(0, ranks[^1].RankScore);
        Assert.Equal(0, new QueueRank { Tier = "UNKNOWN_TIER" }.RankScore);
    }

    [Fact]
    public void RankScore_ApexTiersIgnoreDivisionAndUseLp()
    {
        var masterWithEmpty = new QueueRank { Tier = "MASTER", Division = "", LeaguePoints = 200 };
        var masterWithRoman = new QueueRank { Tier = "MASTER", Division = "I", LeaguePoints = 200 };
        var masterLowerLp = new QueueRank { Tier = "MASTER", Division = "I", LeaguePoints = 199 };

        Assert.Equal(masterWithEmpty.RankScore, masterWithRoman.RankScore);
        Assert.True(masterWithEmpty.RankScore > masterLowerLp.RankScore);
    }

    [Fact]
    public void WinRateAndFormatting_HandlesRankedAndUnranked()
    {
        var ranked = new QueueRank
        {
            Tier = "emerald",
            Division = "II",
            LeaguePoints = 54,
            Wins = 55,
            Losses = 45
        };

        Assert.True(ranked.IsRanked);
        Assert.Equal(100, ranked.TotalGames);
        Assert.Equal(55, ranked.WinRatePercent);
        Assert.Equal("Emerald II (54 LP)", ranked.FormattedRank);
        Assert.Equal("Emerald II 54 LP", ranked.ShortRank);

        var unranked = new QueueRank { Tier = "UNRANKED" };
        Assert.False(unranked.IsRanked);
        Assert.Equal(0, unranked.WinRatePercent);
        Assert.Equal("Unranked", unranked.FormattedRank);
        Assert.Equal("Unranked", unranked.ShortRank);
    }
}
