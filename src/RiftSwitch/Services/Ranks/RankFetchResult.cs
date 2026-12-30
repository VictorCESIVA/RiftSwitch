using System.Diagnostics.CodeAnalysis;
using RiftSwitch.Models;

namespace RiftSwitch.Services.Ranks;

public sealed class RankFetchResult
{
    public RankFetchResult(RankSnapshot snapshot) => Snapshot = snapshot;

    internal RankFetchResult(RankSnapshot snapshot, RiotGame failedGame, RankFetchResult failure)
        : this(snapshot)
    {
        FailedGame = failedGame;
        ErrorMessage = failure.ErrorMessage;
        ErrorResourceKey = failure.ErrorResourceKey;
    }

    public RankFetchResult(string message, string? resourceKey = null)
    {
        ErrorMessage = message;
        ErrorResourceKey = resourceKey;
    }

    [MemberNotNullWhen(true, nameof(Snapshot))]
    public bool Success => Snapshot is not null;
    public RankSnapshot? Snapshot { get; }
    // A multi-game refresh can have both a usable snapshot and one failed game.
    public RiotGame? FailedGame { get; }
    public string? ErrorMessage { get; }
    public string? ErrorResourceKey { get; }
}
