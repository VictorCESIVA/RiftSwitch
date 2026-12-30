using RiftSwitch.Models;

namespace RiftSwitch.Services;

public sealed record CliLaunchRequest(string AccountTarget, RiotGame? GameOverride)
{
    public bool InvalidGame { get; private init; }

    internal static CliLaunchRequest Parse(string? target, string? game)
    {
        target ??= string.Empty;
        if (game is null) return new CliLaunchRequest(target, null);
        return CliLaunchHelper.TryParseGame(game, out var parsed)
            ? new CliLaunchRequest(target, parsed)
            : new CliLaunchRequest(target, null) { InvalidGame = true };
    }

    // An empty game is invalid, an omitted one selects the default. Older instances
    // ignore unknown games, so never send them a usable target for a malformed request.
    internal IpcCommand ToIpcCommand() => InvalidGame
        ? new IpcCommand("launch", Game: string.Empty)
        : new IpcCommand("launch", AccountTarget, GameOverride?.ToString());
}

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
        string? game = null;

        for (var i = 0; i < args.Count; i++)
        {
            if (ReadOption(args, ref i, "--launch") is { } account)
            {
                target = target is null ? account : string.Empty;
            }
            else if (ReadOption(args, ref i, "--game") is { } value)
            {
                game = game is null ? value : string.Empty;
            }
        }

        return target is null ? null : CliLaunchRequest.Parse(target, game);
    }

    // Missing or repeated values are invalid, distinct from an absent option.
    private static string? ReadOption(IReadOnlyList<string> args, ref int index, string option)
    {
        var arg = args[index];
        if (string.IsNullOrWhiteSpace(arg)) return null;
        if (arg.StartsWith(option + "=", StringComparison.OrdinalIgnoreCase))
        {
            return arg[(option.Length + 1)..].Trim().Trim('"');
        }

        if (!arg.Equals(option, StringComparison.OrdinalIgnoreCase)) return null;
        if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]) ||
            args[index + 1].StartsWith("--", StringComparison.Ordinal)) return string.Empty;

        return args[++index].Trim().Trim('"');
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
