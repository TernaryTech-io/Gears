using Ternary.Data;

namespace Ternary.Gears.Vault;

/// <summary>
/// The vault's files in a project's API host: <c>GearsVault.cs</c> (from the template) and
/// <c>GearsVault.Data.cs</c>, its data source and provider for the project's provider, written
/// here since their base classes differ by provider. Gears owns both.
/// </summary>
public static class VaultAppFiles
{
    /// <summary>The vault's service and record, from the template.</summary>
    public const string Source = "GearsVault.cs";

    /// <summary>The vault's data source and provider.</summary>
    public const string Data = "GearsVault.Data.cs";

    /// <summary>Writes <see cref="Data"/> into <paramref name="apiFolder"/>. Returns whether it changed.</summary>
    public static bool WriteData(string apiFolder, string rootNamespace, DataSourceProvider provider)
        => Workspaces.ProviderDataFile.Write(Path.Combine(apiFolder, Data), DataClasses(rootNamespace, provider));

    /// <summary>The text of <see cref="Data"/>.</summary>
    public static string DataClasses(string rootNamespace, DataSourceProvider provider)
        => Workspaces.ProviderDataFile.Text($"{rootNamespace}.Api", provider, "GearsVaultDb", "GearsVaultProvider", "IGearsVaultRecord", "vault's", Source);
}
