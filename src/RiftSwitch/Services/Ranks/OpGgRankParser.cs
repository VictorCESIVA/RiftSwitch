using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using RiftSwitch.Models;

namespace RiftSwitch.Services.Ranks;

/// <summary>
/// Pure HTML / JSON-LD parser for public OP.GG summoner pages.
/// </summary>
public static partial class OpGgRankParser
{
    private static readonly HashSet<string> ValidTiers = new(StringComparer.OrdinalIgnoreCase)
    {
        "IRON", "BRONZE", "SILVER", "GOLD", "PLATINUM", "EMERALD", "DIAMOND",
        "MASTER", "GRANDMASTER", "CHALLENGER"
    };

    public static RankFetchResult Parse(string html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return new RankFetchResult(false, null, "Empty response from OP.GG.");
        }

        if (IsBotChallenge(html))
        {
            return new RankFetchResult(false, null, "OP.GG returned a bot/rate-limit challenge.");
        }

        var snapshot = new RankSnapshot
        {
            Source = RankSource.OpGg,
            LastUpdatedUtc = DateTimeOffset.UtcNow
        };

        string? jsonLdDescription = null;
        ExtractJsonLdData(html, snapshot, out jsonLdDescription);
        snapshot.SummonerLevel ??= ExtractSummonerLevel(html);

        var soloSection = ExtractSectionContaining(html, "Ranked Solo/Duo");
        if (!string.IsNullOrEmpty(soloSection))
        {
            snapshot.SoloQueue = ParseSectionRank(soloSection);
        }

        var flexSection = ExtractSectionContaining(html, "Ranked Flex");
        if (!string.IsNullOrEmpty(flexSection))
        {
            snapshot.FlexQueue = ParseSectionRank(flexSection);
        }

        // Resilient fallbacks for SoloQ if section markup evolves.
        snapshot.SoloQueue ??= TryParseMetaDescriptionSoloRank(html);
        snapshot.SoloQueue ??= TryParseJsonLdSoloRank(jsonLdDescription);

        if (snapshot.SoloQueue is null &&
            snapshot.FlexQueue is null &&
            snapshot.ProfileIconId is null &&
            snapshot.SummonerLevel is null)
        {
            return new RankFetchResult(false, null, "Summoner profile data was not found on OP.GG.");
        }

        snapshot.SoloQueue ??= new QueueRank { Tier = "UNRANKED" };
        snapshot.FlexQueue ??= new QueueRank { Tier = "UNRANKED" };

        return new RankFetchResult(true, snapshot);
    }

    private static bool IsBotChallenge(string html) =>
        html.Contains("_cf_chl_opt", StringComparison.OrdinalIgnoreCase) ||
        html.Contains("/cdn-cgi/challenge-platform/", StringComparison.OrdinalIgnoreCase) ||
        html.Contains("cf-turnstile", StringComparison.OrdinalIgnoreCase);

    private static void ExtractJsonLdData(string html, RankSnapshot snapshot, out string? description)
    {
        description = null;
        foreach (Match match in JsonLdRegex().Matches(html))
        {
            var rawJson = match.Groups[1].Value;
            if (string.IsNullOrWhiteSpace(rawJson))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                if (!doc.RootElement.TryGetProperty("@graph", out var graph) || graph.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var node in graph.EnumerateArray())
                {
                    var nodeType = node.TryGetProperty("@type", out var t) ? t.GetString() : null;
                    if (nodeType == "Person" && node.TryGetProperty("image", out var img))
                    {
                        var imgUrl = img.GetString();
                        if (!string.IsNullOrWhiteSpace(imgUrl))
                        {
                            snapshot.ProfileIconUrl = imgUrl;
                            var iconMatch = ProfileIconIdRegex().Match(imgUrl);
                            if (iconMatch.Success && int.TryParse(iconMatch.Groups[1].Value, out var iconId))
                            {
                                snapshot.ProfileIconId = iconId;
                            }
                        }
                    }
                    else if (nodeType is "ProfilePage" or "Dataset" &&
                             description is null &&
                             node.TryGetProperty("description", out var desc))
                    {
                        description = desc.GetString();
                    }
                }
            }
            catch
            {
                // Ignore malformed JSON-LD script blocks.
            }
        }
    }

    private static int? ExtractSummonerLevel(string html)
    {
        var match = SummonerLevelRegex().Match(html);
        if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level))
        {
            return level;
        }

        return null;
    }

    private static string? ExtractSectionContaining(string html, string headerLabel)
    {
        var marker = $"<span>{headerLabel}</span>";
        var markerIndex = html.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return null;
        }

        // Only look at the actual queue card, not navigation dropdown links.
        var sectionStart = html.LastIndexOf("<section", markerIndex, StringComparison.OrdinalIgnoreCase);
        if (sectionStart < 0 || markerIndex - sectionStart > 600)
        {
            return null;
        }

        var sectionEnd = html.IndexOf("</section>", markerIndex, StringComparison.OrdinalIgnoreCase);
        if (sectionEnd < 0)
        {
            return null;
        }

        return html.Substring(sectionStart, sectionEnd - sectionStart + "</section>".Length);
    }

    private static QueueRank? ParseSectionRank(string sectionHtml)
    {
        var strongMatch = FirstStrongRegex().Match(sectionHtml);
        if (!strongMatch.Success)
        {
            return null;
        }

        var rawTitle = WebUtility.HtmlDecode(strongMatch.Groups[1].Value).Trim();
        if (string.Equals(rawTitle, "Unranked", StringComparison.OrdinalIgnoreCase))
        {
            return new QueueRank { Tier = "UNRANKED" };
        }

        var (tier, division) = ParseTierAndDivision(rawTitle);
        if (tier is null)
        {
            return null;
        }

        // Parse LP and W/L from the first ranked block only (ignoring any trailing "Top tier" block).
        var afterStrong = sectionHtml[(strongMatch.Index + strongMatch.Length)..];
        var topTierIdx = afterStrong.IndexOf("Top tier", StringComparison.OrdinalIgnoreCase);
        if (topTierIdx > 0)
        {
            afterStrong = afterStrong[..topTierIdx];
        }

        var lp = 0;
        var lpMatch = LpRegex().Match(afterStrong);
        if (lpMatch.Success)
        {
            var digits = lpMatch.Groups[1].Value.Replace(",", string.Empty, StringComparison.Ordinal);
            _ = int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out lp);
        }

        var wins = 0;
        var losses = 0;
        var wlMatch = WinLossRegex().Match(afterStrong);
        if (wlMatch.Success)
        {
            _ = int.TryParse(wlMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out wins);
            _ = int.TryParse(wlMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out losses);
        }

        return new QueueRank
        {
            Tier = tier,
            Division = division,
            LeaguePoints = lp,
            Wins = wins,
            Losses = losses
        };
    }

    private static QueueRank? TryParseMetaDescriptionSoloRank(string html)
    {
        var metaMatch = MetaDescriptionRegex().Match(html);
        if (!metaMatch.Success)
        {
            return null;
        }

        var content = WebUtility.HtmlDecode(metaMatch.Groups[1].Value);
        var parts = content.Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length < 3)
        {
            return null;
        }

        // Format: "Name#TAG / Diamond 1 75 LP / 448Win 371Lose Win rate 55% / ..."
        var rankPart = parts[1];
        if (rankPart.Contains("Unranked", StringComparison.OrdinalIgnoreCase))
        {
            return new QueueRank { Tier = "UNRANKED" };
        }

        var rankMatch = MetaRankRegex().Match(rankPart);
        if (!rankMatch.Success)
        {
            return null;
        }

        var tierRaw = rankMatch.Groups[1].Value.ToUpperInvariant();
        if (!ValidTiers.Contains(tierRaw))
        {
            return null;
        }

        var division = NormalizeDivision(rankMatch.Groups[2].Value);
        var lpStr = rankMatch.Groups[3].Value.Replace(",", string.Empty, StringComparison.Ordinal);
        _ = int.TryParse(lpStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lp);

        var wins = 0;
        var losses = 0;
        var wlMatch = MetaWinLossRegex().Match(parts[2]);
        if (wlMatch.Success)
        {
            _ = int.TryParse(wlMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out wins);
            _ = int.TryParse(wlMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out losses);
        }

        return new QueueRank
        {
            Tier = tierRaw,
            Division = division,
            LeaguePoints = lp,
            Wins = wins,
            Losses = losses
        };
    }

    private static QueueRank? TryParseJsonLdSoloRank(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var match = JsonLdSoloRankRegex().Match(description);
        if (!match.Success)
        {
            return null;
        }

        var tier = match.Groups[1].Value.ToUpperInvariant();
        if (!ValidTiers.Contains(tier))
        {
            return null;
        }

        var division = NormalizeDivision(match.Groups[2].Value);
        var lpStr = match.Groups[3].Value.Replace(",", string.Empty, StringComparison.Ordinal);
        _ = int.TryParse(lpStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lp);
        _ = int.TryParse(match.Groups[4].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var wins);
        _ = int.TryParse(match.Groups[5].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var losses);

        return new QueueRank
        {
            Tier = tier,
            Division = division,
            LeaguePoints = lp,
            Wins = wins,
            Losses = losses
        };
    }

    private static (string? Tier, string Division) ParseTierAndDivision(string title)
    {
        var tokens = title.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0 || !ValidTiers.Contains(tokens[0]))
        {
            return (null, string.Empty);
        }

        var tier = tokens[0].ToUpperInvariant();
        var isApex = tier is "MASTER" or "GRANDMASTER" or "CHALLENGER";
        var division = !isApex && tokens.Length > 1 ? NormalizeDivision(tokens[1]) : string.Empty;
        return (tier, division);
    }

    public static string NormalizeDivision(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        return raw.Trim().ToUpperInvariant() switch
        {
            "1" or "I" => "I",
            "2" or "II" => "II",
            "3" or "III" => "III",
            "4" or "IV" => "IV",
            _ => string.Empty
        };
    }

    [GeneratedRegex(@"<script[^>]*type=""application/ld\+json""[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex JsonLdRegex();

    [GeneratedRegex(@"profileIcon(\d+)\.", RegexOptions.IgnoreCase)]
    private static partial Regex ProfileIconIdRegex();

    [GeneratedRegex(@"profile_icons/profileIcon\d+\.(?:jpg|png)[^""]*""[^>]*>\s*(?:</div>\s*)*<div[^>]*>\s*<span[^>]*>(\d+)</span>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex SummonerLevelRegex();

    [GeneratedRegex(@"<strong[^>]*>([^<]+)</strong>", RegexOptions.IgnoreCase)]
    private static partial Regex FirstStrongRegex();

    [GeneratedRegex(@"([\d,]+)(?:<!--\s*-->|\s)*LP", RegexOptions.IgnoreCase)]
    private static partial Regex LpRegex();

    [GeneratedRegex(@"(\d+)(?:<!--\s*-->|\s)*W(?:<!--\s*-->|\s)+(\d+)(?:<!--\s*-->|\s)*L", RegexOptions.IgnoreCase)]
    private static partial Regex WinLossRegex();

    [GeneratedRegex(@"<meta[^>]*name=""description""[^>]*content=""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex MetaDescriptionRegex();

    [GeneratedRegex(@"^(Iron|Bronze|Silver|Gold|Platinum|Emerald|Diamond|Master|Grandmaster|Challenger)(?:\s+([1-4]|I{1,3}|IV))?\s+([\d,]+)\s*LP$", RegexOptions.IgnoreCase)]
    private static partial Regex MetaRankRegex();

    [GeneratedRegex(@"(\d+)\s*Win\s+(\d+)\s*Lose", RegexOptions.IgnoreCase)]
    private static partial Regex MetaWinLossRegex();

    [GeneratedRegex(@"SOLORANKED rank is ([a-z]+)(?:\s+Division\s+([1-4]|I{1,3}|IV))?\s+([\d,]+)\s*LP with (\d+) wins,\s*(\d+) losses", RegexOptions.IgnoreCase)]
    private static partial Regex JsonLdSoloRankRegex();
}
