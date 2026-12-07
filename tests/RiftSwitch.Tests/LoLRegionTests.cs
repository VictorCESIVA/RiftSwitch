using RiftSwitch.Models;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class LoLRegionTests
{
    [Fact]
    public void TrySplitRiotId_ParsesValidAndRejectsInvalid()
    {
        Assert.True(LoLRegionMetadata.TrySplitRiotId("Hide on bush#KR1", out var name, out var tag));
        Assert.Equal("Hide on bush", name);
        Assert.Equal("KR1", tag);

        Assert.False(LoLRegionMetadata.TrySplitRiotId("NoTag", out _, out _));
        Assert.False(LoLRegionMetadata.TrySplitRiotId("#EUW", out _, out _));
        Assert.False(LoLRegionMetadata.TrySplitRiotId("Name#", out _, out _));
        Assert.False(LoLRegionMetadata.TrySplitRiotId("   ", out _, out _));
    }

    [Fact]
    public void GetOpGgUrl_EncodesSpacesAndTagCorrectly()
    {
        var url = LoLRegionMetadata.GetOpGgUrl(LoLRegion.KR, "Hide on bush#KR1");
        Assert.Equal("https://op.gg/lol/summoners/kr/Hide%20on%20bush-KR1", url);
    }
}
