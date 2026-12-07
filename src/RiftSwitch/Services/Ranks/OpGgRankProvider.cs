using System.Net;
using System.Net.Http;
using RiftSwitch.Models;

namespace RiftSwitch.Services.Ranks;

/// <summary>
/// Fetches public summoner rank snapshots from OP.GG without requiring an API key.
/// </summary>
public sealed class OpGgRankProvider : IRankProvider, IDisposable
{
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _throttleGate = new(1, 1);
    private DateTimeOffset _lastRequestUtc = DateTimeOffset.MinValue;

    public OpGgRankProvider(HttpMessageHandler? handler = null)
    {
        var messageHandler = handler ?? new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true
        };

        _http = new HttpClient(messageHandler)
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
    }

    public async Task<RankFetchResult> FetchRankAsync(
        LoLRegion region,
        string riotId,
        CancellationToken cancellationToken = default)
    {
        if (!LoLRegionMetadata.TrySplitRiotId(riotId, out _, out _))
        {
            return new RankFetchResult(false, null, "Invalid Riot ID format (expected Name#TAG).");
        }

        var url = LoLRegionMetadata.GetOpGgUrl(region, riotId);

        await _throttleGate.WaitAsync(cancellationToken);
        try
        {
            var elapsed = DateTimeOffset.UtcNow - _lastRequestUtc;
            if (elapsed < TimeSpan.FromMilliseconds(800))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(800) - elapsed, cancellationToken);
            }

            _lastRequestUtc = DateTimeOffset.UtcNow;

            using var response = await _http.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new RankFetchResult(false, null, $"OP.GG HTTP {(int)response.StatusCode}");
            }

            var html = await response.Content.ReadAsStringAsync(cancellationToken);
            return OpGgRankParser.Parse(html);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new RankFetchResult(false, null, ex.Message);
        }
        finally
        {
            _throttleGate.Release();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _throttleGate.Dispose();
    }
}
