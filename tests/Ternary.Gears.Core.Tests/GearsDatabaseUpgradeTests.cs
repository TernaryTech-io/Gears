using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// A Gears database an older Gears made lacks a newer one's columns (the Schedules switch, A5
/// step 5): starting brings its tables up to date, rather than every query naming the column failing.
/// </summary>
public sealed class GearsDatabaseUpgradeTests
{
    [Fact]
    public void Starting_adds_the_columns_an_older_gears_lacked()
    {
        using var host = new GearsHost();
        // An older Gears' table: without SchedulesOff.
        SqliteConnection.ClearAllPools();
        using (var connection = new SqliteConnection($"Data Source={host.DatabaseFile}"))
        {
            connection.Open();
            using var drop = connection.CreateCommand();
            drop.CommandText = "ALTER TABLE gears_environment_settings DROP COLUMN SchedulesOff";
            drop.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        var db = host.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>();
        Assert.ThrowsAny<Exception>(() => db.Find<GearsEnvironmentSettings>(q => q.ToList()));

        host.Services.GetRequiredService<GearsDatabaseBuilder>().EnsureCreated();
        db.Insert(new GearsEnvironmentSettings { Environment = "development", SchedulesOff = true });
        Assert.True(Assert.Single(db.Find<GearsEnvironmentSettings>(q => q.ToList())).SchedulesOff);
    }
}
