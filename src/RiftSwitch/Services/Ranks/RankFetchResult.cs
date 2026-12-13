using System.Diagnostics.CodeAnalysis;
using RiftSwitch.Models;

namespace RiftSwitch.Services.Ranks;

public sealed class RankFetchResult
{
    public RankFetchResult(RankSnapshot snapshot) => Snapshot = snapshot;

    public RankFetchResult(string message, string? resourceKey = null)
    {
        ErrorMessage = message;
        ErrorResourceKey = resourceKey;
    }

    [MemberNotNullWhen(true, nameof(Snapshot))]
    public bool Success => Snapshot is not null;
    public RankSnapshot? Snapshot { get; }
    public string? ErrorMessage { get; }
    public string? ErrorResourceKey { get; }
}
