using System.Security.Cryptography;
using System.Text;

namespace Ternary.Gears.Vault;

/// <summary>
/// Encrypts and decrypts vault values with an environment's vault key: AES-256-GCM, with the
/// secret's name (lower case) as associated data, so a value can't be moved to another name.
/// Stored as <c>v1:</c> and the base64 of the nonce (12 bytes), the ciphertext and the tag (16 bytes).
/// </summary>
/// <remarks>The app's copy (<c>GearsVault.cs</c> in the template) must read the same format.</remarks>
public static class VaultCipher
{
    private const string Prefix = "v1:";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>A new random key (32 bytes).</summary>
    public static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    /// <summary>Encrypts <paramref name="value"/> for the secret <paramref name="name"/>.</summary>
    public static string Encrypt(byte[] key, string name, string value)
    {
        var plain = Encoding.UTF8.GetBytes(value);
        var output = new byte[NonceSize + plain.Length + TagSize];
        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(NonceSize, plain.Length), output.AsSpan(NonceSize + plain.Length), Associated(name));
        return Prefix + Convert.ToBase64String(output);
    }

    /// <summary>Decrypts a value stored for the secret <paramref name="name"/>.</summary>
    /// <exception cref="CryptographicException">The value wasn't encrypted with this key for this name.</exception>
    public static string Decrypt(byte[] key, string name, string stored)
    {
        if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
            throw new CryptographicException("The value isn't in a vault format Gears knows.");
        var data = Convert.FromBase64String(stored[Prefix.Length..]);
        if (data.Length < NonceSize + TagSize)
            throw new CryptographicException("The value is too short.");
        var length = data.Length - NonceSize - TagSize;
        var plain = new byte[length];
        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(data.AsSpan(0, NonceSize), data.AsSpan(NonceSize, length), data.AsSpan(NonceSize + length), plain, Associated(name));
        return Encoding.UTF8.GetString(plain);
    }

    private static byte[] Associated(string name) => Encoding.UTF8.GetBytes(name.ToLowerInvariant());
}
