namespace RiftSwitch.Models;

public enum RankSource
{
    None,
    OpGg,
    Lcu,
    RiotApi,
    // Kept so existing accounts.json snapshots with "HenrikDev" still deserialize under JsonStringEnumConverter.
    HenrikDev
}

/// <summary>
/// Cached summoner profile and ranked snapshot displayed on account cards.
/// </summary>
public sealed class RankSnapshot
{
    public QueueRank? SoloQueue { get; set; }
    public QueueRank? FlexQueue { get; set; }
    public int? SoloLpDelta { get; set; }
    public ValorantRank? ValorantRank { get; set; }
    public int? ValorantRatingDelta { get; set; }
    public DateTimeOffset? ValorantLastUpdatedUtc { get; set; }
    public RankSource ValorantSource { get; set; } = RankSource.None;
    public int? SummonerLevel { get; set; }
    public int? ProfileIconId { get; set; }
    public string? ProfileIconUrl { get; set; }
    public string? CachedIconPath { get; set; }
    public DateTimeOffset? LastUpdatedUtc { get; set; }
    public RankSource Source { get; set; } = RankSource.None;

    public static int? ComputeValorantDelta(ValorantRank? previous, ValorantRank? current)
    {
        if (previous is null || current is null ||
            previous.TierId <= 0 || current.TierId <= 0 ||
            !previous.Rating.HasValue || !current.Rating.HasValue)
        {
            return null;
        }

        var prevScore = previous.TierId * 100 + previous.Rating.Value;
        var currScore = current.TierId * 100 + current.Rating.Value;
        return currScore - prevScore;
    }

    public RankSnapshot Clone() => new()
    {
        SoloQueue = SoloQueue?.Clone(),
        FlexQueue = FlexQueue?.Clone(),
        SoloLpDelta = SoloLpDelta,
        ValorantRank = ValorantRank,
        ValorantRatingDelta = ValorantRatingDelta,
        ValorantLastUpdatedUtc = ValorantLastUpdatedUtc,
        ValorantSource = ValorantSource,
        SummonerLevel = SummonerLevel,
        ProfileIconId = ProfileIconId,
        ProfileIconUrl = ProfileIconUrl,
        CachedIconPath = CachedIconPath,
        LastUpdatedUtc = LastUpdatedUtc,
        Source = Source
    };
}
