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

            Assert.Throws<InvalidBackupFormatException>(() =>
                EncryptedBackupService.ExportToFile(path, [account, account.Clone()], null, password, protector));
            Assert.Equal(previous, File.ReadAllText(path));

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
    public void Merge_RoundTripsProfilesWithASharedLoginAndKeepsBothOnReimport()
    {
        var protector = new DpapiSecretProtector();
        var league = new AccountRecord
        {
            Alias = "League", Username = "Shared", ProtectedPasswordBase64 = protector.Protect("league-password"),
            Game = RiotGame.LeagueOfLegends, IsLeagueMain = true
        };
        var valorant = new AccountRecord
        {
            Alias = "Valorant", Username = "SHARED", ProtectedPasswordBase64 = protector.Protect("valorant-password"),
            Game = RiotGame.Valorant, IsFavorite = true
        };
        const string password = "backup-password";
        var json = EncryptedBackupService.ExportToJson([league, valorant], null, password, protector);

        List<AccountRecord> saved = [];
        for (var pass = 0; pass < 2; pass++)
        {
            var bundle = EncryptedBackupService.ImportFromJson(json, password, protector);
            var (profiles, summary) = EncryptedBackupService.ApplyImport(saved, bundle.Accounts, BackupImportMode.Merge);
            Assert.Equal(pass == 0 ? 2 : 0, summary.ImportedCount);
            Assert.Equal(pass == 0 ? 0 : 2, summary.UpdatedCount);
            Assert.Equal([league.Id, valorant.Id], profiles.Select(a => a.Id));
            Assert.True(profiles[0].IsLeagueMain);
            Assert.True(profiles[1].IsFavorite);
            Assert.Equal(RiotGame.Valorant, profiles[1].Game);
            Assert.True(protector.TryUnprotect(profiles[0].ProtectedPasswordBase64, out var first, out _));
            Assert.True(protector.TryUnprotect(profiles[1].ProtectedPasswordBase64, out var second, out _));
            Assert.Equal("league-password", first);
            Assert.Equal("valorant-password", second);
            saved = profiles;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Merge_AnAmbiguousLoginOnEitherSideCannotReplaceAnotherProfile(bool multipleLocal)
    {
        var first = new AccountRecord { Username = "shared", Alias = "Local" };
        var second = new AccountRecord { Username = "SHARED", Alias = "Other" };
        var third = new AccountRecord { Username = "shared", Alias = "Incoming" };
        AccountRecord[] local = multipleLocal ? [first, second] : [first];
        AccountRecord[] incoming = multipleLocal ? [third] : [second, third];

        var (profiles, summary) = EncryptedBackupService.ApplyImport(local, incoming, BackupImportMode.Merge);
        Assert.Equal([first.Id, second.Id, third.Id], profiles.Select(a => a.Id));
        Assert.Equal(["Local", "Other", "Incoming"], profiles.Select(a => a.Alias));
        Assert.Equal(incoming.Length, summary.ImportedCount);
        Assert.Equal(0, summary.UpdatedCount);
        var (again, repeated) = EncryptedBackupService.ApplyImport(profiles, incoming, BackupImportMode.Merge);
        Assert.Equal(0, repeated.ImportedCount);
        Assert.Equal(profiles.Select(a => a.Id), again.Select(a => a.Id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Merge_ReservesAnExactIdEvenIfItsOldLoginAppearsFirst(bool exactFirst)
    {
        var local = new AccountRecord { Username = "old" };
        var exact = new AccountRecord { Id = local.Id, Username = "renamed" };
        var other = new AccountRecord { Username = "OLD" };
        AccountRecord[] incoming = exactFirst ? [exact, other] : [other, exact];

        var (profiles, summary) = EncryptedBackupService.ApplyImport([local], incoming, BackupImportMode.Merge);
        Assert.Equal([local.Id, other.Id], profiles.Select(a => a.Id));
        Assert.Equal(["renamed", "OLD"], profiles.Select(a => a.Username));
        Assert.Equal(1, summary.ImportedCount);
        Assert.Equal(1, summary.UpdatedCount);
    }

    [Theory]
    [InlineData(BackupImportMode.Merge)]
    [InlineData(BackupImportMode.Replace)]
    public void ApplyImport_DuplicateArchiveIdsRejectTheEntireRestore(BackupImportMode mode)
    {
        var saved = new AccountRecord { Username = "local" };
        var first = new AccountRecord { Username = "one" };
        var second = new AccountRecord { Id = first.Id, Username = "two" };

        Assert.Throws<InvalidBackupFormatException>(() =>
            EncryptedBackupService.ApplyImport([saved], [first, second], mode));
        Assert.Equal("local", saved.Username);
    }

    [Fact]
    public void Merge_RejectsAmbiguousLocalIdsButReplaceCanRecoverThem()
    {
        var first = new AccountRecord { Username = "one" };
        var second = new AccountRecord { Id = first.Id, Username = "two" };
        var incoming = new AccountRecord { Id = first.Id, Username = "replacement" };

        Assert.Throws<InvalidOperationException>(() =>
            EncryptedBackupService.ApplyImport([first, second], [incoming], BackupImportMode.Merge));
        var (profiles, _) = EncryptedBackupService.ApplyImport([first, second], [incoming], BackupImportMode.Replace);
        Assert.Equal("replacement", Assert.Single(profiles).Username);
    }

    [Fact]
    public void ImportFromJson_RejectsMissingAccountListBeforeReplaceCouldEraseProfiles()
    {
        // A synthetic v1 archive containing just {}. An explicit empty list is still valid.
        const string archive = """
            {
                "format":"riftswitch-backup","version":1,"kdf":"PBKDF2-SHA256","iterations":600000,
                "salt":"lYaEgqoobOliymhtuYbwFg==","nonce":"C2EuYP5/RufuRPth",
                "tag":"lQw7j1lFjYVrrh1U+nJpPg==","ciphertext":"3pI="
            }
            """;
        var protector = new DpapiSecretProtector();
        Assert.Throws<InvalidBackupFormatException>(() =>
            EncryptedBackupService.ImportFromJson(archive, "synthetic-archive", protector));
        var empty = EncryptedBackupService.ExportToJson([], null, "synthetic-archive", protector);
        Assert.Empty(EncryptedBackupService.ImportFromJson(empty, "synthetic-archive", protector).Accounts);
    }

    [Fact]
    public void EmptyIdsAreInvalidForV1Archives()
    {
        var protector = new DpapiSecretProtector();
        var account = new AccountRecord { Id = Guid.Empty, Username = "shared" };

        Assert.Throws<InvalidBackupFormatException>(() =>
            EncryptedBackupService.ExportToJson([account], null, "backup-password", protector));
        Assert.Throws<InvalidBackupFormatException>(() =>
            EncryptedBackupService.ApplyImport([], [account], BackupImportMode.Merge));
        Assert.Throws<InvalidBackupFormatException>(() =>
            EncryptedBackupService.ApplyImport([], [account], BackupImportMode.Replace));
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

        var (again, repeated) = EncryptedBackupService.ApplyImport(
            merged, [importedUpdate, importedNew], BackupImportMode.Merge);
        Assert.Equal(0, repeated.ImportedCount);
        Assert.Equal(merged.Select(a => a.Id), again.Select(a => a.Id));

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
