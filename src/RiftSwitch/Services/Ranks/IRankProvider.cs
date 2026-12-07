using RiftSwitch.Models;

namespace RiftSwitch.Services.Ranks;

public sealed record RankFetchResult(
    bool Success,
    RankSnapshot? Snapshot,
    string? ErrorMessage = null);

public interface IRankProvider
{
    Task<RankFetchResult> FetchRankAsync(
        LoLRegion region,
        string riotId,
        CancellationToken cancellationToken = default);
}
