using System.Security.Cryptography;
using System.Text;
// Only ModelLibrary from the models: importing their namespace would let a model's name (Task, say) clash with a framework type.
using ModelLibrary = GearsApp.Models.ModelLibrary;
using Ternary.Data;
using Ternary.Data.GearsProvider;

[assembly: HostingStartup(typeof(GearsApp.Api.GearsVaultStartup))]

namespace GearsApp.Api;

/// <summary>
/// The environment's vault: secrets and credentials set on the Studio's Vault page, for code in
/// this app to use (inject <see cref="IGearsVault"/>). Values are stored encrypted in the project
/// database and decrypted here with the environment's vault key (<c>Gears:VaultKey</c>), which
/// Gears gives the app when it starts it.
/// </summary>
/// <example>
/// <code>
/// public class PaymentsController(IGearsVault vault) : ControllerBase
/// {
///     [Authorize, HttpPost("charge")]
///     public IActionResult Charge() { var apiKey = vault.Require("Stripe.ApiKey"); ... }
/// }
/// </code>
/// </example>
public interface IGearsVault
{
    /// <summary>A secret's value; <see langword="null"/> when there's no such secret or it has no value yet.</summary>
    string? Get(string name);

    /// <summary>A secret's value.</summary>
    /// <exception cref="KeyNotFoundException">There's no such secret, or it has no value yet.</exception>
    string Require(string name);

    /// <summary>The names of the secrets, with or without values.</summary>
    IReadOnlyList<string> Names();
}

/// <summary>The vault's record interface: its own table, apart from the model library's categories.</summary>
public interface IGearsVaultRecord : IRecord
{
}

/// <summary>A secret, as Gears stores it: the value encrypted (AES-256-GCM).</summary>
[DbTable("gears_vault")]
public class GearsVaultSecret : RecordBase, IGearsVaultRecord
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ProtectedValue { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>A File Category grant, as Gears stores it beside the vault (File-Storage-Plan S6b): what a group or role may do with a category's files here.</summary>
[DbTable("gears_file_grants")]
public class GearsFileGrant : RecordBase, IGearsVaultRecord
{
    public string Category { get; set; } = string.Empty;
    public string Grantee { get; set; } = string.Empty;
    public string GranteeKind { get; set; } = "Group";
    public bool See { get; set; }
    public bool Add { get; set; }
    public bool Change { get; set; }
    public bool Move { get; set; }
    public bool Delete { get; set; }
    public bool ManageHolds { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>A File Category and its file types (one per line), as Gears writes them for this environment's commit.</summary>
[DbTable("gears_file_categories")]
public class GearsFileCategory : RecordBase, IGearsVaultRecord
{
    public string Category { get; set; } = string.Empty;
    public string FileTypes { get; set; } = string.Empty;
}

internal sealed class GearsVault(GearsVaultProvider provider, IConfiguration configuration) : IGearsVault
{
    public const string KeySetting = "Gears:VaultKey";

    public string? Get(string name)
    {
        var secret = Secrets().FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        return secret?.ProtectedValue is { } stored ? Decrypt(Key(), secret.Name, stored) : null;
    }

    public string Require(string name)
        => Get(name) ?? throw new KeyNotFoundException($"The vault has no value for {name}. Set it on the Studio's Vault page for this environment.");

    public IReadOnlyList<string> Names() => [.. Secrets().Select(s => s.Name).Order(StringComparer.OrdinalIgnoreCase)];

    // Gears makes the table before it starts the app.
    private List<GearsVaultSecret> Secrets() => [.. provider.Find<GearsVaultSecret>(q => q.ToList())];

    private byte[] Key()
        => configuration[KeySetting] is { Length: > 0 } key
            ? Convert.FromBase64String(key)
            : throw new InvalidOperationException($"The app has no vault key. Gears sets {KeySetting} when it starts the app; elsewhere, set it to the environment's key.");

    // The format Gears writes: "v1:" and the base64 of nonce (12 bytes) + ciphertext + tag (16
    // bytes), with the name in lower case as associated data.
    private static string Decrypt(byte[] key, string name, string stored)
    {
        if (!stored.StartsWith("v1:", StringComparison.Ordinal))
            throw new CryptographicException($"{name}'s value isn't in a vault format this app knows.");
        var data = Convert.FromBase64String(stored[3..]);
        var length = data.Length - 12 - 16;
        var plain = new byte[length];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(12, length), data.AsSpan(12 + length), plain, Encoding.UTF8.GetBytes(name.ToLowerInvariant()));
        return Encoding.UTF8.GetString(plain);
    }
}

/// <summary>
/// Registers <see cref="IGearsVault"/> on the project database. Loaded as a hosting startup, so
/// <c>Program.cs</c> doesn't call it.
/// </summary>
/// <remarks>Gears owns this file: it's brought up to the current template when the model is saved.</remarks>
internal sealed class GearsVaultStartup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder)
        => builder.ConfigureServices((context, services) =>
        {
            var settings = DependenctInjectionExtentions.ReadSettings(context.Configuration, ModelLibrary.DatabaseName);
            settings.Protection.NeverDeleteDatabase = true;
            services.UseGearsProviderDataSource(typeof(IGearsVaultRecord), settings);
            services.AddSingleton<IGearsVault, GearsVault>();
        });
}
