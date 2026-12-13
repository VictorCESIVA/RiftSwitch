using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RiftSwitch.Models;
using RiftSwitch.Services;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class RiotClientAutomationTests
{
    [Fact]
    public void ProcessLists_IncludeBothElectronAndLegacyRiotClientNames()
    {
        Assert.Contains("Riot Client", RiotClientAutomationService.RiotClientUiProcesses);
        Assert.Contains("RiotClientUx", RiotClientAutomationService.RiotClientUiProcesses);
        Assert.Contains("Riot Client", RiotClientAutomationService.ProcessesToClose);
        Assert.Contains("RiotClientUx", RiotClientAutomationService.ProcessesToClose);
        Assert.Contains("RiotClientServices", RiotClientAutomationService.ProcessesToClose);
        Assert.Contains("League of Legends", RiotClientAutomationService.ProcessesToClose);
        Assert.Contains("VALORANT-Win64-Shipping", RiotClientAutomationService.ProcessesToClose);
    }

    [Theory]
    [InlineData(RiotGame.LeagueOfLegends, "league_of_legends")]
    [InlineData(RiotGame.Valorant, "valorant")]
    public void CreateRiotClientStartInfo_TargetsSelectedGame(RiotGame game, string productId)
    {
        const string launcherPath = @"D:\Riot Games\Riot Client\RiotClientServices.exe";

        var startInfo = RiotClientAutomationService.CreateRiotClientStartInfo(game, launcherPath);

        Assert.Equal(launcherPath, startInfo.FileName);
        Assert.Equal($"--launch-product={productId} --launch-patchline=live", startInfo.Arguments);
    }

    [Theory]
    [InlineData("""{"preferred_username":"SavedLogin","acct":{"game_name":"PublicName"}}""", "savedlogin", true)]
    [InlineData("""{"preferred_username":"OtherLogin","acct":{"game_name":"SavedLogin"}}""", "SavedLogin", false)]
    [InlineData("""{"acct":{"game_name":"SavedLogin"}}""", "SavedLogin", false)]
    [InlineData("""{"preferred_username":42}""", "SavedLogin", false)]
    [InlineData("""{"preferred_username":" "}""", "SavedLogin", false)]
    [InlineData("invalid JSON", "SavedLogin", false)]
    public void IsSignedInAs_RequiresMatchingRiotLogin(string userInfo, string savedLogin, bool expected)
    {
        var signedInUsername = RiotClientAutomationService.ReadSignedInUsername(userInfo);

        Assert.Equal(expected, RiotClientAutomationService.IsSignedInAs(signedInUsername, savedLogin));
    }

    [Fact]
    public void SelectCredentialCandidateIndices_FrenchLabels_SelectsUsernameAndPassword()
    {
        var candidates = new List<EditFieldCandidate>
        {
            new(0, "Nom d'utilisateur", "username", "", false, true, false, 100, 200, 300, 40),
            new(1, "Mot de passe", "password", "", true, true, false, 100, 260, 300, 40)
        };

        var (userIdx, passIdx) = RiotClientAutomationService.SelectCredentialCandidateIndices(
            candidates, 0, 0, 1280, 720);

        Assert.Equal(0, userIdx);
        Assert.Equal(1, passIdx);
    }

    [Fact]
    public void SelectCredentialCandidateIndices_UnlabeledWithIsOffscreenInsideWindow_StillSelectsBoth()
    {
        // Chromium at 125% scaling can momentarily mark visible inputs IsOffscreen=true while bounds lie inside the window.
        var candidates = new List<EditFieldCandidate>
        {
            new(0, "", "", "", false, false, false, 10, 10, 100, 20), // disabled hidden helper
            new(1, "", "", "", false, true, true, 120, 220, 280, 36),   // username
            new(2, "", "", "", true, true, true, 120, 280, 280, 36)     // password
        };

        var (userIdx, passIdx) = RiotClientAutomationService.SelectCredentialCandidateIndices(
            candidates, 50, 50, 1000, 750);

        Assert.Equal(1, userIdx);
        Assert.Equal(2, passIdx);
    }

    [Fact]
    public void SelectCredentialCandidateIndices_NoIsPasswordFlag_UsesVerticalOrderFallback()
    {
        var candidates = new List<EditFieldCandidate>
        {
            new(0, "", "", "", false, true, false, 120, 300, 280, 36), // lower box (password)
            new(1, "", "", "", false, true, false, 120, 220, 280, 36)  // upper box (username)
        };

        var (userIdx, passIdx) = RiotClientAutomationService.SelectCredentialCandidateIndices(
            candidates, 0, 0, 1280, 720);

        Assert.Equal(1, userIdx);
        Assert.Equal(0, passIdx);
    }

    [Fact]
    public void SelectCredentialCandidateIndices_ExcludesTrulyOffscreenInputsOutsideWindow()
    {
        var candidates = new List<EditFieldCandidate>
        {
            new(0, "Username", "", "", false, true, true, -500, -500, 200, 30),
            new(1, "Password", "", "", true, true, true, 2000, 2000, 200, 30)
        };

        var (userIdx, passIdx) = RiotClientAutomationService.SelectCredentialCandidateIndices(
            candidates, 100, 100, 1000, 700);

        Assert.Null(userIdx);
        Assert.Null(passIdx);
    }

    [Fact]
    public void EnsureTargetStillForegroundOrThrow_AbortsImmediatelyWhenFocusLost()
    {
        var targetHwnd = new IntPtr(0x1234);

        // Focus retained -> no exception
        RiotClientAutomationService.EnsureTargetStillForegroundOrThrow(targetHwnd, h => h == targetHwnd);

        // Focus stolen by another window -> throws immediately before SendInput
        var ex = Record.Exception(() =>
            RiotClientAutomationService.EnsureTargetStillForegroundOrThrow(targetHwnd, _ => false));
        Assert.NotNull(ex);
    }

    [Fact]
    public void IsTrustedRiotLoopbackCertificate_ValidatesLoopbackAndRiotSubjectOrIssuer()
    {
        using var rsa = RSA.Create(2048);
        var riotReq = new CertificateRequest("CN=rclient, O=Riot Games", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var riotCert = riotReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

        var otherReq = new CertificateRequest("CN=unrelated-local-app", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var otherCert = otherReq.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

        Assert.True(Win32InputHelper.IsTrustedRiotLoopbackCertificate(new Uri("https://127.0.0.1:2999/lol-summoner"), riotCert));
        Assert.False(Win32InputHelper.IsTrustedRiotLoopbackCertificate(new Uri("https://example.com:2999/lol-summoner"), riotCert));
        Assert.False(Win32InputHelper.IsTrustedRiotLoopbackCertificate(new Uri("https://127.0.0.1:2999/lol-summoner"), otherCert));
        Assert.False(Win32InputHelper.IsTrustedRiotLoopbackCertificate(new Uri("https://127.0.0.1:2999/lol-summoner"), null));
    }
}
