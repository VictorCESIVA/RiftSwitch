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

    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private bool _disposed;

    public event EventHandler<IpcCommand>? CommandReceived;

    public static string BuildPipeName(AppPaths paths)
    {
        if (!paths.IsCustomDataDirectory)
        {
            return BasePipeName;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(paths.RootDirectory.ToUpperInvariant())))[..16];
        return $"{BasePipeName}_{hash}";
    }

    public void StartListening(AppPaths paths)
    {
        if (_disposed || _listenTask is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        var pipeName = BuildPipeName(paths);
        _listenTask = Task.Run(() => ListenLoopAsync(pipeName, _cts.Token));
    }

    public static async Task<bool> TrySendCommandAsync(
        AppPaths paths,
        IpcCommand command,
        int timeoutMs = 1500,
        CancellationToken cancellationToken = default)
    {
        var pipeName = BuildPipeName(paths);
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
            await client.ConnectAsync(timeoutMs, cancellationToken);
            var json = JsonSerializer.Serialize(command);
            await using var writer = new StreamWriter(client, Encoding.UTF8, leaveOpen: false);
            await writer.WriteLineAsync(json);
            await writer.FlushAsync(cancellationToken);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(string pipeName, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.In,
                    4,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(cancellationToken);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var line = await reader.ReadLineAsync(cancellationToken);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    var command = JsonSerializer.Deserialize<IpcCommand>(line);
                    if (command is not null)
                    {
                        CommandReceived?.Invoke(this, command);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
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
