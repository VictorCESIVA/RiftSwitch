using System.IO;
using RiftSwitch.Services;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class LcuClientServiceTests : IDisposable
{
    private readonly string _tempDir;

    public LcuClientServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "RiftSwitchLcuTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task PollAsync_MissingOrNullPath_DoesNotThrowAndReturnsNullSummoner()
    {
        var service = new LcuClientService();
        var clientRunning = service.IsLeagueClientProcessRunning();

        var nullPoll = await service.PollAsync(null);
        Assert.Equal(clientRunning, nullPoll.IsClientRunning);
        Assert.Null(nullPoll.Summoner);

        var missingPoll = await service.PollAsync(Path.Combine(_tempDir, "does-not-exist"));
        Assert.Equal(clientRunning, missingPoll.IsClientRunning);
        Assert.Null(missingPoll.Summoner);
    }

    [Fact]
    public async Task PollAsync_StaleOrMalformedLockfile_DoesNotThrowAndReturnsNullSummoner()
    {
        var service = new LcuClientService();
        var clientRunning = service.IsLeagueClientProcessRunning();

        var staleLockfile = Path.Combine(_tempDir, "lockfile");
        await File.WriteAllTextAsync(staleLockfile, "LeagueClient:999999:54321:password123:https");
        var stalePoll = await service.PollAsync(_tempDir);
        Assert.Equal(clientRunning, stalePoll.IsClientRunning);
        Assert.Null(stalePoll.Summoner);

        await File.WriteAllTextAsync(staleLockfile, "LeagueClient:badpid:notaport:pw");
        var malformedPoll = await service.PollAsync(_tempDir);
        Assert.Equal(clientRunning, malformedPoll.IsClientRunning);
        Assert.Null(malformedPoll.Summoner);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
