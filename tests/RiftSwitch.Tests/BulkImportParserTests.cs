using RiftSwitch.Models;
using RiftSwitch.Services;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class BulkImportParserTests
{
    [Fact]
    public void Parse_SupportsBasicExtendedSeparatorsCommentsAndMasksSecrets()
    {
        var existing = new List<AccountRecord>
        {
            new() { Id = Guid.NewGuid(), Alias = "Existing Main", Username = "already_here" }
        };

        const string input = """
            # Comment line
            // Double slash comment

            user1:Pass123!
            user2:SecretPw:Smurf Two
            user3:AnotherPw:Faker#KR1
            user4:Pw4:Named Smurf:Caps#EUW
            user5;SemiPw;Semi Alias;Semi#NA1
            user6	TabPw	Tab Alias
            ALREADY_HERE:NewPass999
            user1:DuplicateInBatch
            invalid_single_token
            badriot:pw:Alias:NoTagHere
            """;

        var rows = BulkImportParser.Parse(input, existing);

        Assert.Equal(10, rows.Count);

        Assert.Equal(BulkImportRowStatus.New, rows[0].Status);
        Assert.Equal("user1", rows[0].Username);
        Assert.Equal("Pass123!", rows[0].Password);
        Assert.Equal("user1", rows[0].Alias);
        Assert.Equal("user1:••••", rows[0].RawPreview);
        Assert.DoesNotContain("Pass123!", rows[0].RawPreview);

        Assert.Equal(BulkImportRowStatus.New, rows[1].Status);
        Assert.Equal("Smurf Two", rows[1].Alias);
        Assert.Equal(string.Empty, rows[1].RiotId);

        Assert.Equal(BulkImportRowStatus.New, rows[2].Status);
        Assert.Equal("Faker", rows[2].Alias);
        Assert.Equal("Faker#KR1", rows[2].RiotId);

        Assert.Equal(BulkImportRowStatus.New, rows[3].Status);
        Assert.Equal("Named Smurf", rows[3].Alias);
        Assert.Equal("Caps#EUW", rows[3].RiotId);

        Assert.Equal(BulkImportRowStatus.New, rows[4].Status);
        Assert.Equal("Semi Alias", rows[4].Alias);
        Assert.Equal("Semi#NA1", rows[4].RiotId);

        Assert.Equal(BulkImportRowStatus.New, rows[5].Status);
        Assert.Equal("Tab Alias", rows[5].Alias);

        Assert.Equal(BulkImportRowStatus.DuplicateUsername, rows[6].Status);
        Assert.Equal(existing[0].Id, rows[6].ExistingAccountId);
        Assert.Equal("Existing Main", rows[6].ExistingAlias);

        Assert.Equal(BulkImportRowStatus.DuplicateUsername, rows[7].Status);
        Assert.Null(rows[7].ExistingAccountId);

        Assert.Equal(BulkImportRowStatus.Invalid, rows[8].Status);
        Assert.Equal("ErrBulkLineInvalid", rows[8].ErrorResourceKey);

        Assert.Equal(BulkImportRowStatus.Invalid, rows[9].Status);
        Assert.Equal("ErrBulkInvalidRiotId", rows[9].ErrorResourceKey);
    }

    [Fact]
    public void Parse_StrictUserPassColon_AllowsColonsInsidePasswords()
    {
        const string input = "loginUser:pass:with:colons!";
        var rows = BulkImportParser.Parse(input, [], strictUserPassColon: true);

        var row = Assert.Single(rows);
        Assert.Equal(BulkImportRowStatus.New, row.Status);
        Assert.Equal("loginUser", row.Username);
        Assert.Equal("pass:with:colons!", row.Password);
        Assert.Equal("loginUser", row.Alias);
        Assert.Equal("loginUser:••••", row.RawPreview);
    }
}
