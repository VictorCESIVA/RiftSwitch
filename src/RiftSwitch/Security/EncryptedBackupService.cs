using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RiftSwitch.Models;

namespace RiftSwitch.Security;

public enum BackupImportMode
{
    Merge,
    Replace
}

public sealed record BackupImportResult(
    int ImportedCount,
    int UpdatedCount,
    int SkippedCount,
    bool SettingsRestored);

public sealed class InvalidBackupPasswordException(string message, Exception? inner = null)
    : Exception(message, inner);

public sealed class InvalidBackupFormatException(string message, Exception? inner = null)
    : Exception(message, inner);

public sealed class UnreadableBackupSecretException(Guid? accountId)
    : InvalidOperationException("A saved credential could not be decrypted for export.")
{
    // A null ID identifies the optional Riot API key.
    public Guid? AccountId { get; } = accountId;
}

public sealed class BackupSettingsPayload
{
    public string Language { get; set; } = "auto";
    public string SortMode { get; set; } = "custom";
    public bool StreamerModeEnabled { get; set; }
    public string QuickSwitchHotkey { get; set; } = "Ctrl+Alt+R";
    public bool SyncLeagueMainSettings { get; set; }
    public string RiotApiKey { get; set; } = string.Empty;
}

public sealed record DecryptedBackupBundle(
    List<AccountRecord> Accounts,
    BackupSettingsPayload? Settings);

/// <summary>
/// Exports and imports portable encrypted .riftswitch archives protected by PBKDF2-SHA256 + AES-256-GCM.
/// </summary>
public static class EncryptedBackupService
{
    public const string FormatId = "riftswitch-backup";
    public const int FormatVersion = 1;
    public const int Pbkdf2Iterations = 600_000;
    public const int MinimumPasswordLength = 6;

    private const int SaltSize = 16;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed class EncryptedEnvelope
    {
        public string Format { get; set; } = FormatId;
        public int Version { get; set; } = FormatVersion;
        public string Kdf { get; set; } = "PBKDF2-SHA256";
        public int Iterations { get; set; } = Pbkdf2Iterations;
        public string Salt { get; set; } = string.Empty;
        public string Nonce { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
        public string Ciphertext { get; set; } = string.Empty;
    }

    private sealed class BackupPayload
    {
        public DateTimeOffset ExportedUtc { get; set; } = DateTimeOffset.UtcNow;
        public required List<BackupAccountPayload> Accounts { get; set; }
        public BackupSettingsPayload? Settings { get; set; }
    }

    private sealed class BackupAccountPayload
    {
        public Guid Id { get; set; }
        public string Alias { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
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
    }

    public static void ExportToFile(
        string path,
        IReadOnlyList<AccountRecord> accounts,
        AppSettings? settingsToInclude,
        string masterPassword,
        ISecretProtector protector)
    {
        var json = ExportToJson(accounts, settingsToInclude, masterPassword, protector);
        var destination = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(Encoding.UTF8.GetBytes(json));
                stream.Flush(flushToDisk: true);
            }

            // Replace the previous archive only once the full ciphertext is on disk.
            File.Move(temp, destination, overwrite: true);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Preserve the original export failure.
            }
            throw;
        }
    }

    private static string ReadSavedSecret(string? protectedValue, ISecretProtector protector, Guid? accountId = null)
    {
        if (string.IsNullOrEmpty(protectedValue))
        {
            return string.Empty;
        }

        if (!protector.TryUnprotect(protectedValue, out var secret, out _) || string.IsNullOrEmpty(secret))
        {
            throw new UnreadableBackupSecretException(accountId);
        }

        return secret;
    }

    private static HashSet<Guid> ValidateArchiveIds(IEnumerable<Guid> ids)
    {
        var seen = new HashSet<Guid>();
        foreach (var id in ids)
        {
            if (id == Guid.Empty || !seen.Add(id))
            {
                throw new InvalidBackupFormatException("Backup account IDs must be present and unique.");
            }
        }
        return seen;
    }

    public static string ExportToJson(
        IReadOnlyList<AccountRecord> accounts,
        AppSettings? settingsToInclude,
        string masterPassword,
        ISecretProtector protector)
    {
        if (string.IsNullOrEmpty(masterPassword) || masterPassword.Length < MinimumPasswordLength)
        {
            throw new ArgumentException($"Master password must be at least {MinimumPasswordLength} characters.", nameof(masterPassword));
        }

        ValidateArchiveIds(accounts.Select(a => a.Id));
        var payload = new BackupPayload
        {
            ExportedUtc = DateTimeOffset.UtcNow,
            Accounts = new List<BackupAccountPayload>(accounts.Count)
        };

        foreach (var account in accounts)
        {
            var snapshot = account.RankSnapshot?.Clone();
            if (snapshot is not null)
            {
                // Machine-local cache paths should not leak or break on another PC.
                snapshot.CachedIconPath = null;
            }

            payload.Accounts.Add(new BackupAccountPayload
            {
                Id = account.Id,
                Alias = account.Alias,
                Username = account.Username,
                Password = ReadSavedSecret(account.ProtectedPasswordBase64, protector, account.Id),
                RiotId = account.RiotId,
                Game = account.Game,
                EnabledGames = account.EnabledGames is null ? null : [.. account.EnabledGames],
                Region = account.Region,
                Note = account.Note,
                Tags = AccountRecord.NormalizeTags(account.Tags),
                IsFavorite = account.IsFavorite,
                IsLeagueMain = account.IsLeagueMain,
                SortOrder = account.SortOrder,
                LastUsedUtc = account.LastUsedUtc,
                RankSnapshot = snapshot
            });
        }

        if (settingsToInclude is not null)
        {
            payload.Settings = new BackupSettingsPayload
            {
                Language = settingsToInclude.Language,
                SortMode = settingsToInclude.SortMode,
                StreamerModeEnabled = settingsToInclude.StreamerModeEnabled,
                QuickSwitchHotkey = settingsToInclude.QuickSwitchHotkey,
                SyncLeagueMainSettings = settingsToInclude.SyncLeagueMainSettings,
                RiotApiKey = ReadSavedSecret(settingsToInclude.ProtectedRiotApiKeyBase64, protector)
            };
        }

        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var passwordBytes = Encoding.UTF8.GetBytes(masterPassword);
        var plaintextBytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagSize];
        var key = new byte[KeySize];

        try
        {
            Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, key, Pbkdf2Iterations, HashAlgorithmName.SHA256);
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

            var envelope = new EncryptedEnvelope
            {
                Format = FormatId,
                Version = FormatVersion,
                Kdf = "PBKDF2-SHA256",
                Iterations = Pbkdf2Iterations,
                Salt = Convert.ToBase64String(salt),
                Nonce = Convert.ToBase64String(nonce),
                Tag = Convert.ToBase64String(tag),
                Ciphertext = Convert.ToBase64String(ciphertext)
            };

            return JsonSerializer.Serialize(envelope, JsonOptions);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }

    public static DecryptedBackupBundle ImportFromJson(
        string json,
        string masterPassword,
        ISecretProtector protector)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidBackupFormatException("Backup file is empty.");
        }

        if (string.IsNullOrEmpty(masterPassword))
        {
            throw new InvalidBackupPasswordException("Master password is required.");
        }

        EncryptedEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<EncryptedEnvelope>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidBackupFormatException("Backup file is not valid JSON.", ex);
        }

        if (envelope is null ||
            !string.Equals(envelope.Format, FormatId, StringComparison.Ordinal) ||
            envelope.Version != FormatVersion ||
            envelope.Iterations is < 100_000 or > 5_000_000)
        {
            throw new InvalidBackupFormatException("Unsupported or corrupted RiftSwitch backup header.");
        }

        byte[] salt;
        byte[] nonce;
        byte[] tag;
        byte[] ciphertext;
        try
        {
            salt = Convert.FromBase64String(envelope.Salt);
            nonce = Convert.FromBase64String(envelope.Nonce);
            tag = Convert.FromBase64String(envelope.Tag);
            ciphertext = Convert.FromBase64String(envelope.Ciphertext);
        }
        catch (FormatException ex)
        {
            throw new InvalidBackupFormatException("Backup file contains malformed encrypted blocks.", ex);
        }

        if (salt.Length != SaltSize || nonce.Length != NonceSize || tag.Length != TagSize)
        {
            throw new InvalidBackupFormatException("Backup file contains invalid cryptographic metadata.");
        }

        var passwordBytes = Encoding.UTF8.GetBytes(masterPassword);
        var key = new byte[KeySize];
        var plaintext = new byte[ciphertext.Length];

        try
        {
            Rfc2898DeriveBytes.Pbkdf2(passwordBytes, salt, key, envelope.Iterations, HashAlgorithmName.SHA256);
            using var aes = new AesGcm(key, TagSize);
            try
            {
                aes.Decrypt(nonce, ciphertext, tag, plaintext);
            }
            catch (CryptographicException ex)
            {
                throw new InvalidBackupPasswordException("Incorrect master password or tampered backup archive.", ex);
            }

            BackupPayload? payload;
            try
            {
                payload = JsonSerializer.Deserialize<BackupPayload>(plaintext, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidBackupFormatException("Decrypted backup payload is malformed.", ex);
            }

            if (payload?.Accounts is null)
            {
                throw new InvalidBackupFormatException("Decrypted backup payload is empty.");
            }

            ValidateArchiveIds(payload.Accounts.Select(a => a?.Id ?? Guid.Empty));
            var accounts = new List<AccountRecord>(payload.Accounts.Count);
            foreach (var item in payload.Accounts)
            {
                var record = new AccountRecord
                {
                    Id = item.Id,
                    Alias = item.Alias?.Trim() ?? string.Empty,
                    Username = item.Username?.Trim() ?? string.Empty,
                    ProtectedPasswordBase64 = string.IsNullOrEmpty(item.Password)
                        ? string.Empty
                        : protector.Protect(item.Password),
                    RiotId = item.RiotId?.Trim() ?? string.Empty,
                    Game = Enum.IsDefined(item.Game) ? item.Game : RiotGame.LeagueOfLegends,
                    EnabledGames = item.EnabledGames,
                    Region = Enum.IsDefined(item.Region) ? item.Region : LoLRegion.EUW,
                    Note = item.Note?.Trim() ?? string.Empty,
                    Tags = AccountRecord.NormalizeTags(item.Tags),
                    IsFavorite = item.IsFavorite,
                    IsLeagueMain = item.IsLeagueMain,
                    SortOrder = item.SortOrder,
                    LastUsedUtc = item.LastUsedUtc,
                    RankSnapshot = item.RankSnapshot?.Clone()
                };

                var enabled = record.GetEnabledGames();
                record.SetEnabledGames(
                    enabled.Contains(RiotGame.LeagueOfLegends),
                    enabled.Contains(RiotGame.Valorant),
                    record.Game);
                if (!record.HasGame(RiotGame.LeagueOfLegends))
                {
                    record.IsLeagueMain = false;
                }

                accounts.Add(record);
            }

            return new DecryptedBackupBundle(accounts, payload.Settings);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static (List<AccountRecord> ResultAccounts, BackupImportResult Summary) ApplyImport(
        IReadOnlyList<AccountRecord> existing,
        IReadOnlyList<AccountRecord> imported,
        BackupImportMode mode,
        bool settingsRestored = false)
    {
        var importedIds = ValidateArchiveIds(imported.Select(a => a.Id));
        List<AccountRecord> result;
        int importedCount = 0;
        int updatedCount = 0;
        int skippedCount = 0;

        if (mode == BackupImportMode.Replace)
        {
            result = imported.Select(a => a.Clone()).ToList();
            importedCount = result.Count;
        }
        else
        {
            // Match against the original lists only. Reserve exact IDs even if a renamed
            // profile appears later in the archive than another profile using its old login.
            var localById = new Dictionary<Guid, int>(existing.Count);
            for (var i = 0; i < existing.Count; i++)
            {
                if (existing[i].Id == Guid.Empty || !localById.TryAdd(existing[i].Id, i))
                {
                    throw new InvalidOperationException("Saved account IDs must be present and unique.");
                }
            }

            static string Login(AccountRecord account) => account.Username?.Trim() ?? string.Empty;
            var localByLogin = existing.ToLookup(Login, StringComparer.OrdinalIgnoreCase);
            var importedByLogin = imported.ToLookup(Login, StringComparer.OrdinalIgnoreCase);
            result = existing.Select(a => a.Clone()).ToList();
            foreach (var candidate in imported)
            {
                var login = Login(candidate);
                if (login.Length == 0)
                {
                    skippedCount++;
                    continue;
                }

                if (!localById.TryGetValue(candidate.Id, out var matchIdx))
                {
                    var matches = localByLogin[login];
                    var unique = matches.Count() == 1 ? matches.Single() : null;
                    if (unique is null || importedByLogin[login].Count() != 1 || importedIds.Contains(unique.Id))
                    {
                        result.Add(candidate.Clone());
                        importedCount++;
                        continue;
                    }
                    matchIdx = localById[unique.Id];
                }

                var current = existing[matchIdx];
                var updated = candidate.Clone();
                updated.Id = current.Id;
                if (string.IsNullOrEmpty(updated.ProtectedPasswordBase64))
                {
                    updated.ProtectedPasswordBase64 = current.ProtectedPasswordBase64;
                }
                result[matchIdx] = updated;
                updatedCount++;
            }
        }

        // Enforce single League Main across merged/replaced list.
        var mainSeen = false;
        for (var i = 0; i < result.Count; i++)
        {
            result[i].Tags = AccountRecord.NormalizeTags(result[i].Tags);
            result[i].SortOrder = i;
            if (!result[i].HasGame(RiotGame.LeagueOfLegends))
            {
                result[i].IsLeagueMain = false;
            }
            else if (result[i].IsLeagueMain)
            {
                if (mainSeen)
                {
                    result[i].IsLeagueMain = false;
                }
                else
                {
                    mainSeen = true;
                }
            }
        }

        return (result, new BackupImportResult(importedCount, updatedCount, skippedCount, settingsRestored));
    }
}
