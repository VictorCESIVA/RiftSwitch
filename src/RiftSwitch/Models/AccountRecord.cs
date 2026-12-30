namespace RiftSwitch.Models;

/// <summary>
/// Persisted account record. Passwords are stored exclusively as DPAPI-protected base64 strings.
/// </summary>
public sealed class AccountRecord
{
    public const int MaxTagCount = 8;
    public const int MaxTagLength = 24;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Alias { get; set; } = string.Empty;
    // Keep an unchanged alias private after its source login or Riot ID changes.
    public bool AliasWasIdentity { get; set; }
    public string Username { get; set; } = string.Empty;
    public string ProtectedPasswordBase64 { get; set; } = string.Empty;
    public string RiotId { get; set; } = string.Empty;
    public RiotGame Game { get; set; } = RiotGame.LeagueOfLegends;
    public List<RiotGame>? EnabledGames { get; set; }
    public LoLRegion Region { get; set; } = LoLRegion.EUW;
    public string Note { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = [];
    public bool IsFavorite { get; set; }
    public bool IsLeagueMain { get; set; }
    public int SortOrder { get; set; }
    public DateTimeOffset? LastUsedUtc { get; set; }
    public RankSnapshot? RankSnapshot { get; set; }

    public IReadOnlyList<RiotGame> GetEnabledGames()
    {
        if (EnabledGames is null || EnabledGames.Count == 0)
        {
            return [Game];
        }

        var list = new List<RiotGame>(2);
        foreach (var g in EnabledGames)
        {
            if (Enum.IsDefined(g) && !list.Contains(g))
            {
                list.Add(g);
            }
        }

        if (list.Count == 0)
        {
            list.Add(Game);
        }
        else if (Enum.IsDefined(Game) && !list.Contains(Game))
        {
            list.Insert(0, Game);
        }

        return list;
    }

    public bool HasGame(RiotGame game)
    {
        var enabled = GetEnabledGames();
        for (var i = 0; i < enabled.Count; i++)
        {
            if (enabled[i] == game)
            {
                return true;
            }
        }

        return false;
    }

    public bool IsMultiGame => HasGame(RiotGame.LeagueOfLegends) && HasGame(RiotGame.Valorant);

    public RiotGame? SecondaryGame => IsMultiGame
        ? (Game == RiotGame.LeagueOfLegends ? RiotGame.Valorant : RiotGame.LeagueOfLegends)
        : null;

    public void SetEnabledGames(bool league, bool valorant, RiotGame preferred)
    {
        if (!league && !valorant)
        {
            if (preferred == RiotGame.Valorant)
            {
                valorant = true;
            }
            else
            {
                league = true;
            }
        }

        var effectivePreferred = preferred switch
        {
            RiotGame.LeagueOfLegends when league => RiotGame.LeagueOfLegends,
            RiotGame.Valorant when valorant => RiotGame.Valorant,
            _ => league ? RiotGame.LeagueOfLegends : RiotGame.Valorant
        };

        Game = effectivePreferred;
        if (league && valorant)
        {
            var secondary = effectivePreferred == RiotGame.LeagueOfLegends
                ? RiotGame.Valorant
                : RiotGame.LeagueOfLegends;
            EnabledGames = [effectivePreferred, secondary];
        }
        else
        {
            EnabledGames = null;
        }
    }

    public static List<string> NormalizeTags(IEnumerable<string>? tags)
    {
        var result = new List<string>();
        if (tags is null)
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in tags)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var cleaned = raw.Trim();
            if (cleaned.Length > MaxTagLength)
            {
                cleaned = cleaned[..MaxTagLength].Trim();
            }

            if (cleaned.Length == 0 || !seen.Add(cleaned))
            {
                continue;
            }

            result.Add(cleaned);
            if (result.Count >= MaxTagCount)
            {
                break;
            }
        }

        return result;
    }

    public AccountRecord Clone() => new()
    {
        Id = Id,
        Alias = Alias,
        AliasWasIdentity = AliasWasIdentity,
        Username = Username,
        ProtectedPasswordBase64 = ProtectedPasswordBase64,
        RiotId = RiotId,
        Game = Game,
        EnabledGames = EnabledGames is null ? null : [.. EnabledGames],
        Region = Region,
        Note = Note,
        Tags = NormalizeTags(Tags),
        IsFavorite = IsFavorite,
        IsLeagueMain = IsLeagueMain,
        SortOrder = SortOrder,
        LastUsedUtc = LastUsedUtc,
        RankSnapshot = RankSnapshot?.Clone()
    };
}
