using System.IO;
using System.IO.Pipes;
using System.Text;
using RiftSwitch.Services;
using RiftSwitch.Storage;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class SingleInstanceIpcServiceTests
{
    private readonly AppPaths _profile = new(Path.Combine(Path.GetTempPath(), $"RiftSwitch-{Guid.NewGuid():N}"));
    private static readonly IpcCommand Launch = new("launch", "Compte préféré", "Valorant");
    private readonly List<IpcCommand> _received = [];

    private bool Accept(IpcCommand command, CancellationToken _)
    {
        _received.Add(command);
        return true;
    }

    [Fact]
    public void WaitingSecondary_DoesNotPreventReplacementAfterPrimaryExits()
    {
        var name = $"RiftSwitch-Test-{Guid.NewGuid():N}";
        using (var owner = App.TryCreatePrimaryMutex(name))
        {
            Assert.NotNull(owner);
            Assert.Null(App.TryCreatePrimaryMutex(name));
            owner.ReleaseMutex();
        }

        using var replacement = App.TryCreatePrimaryMutex(name);
        Assert.NotNull(replacement);
        replacement.ReleaseMutex();
    }

    [Fact]
    public async Task ShortcutDuringColdStart_WaitsForThePrimaryToBeReady()
    {
        var sent = SingleInstanceIpcService.TrySendCommandAsync(_profile, Launch);
        // Simulate profile loading beyond the original 1.5 second connection timeout.
        await Task.Delay(TimeSpan.FromSeconds(2));
        using var primary = new SingleInstanceIpcService();
        primary.StartListening(_profile, Accept);

        Assert.True(await sent.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(Launch, Assert.Single(_received));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoReceiptAfterReading_ReportsFailureWithinDeadline(bool disconnect)
    {
        using var primary = new NamedPipeServerStream(SingleInstanceIpcService.BuildPipeName(_profile),
            PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var sent = SingleInstanceIpcService.TrySendCommandAsync(_profile, Launch, timeoutMs: 2000);
        await primary.WaitForConnectionAsync(deadline.Token);
        using var reader = new StreamReader(primary, Encoding.UTF8, leaveOpen: true);
        Assert.NotNull(await reader.ReadLineAsync(deadline.Token));
        if (disconnect) primary.Disconnect();

        Assert.False(await sent.WaitAsync(deadline.Token));
    }

    [Fact]
    public async Task RejectedLaunch_IsNotReplayedAndShowStillWorks()
    {
        using var primary = new SingleInstanceIpcService();
        var show = new IpcCommand("show");
        primary.StartListening(_profile, (command, _) =>
        {
            _received.Add(command);
            return command == show;
        });

        Assert.False(await SingleInstanceIpcService.TrySendCommandAsync(_profile, Launch));
        Assert.True(await SingleInstanceIpcService.TrySendCommandAsync(_profile, show));
        Assert.Equal([Launch, show], _received);
    }

    [Fact]
    public async Task IncompleteRequest_DoesNotBlockTheNextShortcut()
    {
        using var primary = new SingleInstanceIpcService();
        primary.StartListening(_profile, Accept);
        using var stalled = new NamedPipeClientStream(".", SingleInstanceIpcService.BuildPipeName(_profile),
            PipeDirection.Out, PipeOptions.Asynchronous);
        await stalled.ConnectAsync(3000);
        await stalled.WriteAsync("{"u8.ToArray());

        Assert.True(await SingleInstanceIpcService.TrySendCommandAsync(_profile, Launch, timeoutMs: 5000));
        Assert.Equal(Launch, Assert.Single(_received));
    }
}
