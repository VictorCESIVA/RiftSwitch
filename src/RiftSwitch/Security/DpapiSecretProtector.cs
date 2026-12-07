using System.Security.Cryptography;
using System.Text;

namespace RiftSwitch.Security;

/// <summary>
/// Encrypts and decrypts secrets using Windows DPAPI scoped to the current Windows user.
/// </summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RiftSwitch.DPAPI.v1");

    public string Protect(string plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return string.Empty;
        }

        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        try
        {
            var encrypted = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(encrypted);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public bool TryUnprotect(string protectedBase64, out string plainText, out string? errorMessage)
    {
        plainText = string.Empty;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(protectedBase64))
        {
            return true;
        }

        byte[] encryptedBytes;
        try
        {
            encryptedBytes = Convert.FromBase64String(protectedBase64);
        }
        catch (FormatException)
        {
            errorMessage = "Stored secret is corrupted (invalid base64).";
            return false;
        }

        byte[]? decryptedBytes = null;
        try
        {
            decryptedBytes = ProtectedData.Unprotect(encryptedBytes, Entropy, DataProtectionScope.CurrentUser);
            plainText = Encoding.UTF8.GetString(decryptedBytes);
            return true;
        }
        catch (CryptographicException)
        {
            errorMessage = "Unable to decrypt secret with the current Windows user profile.";
            return false;
        }
        finally
        {
            if (decryptedBytes is not null)
            {
                CryptographicOperations.ZeroMemory(decryptedBytes);
            }
        }
    }
}
