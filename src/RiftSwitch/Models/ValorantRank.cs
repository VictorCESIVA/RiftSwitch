namespace RiftSwitch.Models;

public sealed record ValorantRank(int TierId, string TierName, int? Rating = null);

public static class ValorantOpGg
{
    public static string GetProfileUrl(string riotId)
    {
        if (!LoLRegionMetadata.TrySplitRiotId(riotId, out var gameName, out var tagLine))
        {
            return "https://op.gg/valorant";
        }

        return $"https://op.gg/valorant/profile/{Uri.EscapeDataString(gameName)}-{Uri.EscapeDataString(tagLine)}";
    }
}
