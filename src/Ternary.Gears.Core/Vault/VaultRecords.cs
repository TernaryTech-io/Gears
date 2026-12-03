using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Ternary.Data;
using Ternary.Data.LiteDb;
using Ternary.Data.MongoDb;
using Ternary.Data.MsSql;
using Ternary.Data.MySql;
using Ternary.Data.PgSql;
using Ternary.Data.SqlLite;
using Ternary.Gears.Records;

namespace Ternary.Gears.Vault;

/// <summary>
/// The record interface of an environment's vault: Gears' own tables in its Project Database (the
/// secrets, and the File Category grants), apart from the project's own models (their migrations
/// never touch them). The app reads the same table with
/// its own copy of the record (<c>GearsVault.cs</c> in the API project).
/// </summary>
public interface IGearsVaultRecord : IRecord
{
}

/// <summary>
/// A secret in an environment's vault: its name, and its value encrypted with the environment's
/// vault key (see <see cref="VaultCipher"/>). A secret can have no value: promotion adds the names
/// of the environment before, to be filled in.
/// </summary>
[DbTable(TableName)]
public class VaultSecret : RecordBase, IGearsVaultRecord
{
    /// <summary>The table (or collection) in the Project Database.</summary>
    public const string TableName = "gears_vault";

    /// <summary>Its name, unique in the environment ignoring case, such as <c>Stripe.ApiKey</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>What it's for.</summary>
    public string? Description { get; set; }

    /// <summary>The value, encrypted (<see cref="VaultCipher"/>); <see langword="null"/> when it has none.</summary>
    public string? ProtectedValue { get; set; }

    /// <summary>When it was last changed (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Who last changed it: a Gears user's id.</summary>
    public string? UpdatedBy { get; set; }
}

/// <summary>
/// A File Category as an environment's app sees it (File-Storage-Plan S6b step 4b): its name
/// and its file types, as <c>.gears/file-categories.json</c> has them at the environment's commit.
/// Gears writes these beside the grants when the categories change (a save in Development, an app
/// start anywhere), so the app matches file types to grants without being built again. The
/// reserved categories aren't here: they're built in.
/// </summary>
[DbTable(TableName)]
public class FileCategoryRow : RecordBase, IGearsVaultRecord
{
    /// <summary>The table (or collection) in the Project Database.</summary>
    public const string TableName = "gears_file_categories";

    /// <summary>The category's name.</summary>
    public string Category { get; set; } = string.Empty;

    /// <summary>Its file types, by model name, one per line.</summary>
    public string FileTypes { get; set; } = string.Empty;
}

/// <summary>
/// A File Category grant (File-Storage-Plan S6b step 3): what a User Group or a role below
/// Builder may do with a category's files in this environment. Kept in the environment's Project
/// Database beside the vault, so the app reads the same table (with its own copy of the record).
/// A category with no grants works by roles alone; with grants, they narrow the roles.
/// </summary>
[DbTable(TableName)]
public class FileGrant : RecordBase, IGearsVaultRecord
{
    /// <summary>The table (or collection) in the Project Database.</summary>
    public const string TableName = "gears_file_grants";

    /// <summary>The category's name, as <c>.gears/file-categories.json</c> or the reserved ones have it.</summary>
    public string Category { get; set; } = string.Empty;

    /// <summary>Who it's given to: a User Group's name (<see cref="GranteeKind"/> Group) or a role's (Viewer, Editor).</summary>
    public string Grantee { get; set; } = string.Empty;

    /// <summary><c>Group</c> or <c>Role</c>.</summary>
    public string GranteeKind { get; set; } = "Group";

    /// <summary>May see the category's files: list, get, read their content and links.</summary>
    public bool See { get; set; }

    /// <summary>May add files to the category: upload them, or classify a file into it.</summary>
    public bool Add { get; set; }

    /// <summary>May change its files' metadata, tags, file type and links, rename them and replace their content.</summary>
    public bool Change { get; set; }

    /// <summary>May move its files to another folder.</summary>
    public bool Move { get; set; }

    /// <summary>May delete (hide) and restore its files.</summary>
    public bool Delete { get; set; }

    /// <summary>May put its files on hold and release them (enforced from S9).</summary>
    public bool ManageHolds { get; set; }

    /// <summary>When it was last changed (UTC).</summary>
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Who last changed it: a Gears user's id.</summary>
    public string? UpdatedBy { get; set; }
}

/// <summary>
/// An environment's vault key, protected (see <c>ISecretProtector</c>). Gears hands it to the
/// environment's app when it starts the app (<c>Gears:VaultKey</c>), so the app decrypts values
/// itself.
/// </summary>
[DbTable("gears_vault_keys")]
public class GearsVaultKey : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>The key (32 bytes, base64), protected.</summary>
    public string ProtectedKey { get; set; } = string.Empty;

    /// <summary>When it was made (UTC).</summary>
    public DateTime CreatedAt { get; set; }
}

// One data source and provider per supported provider. Ternary.Data finds them by the record
// interface's assembly, so they must stay in this assembly next to IGearsVaultRecord.

/// <summary>A vault on SQLite.</summary>
public class VaultSqlLiteDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : SqlLiteDataSource<VaultSqlLiteDb, IGearsVaultRecord>(settings, options, logger);

/// <summary>A vault provider on SQLite.</summary>
public class VaultSqlLiteProvider(ILogger<VaultSqlLiteProvider> logger, SqlLiteDataSourceFactory factory)
    : SqlLiteProvider<VaultSqlLiteDb, IGearsVaultRecord>(logger, factory);

/// <summary>A vault on SQL Server.</summary>
public class VaultMsSqlDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : MsSqlDataSource<VaultMsSqlDb, IGearsVaultRecord>(settings, options, logger);

/// <summary>A vault provider on SQL Server.</summary>
public class VaultMsSqlProvider(ILogger<VaultMsSqlProvider> logger, MsSqlDataSourceFactory factory)
    : MsSqlDataSourceProvider<VaultMsSqlDb, IGearsVaultRecord>(logger, factory);

/// <summary>A vault on PostgreSQL.</summary>
public class VaultPgSqlDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : PgSqlDataSource<VaultPgSqlDb, IGearsVaultRecord>(settings, options, logger);

/// <summary>A vault provider on PostgreSQL.</summary>
public class VaultPgSqlProvider(ILogger<VaultPgSqlProvider> logger, PgSqlDataSourceFactory factory)
    : PgSqlDataProvider<VaultPgSqlDb, IGearsVaultRecord>(logger, factory);

/// <summary>A vault on MySQL.</summary>
public class VaultMySqlDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : MySqlDataSource<VaultMySqlDb, IGearsVaultRecord>(settings, options, logger);

/// <summary>A vault provider on MySQL.</summary>
public class VaultMySqlProvider(ILogger<VaultMySqlProvider> logger, MySqlDataSourceFactory factory)
    : MySqlDataSourceProvider<VaultMySqlDb, IGearsVaultRecord>(logger, factory);

/// <summary>A vault on MongoDB.</summary>
public class VaultMongoDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
    : MongoDbDataSource<VaultMongoDb, IGearsVaultRecord>(settings, options, logger);

/// <summary>A vault provider on MongoDB.</summary>
public class VaultMongoProvider(ILogger<VaultMongoProvider> logger, MongoDbDataSourceFactory factory)
    : MongoDbDataProvider<VaultMongoDb, IGearsVaultRecord>(logger, factory);

/// <summary>A vault on LiteDB.</summary>
public class VaultLiteDb(LiteDbOptions options, DatabaseSettings settings, ILogger logger)
    : LiteDbDataSource<VaultLiteDb, IGearsVaultRecord>(options, settings, logger);

/// <summary>A vault provider on LiteDB.</summary>
public class VaultLiteDbProvider(ILogger<VaultLiteDbProvider> logger, LiteDbDataSourceFactory factory)
    : LiteDbDataProvider<VaultLiteDb, IGearsVaultRecord>(logger, factory);
