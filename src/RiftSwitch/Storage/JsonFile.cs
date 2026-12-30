using System.IO;
using System.Text.Json;

namespace RiftSwitch.Storage;

internal static class JsonFile
{
    public static async Task SaveAsync<T>(
        string path, T data, JsonSerializerOptions options, CancellationToken cancellationToken,
        string? backupPath = null)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using (stream.ConfigureAwait(false))
            {
                await JsonSerializer.SerializeAsync(stream, data, options, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (backupPath is not null && File.Exists(path))
            {
                // Even [] is a valid previous generation.
                File.Replace(temp, path, backupPath);
            }
            else
            {
                File.Move(temp, path, overwrite: backupPath is null);
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
