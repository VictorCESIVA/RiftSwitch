using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using RiftSwitch.Storage;

namespace RiftSwitch.Services.Ranks;

/// <summary>
/// Downloads and caches summoner profile icons in %APPDATA%\RiftSwitch\cache\icons\.
/// </summary>
public sealed class IconCacheService : IDisposable
{
    private readonly AppPaths _paths;
    private readonly HttpClient _http;

    public IconCacheService(AppPaths paths, HttpMessageHandler? handler = null)
    {
        _paths = paths;
        _http = handler is null
            ? new HttpClient { Timeout = TimeSpan.FromSeconds(10) }
            : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<string?> EnsureCachedIconAsync(
        int? iconId,
        string? iconUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(iconUrl))
        {
            return null;
        }

        _paths.EnsureDirectoriesExist();
        var ext = iconUrl.Contains(".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
        var fileName = iconId.HasValue
            ? $"{iconId.Value}{ext}"
            : $"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(iconUrl)))[..16]}{ext}";
        var targetPath = Path.Combine(_paths.IconCacheDirectory, fileName);

        if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
        {
            return targetPath;
        }

        try
        {
            var bytes = await _http.GetByteArrayAsync(iconUrl, cancellationToken);
            if (bytes.Length == 0)
            {
                return null;
            }

            var tmpPath = targetPath + ".tmp";
            await File.WriteAllBytesAsync(tmpPath, bytes, cancellationToken);
            File.Move(tmpPath, targetPath, overwrite: true);
            return targetPath;
        }
        catch
        {
            return File.Exists(targetPath) ? targetPath : null;
        }
    }

    public void ClearCache()
    {
        if (!Directory.Exists(_paths.IconCacheDirectory))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(_paths.IconCacheDirectory))
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
                // Ignore files locked by transient rendering.
            }
        }
    }

    public void Dispose() => _http.Dispose();
}
