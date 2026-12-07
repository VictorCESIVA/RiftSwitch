namespace RiftSwitch.Models;

/// <summary>
/// Supported League of Legends server regions and routing helpers.
/// </summary>
public enum LoLRegion
{
    EUW,
    NA,
    EUNE,
    KR,
    BR,
    LAN,
    LAS,
    OCE,
    JP,
    TR,
    RU,
    TW,
    VN,
    SG,
    ME
}

public sealed record RegionInfo(
    LoLRegion Region,
    string Code,
    string OpGgSlug,
    string PlatformHost,
    string RegionalHost,
    string DisplayName);

public static class LoLRegionMetadata
{
    private static readonly IReadOnlyDictionary<LoLRegion, RegionInfo> Map = new Dictionary<LoLRegion, RegionInfo>
    {
        [LoLRegion.EUW] = new(LoLRegion.EUW, "EUW", "euw", "euw1.api.riotgames.com", "europe.api.riotgames.com", "EU West"),
        [LoLRegion.NA] = new(LoLRegion.NA, "NA", "na", "na1.api.riotgames.com", "americas.api.riotgames.com", "North America"),
        [LoLRegion.EUNE] = new(LoLRegion.EUNE, "EUNE", "eune", "eun1.api.riotgames.com", "europe.api.riotgames.com", "EU Nordic & East"),
        [LoLRegion.KR] = new(LoLRegion.KR, "KR", "kr", "kr.api.riotgames.com", "asia.api.riotgames.com", "Korea"),
        [LoLRegion.BR] = new(LoLRegion.BR, "BR", "br", "br1.api.riotgames.com", "americas.api.riotgames.com", "Brazil"),
        [LoLRegion.LAN] = new(LoLRegion.LAN, "LAN", "lan", "la1.api.riotgames.com", "americas.api.riotgames.com", "Latin America North"),
        [LoLRegion.LAS] = new(LoLRegion.LAS, "LAS", "las", "la2.api.riotgames.com", "americas.api.riotgames.com", "Latin America South"),
        [LoLRegion.OCE] = new(LoLRegion.OCE, "OCE", "oce", "oc1.api.riotgames.com", "sea.api.riotgames.com", "Oceania"),
        [LoLRegion.JP] = new(LoLRegion.JP, "JP", "jp", "jp1.api.riotgames.com", "asia.api.riotgames.com", "Japan"),
        [LoLRegion.TR] = new(LoLRegion.TR, "TR", "tr", "tr1.api.riotgames.com", "europe.api.riotgames.com", "Turkey"),
        [LoLRegion.RU] = new(LoLRegion.RU, "RU", "ru", "ru.api.riotgames.com", "europe.api.riotgames.com", "Russia"),
        [LoLRegion.TW] = new(LoLRegion.TW, "TW", "tw", "tw2.api.riotgames.com", "asia.api.riotgames.com", "Taiwan"),
        [LoLRegion.VN] = new(LoLRegion.VN, "VN", "vn", "vn2.api.riotgames.com", "sea.api.riotgames.com", "Vietnam"),
        [LoLRegion.SG] = new(LoLRegion.SG, "SG", "sg", "sg2.api.riotgames.com", "sea.api.riotgames.com", "Singapore / SEA"),
        [LoLRegion.ME] = new(LoLRegion.ME, "ME", "me", "me1.api.riotgames.com", "europe.api.riotgames.com", "Middle East")
    };

    public static IReadOnlyList<RegionInfo> All { get; } = Map.Values.ToList();

    public static RegionInfo Get(LoLRegion region) =>
        Map.TryGetValue(region, out var info) ? info : Map[LoLRegion.EUW];

    public static string GetOpGgUrl(LoLRegion region, string riotId)
    {
        if (!TrySplitRiotId(riotId, out var gameName, out var tagLine))
        {
            return $"https://op.gg/lol/regions/{Get(region).OpGgSlug}";
        }

        return $"https://op.gg/lol/summoners/{Get(region).OpGgSlug}/{Uri.EscapeDataString(gameName)}-{Uri.EscapeDataString(tagLine)}";
    }

    public static bool TrySplitRiotId(string? riotId, out string gameName, out string tagLine)
    {
        gameName = string.Empty;
        tagLine = string.Empty;

        if (string.IsNullOrWhiteSpace(riotId))
        {
            return false;
        }

        var trimmed = riotId.Trim();
        var hashIndex = trimmed.LastIndexOf('#');
        if (hashIndex <= 0 || hashIndex >= trimmed.Length - 1)
        {
            return false;
        }

        gameName = trimmed[..hashIndex].Trim();
        tagLine = trimmed[(hashIndex + 1)..].Trim();
        return gameName.Length > 0 && tagLine.Length > 0;
    }
}
