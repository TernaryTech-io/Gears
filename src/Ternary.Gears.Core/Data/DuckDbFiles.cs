using Ternary.Data.DuckDb;

namespace Ternary.Gears.Data;

/// <summary>
/// A DuckDB file Gears reads (a Database Data Source): it must already exist, since opening a
/// missing one would make it, and Gears opens it read-only.
/// </summary>
/// <remarks>
/// DuckDB lets one process write a file, or several read it. Gears' read-only connection is
/// refused while another process (the app, say) has the file open for writing, and the reverse.
/// </remarks>
public static class DuckDbFiles
{
    /// <summary>
    /// <paramref name="connectionString"/> opening its file read-only (<c>access_mode=READ_ONLY</c>,
    /// unless it already says how).
    /// </summary>
    /// <exception cref="GearsException">It's an in-memory database, or the file isn't there.</exception>
    public static string ReadOnly(string connectionString)
    {
        var duck = Require(connectionString);
        return duck.IsReadOnly || connectionString.Contains("access_mode", StringComparison.OrdinalIgnoreCase)
            ? connectionString
            : connectionString.TrimEnd().TrimEnd(';') + ";access_mode=READ_ONLY";
    }

    /// <summary>
    /// Checks that the file exists. An in-memory database is private to the connection (or shared
    /// while the app that made it holds one), so Gears has nothing to read there.
    /// </summary>
    /// <exception cref="GearsException">It's an in-memory database, or the file isn't there.</exception>
    public static DuckDbConnectionString Require(string connectionString)
    {
        var duck = new DuckDbConnectionString(connectionString);
        if (duck.IsMemory)
            throw new GearsException(GearsError.Validation, "DuckDB: an in-memory database lives inside the application that opened it; Gears can only read a DuckDB file.");
        if (!duck.File.Exists)
            throw new GearsException(GearsError.Validation, $"DuckDB: {duck.File.FullName} doesn't exist.");
        return duck;
    }
}
