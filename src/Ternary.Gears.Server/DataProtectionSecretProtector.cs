using Microsoft.AspNetCore.DataProtection;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server;

/// <summary>Protects secrets at rest (environment connection strings) with ASP.NET Data Protection.</summary>
internal sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("Ternary.Gears.Secrets.v1");

    public string Protect(string plain) => _protector.Protect(plain);

    public string Unprotect(string protectedText) => _protector.Unprotect(protectedText);
}
