using RiftSwitch.Models;

namespace RiftSwitch.Services;

public enum BulkImportRowStatus
{
    New,
    DuplicateUsername,
    Invalid
}

public enum BulkDuplicatePolicy
{
    Skip,
    UpdatePassword
}

public sealed record BulkImportParsedRow(
    int LineNumber,
    string RawPreview,
    BulkImportRowStatus Status,
    string Alias,
    string Username,
    string Password,
    string RiotId,
    Guid? ExistingAccountId,
    string? ExistingAlias,
    string? ErrorResourceKey);

/// <summary>
/// Parses pasted or file-loaded username:password batches without exposing plaintext secrets in previews.
/// </summary>
public static class BulkImportParser
{
    public static IReadOnlyList<BulkImportParsedRow> Parse(
        string? rawText,
        IReadOnlyList<AccountRecord> existingAccounts,
        bool strictUserPassColon = false)
    {
        var results = new List<BulkImportParsedRow>();
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return results;
        }

        var existingByUsername = new Dictionary<string, AccountRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var account in existingAccounts)
        {
            if (!string.IsNullOrWhiteSpace(account.Username) && !existingByUsername.ContainsKey(account.Username.Trim()))
            {
                existingByUsername[account.Username.Trim()] = account;
            }
        }

        var seenInBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lines = rawText.Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var rawLine = lines[i].TrimEnd('\r');
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            var lineNumber = i + 1;
            if (!TrySplitLine(rawLine, strictUserPassColon, out var username, out var password, out var alias, out var riotId))
            {
                var safeHint = BuildMaskedPreview(trimmed);
                results.Add(new BulkImportParsedRow(
                    lineNumber,
                    safeHint,
                    BulkImportRowStatus.Invalid,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    null,
                    null,
                    "ErrBulkLineInvalid"));
                continue;
            }

            var preview = $"{username}:••••";
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            {
                results.Add(new BulkImportParsedRow(
                    lineNumber,
                    preview,
                    BulkImportRowStatus.Invalid,
                    alias,
                    username,
                    string.Empty,
                    riotId,
                    null,
                    null,
                    "ErrBulkLineInvalid"));
                continue;
            }

            if (!string.IsNullOrEmpty(riotId) && !LoLRegionMetadata.TrySplitRiotId(riotId, out _, out _))
            {
                results.Add(new BulkImportParsedRow(
                    lineNumber,
                    preview,
                    BulkImportRowStatus.Invalid,
                    alias,
                    username,
                    string.Empty,
                    riotId,
                    null,
                    null,
                    "ErrBulkInvalidRiotId"));
                continue;
            }

            if (existingByUsername.TryGetValue(username, out var existing))
            {
                results.Add(new BulkImportParsedRow(
                    lineNumber,
                    preview,
                    BulkImportRowStatus.DuplicateUsername,
                    alias,
                    username,
                    password,
                    riotId,
                    existing.Id,
                    existing.Alias,
                    null));
                continue;
            }

            if (!seenInBatch.Add(username))
            {
                results.Add(new BulkImportParsedRow(
                    lineNumber,
                    preview,
                    BulkImportRowStatus.DuplicateUsername,
                    alias,
                    username,
                    password,
                    riotId,
                    null,
                    username,
                    null));
                continue;
            }

            results.Add(new BulkImportParsedRow(
                lineNumber,
                preview,
                BulkImportRowStatus.New,
                alias,
                username,
                password,
                riotId,
                null,
                null,
                null));
        }

        return results;
    }

    private static bool TrySplitLine(
        string rawLine,
        bool strictUserPassColon,
        out string username,
        out string password,
        out string alias,
        out string riotId)
    {
        username = string.Empty;
        password = string.Empty;
        alias = string.Empty;
        riotId = string.Empty;

        var line = rawLine.TrimEnd('\r');
        if (strictUserPassColon)
        {
            var pair = line.Split(':', 2);
            if (pair.Length != 2)
            {
                return false;
            }

            username = pair[0].Trim();
            password = pair[1];
            alias = username;
            return !string.IsNullOrWhiteSpace(username) && !string.IsNullOrWhiteSpace(password);
        }

        string[] parts;
        if (line.Contains('\t'))
        {
            parts = line.Split('\t');
        }
        else if (line.Contains(';'))
        {
            parts = line.Split(';');
        }
        else
        {
            parts = line.Split(':');
        }

        if (parts.Length < 2 || parts.Length > 4)
        {
            return false;
        }

        username = parts[0].Trim();
        password = parts[1];
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            return false;
        }

        if (parts.Length == 2)
        {
            alias = username;
            return true;
        }

        if (parts.Length == 3)
        {
            var third = parts[2].Trim();
            if (LoLRegionMetadata.TrySplitRiotId(third, out var gameName, out _))
            {
                riotId = third;
                alias = gameName;
            }
            else
            {
                alias = string.IsNullOrWhiteSpace(third) ? username : third;
            }

            return true;
        }

        var fourth = parts[3].Trim();
        var explicitAlias = parts[2].Trim();
        riotId = fourth;
        if (!string.IsNullOrWhiteSpace(explicitAlias))
        {
            alias = explicitAlias;
        }
        else if (LoLRegionMetadata.TrySplitRiotId(riotId, out var gn, out _))
        {
            alias = gn;
        }
        else
        {
            alias = username;
        }

        return true;
    }

    private static string BuildMaskedPreview(string trimmedLine)
    {
        var sep = trimmedLine.IndexOfAny([':', ';', '\t']);
        if (sep <= 0)
        {
            return trimmedLine.Length > 24 ? trimmedLine[..24] + "…" : trimmedLine;
        }

        return $"{trimmedLine[..sep].Trim()}:••••";
    }
}
