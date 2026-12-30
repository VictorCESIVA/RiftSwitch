using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RiftSwitch.Storage;

namespace RiftSwitch.Services;

public sealed record IpcCommand(string Action, string? Target = null, string? Game = null);

/// <summary>
/// Named-pipe IPC channel between a secondary RiftSwitch launch (desktop shortcut / CLI) and the running primary instance.
/// </summary>
public sealed class SingleInstanceIpcService : IDisposable
{
    private const string BasePipeName = "RiftSwitch_IPC";
    private const byte Accepted = 1;
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private bool _disposed;

    public static string BuildPipeName(AppPaths paths)
    {
        if (!paths.IsCustomDataDirectory)
        {
            return BasePipeName;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(paths.RootDirectory.ToUpperInvariant())))[..16];
        return $"{BasePipeName}_{hash}";
    }

    public void StartListening(AppPaths paths, Func<IpcCommand, CancellationToken, bool> tryAccept)
    {
        if (_disposed || _listenTask is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        var pipeName = BuildPipeName(paths);
        var token = _cts.Token;
        _listenTask = Task.Run(() => ListenLoopAsync(pipeName, tryAccept, token));
    }

    public static async Task<bool> TrySendCommandAsync(
        AppPaths paths,
        IpcCommand command,
        int? timeoutMs = null,
        CancellationToken cancellationToken = default)
    {
        var pipeName = BuildPipeName(paths);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            // Only "show" has a fast fallback through the existing window event.
            deadline.CancelAfter(timeoutMs ?? (command.Action == "show" ? 1_500 : 15_000));
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, Options);
            await client.ConnectAsync(deadline.Token);
            var request = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(command) + "\n");
            await client.WriteAsync(request, deadline.Token);

            // A lost receipt is ambiguous. Never replay a launch after writing it.
            var receipt = new byte[1];
            return await client.ReadAsync(receipt, deadline.Token) == 1 && receipt[0] == Accepted;
        }
        catch
        {
            return false;
        }
    }

    private static async Task ListenLoopAsync(
        string pipeName, Func<IpcCommand, CancellationToken, bool> tryAccept, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    Options);

                await server.WaitForConnectionAsync(cancellationToken);
                using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                request.CancelAfter(TimeSpan.FromSeconds(2));
                using var reader = new StreamReader(server, Encoding.UTF8);
                var line = await reader.ReadLineAsync(request.Token);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    var command = JsonSerializer.Deserialize<IpcCommand>(line);
                    var accepted = command is not null && tryAccept(command, request.Token);
                    await server.WriteAsync(new byte[] { accepted ? Accepted : (byte)0 }, request.Token);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                // Drop an incomplete request without stopping the listener.
            }
            catch
            {
                await Task.Delay(100, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _cts?.Cancel();
            _cts?.Dispose();
        }
        catch
        {
            // Ignore shutdown disposal errors.
        }
    }
}
