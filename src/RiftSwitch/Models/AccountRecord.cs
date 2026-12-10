namespace RiftSwitch.Models;

/// <summary>
/// Persisted account record. Passwords are stored exclusively as DPAPI-protected base64 strings.
/// </summary>
public sealed class AccountRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Alias { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string ProtectedPasswordBase64 { get; set; } = string.Empty;
    public string RiotId { get; set; } = string.Empty;
    public RiotGame Game { get; set; } = RiotGame.LeagueOfLegends;
    public LoLRegion Region { get; set; } = LoLRegion.EUW;
    public string Note { get; set; } = string.Empty;
    public int SortOrder { get; set; }
    public DateTimeOffset? LastUsedUtc { get; set; }
    public RankSnapshot? RankSnapshot { get; set; }

    public AccountRecord Clone() => new()
    {
        Id = Id,
        Alias = Alias,
        Username = Username,
        ProtectedPasswordBase64 = ProtectedPasswordBase64,
        RiotId = RiotId,
        Game = Game,
        Region = Region,
        Note = Note,
        SortOrder = SortOrder,
        LastUsedUtc = LastUsedUtc,
        RankSnapshot = RankSnapshot?.Clone()
    };
}
