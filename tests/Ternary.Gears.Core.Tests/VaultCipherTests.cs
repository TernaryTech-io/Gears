using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Ternary.Data;
using Ternary.Gears.Vault;

namespace Ternary.Gears.Core.Tests;

public class VaultCipherTests
{
    [Fact]
    public void Values_round_trip_and_are_bound_to_their_key_and_name()
    {
        var key = VaultCipher.NewKey();
        var stored = VaultCipher.Encrypt(key, "Stripe.ApiKey", "sk_live_é€\nsecond line");
        Assert.StartsWith("v1:", stored);
        Assert.DoesNotContain("sk_live", stored);
        Assert.Equal("sk_live_é€\nsecond line", VaultCipher.Decrypt(key, "Stripe.ApiKey", stored));
        // Names are matched ignoring case.
        Assert.Equal("sk_live_é€\nsecond line", VaultCipher.Decrypt(key, "stripe.apikey", stored));
        // The same value twice encrypts differently.
        Assert.NotEqual(stored, VaultCipher.Encrypt(key, "Stripe.ApiKey", "sk_live_é€\nsecond line"));

        Assert.ThrowsAny<CryptographicException>(() => VaultCipher.Decrypt(key, "Other.Name", stored));
        Assert.ThrowsAny<CryptographicException>(() => VaultCipher.Decrypt(VaultCipher.NewKey(), "Stripe.ApiKey", stored));
        Assert.ThrowsAny<CryptographicException>(() => VaultCipher.Decrypt(key, "Stripe.ApiKey", "plain text"));
    }

    [Fact]
    public void Empty_values_round_trip()
    {
        var key = VaultCipher.NewKey();
        Assert.Equal("", VaultCipher.Decrypt(key, "Empty", VaultCipher.Encrypt(key, "Empty", "")));
    }

    [Theory]
    [InlineData(DataSourceProvider.SqlLite)]
    [InlineData(DataSourceProvider.MsSql)]
    [InlineData(DataSourceProvider.PgSql)]
    [InlineData(DataSourceProvider.MySql)]
    [InlineData(DataSourceProvider.MongoDb)]
    [InlineData(DataSourceProvider.LiteDb)]
    public void The_apps_vault_classes_name_real_base_classes(DataSourceProvider provider)
    {
        // The app's GearsVault.Data.cs derives from the provider's data source and provider; the
        // same bases Gears' own vault classes use.
        var text = VaultAppFiles.DataClasses("Shop", provider);
        Assert.Contains("namespace Shop.Api;", text);
        var config = ITernaryData.GetDynamicConfiguraton(typeof(IGearsVaultRecord), provider);
        Assert.Contains($": {GenericName(config.DataSourceType.BaseType!)}<GearsVaultDb, IGearsVaultRecord>(", text);
        Assert.Contains($": {GenericName(config.ServiceType.BaseType!)}<GearsVaultDb, IGearsVaultRecord>(logger, factory);", text);
        var factory = config.ServiceType.GetConstructors().Single().GetParameters()[1].ParameterType;
        Assert.Contains($", {factory.Name} factory)", text);
        Assert.Contains($"using {config.DataSourceType.BaseType!.Namespace};", text);
        // LiteDB's data source takes its options first.
        Assert.Equal(provider == DataSourceProvider.LiteDb, text.Contains("(LiteDbOptions options, DatabaseSettings settings, ILogger logger)"));

        static string GenericName(Type type) => Regex.Replace(type.Name, "`.*$", "");
    }
}
