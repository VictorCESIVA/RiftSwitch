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

    /// <summary>
    /// Deterministic descending-sortable score across tiers, divisions, and LP.
    /// </summary>
    [JsonIgnore]
    public int RankScore
    {
        get
        {
            if (!IsRanked)
            {
                return 0;
            }

            var tierScore = Tier.Trim().ToUpperInvariant() switch
            {
                "IRON" => 1,
                "BRONZE" => 2,
                "SILVER" => 3,
                "GOLD" => 4,
                "PLATINUM" => 5,
                "EMERALD" => 6,
                "DIAMOND" => 7,
                "MASTER" => 8,
                "GRANDMASTER" => 9,
                "CHALLENGER" => 10,
                _ => 0
            };

            if (tierScore == 0)
            {
                return 0;
            }

            // Apex tiers (Master+) do not separate players by division.
            var divisionScore = tierScore >= 8
                ? 4
                : Division.Trim().ToUpperInvariant() switch
                {
                    "I" or "1" => 4,
                    "II" or "2" => 3,
                    "III" or "3" => 2,
                    "IV" or "4" => 1,
                    _ => 0
                };

            var lp = Math.Clamp(LeaguePoints, 0, 99_999);
            return tierScore * 1_000_000 + divisionScore * 100_000 + lp;
        }
    }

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
