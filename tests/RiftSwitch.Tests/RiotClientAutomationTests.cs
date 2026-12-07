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
}
