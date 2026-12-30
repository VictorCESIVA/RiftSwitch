using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RiftSwitch.Models;

namespace RiftSwitch.Storage;

public enum AccountLoadStatus
{
    Ok,
    RecoveredFromBackup,
    ResetCorruptFile
}

/// <summary>
/// Thread-safe JSON persistence for accounts with atomic file replacement, .bak backup, and corruption recovery.
/// </summary>
public sealed class AccountStore : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AccountStore(AppPaths paths)
    {
        _paths = paths;
    }

    public AccountLoadStatus LastLoadStatus { get; private set; } = AccountLoadStatus.Ok;
    public string? LastCorruptArchivePath { get; private set; }

    public async Task<IReadOnlyList<AccountRecord>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return await LoadInternalAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAllAsync(IEnumerable<AccountRecord> accounts, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await SaveInternalAsync(accounts, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    // The delegate runs under the same gate as the read and commit. A stale or
    // redundant edit can return false without replacing the file or rotating its backup.
    internal async Task<bool> UpdateAsync(
        Func<List<AccountRecord>, bool> edit, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var records = await LoadInternalAsync(cancellationToken);
            if (!edit(records)) return false;

            await SaveInternalAsync(records, cancellationToken);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task UpsertAsync(AccountRecord account, CancellationToken cancellationToken = default) =>
        UpdateAsync(records =>
        {
            var copy = account.Clone();
            copy.IsLeagueMain &= copy.HasGame(RiotGame.LeagueOfLegends);
            var index = records.FindIndex(a => a.Id == copy.Id);
            if (index >= 0) records[index] = copy;
            else records.Add(copy);
            if (copy.IsLeagueMain) AssignLeagueMain(records, copy);
            return true;
        }, cancellationToken);

    public Task DeleteAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        UpdateAsync(records => records.RemoveAll(a => a.Id == accountId) > 0, cancellationToken);

    internal Task<bool> SetFavoriteAsync(Guid id, bool favorite) =>
        UpdateAsync(records =>
        {
            var saved = records.Find(a => a.Id == id);
            if (saved is null) return false;
            saved.IsFavorite = favorite;
            return true;
        });

    internal Task<bool> SetLeagueMainAsync(Guid id, bool active) =>
        UpdateAsync(records =>
        {
            var saved = records.Find(a => a.Id == id);
            if (saved is null || !saved.HasGame(RiotGame.LeagueOfLegends)) return false;
            if (!active && !saved.IsLeagueMain) return false;
            if (active) AssignLeagueMain(records, saved);
            else saved.IsLeagueMain = false;
            return true;
        });

    private static void AssignLeagueMain(List<AccountRecord> records, AccountRecord main)
    {
        foreach (var account in records) account.IsLeagueMain = account == main;
    }

    internal async Task<Guid[]?> ReorderAsync(Guid source, Guid target, bool swap)
    {
        Guid[]? order = null;
        await UpdateAsync(records =>
        {
            var from = records.FindIndex(a => a.Id == source);
            var to = records.FindIndex(a => a.Id == target);
            if (from < 0 || to < 0 || from == to || records[from].IsFavorite != records[to].IsFavorite)
                return false;

            var moved = records[from];
            if (swap)
            {
                (records[from], records[to]) = (records[to], moved);
            }
            else
            {
                records.RemoveAt(from);
                records.Insert(to, moved);
            }

            order = records.Select(a => a.Id).ToArray();
            return true;
        });
        return order;
    }

    internal Task SaveRanksAsync(IReadOnlyDictionary<Guid, AccountRecord> observations) =>
        UpdateAsync(records =>
        {
            var changed = false;
            foreach (var saved in records)
            {
                if (observations.TryGetValue(saved.Id, out var source))
                {
                    changed |= ApplyRankObservation(saved, source);
                }
            }
            return changed;
        });

    internal Task SaveUsageAsync(AccountRecord source, bool includeRanks) =>
        UpdateAsync(records =>
        {
            var saved = records.Find(a => a.Id == source.Id);
            if (saved is null || !string.Equals(saved.Username, source.Username, StringComparison.OrdinalIgnoreCase))
                return false;

            var changed = includeRanks && ApplyRankObservation(saved, source);
            if (source.LastUsedUtc is { } used && (saved.LastUsedUtc is null || used > saved.LastUsedUtc))
            {
                saved.LastUsedUtc = used;
                changed = true;
            }
            return changed;
        });

    // An ID can survive an edit that points this row at a different player.
    private static bool ApplyRankObservation(AccountRecord saved, AccountRecord source)
    {
        if (!string.Equals(saved.Username, source.Username, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(saved.RiotId, source.RiotId, StringComparison.OrdinalIgnoreCase) ||
            saved.Region != source.Region || saved.Game != source.Game || saved.IsMultiGame != source.IsMultiGame)
        {
            return false;
        }

        saved.RankSnapshot = source.RankSnapshot;
        return true;
    }

    internal Task ClearIconPathsAsync() =>
        UpdateAsync(records =>
        {
            var changed = false;
            foreach (var record in records)
            {
                if (record.RankSnapshot?.CachedIconPath is null) continue;
                record.RankSnapshot.CachedIconPath = null;
                changed = true;
            }
            return changed;
        });

    private async Task<List<AccountRecord>> LoadInternalAsync(CancellationToken cancellationToken)
    {
        LastLoadStatus = AccountLoadStatus.Ok;
        LastCorruptArchivePath = null;

        if (!File.Exists(_paths.AccountsFilePath))
        {
            return [];
        }

        try
        {
            return await ReadAndOrderAccountsAsync(_paths.AccountsFilePath, cancellationToken);
        }
        catch (JsonException)
        {
            ArchiveCorruptFileSafe(_paths.AccountsFilePath);

            if (File.Exists(_paths.AccountsBackupFilePath))
            {
                try
                {
                    var recovered = await ReadAndOrderAccountsAsync(_paths.AccountsBackupFilePath, cancellationToken);
                    File.Copy(_paths.AccountsBackupFilePath, _paths.AccountsFilePath, overwrite: true);
                    LastLoadStatus = AccountLoadStatus.RecoveredFromBackup;
                    return recovered;
                }
                catch
                {
                    // Backup is also unreadable; fall back to clean state without crashing.
                }
            }

            LastLoadStatus = AccountLoadStatus.ResetCorruptFile;
            return [];
        }
    }

    private static async Task<List<AccountRecord>> ReadAndOrderAccountsAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);

        if (stream.Length == 0)
        {
            throw new JsonException("Accounts file is empty.");
        }

        var accounts = await JsonSerializer.DeserializeAsync<List<AccountRecord>>(stream, JsonOptions, cancellationToken)
            ?? throw new JsonException("Accounts JSON deserialized to null.");

        var mainAssigned = false;
        foreach (var acc in accounts)
        {
            acc.Tags = AccountRecord.NormalizeTags(acc.Tags);
            if (!acc.HasGame(RiotGame.LeagueOfLegends))
            {
                acc.IsLeagueMain = false;
            }
            else if (acc.IsLeagueMain)
            {
                if (mainAssigned)
                {
                    acc.IsLeagueMain = false;
                }
                else
                {
                    mainAssigned = true;
                }
            }
        }

        return accounts
            .OrderBy(a => a.SortOrder)
            .ThenBy(a => a.Alias, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void ArchiveCorruptFileSafe(string corruptPath)
    {
        try
        {
            var archivePath = $"{corruptPath}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
            File.Move(corruptPath, archivePath, overwrite: true);
            LastCorruptArchivePath = archivePath;
        }
        catch
        {
            try
            {
                File.Delete(corruptPath);
            }
            catch
            {
                // Ignore best-effort cleanup failure.
            }
        }
    }

    private async Task SaveInternalAsync(IEnumerable<AccountRecord> accounts, CancellationToken cancellationToken)
    {
        _paths.EnsureDirectoriesExist();
        var ordered = accounts.Select((a, idx) =>
        {
            var copy = a.Clone();
            copy.SortOrder = idx;
            return copy;
        }).ToList();

        var tempPath = _paths.AccountsFilePath + ".tmp";
        await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(stream, ordered, JsonOptions, cancellationToken);
            await stream.FlushAsync(cancellationToken);
        }

        if (File.Exists(_paths.AccountsFilePath))
        {
            try
            {
                var existingInfo = new FileInfo(_paths.AccountsFilePath);
                if (existingInfo.Length > 2)
                {
                    File.Copy(_paths.AccountsFilePath, _paths.AccountsBackupFilePath, overwrite: true);
                }
            }
            catch
            {
                // Best-effort backup before atomic replace.
            }
        }

        File.Move(tempPath, _paths.AccountsFilePath, overwrite: true);
    }

    public void Dispose() => _gate.Dispose();
}
