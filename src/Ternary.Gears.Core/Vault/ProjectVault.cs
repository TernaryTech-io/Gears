using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Data.LiteDb;
using Ternary.Data.MongoDb;
using Ternary.Data.MsSql;
using Ternary.Data.MySql;
using Ternary.Data.PgSql;
using Ternary.Data.Sqlite;
using Ternary.Gears.Licensing;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Vault;

/// <summary>A secret as the Studio lists it: never its value.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it's for.</param>
/// <param name="HasValue">Whether it has a value; promotion adds names without one.</param>
/// <param name="UpdatedAt">When it was last changed (UTC).</param>
/// <param name="UpdatedBy">Who last changed it.</param>
/// <param name="Shape">The key of its credential shape when it's a credential (one secret of its fields as JSON); null for a plain secret.</param>
public sealed record VaultSecretInfo(string Name, string? Description, bool HasValue, DateTime? UpdatedAt, string? UpdatedBy, string? Shape = null);

/// <summary>An environment's vault, for the Studio.</summary>
/// <param name="Available">Whether it could be read; false before the environment's database exists.</param>
/// <param name="Message">Why it couldn't be read.</param>
/// <param name="Secrets">Its secrets, by name.</param>
public sealed record VaultListing(bool Available, string? Message, IReadOnlyList<VaultSecretInfo> Secrets);

/// <summary>
/// Each environment's vault key: made the first time it's needed, kept in the Gears database,
/// protected (see <see cref="ISecretProtector"/>).
/// </summary>
public sealed class VaultKeys(IDataSourceProvider<IGearsRecord, Key> db, ISecretProtector protector)
{
    private readonly Lock _gate = new();

    /// <summary>The environment's key, made when it has none.</summary>
    public byte[] For(GearsProject project, EnvironmentSlug slug)
    {
        lock (_gate)
        {
            var record = db.Find<GearsVaultKey>(q => q.ToList()).FirstOrDefault(k => k.ProjectId == project.Id && k.Environment == slug.Value);
            if (record is not null)
                return Convert.FromBase64String(protector.Unprotect(record.ProtectedKey));
            var key = VaultCipher.NewKey();
            db.Insert(new GearsVaultKey
            {
                ProjectId = project.Id,
                Environment = slug.Value,
                ProtectedKey = protector.Protect(Convert.ToBase64String(key)),
                CreatedAt = DateTime.UtcNow
            });
            return key;
        }
    }

    /// <summary>The environment's key as the app's <c>Gears:VaultKey</c> setting takes it (base64).</summary>
    public string ForApp(GearsProject project, EnvironmentSlug slug) => Convert.ToBase64String(For(project, slug));

    /// <summary>Removes a deleted project's keys.</summary>
    public void DeleteAll(GearsProject project)
    {
        var records = db.Find<GearsVaultKey>(q => q.ToList()).Where(k => k.ProjectId == project.Id).ToList();
        if (records.Count > 0)
            db.Delete<GearsVaultKey>(records);
    }
}

/// <summary>
/// An environment's vault: secrets in a table of its Project Database (<see cref="VaultSecret.TableName"/>),
/// their values encrypted with the environment's key (<see cref="VaultKeys"/>). Gears opens it
/// directly with its own record type; the app reads the same table (<c>GearsVault.cs</c>).
/// </summary>
/// <remarks>
/// It needs the environment's database: before it exists, the vault reads as unavailable and can't
/// be written. Its table is made the first time it's opened in a Gears run.
/// </remarks>
public sealed partial class ProjectVault(EnvironmentService environments, LicenseService licenses, VaultKeys keys,
    IDataSourceProvider<IGearsRecord, Key> db, ILoggerFactory loggers) : IDisposable
{
    /// <summary>The longest value accepted, in characters.</summary>
    public const int MaxValueLength = 32 * 1024;

    private readonly ConcurrentDictionary<(DataSourceProvider, string), Lazy<Store>> _stores = new();

    /// <summary>The environment's secrets, without their values. Unavailable (not an error) before its database exists.</summary>
    public VaultListing List(GearsProject project, EnvironmentSlug slug)
    {
        List<VaultSecret> records;
        try
        {
            records = Read(project, slug);
        }
        catch (GearsException e)
        {
            return new(false, e.Message, []);
        }
        var users = Users();
        var key = keys.For(project, slug);
        return new(true, null, [.. records.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Select(r => Describe(r, users, key))]);
    }

    /// <summary>
    /// Adds a secret, or changes one: its description always, its value when <paramref name="value"/>
    /// is given (an empty one clears it).
    /// </summary>
    /// <exception cref="GearsException">The name or value isn't acceptable, or the vault couldn't be written.</exception>
    public VaultSecretInfo Set(GearsProject project, GearsUser user, EnvironmentSlug slug, string name, string? description, string? value)
    {
        licenses.EnsureWritable();
        name = CheckName(name);
        if (value is { Length: > MaxValueLength })
            throw new GearsException(GearsError.Validation, $"A value can be at most {MaxValueLength / 1024} KB.");
        return Use(project, slug, source =>
        {
            var record = Find(source, name);
            var added = record is null;
            record ??= new VaultSecret { Name = name };
            record.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
            if (value is not null)
                record.ProtectedValue = value.Length == 0 ? null : VaultCipher.Encrypt(keys.For(project, slug), record.Name, value);
            record.UpdatedAt = DateTime.UtcNow;
            record.UpdatedBy = user.Id;
            record = added ? source.Insert(record) : source.Update(record);
            return Describe(record, Users(), keys.For(project, slug));
        });
    }

    /// <summary>
    /// Replaces a secret's value for Gears itself (an OAuth 2 token it refreshed), keeping its
    /// description and who last changed it. Not refused on a read-only license: it keeps what's
    /// running signed in.
    /// </summary>
    /// <exception cref="GearsException">There's no such secret, or the vault couldn't be written.</exception>
    internal void Replace(GearsProject project, EnvironmentSlug slug, string name, string value)
    {
        if (value.Length > MaxValueLength)
            throw new GearsException(GearsError.Validation, $"A value can be at most {MaxValueLength / 1024} KB.");
        Use(project, slug, source =>
        {
            var record = Find(source, name) ?? throw new GearsException(GearsError.NotFound, $"The vault has no secret named {name}.");
            record.ProtectedValue = VaultCipher.Encrypt(keys.For(project, slug), record.Name, value);
            record.UpdatedAt = DateTime.UtcNow;
            return source.Update(record);
        });
    }

    /// <summary>A secret's value; <see langword="null"/> when it has none.</summary>
    /// <exception cref="GearsException">There's no such secret, or its value can't be decrypted.</exception>
    public string? Reveal(GearsProject project, EnvironmentSlug slug, string name)
    {
        var record = Use(project, slug, source => Find(source, name))
            ?? throw new GearsException(GearsError.NotFound, $"The vault has no secret named {name}.");
        if (record.ProtectedValue is not { } stored)
            return null;
        try
        {
            return VaultCipher.Decrypt(keys.For(project, slug), record.Name, stored);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            throw new GearsException(GearsError.Conflict, $"{record.Name}'s value can't be decrypted with this environment's key. Set it again.");
        }
    }

    /// <summary>Deletes a secret.</summary>
    /// <exception cref="GearsException">There's no such secret.</exception>
    public void Delete(GearsProject project, EnvironmentSlug slug, string name)
    {
        licenses.EnsureWritable();
        Use(project, slug, source =>
        {
            var record = Find(source, name) ?? throw new GearsException(GearsError.NotFound, $"The vault has no secret named {name}.");
            source.Delete(record);
            return 0;
        });
    }

    /// <summary>The environment's vault key as the app's <c>Gears:VaultKey</c> setting takes it (base64).</summary>
    public string AppKey(GearsProject project, EnvironmentSlug slug) => keys.ForApp(project, slug);

    /// <summary>Makes the environment's vault table when it's missing. Returns why it couldn't, or <see langword="null"/>.</summary>
    public string? Prepare(GearsProject project, EnvironmentSlug slug)
    {
        try
        {
            Use(project, slug, _ => 0);
            return null;
        }
        catch (GearsException e)
        {
            return e.Message;
        }
    }

    /// <summary>
    /// Adds to <paramref name="to"/> the secrets of <paramref name="from"/> it lacks, by name and
    /// description, without values: they're filled in there. Returns the names added.
    /// </summary>
    internal IReadOnlyList<string> CopyNames(GearsProject project, EnvironmentSlug from, EnvironmentSlug to)
    {
        var source = Read(project, from);
        return Use(project, to, target =>
        {
            var existing = target.Query<VaultSecret>(q => q.ToList()).Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<string> added = [];
            foreach (var secret in source.Where(s => !existing.Contains(s.Name)).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
            {
                target.Insert(new VaultSecret { Name = secret.Name, Description = secret.Description, UpdatedAt = DateTime.UtcNow, UpdatedBy = secret.UpdatedBy });
                added.Add(secret.Name);
            }
            return (IReadOnlyList<string>)added;
        });
    }

    /// <summary>The environment's secrets as stored (values still encrypted), for keeping them across a recreate. Empty when it can't be read.</summary>
    internal IReadOnlyList<VaultSecret> Keep(GearsProject project, EnvironmentSlug slug)
    {
        try
        {
            return Read(project, slug);
        }
        catch (GearsException)
        {
            return [];
        }
        finally
        {
            // Pooled connections keep a SQLite file open, and the recreate deletes it.
            if (project.Provider == DataSourceProvider.Sqlite)
                Data.SqlitePools.Release(environments.ConnectionString(project, slug));
        }
    }

    /// <summary>Writes kept secrets back after a recreate. Returns how many were written.</summary>
    internal int PutBack(GearsProject project, EnvironmentSlug slug, IReadOnlyList<VaultSecret> kept)
    {
        Forget(project, slug);
        return Use(project, slug, source =>
        {
            foreach (var secret in kept)
                source.Insert(new VaultSecret
                {
                    Name = secret.Name,
                    Description = secret.Description,
                    ProtectedValue = secret.ProtectedValue,
                    UpdatedAt = Utc(secret.UpdatedAt),
                    UpdatedBy = secret.UpdatedBy
                });
            return kept.Count;
        });
    }

    /// <summary>Forgets that a vault's table was made (its database was recreated).</summary>
    internal void Forget(GearsProject project, EnvironmentSlug slug)
    {
        if (environments.ConnectionString(project, slug) is { } connection && _stores.TryGetValue((project.Provider, connection), out var store) && store.IsValueCreated)
            store.Value.Updated = false;
    }

    private List<VaultSecret> Read(GearsProject project, EnvironmentSlug slug)
        => Use(project, slug, source => source.Query<VaultSecret>(q => q.ToList()).ToList());

    /// <summary>Runs <paramref name="use"/> on the environment's vault, making its tables first when they're missing (also the File Category grants').</summary>
    internal T Use<T>(GearsProject project, EnvironmentSlug slug, Func<IDataSource<IGearsVaultRecord, Key>, T> use)
    {
        var info = environments.Info(project, slug);
        if (info.AppliedCommit is null)
            throw new GearsException(GearsError.Validation, $"{info.Name} has no database yet. {(slug.IsDevelopment ? "Saving a model creates it." : "Promoting to it creates it.")}");
        var connection = environments.ConnectionString(project, slug)
            ?? throw new GearsException(GearsError.Validation, $"The {info.Name} database isn't configured. An owner can set its connection on the environment's Database page.");
        IDataSource<IGearsVaultRecord, Key> source;
        try
        {
            var store = _stores.GetOrAdd((project.Provider, connection), key => new Lazy<Store>(() => new Store(key.Item1, key.Item2, loggers))).Value;
            store.EnsureUpdated();
            source = store.Open();
        }
        catch (GearsException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new GearsException(GearsError.Validation, $"The {info.Name} vault couldn't be opened: {e.GetBaseException().Message}");
        }
        using (source)
            return use(source);
    }

    private static VaultSecret? Find(IDataSource<IGearsVaultRecord, Key> source, string name)
        => source.Query<VaultSecret>(q => q.ToList()).FirstOrDefault(r => string.Equals(r.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>A name: a letter, then letters, digits, <c>.</c>, <c>_</c>, <c>-</c> or <c>:</c>; at most 100 characters.</summary>
    private static string CheckName(string? name)
    {
        name = (name ?? "").Trim();
        if (!NamePattern().IsMatch(name))
            throw new GearsException(GearsError.Validation, "A secret's name starts with a letter and has only letters, digits, dots, dashes, underscores and colons, in at most 100 characters.");
        return name;
    }

    /// <summary>Whether <paramref name="name"/> can name a secret (see <see cref="CheckName"/>).</summary>
    public static bool IsSecretName(string? name) => name is not null && NamePattern().IsMatch(name);

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9._:\-]{0,99}$")]
    private static partial Regex NamePattern();

    private Dictionary<string, string> Users()
        => db.Find<GearsUser>(q => q.ToList()).ToDictionary(u => (string)u.Id, u => string.IsNullOrWhiteSpace(u.Name) ? u.Email : u.Name);

    private static VaultSecretInfo Describe(VaultSecret r, IReadOnlyDictionary<string, string> users, byte[] key)
        => new(r.Name, r.Description, r.ProtectedValue is not null, Utc(r.UpdatedAt),
            r.UpdatedBy is null ? null : users.TryGetValue(r.UpdatedBy, out var name) ? name : r.UpdatedBy, ShapeOf(r, key));

    /// <summary>A credential's shape key (never a value), read from its decrypted JSON; null for a plain secret, or one that can't be decrypted.</summary>
    private static string? ShapeOf(VaultSecret r, byte[] key)
    {
        if (r.ProtectedValue is not { } stored)
            return null;
        try
        {
            return Connectors.CredentialJson.ShapeIn(VaultCipher.Decrypt(key, r.Name, stored));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private static DateTime? Utc(DateTime? value) => Files.ProjectFiles.Utc(value);

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var store in _stores.Values.Where(s => s.IsValueCreated))
            store.Value.Dispose();
    }

    /// <summary>One Project Database's vault: its own small service collection, kept for the Gears run.</summary>
    private sealed class Store : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly DataSourceConfiguration _config;
        private readonly Lock _gate = new();

        public bool Updated { get; set; }

        public Store(DataSourceProvider provider, string connection, ILoggerFactory loggers)
        {
            var settings = new DatabaseSettings { Provider = provider, ConnectionString = connection };
            // Gears never deletes a Project Database through its vault.
            settings.Protection.NeverDeleteDatabase = true;
            var services = new ServiceCollection();
            services.AddSingleton(loggers);
            services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
            var recordInterface = typeof(IGearsVaultRecord);
            _ = provider switch
            {
                DataSourceProvider.PgSql => services.UsePgSqlDataSource(recordInterface, settings),
                DataSourceProvider.MsSql => services.UseMsSqlDataSource(recordInterface, settings),
                DataSourceProvider.MySql => services.UseMySqlDataSource(recordInterface, settings),
                DataSourceProvider.MongoDb => services.UseMongoDbDataSource(recordInterface, settings),
                DataSourceProvider.LiteDb => services.UseLiteDbDataSource(recordInterface, settings),
                DataSourceProvider.Sqlite => services.UseSqliteDataSource(recordInterface, settings),
                _ => throw new GearsException(GearsError.Validation, $"Gears can't open a vault on {provider}.")
            };
            _config = ITernaryData.GetDynamicConfiguraton(recordInterface, provider);
            _services = services.BuildServiceProvider();
        }

        public IDataSource<IGearsVaultRecord, Key> Open()
            => (IDataSource<IGearsVaultRecord, Key>)((IDataSourceFactory)_services.GetRequiredService(_config.FactoryType)).OpenDataSource(_config.DataSourceType);

        /// <summary>Makes the vault's table when it's missing, once per run.</summary>
        public void EnsureUpdated()
        {
            if (Updated)
                return;
            lock (_gate)
            {
                if (Updated || _config.BuilderType is not { } builderType)
                    return;
                BuildResult result;
                try
                {
                    result = ((IDataSourceBuilder)_services.GetRequiredService(builderType)).UpdateTables();
                }
                catch (NotSupportedException)
                {
                    // Document databases keep records without tables to make.
                    result = BuildResult.NoChanges("");
                }
                if (!result.IsSuccess && result.Status != BuildResultStatus.NotSupported)
                    throw new GearsException(GearsError.Validation, $"The vault couldn't be prepared: {result.Message}");
                Updated = true;
            }
        }

        public void Dispose() => _services.Dispose();
    }
}
