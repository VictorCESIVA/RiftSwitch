using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RiftSwitch.Models;

namespace RiftSwitch.Storage;

/// <summary>
/// Thread-safe JSON persistence for accounts with atomic file replacement.
/// </summary>
public sealed class AccountStore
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
                account.SortOrder = list.Count > 0 ? list.Max(a => a.SortOrder) + 1 : 0;
                list.Add(account.Clone());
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

            for (var i = 0; i < list.Count; i++)
            {
                list[i].SortOrder = i;
            }

            await SaveInternalAsync(list, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<AccountRecord>> LoadInternalAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_paths.AccountsFilePath))
        {
            return [];
        }

        await using var stream = new FileStream(
            _paths.AccountsFilePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read);

        var accounts = await JsonSerializer.DeserializeAsync<List<AccountRecord>>(stream, JsonOptions, cancellationToken);
        return accounts?
            .OrderBy(a => a.SortOrder)
            .ThenBy(a => a.Alias, StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];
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
        }

        File.Move(tempPath, _paths.AccountsFilePath, overwrite: true);
    }
}
