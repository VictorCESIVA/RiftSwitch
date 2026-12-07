using System.Text.Json.Serialization;

namespace RiftSwitch.Models;

/// <summary>
/// Ranked standing for a single queue (Solo/Duo or Flex).
/// </summary>
public sealed class QueueRank
{
    public string Tier { get; set; } = "UNRANKED";
    public string Division { get; set; } = string.Empty;
    public int LeaguePoints { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }

    [JsonIgnore]
    public bool IsRanked =>
        !string.IsNullOrWhiteSpace(Tier) &&
        !string.Equals(Tier, "UNRANKED", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public int TotalGames => Wins + Losses;

    [JsonIgnore]
    public int WinRatePercent => TotalGames > 0
        ? (int)Math.Round(Wins * 100.0 / TotalGames, MidpointRounding.AwayFromZero)
        : 0;

    [JsonIgnore]
    public string FormattedRank
    {
        get
        {
            if (!IsRanked)
            {
                return "Unranked";
            }

            var tierTitle = ToTitleTier(Tier);
            var isApex = tierTitle is "Master" or "Grandmaster" or "Challenger";
            return isApex || string.IsNullOrWhiteSpace(Division)
                ? $"{tierTitle} ({LeaguePoints} LP)"
                : $"{tierTitle} {Division} ({LeaguePoints} LP)";
        }
    }

    [JsonIgnore]
    public string ShortRank
    {
        get
        {
            if (!IsRanked)
            {
                return "Unranked";
            }

            var tierTitle = ToTitleTier(Tier);
            var isApex = tierTitle is "Master" or "Grandmaster" or "Challenger";
            return isApex || string.IsNullOrWhiteSpace(Division)
                ? $"{tierTitle} {LeaguePoints} LP"
                : $"{tierTitle} {Division} {LeaguePoints} LP";
        }
    }

    public static string ToTitleTier(string? tier)
    {
        if (string.IsNullOrWhiteSpace(tier))
        {
            return "Unranked";
        }

        var lower = tier.Trim().ToLowerInvariant();
        return char.ToUpperInvariant(lower[0]) + lower[1..];
    }

    public QueueRank Clone() => new()
    {
        Tier = Tier,
        Division = Division,
        LeaguePoints = LeaguePoints,
        Wins = Wins,
        Losses = Losses
    };
}
