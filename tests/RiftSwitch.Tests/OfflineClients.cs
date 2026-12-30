using System.Net.Http;
using RiftSwitch.Services;
using RiftSwitch.Storage;

namespace RiftSwitch.Tests;

// AppPaths isolates RiftSwitch files. Stub Riot sessions and process checks separately.
internal static class OfflineClients
{
    public static RiotClientAutomationService Riot(AppPaths paths) =>
        new(paths, new MultiGameAndV15ViewModelTests.FakeSessionBackend());

    public static LcuClientService League(HttpMessageHandler? handler = null, bool running = false) =>
        new(handler ?? new OfflineHandler(), () => running);

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No League client is connected.");
    }
}
