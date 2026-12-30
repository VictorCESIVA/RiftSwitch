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
    string? ErrorResourceKey)
{
    // The generated record formatter would include Password.
    public override string ToString() => $"Line {LineNumber} ({Status})";
}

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
            if (!string.IsNullOrWhiteSpace(account.Username))
            {
                existingByUsername.TryAdd(account.Username.Trim(), account);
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
                results.Add(InvalidRow(lineNumber, "ErrBulkLineInvalid"));
                continue;
            }

            if (riotId.Length != 0 && !LoLRegionMetadata.TrySplitRiotId(riotId, out _, out _))
            {
                results.Add(InvalidRow(lineNumber, "ErrBulkInvalidRiotId"));
                continue;
            }

            var duplicate = existingByUsername.TryGetValue(username, out var existing) || !seenInBatch.Add(username);
            results.Add(new BulkImportParsedRow(
                lineNumber,
                $"{username}:••••",
                duplicate ? BulkImportRowStatus.DuplicateUsername : BulkImportRowStatus.New,
                alias,
                username,
                password,
                riotId,
                existing?.Id,
                duplicate ? existing?.Alias ?? username : null,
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

        // Only the separator immediately after the login defines columns.
        // Another delimiter may be part of the password or alias.
        var first = rawLine.IndexOfAny([':', ';', '\t']);
        if (first <= 0 || (strictUserPassColon && rawLine[first] != ':'))
        {
            return false;
        }

        // A fifth field is enough to reject an overlong row.
        var parts = rawLine.Split(rawLine[first], strictUserPassColon ? 2 : 5);
        if (parts.Length > 4)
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

    // Even the first field may be a secret on a malformed line.
    private static BulkImportParsedRow InvalidRow(int lineNumber, string errorKey) =>
        new(lineNumber, "••••", BulkImportRowStatus.Invalid, "", "", "", "", null, null, errorKey);
}
