using System.IO;
using System.Text.Json;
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
    private static readonly JsonSerializerOptions JsonOptions = AccountJson.Options;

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

        try
        {
            return await ReadAndOrderAccountsAsync(_paths.AccountsFilePath, cancellationToken);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
        catch (JsonException)
        {
            return await RecoverAsync(cancellationToken);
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
            if (acc is null)
            {
                throw new JsonException("Accounts JSON contains a null entry.");
            }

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

    private async Task<List<AccountRecord>> RecoverAsync(CancellationToken cancellationToken)
    {
        var current = _paths.AccountsFilePath;
        var archive = $"{current}.corrupt-{Guid.NewGuid():N}";
        var candidate = $"{current}.{Guid.NewGuid():N}.tmp";

        // Validate the exact bytes that will be installed. If either file is locked,
        // leave the original in place for a retry instead of returning an empty list.
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            File.Copy(_paths.AccountsBackupFilePath, candidate);
            var recovered = await ReadAndOrderAccountsAsync(candidate, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Replace(candidate, current, archive);
            LastCorruptArchivePath = archive;
            LastLoadStatus = AccountLoadStatus.RecoveredFromBackup;
            return recovered;
        }
        catch (Exception ex) when (ex is FileNotFoundException or JsonException)
        {
            // An absent or malformed backup cannot be used. Never discard the original.
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(current, archive);
            LastCorruptArchivePath = archive;
            LastLoadStatus = AccountLoadStatus.ResetCorruptFile;
            return [];
        }
        finally
        {
            File.Delete(candidate);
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

        await JsonFile.SaveAsync(_paths.AccountsFilePath, ordered, JsonOptions, cancellationToken,
            _paths.AccountsBackupFilePath);
    }

    public void Dispose() => _gate.Dispose();
}
