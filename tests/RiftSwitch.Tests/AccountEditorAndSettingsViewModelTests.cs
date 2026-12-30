using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using RiftSwitch.Localization;
using RiftSwitch.Models;
using RiftSwitch.Security;
using RiftSwitch.Services;
using RiftSwitch.Services.Ranks;
using RiftSwitch.Storage;
using RiftSwitch.ViewModels;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class AccountEditorAndSettingsViewModelTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppPaths _paths;

    public AccountEditorAndSettingsViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchEditorSettingsTests_" + Guid.NewGuid().ToString("N"));
        _paths = new AppPaths(_tempDir);
        _paths.EnsureDirectoriesExist();
    }

    [Fact]
    public void SettingsAfterAccountReplacement_CapturesOnlyForTheNewMainAndLeavesReadOnlyAlone()
    {
        using var icons = new IconCacheService(_paths);
        var sync = new LeagueSettingsSyncService(_paths);
        var old = new AccountRecord { Alias = "Old", IsLeagueMain = true };
        var next = new AccountRecord { Alias = "New", IsLeagueMain = true };
        var live = sync.GetLeaguePersistedSettingsPath(_tempDir);
        Directory.CreateDirectory(Path.GetDirectoryName(live)!);
        File.WriteAllText(live, """{"old":1}""");
        Assert.True(sync.CaptureFromLeague(_tempDir, old.Id));
        var vm = new SettingsViewModel(new AppSettings { LeagueInstallPath = _tempDir },
            new LocalizationService(), new DpapiSecretProtector(), icons,
            leagueSettingsSync: sync, accounts: [old]);
        Assert.True(vm.HasCapturedMainProfile);

        vm.UpdateAccounts([next]);
        Assert.False(vm.HasCapturedMainProfile);
        Assert.Same(next, vm.MainLeagueAccount);
        File.WriteAllText(live, """{"new":2}""");
        File.SetAttributes(live, FileAttributes.ReadOnly);
        try
        {
            vm.CaptureMainSettingsNowCommand.Execute(null);
            Assert.True(vm.HasCapturedMainProfile);
            Assert.True(sync.IsLeagueConfigReadOnly(_tempDir));
            Assert.Equal("""{"old":1}""", File.ReadAllText(_paths.GetLeagueProfilePath(old.Id)));
            Assert.Equal("""{"new":2}""", File.ReadAllText(_paths.GetLeagueProfilePath(next.Id)));
            vm.UpdateAccounts([]);
            Assert.False(vm.HasMainLeagueAccount);
            Assert.False(vm.HasCapturedMainProfile);
        }
        finally
        {
            File.SetAttributes(live, FileAttributes.Normal);
        }
    }

    [Fact]
    public void AccountEditorViewModel_ValidatesRequiredFieldsRiotIdAndPasswordPreservation()
    {
        var localization = new LocalizationService();
        var protector = new DpapiSecretProtector();

        var addVm = new AccountEditorViewModel(localization, protector);
        Assert.False(addVm.IsEditMode);

        // Empty alias
        Assert.Null(addVm.TryBuildRecord());
        Assert.True(addVm.HasValidationError);

        // Empty username
        addVm.Alias = "  Main EUW  ";
        Assert.Null(addVm.TryBuildRecord());
        Assert.True(addVm.HasValidationError);

        // Empty password on new account
        addVm.Username = "  riot_login  ";
        Assert.Null(addVm.TryBuildRecord());
        Assert.True(addVm.HasValidationError);

        // Malformed Riot ID (missing #TAG)
        addVm.Password = "Secret!123";
        addVm.RiotId = "InvalidRiotIdWithoutHash";
        Assert.Null(addVm.TryBuildRecord());
        Assert.True(addVm.HasValidationError);

        // Valid creation
        addVm.RiotId = "Faker#KR1";
        addVm.SelectedRegion = LoLRegionMetadata.Get(LoLRegion.KR);
        addVm.Note = "  Mid lane  ";

        var created = addVm.TryBuildRecord();
        Assert.NotNull(created);
        Assert.False(addVm.HasValidationError);
        Assert.Equal("Main EUW", created!.Alias);
        Assert.Equal("riot_login", created.Username);
        Assert.Equal("Faker#KR1", created.RiotId);
        Assert.Equal(LoLRegion.KR, created.Region);
        Assert.Equal("Mid lane", created.Note);
        Assert.True(protector.TryUnprotect(created.ProtectedPasswordBase64, out var plain, out _));
        Assert.Equal("Secret!123", plain);

        // Edit mode preserves existing encrypted password when password field is left blank
        var editVm = new AccountEditorViewModel(localization, protector, created);
        Assert.True(editVm.IsEditMode);
        editVm.Alias = "Renamed Main";
        editVm.Password = string.Empty;

        var editedKeepPw = editVm.TryBuildRecord();
        Assert.NotNull(editedKeepPw);
        Assert.Equal(created.Id, editedKeepPw!.Id);
        Assert.Equal("Renamed Main", editedKeepPw.Alias);
        Assert.Equal(created.ProtectedPasswordBase64, editedKeepPw.ProtectedPasswordBase64);

        // Edit mode replaces password when user enters a new one
        editVm.Password = "UpdatedSecret#456";
        var editedNewPw = editVm.TryBuildRecord();
        Assert.NotNull(editedNewPw);
        Assert.True(protector.TryUnprotect(editedNewPw!.ProtectedPasswordBase64, out var updatedPlain, out _));
        Assert.Equal("UpdatedSecret#456", updatedPlain);
    }

    [Fact]
    public void SettingsViewModel_PreservesUnreadableApiKeyUntilReplacedOrExplicitlyRemoved()
    {
        var protector = new DpapiSecretProtector();
        using var iconCache = new IconCacheService(_paths);
        var original = new AppSettings
        {
            StartWithWindows = true,
            ProtectedRiotApiKeyBase64 = "malformed-protected-secret!"
        };
        var vm = new SettingsViewModel(original, new LocalizationService(), protector, iconCache);
        Assert.Empty(vm.RiotApiKey);
        Assert.True(vm.HasUnreadableRiotApiKey);

        vm.AutoUpdateEnabled = false;
        var unchanged = vm.BuildUpdatedSettings();
        Assert.False(unchanged.AutoUpdateEnabled);
        Assert.Equal(original.ProtectedRiotApiKeyBase64, unchanged.ProtectedRiotApiKeyBase64);

        vm.RemoveUnreadableRiotApiKey = true;
        Assert.Empty(vm.BuildUpdatedSettings().ProtectedRiotApiKeyBase64);
        vm.RemoveUnreadableRiotApiKey = false;
        Assert.Equal(original.ProtectedRiotApiKeyBase64, vm.BuildUpdatedSettings().ProtectedRiotApiKeyBase64);

        vm.RiotApiKey = "replacement";
        Assert.False(vm.HasUnreadableRiotApiKey);
        var replaced = vm.BuildUpdatedSettings();
        Assert.True(protector.TryUnprotect(replaced.ProtectedRiotApiKeyBase64, out var key, out _));
        Assert.Equal("replacement", key);
        foreach (var reverted in new[] { string.Empty, "  " })
        {
            vm.RiotApiKey = reverted;
            Assert.True(vm.HasUnreadableRiotApiKey);
            Assert.Equal(original.ProtectedRiotApiKeyBase64, vm.BuildUpdatedSettings().ProtectedRiotApiKeyBase64);
        }

        vm.RemoveUnreadableRiotApiKey = true;
        Assert.Empty(vm.BuildUpdatedSettings().ProtectedRiotApiKeyBase64);
    }

    [Fact]
    public async Task SettingsViewModel_EncryptsApiKeyClearsCacheAndChecksUpdates()
    {
        var localization = new LocalizationService();
        var protector = new DpapiSecretProtector();
        using var iconCache = new IconCacheService(_paths);

        var cachedFile = Path.Combine(_paths.IconCacheDirectory, "42.png");
        await File.WriteAllBytesAsync(cachedFile, [9, 8, 7]);

        var initial = new AppSettings
        {
            Language = "fr",
            AutoUpdateEnabled = true,
            RiotClientPath = @"C:\Riot Games\Riot Client\RiotClientServices.exe",
            LeagueInstallPath = @"C:\Riot Games\League of Legends",
            ProtectedRiotApiKeyBase64 = protector.Protect("RGAPI-initial-key")
        };

        const string upToDateJson = """
        {
          "tag_name": "v1.0.0",
          "html_url": "https://github.com/VictorCESIVA/RiftSwitch/releases/tag/v1.0.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "RiftSwitch-win-x64.exe",
              "browser_download_url": "https://github.com/VictorCESIVA/RiftSwitch/releases/download/v1.0.0/RiftSwitch-win-x64.exe"
            },
            {
              "name": "RiftSwitch-win-x64.exe.sha256",
              "browser_download_url": "https://github.com/VictorCESIVA/RiftSwitch/releases/download/v1.0.0/RiftSwitch-win-x64.exe.sha256"
            }
          ]
        }
        """;

        using var http = new HttpClient(new StaticJsonHandler(upToDateJson));
        using var updater = new AppUpdateService(_paths, http);

        var vm = new SettingsViewModel(initial, localization, protector, iconCache, updater);
        Assert.Equal("fr", vm.SelectedLanguage.Code);
        Assert.Equal("RGAPI-initial-key", vm.RiotApiKey);
        Assert.False(vm.HasUnreadableRiotApiKey);
        Assert.Equal(initial.ProtectedRiotApiKeyBase64, vm.BuildUpdatedSettings().ProtectedRiotApiKeyBase64);

        // ClearCache deletes cached icons and raises CacheCleared
        var cacheClearedEventCount = 0;
        vm.CacheCleared += (_, _) => cacheClearedEventCount++;
        vm.ClearCacheCommand.Execute(null);
        Assert.Equal(1, cacheClearedEventCount);
        Assert.False(File.Exists(cachedFile));
        Assert.False(string.IsNullOrWhiteSpace(vm.FeedbackMessage));

        // CheckForUpdatesCommand updates LastUpdateCheckResult
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.NotNull(vm.LastUpdateCheckResult);
        Assert.Equal(UpdateStatus.UpToDate, vm.LastUpdateCheckResult!.Status);

        // Updating and building settings round-trips new API key via DPAPI
        vm.SelectedLanguage = vm.LanguageOptions.First(l => l.Code == "en");
        vm.AutoUpdateEnabled = false;
        vm.RiotApiKey = "  RGAPI-updated-key  ";

        var updated = vm.BuildUpdatedSettings();
        Assert.Equal("en", updated.Language);
        Assert.False(updated.AutoUpdateEnabled);
        Assert.True(protector.TryUnprotect(updated.ProtectedRiotApiKeyBase64, out var decryptedKey, out _));
        Assert.Equal("RGAPI-updated-key", decryptedKey);
        using var store = new SettingsStore(_paths);
        await store.SaveAsync(updated);
        var saved = await store.LoadAsync();
        Assert.True(protector.TryUnprotect(saved.ProtectedRiotApiKeyBase64, out var savedKey, out _));
        Assert.Equal("RGAPI-updated-key", savedKey);

        // Clearing API key yields empty ciphertext
        vm.RiotApiKey = "   ";
        Assert.Equal(string.Empty, vm.BuildUpdatedSettings().ProtectedRiotApiKeyBase64);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StaticJsonHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }
}
