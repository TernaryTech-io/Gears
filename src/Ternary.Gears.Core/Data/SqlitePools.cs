using Microsoft.Data.Sqlite;

namespace Ternary.Gears.Data;

/// <summary>
/// Releases Gears' pooled connections to one SQLite database, so its file can be deleted (Windows
/// locks open files). Never <see cref="SqliteConnection.ClearAllPools"/>: that closes every SQLite
/// connection in the process, such as other projects' and the Gears database's.
/// </summary>
/// <remarks>
/// Pools are kept by connection string. Gears opens an environment's database with its connection
/// string as stored (the vault, the file store) and read-only (<see cref="ReadOnly"/>, queries), so
/// both are released.
/// </remarks>
public static class SqlitePools
{
    /// <summary>Releases the pools of <paramref name="connectionString"/> and its read-only form.</summary>
    public static void Release(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return;
        Clear(connectionString);
        Clear(ReadOnly(connectionString));
    }

    /// <summary>The database opened read-only, which also fails, rather than creating it, when it's missing.</summary>
    public static string ReadOnly(string connectionString)
        => new SqliteConnectionStringBuilder(connectionString) { Mode = SqliteOpenMode.ReadOnly }.ToString();

    private static void Clear(string connectionString)
    {
        using var connection = new SqliteConnection(connectionString);
        SqliteConnection.ClearPool(connection);
    }
}
