using System.Security.Cryptography;
using Ternary.Gears.Pipelines.Data;

namespace Ternary.Gears.Vault;

/// <summary>A Vault secret as it's stored: its name, and its value encrypted with the environment's key (<see cref="VaultCipher"/>).</summary>
/// <param name="Name">The secret's name.</param>
/// <param name="ProtectedValue">Its value, encrypted; null when it has none.</param>
public sealed record StoredSecret(string Name, string? ProtectedValue);

/// <summary>
/// The environment's Vault for a process Gears starts (the Worker): the secrets read from the
/// Project Database's <c>gears_vault</c> table and decrypted with the environment's vault key
/// (<c>Gears:VaultKey</c>), which Gears gives the process when it starts it.
/// </summary>
/// <param name="read">Reads the stored secrets.</param>
/// <param name="key">The vault key, base64; null or empty when the process wasn't given one.</param>
public sealed class StoredSecrets(Func<IReadOnlyList<StoredSecret>> read, string? key) : IGearsSecrets
{
    /// <summary>The setting holding the vault key.</summary>
    public const string KeySetting = "Gears:VaultKey";

    /// <inheritdoc/>
    public string? Reveal(string name)
    {
        var secret = read().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new GearsException(GearsError.NotFound, $"The vault has no secret named {name}.");
        if (secret.ProtectedValue is not { } stored)
            return null;
        if (string.IsNullOrEmpty(key))
            throw new GearsException(GearsError.Conflict, $"There's no vault key to read {name} with: Gears sets {KeySetting} when it starts the process.");
        try
        {
            return VaultCipher.Decrypt(Convert.FromBase64String(key), secret.Name, stored);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            throw new GearsException(GearsError.Conflict, $"{secret.Name}'s value can't be decrypted with this environment's key. Set it again.");
        }
    }
}
