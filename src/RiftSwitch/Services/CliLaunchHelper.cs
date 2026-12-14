using RiftSwitch.Models;

namespace RiftSwitch.Services;

public sealed record CliLaunchRequest(string AccountTarget, RiotGame? GameOverride);

/// <summary>
/// Parses CLI direct-launch arguments (--launch &lt;id-or-alias&gt; [--game lol|valorant]).
/// </summary>
public static class CliLaunchHelper
{
    public static CliLaunchRequest? TryParseLaunchArgs(IReadOnlyList<string>? args)
    {
        if (args is null || args.Count == 0)
        {
            return null;
        }

        string? target = null;
        RiotGame? gameOverride = null;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (string.IsNullOrWhiteSpace(arg))
            {
                continue;
            }

            if (string.Equals(arg, "--launch", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Count && !string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    target = args[++i].Trim().Trim('"');
                }
            }
            else if (arg.StartsWith("--launch=", StringComparison.OrdinalIgnoreCase))
            {
                var value = arg["--launch=".Length..].Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(value))
                {
                    target = value;
                }
            }
            else if (string.Equals(arg, "--game", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Count && TryParseGame(args[i + 1], out var parsed))
                {
                    gameOverride = parsed;
                    i++;
                }
            }
            else if (arg.StartsWith("--game=", StringComparison.OrdinalIgnoreCase))
            {
                var value = arg["--game=".Length..];
                if (TryParseGame(value, out var parsed))
                {
                    gameOverride = parsed;
                }
            }
        }

        return string.IsNullOrWhiteSpace(target)
            ? null
            : new CliLaunchRequest(target, gameOverride);
    }

    public static bool TryParseGame(string? raw, out RiotGame game)
    {
        game = RiotGame.LeagueOfLegends;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        switch (raw.Trim().Trim('"').ToLowerInvariant())
        {
            case "lol":
            case "league":
            case "leagueoflegends":
            case "league_of_legends":
                game = RiotGame.LeagueOfLegends;
                return true;
            case "valo":
            case "valorant":
                game = RiotGame.Valorant;
                return true;
            default:
                return false;
        }
    }
}
