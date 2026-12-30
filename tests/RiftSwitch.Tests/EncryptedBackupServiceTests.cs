using System.IO;
using System.Text.Json.Nodes;
using RiftSwitch.Models;
using RiftSwitch.Security;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class EncryptedBackupServiceTests
{
    [Theory]
    [InlineData(false, "malformed-protected-secret!")]
    [InlineData(true, "malformed-protected-secret!")]
    [InlineData(false, "AQIDBAUGBwg=")]
    [InlineData(true, "   ")]
    public void ExportToJson_RejectsUnreadableSavedCredentials(bool unreadableApiKey, string unreadable)
    {
        var protector = new DpapiSecretProtector();
        var account = new AccountRecord
        {
            Alias = "Private alias",
            Username = "private-user",
            ProtectedPasswordBase64 = unreadableApiKey ? protector.Protect("private-password") : unreadable
        };
        var settings = new AppSettings { ProtectedRiotApiKeyBase64 = unreadableApiKey ? unreadable : "" };

        var error = Assert.Throws<UnreadableBackupSecretException>(() =>
            EncryptedBackupService.ExportToJson([account], settings, "private-master", protector));

        Assert.Equal(unreadableApiKey ? (Guid?)null : account.Id, error.AccountId);
        Assert.Null(error.InnerException);
        Assert.DoesNotContain(unreadable, error.Message);
        Assert.DoesNotContain("private", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExportToFile_PreservesExistingArchiveOnFailureAndReplacesItOnSuccess()
    {
        var directory = Directory.CreateTempSubdirectory("RiftSwitchBackupTests_");
        try
        {
            var path = Path.Combine(directory.FullName, "backup.riftswitch");
            var protector = new DpapiSecretProtector();
            var account = new AccountRecord { Username = "primary", ProtectedPasswordBase64 = protector.Protect("original") };
            const string password = "backup-password";
            EncryptedBackupService.ExportToFile(path, [account], null, password, protector);
            var previous = File.ReadAllText(path);

            var badSettings = new AppSettings { ProtectedRiotApiKeyBase64 = "invalid!" };
            Assert.Throws<UnreadableBackupSecretException>(() =>
                EncryptedBackupService.ExportToFile(path, [account], badSettings, password, protector));
            Assert.Equal(previous, File.ReadAllText(path));

            account.ProtectedPasswordBase64 = protector.Protect("replacement");
            // Permit an in-place write but block replacement. A direct overwrite would lose the old backup.
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var failure = Record.Exception(() =>
                    EncryptedBackupService.ExportToFile(path, [account], null, password, protector));
                Assert.True(failure is IOException or UnauthorizedAccessException);
            }
            Assert.Equal(previous, File.ReadAllText(path));
            Assert.Single(directory.GetFiles());

            EncryptedBackupService.ExportToFile(path, [account], null, password, protector);
            Assert.Single(directory.GetFiles());
            var bundle = EncryptedBackupService.ImportFromJson(File.ReadAllText(path), password, protector);
            Assert.Null(bundle.Settings);
            var restored = Assert.Single(bundle.Accounts);
            Assert.True(protector.TryUnprotect(restored.ProtectedPasswordBase64, out var saved, out _));
            Assert.Equal("replacement", saved);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExportToJson_AllowsAbsentCredentials()
    {
        var protector = new DpapiSecretProtector();
        var account = new AccountRecord { Username = "no-saved-password" };
        var json = EncryptedBackupService.ExportToJson([account], new AppSettings(), "backup-password", protector);
        var bundle = EncryptedBackupService.ImportFromJson(json, "backup-password", protector);
        Assert.Empty(Assert.Single(bundle.Accounts).ProtectedPasswordBase64);
        Assert.Empty(bundle.Settings!.RiotApiKey);
    }

    [Fact]
    public void ExportAndImport_RoundTripsMultiGameFavoritesTagsMainAndSettings()
    {
        var protector = new DpapiSecretProtector();
        var acc1 = new AccountRecord
        {
            Alias = "Main Account",
            Username = "main_riot",
            ProtectedPasswordBase64 = protector.Protect("MainSecret#99"),
            RiotId = "Caps#EUW",
            Region = LoLRegion.EUW,
            Note = "Primary",
            Tags = ["Main", "Tryhard"],
            IsFavorite = true,
            IsLeagueMain = true,
            RankSnapshot = new RankSnapshot
            {
                SoloQueue = new QueueRank { Tier = "DIAMOND", Division = "I", LeaguePoints = 82, Wins = 40, Losses = 30 },
                ValorantRank = new ValorantRank(22, "Ascendant 2", 45),
                SoloLpDelta = 18,
                ValorantRatingDelta = -14
            }
        };
        acc1.SetEnabledGames(league: true, valorant: true, preferred: RiotGame.Valorant);

        var settings = new AppSettings
        {
            Language = "fr",
            SortMode = "rank",
            StreamerModeEnabled = true,
            QuickSwitchHotkey = "Ctrl+Shift+Q",
            SyncLeagueMainSettings = true,
            ProtectedRiotApiKeyBase64 = protector.Protect("RGAPI-secret-12345")
        };

        var json = EncryptedBackupService.ExportToJson([acc1], settings, "MasterPass!1", protector);

        Assert.DoesNotContain("MainSecret#99", json);
        Assert.DoesNotContain("RGAPI-secret-12345", json);
        Assert.DoesNotContain("Caps#EUW", json);

        var bundle = EncryptedBackupService.ImportFromJson(json, "MasterPass!1", protector);
        var restored = Assert.Single(bundle.Accounts);
        Assert.Equal(acc1.Id, restored.Id);
        Assert.Equal("Main Account", restored.Alias);
        Assert.Equal("main_riot", restored.Username);
        Assert.True(protector.TryUnprotect(restored.ProtectedPasswordBase64, out var restoredPw, out _));
        Assert.Equal("MainSecret#99", restoredPw);
        Assert.True(restored.IsMultiGame);
        Assert.Equal(RiotGame.Valorant, restored.Game);
        Assert.True(restored.IsFavorite);
        Assert.True(restored.IsLeagueMain);
        Assert.Equal(["Main", "Tryhard"], restored.Tags);
        Assert.Equal(18, restored.RankSnapshot?.SoloLpDelta);
        Assert.Equal(-14, restored.RankSnapshot?.ValorantRatingDelta);

        Assert.NotNull(bundle.Settings);
        Assert.Equal("fr", bundle.Settings!.Language);
        Assert.True(bundle.Settings.StreamerModeEnabled);
        Assert.Equal("Ctrl+Shift+Q", bundle.Settings.QuickSwitchHotkey);
        Assert.True(bundle.Settings.SyncLeagueMainSettings);
        Assert.Equal("RGAPI-secret-12345", bundle.Settings.RiotApiKey);
    }

    [Fact]
    public void ImportFromJson_RejectsWrongPasswordAndTamperedCiphertext()
    {
        var protector = new DpapiSecretProtector();
        var acc = new AccountRecord
        {
            Alias = "Smurf",
            Username = "smurf_u",
            ProtectedPasswordBase64 = protector.Protect("Pw123!")
        };

        var json = EncryptedBackupService.ExportToJson([acc], null, "CorrectPass1", protector);

        Assert.Throws<InvalidBackupPasswordException>(() =>
            EncryptedBackupService.ImportFromJson(json, "WrongPass1", protector));

        var doc = JsonNode.Parse(json)!.AsObject();
        var tagBytes = Convert.FromBase64String(doc["tag"]!.GetValue<string>());
        tagBytes[0] ^= 0xFF;
        doc["tag"] = Convert.ToBase64String(tagBytes);

        Assert.Throws<InvalidBackupPasswordException>(() =>
            EncryptedBackupService.ImportFromJson(doc.ToJsonString(), "CorrectPass1", protector));
    }

    [Fact]
    public void ApplyImport_MergeAndReplace_HandleMatchesAndSingleLeagueMain()
    {
        var protector = new DpapiSecretProtector();
        var existingMain = new AccountRecord
        {
            Id = Guid.NewGuid(),
            Alias = "Existing Main",
            Username = "u_existing",
            IsLeagueMain = true,
            SortOrder = 0
        };
        var existingOther = new AccountRecord
        {
            Id = Guid.NewGuid(),
            Alias = "Existing Other",
            Username = "u_other",
            SortOrder = 1
        };

        var importedUpdate = new AccountRecord
        {
            Id = Guid.NewGuid(),
            Alias = "Updated Other",
            Username = "U_OTHER",
            ProtectedPasswordBase64 = protector.Protect("UpdatedPw"),
            IsLeagueMain = true
        };
        var importedNew = new AccountRecord
        {
            Id = Guid.NewGuid(),
            Alias = "Brand New",
            Username = "u_new",
            IsLeagueMain = true
        };

        var (merged, mergeSummary) = EncryptedBackupService.ApplyImport(
            [existingMain, existingOther],
            [importedUpdate, importedNew],
            BackupImportMode.Merge,
            settingsRestored: false);

        Assert.Equal(1, mergeSummary.ImportedCount);
        Assert.Equal(1, mergeSummary.UpdatedCount);
        Assert.Equal(3, merged.Count);
        Assert.Equal(1, merged.Count(a => a.IsLeagueMain));
        Assert.Equal("Updated Other", merged[1].Alias);
        Assert.Equal(existingOther.Id, merged[1].Id);

        var (replaced, replaceSummary) = EncryptedBackupService.ApplyImport(
            [existingMain, existingOther],
            [importedUpdate, importedNew],
            BackupImportMode.Replace,
            settingsRestored: true);

        Assert.Equal(2, replaceSummary.ImportedCount);
        Assert.True(replaceSummary.SettingsRestored);
        Assert.Equal(2, replaced.Count);
        Assert.Equal(1, replaced.Count(a => a.IsLeagueMain));
    }
}
