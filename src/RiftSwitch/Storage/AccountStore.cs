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

    public async Task UpsertAsync(AccountRecord account, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var list = (await LoadInternalAsync(cancellationToken)).ToList();
            var index = list.FindIndex(a => a.Id == account.Id);
            if (index >= 0)
            {
                list[index] = account.Clone();
            }
            else
            {
                var copy = account.Clone();
                copy.SortOrder = list.Count > 0 ? list.Max(a => a.SortOrder) + 1 : 0;
                list.Add(copy);
            }

            await SaveInternalAsync(list, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var list = (await LoadInternalAsync(cancellationToken))
                .Where(a => a.Id != accountId)
                .OrderBy(a => a.SortOrder)
                .ToList();

            await SaveInternalAsync(list, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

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
