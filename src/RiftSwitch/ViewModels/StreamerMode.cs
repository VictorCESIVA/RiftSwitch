using RiftSwitch.Models;

namespace RiftSwitch.ViewModels;

internal static class StreamerMode
{
    // Both bulk import and session prefill can use the login or the Riot game name as the alias.
    public static bool IsIdentityAlias(string? alias, string? username, string? riotId)
    {
        if (string.IsNullOrWhiteSpace(alias)) return false;
        var name = alias.Trim();
        return name.Equals(username?.Trim(), StringComparison.OrdinalIgnoreCase)
            || name.Equals(riotId?.Trim(), StringComparison.OrdinalIgnoreCase)
            || (LoLRegionMetadata.TrySplitRiotId(riotId, out var gameName, out _)
                && name.Equals(gameName, StringComparison.OrdinalIgnoreCase));
    }
}
