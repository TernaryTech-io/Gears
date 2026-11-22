using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.ApiBuilder;

/// <summary>
/// Api Keys: keys that call an environment's app API through Gears' proxy (see Gears-Plan.md, "API
/// Builder"). A service key is made by a Builder and acts for a service; a user key is made by any
/// member and acts as them, within their role. Each belongs to one project and environment. The
/// plain key is shown once; only its hash is kept. Keys start with <see cref="Prefix"/>, apart from
/// the CLI's tokens (<c>gears_</c>), so the two can't be mistaken for each other.
/// </summary>
public sealed class ApiKeyService(IDataSourceProvider<IGearsRecord, Key> db, EnvironmentService environments, TimeProvider clock)
{
    /// <summary>The prefix every Api Key starts with.</summary>
    public const string Prefix = "gak_";

    /// <summary>The longest name a key may have.</summary>
    public const int MaxName = 100;

    /// <summary>
    /// The keys of an environment that <paramref name="user"/> may see, newest first: service keys for
    /// Builders and up, their own user keys, and Owners also everyone else's user keys (to revoke them).
    /// </summary>
    public IReadOnlyList<ApiKey> List(GearsProject project, EnvironmentSlug environment, GearsUser user, ProjectRole role)
        => [.. Of(project, environment)
            .Where(k => k.Kind == ApiKeyKind.Service ? role >= ProjectRole.Builder : k.CreatedBy == user.Id || role >= ProjectRole.Owner)
            .OrderByDescending(k => k.Version.CreatedAt)];

    /// <summary>Makes a key.</summary>
    /// <returns>The record and the plain key, which can't be recovered later.</returns>
    /// <exception cref="GearsException">No such environment, no name, or a service key without the Builder role.</exception>
    public (ApiKey Record, string Key) Create(GearsProject project, EnvironmentSlug environment, GearsUser user, ProjectRole role, ApiKeyKind kind, string? name)
    {
        if (!environments.Exists(project, environment))
            throw new GearsException(GearsError.NotFound, $"{project.Name} has no environment {environment}.");
        if (kind == ApiKeyKind.Service && role < ProjectRole.Builder)
            throw new GearsException(GearsError.Forbidden, "Service keys are made by Builders.");
        var label = name?.Trim() ?? string.Empty;
        if (label.Length == 0)
            throw new GearsException(GearsError.Validation, kind == ApiKeyKind.Service ? "Name the key after the service it's for." : "Name the key, for example after the script it's for.");
        if (label.Length > MaxName)
            throw new GearsException(GearsError.Validation, $"A key's name is at most {MaxName} characters.");
        var key = Prefix + Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var record = db.Insert(new ApiKey
        {
            ProjectId = project.Id,
            Environment = environment.Value,
            Kind = kind,
            Name = label,
            CreatedBy = user.Id,
            KeyHash = Hash(key),
            Prefix = key[..(Prefix.Length + 6)]
        });
        return (record, key);
    }

    /// <summary>
    /// Revokes a key: its maker revokes their own user key; Builders revoke service keys, and Owners
    /// any key.
    /// </summary>
    /// <exception cref="GearsException">No such key in the environment, or not allowed.</exception>
    public void Revoke(GearsProject project, EnvironmentSlug environment, GearsUser user, ProjectRole role, Key keyId)
    {
        var record = Of(project, environment).FirstOrDefault(k => k.Id == keyId)
            ?? throw new GearsException(GearsError.NotFound, "No such key.");
        var allowed = role >= ProjectRole.Owner
            || (record.Kind == ApiKeyKind.Service ? role >= ProjectRole.Builder : record.CreatedBy == user.Id);
        if (!allowed)
            throw new GearsException(GearsError.Forbidden, record.Kind == ApiKeyKind.Service ? "Service keys are revoked by Builders." : "Only its maker or an Owner revokes a user key.");
        db.Delete(record);
    }

    /// <summary>The key's record if it's one, updating when it was last used; <see langword="null"/> otherwise.</summary>
    public ApiKey? Validate(string key)
    {
        if (string.IsNullOrEmpty(key) || !key.StartsWith(Prefix, StringComparison.Ordinal))
            return null;
        var hash = Hash(key);
        var record = db.Find<ApiKey>(q => q.FirstOrDefault(k => k.KeyHash == hash));
        if (record is null)
            return null;
        var now = clock.GetUtcNow().UtcDateTime;
        if (record.LastUsed is null || now - record.LastUsed > TimeSpan.FromMinutes(5))
        {
            record.LastUsed = now;
            db.Update(record);
        }
        return record;
    }

    private List<ApiKey> Of(GearsProject project, EnvironmentSlug environment)
        => [.. db.Find<ApiKey>(q => q.ToList()).Where(k => k.ProjectId == project.Id && k.Environment == environment.Value)];

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
}
