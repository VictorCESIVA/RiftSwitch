using RiftSwitch.Models;

namespace RiftSwitch.Services.Ranks;

public sealed record RankFetchResult(
    bool Success,
    RankSnapshot? Snapshot,
    string? ErrorMessage = null,
    string? ErrorResourceKey = null);
