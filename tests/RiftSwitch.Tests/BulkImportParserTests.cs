using RiftSwitch.Models;
using RiftSwitch.Services;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class BulkImportParserTests
{
    [Theory]
    [InlineData("user:opaque;tail", "opaque;tail", "user", "")]
    [InlineData("user:opaque\ttail:Main:Main#EUW", "opaque\ttail", "Main", "Main#EUW")]
    [InlineData("user;opaque:tail\tmore;Main;Main#EUW", "opaque:tail\tmore", "Main", "Main#EUW")]
    [InlineData("user\topaque;tail:more\tMain#EUW", "opaque;tail:more", "Main", "Main#EUW")]
    [InlineData("user: opaque;tail :Main;Two", " opaque;tail ", "Main;Two", "")]
    public void Parse_FirstDelimiterDefinesColumnsForTheEntireRow(
        string line, string password, string alias, string riotId)
    {
        var row = Assert.Single(BulkImportParser.Parse(line, []));

        Assert.Equal(BulkImportRowStatus.New, row.Status);
        Assert.Equal("user", row.Username);
        Assert.Equal("user:••••", row.RawPreview);
        Assert.Equal(password, row.Password);
        Assert.Equal(alias, row.Alias);
        Assert.Equal(riotId, row.RiotId);
        Assert.DoesNotContain("opaque", row.ToString());
    }

    [Theory]
    [InlineData("opaque", false)]
    [InlineData(":opaque", false)]
    [InlineData("\topaque", false)]
    [InlineData("user:pw:opaque:bad-tag", false)]
    [InlineData("user:pw:opaque:extra:field", false)]
    [InlineData("user;opaque:rest", true)]
    [InlineData("user\topaque:rest", true)]
    public void Parse_InvalidRowsDoNotEchoAnyFields(string line, bool strict)
    {
        var row = Assert.Single(BulkImportParser.Parse(line, [], strict));

        Assert.Equal(BulkImportRowStatus.Invalid, row.Status);
        Assert.Equal(1, row.LineNumber);
        Assert.Equal("••••", row.RawPreview);
        Assert.Empty(row.Username);
        Assert.Empty(row.Password);
        Assert.Empty(row.Alias);
        Assert.Empty(row.RiotId);
        Assert.DoesNotContain("opaque", row.ToString());
    }

    [Fact]
    public void Parse_StrictModeKeepsAllPasswordCharactersAndDetectsExistingLogin()
    {
        var existing = new AccountRecord { Username = "user", Alias = "Main" };
        var row = Assert.Single(BulkImportParser.Parse(
            " USER : opaque;:tail\t \r\n", [existing], strictUserPassColon: true));

        Assert.Equal(BulkImportRowStatus.DuplicateUsername, row.Status);
        Assert.Equal(existing.Id, row.ExistingAccountId);
        Assert.Equal(" opaque;:tail\t ", row.Password);
        Assert.DoesNotContain("opaque", row.ToString());
    }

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
