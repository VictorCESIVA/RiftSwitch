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
    public ValorantRank? ValorantRank { get; set; }
    public int? SummonerLevel { get; set; }
    public int? ProfileIconId { get; set; }
    public string? ProfileIconUrl { get; set; }
    public string? CachedIconPath { get; set; }
    public DateTimeOffset? LastUpdatedUtc { get; set; }
    public RankSource Source { get; set; } = RankSource.None;

    public RankSnapshot Clone() => new()
    {
        SoloQueue = SoloQueue?.Clone(),
        FlexQueue = FlexQueue?.Clone(),
        ValorantRank = ValorantRank,
        SummonerLevel = SummonerLevel,
        ProfileIconId = ProfileIconId,
        ProfileIconUrl = ProfileIconUrl,
        CachedIconPath = CachedIconPath,
        LastUpdatedUtc = LastUpdatedUtc,
        Source = Source
    };
}
