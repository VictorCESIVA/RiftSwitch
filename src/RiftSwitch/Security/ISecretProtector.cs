namespace RiftSwitch.Security;

public interface ISecretProtector
{
    string Protect(string plainText);
    bool TryUnprotect(string protectedBase64, out string plainText, out string? errorMessage);
}
