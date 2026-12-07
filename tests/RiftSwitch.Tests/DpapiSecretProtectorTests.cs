using RiftSwitch.Security;
using Xunit;

namespace RiftSwitch.Tests;

public sealed class DpapiSecretProtectorTests
{
    [Fact]
    public void ProtectAndUnprotect_RoundTripsUnicodeSecrets()
    {
        var protector = new DpapiSecretProtector();
        const string original = "P@ssw0rd-Azerty!éà€#123";

        var protectedValue = protector.Protect(original);
        Assert.NotEqual(original, protectedValue);
        Assert.False(string.IsNullOrWhiteSpace(protectedValue));

        var ok = protector.TryUnprotect(protectedValue, out var decrypted, out var error);
        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(original, decrypted);
    }

    [Fact]
    public void ProtectEmpty_ReturnsEmptyAndUnprotectsCleanly()
    {
        var protector = new DpapiSecretProtector();

        Assert.Equal(string.Empty, protector.Protect(string.Empty));
        var ok = protector.TryUnprotect(string.Empty, out var decrypted, out var error);
        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(string.Empty, decrypted);
    }

    [Fact]
    public void TryUnprotect_CorruptedBase64_ReturnsFalseWithoutThrowing()
    {
        var protector = new DpapiSecretProtector();

        var ok = protector.TryUnprotect("not!valid@base64", out var decrypted, out var error);
        Assert.False(ok);
        Assert.Equal(string.Empty, decrypted);
        Assert.NotNull(error);
    }

    [Fact]
    public void TryUnprotect_TamperedCiphertext_ReturnsFalseWithoutThrowing()
    {
        var protector = new DpapiSecretProtector();
        var invalidCipher = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

        var ok = protector.TryUnprotect(invalidCipher, out var decrypted, out var error);
        Assert.False(ok);
        Assert.Equal(string.Empty, decrypted);
        Assert.NotNull(error);
    }
}
