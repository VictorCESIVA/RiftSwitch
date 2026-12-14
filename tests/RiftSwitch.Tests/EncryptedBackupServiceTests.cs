using System.Text.Json.Nodes;
using RiftSwitch.Models;
using RiftSwitch.Security;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class EncryptedBackupServiceTests
{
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
