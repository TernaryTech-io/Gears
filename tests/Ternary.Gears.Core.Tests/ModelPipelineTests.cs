using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Modeling;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// The whole save pipeline on a SQLite project: template, generated code, dotnet build,
/// migrations, git commits and the Development database. Needs the local package feed
/// (build/pack-local.ps1), git and the .NET SDK; takes a few minutes.
/// </summary>
[Trait("Category", "Integration")]
public class ModelPipelineTests
{
    [Fact]
    public async Task SaveRenameAndDrop_KeepDataAndNeedConfirmation()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsHost.GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Online Shop", null, DataSourceProvider.SqlLite);
        var models = host.Services.GetRequiredService<ModelService>();
        var queue = host.Services.GetRequiredService<BuildQueue>();
        var workspace = host.Services.GetRequiredService<ProjectWorkspace>();
        var connection = host.Services.GetRequiredService<EnvironmentService>().ConnectionString(project, EnvironmentSlug.Development)!;
        var token = TestContext.Current.CancellationToken;

        // 1. First save: the repository is created, built, migrated and committed.
        Assert.Empty((await models.ReadAsync(project, token)).Document.Models);
        var first = await models.SaveAsync(project, admin, ModelMapperTests.Shop(), confirmed: false, "Create the shop", token);
        var run = await queue.WaitAsync(Assert.IsType<BuildRun>(first.Run));
        Assert.True(run.Status == BuildStatus.Succeeded, run.Log);
        Assert.Contains("Product", Tables(connection));
        Execute(connection, "INSERT INTO \"Product\" (\"Id\", \"Name\", \"Price\", \"Status\", \"Version\") VALUES (x'0102030405060708090a0b0c', 'Widget', 9.99, 'active', '{}')");

        // 2. A rename and a nullable property: safe, so no confirmation; the data stays.
        var document = (await models.ReadAsync(project, token)).Document;
        Assert.Equal(run.Commit, document.BaseCommit);
        var product = document.Models.Single(m => m.Name == "Product");
        product.Properties.Single(p => p.Name == "Name").Name = "Title";
        product.Properties.Add(new PropertyModel { Name = "Notes", Type = PropertyType.String, Nullable = true });
        var second = await models.SaveAsync(project, admin, document, confirmed: false, null, token);
        Assert.False(second.NeedsConfirmation);
        run = await queue.WaitAsync(second.Run!);
        Assert.True(run.Status == BuildStatus.Succeeded, run.Log);
        Assert.Equal("Widget", Scalar(connection, "SELECT \"Name\" FROM \"Product\""));
        Assert.Contains("Notes", Columns(connection, "Product"));
        Assert.Contains("[DbColumn(\"Name\")]", File.ReadAllText(Path.Combine(workspace.ModelsFolder(project), "Models", "Generated", "Product.g.cs")));

        // 3. Dropping a property is destructive: refused until confirmed.
        document = (await models.ReadAsync(project, token)).Document;
        document.Models.Single(m => m.Name == "Product").Properties.RemoveAll(p => p.Name == "Status");
        var unconfirmed = await models.SaveAsync(project, admin, document, confirmed: false, null, token);
        Assert.True(unconfirmed.NeedsConfirmation);
        Assert.Null(unconfirmed.Run);
        Assert.Contains(unconfirmed.Changes, c => c.Risk == ChangeRisk.Destructive);
        run = await queue.WaitAsync((await models.SaveAsync(project, admin, document, confirmed: true, null, token)).Run!);
        Assert.True(run.Status == BuildStatus.Succeeded, run.Log);
        Assert.DoesNotContain("Status", Columns(connection, "Product"));
        Assert.Equal("Widget", Scalar(connection, "SELECT \"Name\" FROM \"Product\""));

        // 4. A stale document is refused.
        var stale = (await models.ReadAsync(project, token)).Document;
        stale.BaseCommit = first.Run!.Commit;
        Assert.Equal(GearsError.Conflict, (await Assert.ThrowsAsync<GearsException>(() => models.SaveAsync(project, admin, stale, true, null, token))).Error);

        // Every save is a commit: create, plus three saves.
        Assert.Equal(4, (await workspace.LogAsync(project, 10, token)).Count);
        Ternary.Gears.Data.SqlitePools.Release(connection);
    }

    [Fact]
    public async Task SingleSidedHasMany_KeyIsTheRelationsForeignKey()
    {
        Assert.SkipUnless(Directory.Exists(Path.Combine(GearsHost.GearsRoot, "artifacts", "packages")), "Run build/pack-local.ps1 first.");
        using var host = new GearsHost(Edition.Enterprise);
        var admin = await host.ActivateAsync();
        var project = host.Projects.Create(admin, "Online Shop", null, DataSourceProvider.SqlLite);
        var models = host.Services.GetRequiredService<ModelService>();
        var queue = host.Services.GetRequiredService<BuildQueue>();
        var workspace = host.Services.GetRequiredService<ProjectWorkspace>();
        var connection = host.Services.GetRequiredService<EnvironmentService>().ConnectionString(project, EnvironmentSlug.Development)!;
        var token = TestContext.Current.CancellationToken;

        // Order.Lines with no OrderLine.Order: OrderLine.OrderId is a real property, and EF's key for it.
        var document = new ModelDocument
        {
            Models =
            [
                new RecordModel { Name = "Order", Properties = [new() { Name = "Number", Type = PropertyType.String, Nullable = true }],
                    Relations = [new() { Name = "Lines", Kind = RelationKind.HasMany, Target = "OrderLine" }] },
                new RecordModel { Name = "OrderLine", Properties = [new() { Name = "Item", Type = PropertyType.String, Nullable = true }] }
            ]
        };
        var run = await queue.WaitAsync(Assert.IsType<BuildRun>((await models.SaveAsync(project, admin, document, confirmed: false, "Create the shop", token)).Run));
        Assert.True(run.Status == BuildStatus.Succeeded, run.Log);

        var columns = Columns(connection, "OrderLine");
        Assert.Contains("OrderId", columns);
        Assert.DoesNotContain("OrderId1", columns);
        Assert.Contains("Key? OrderId", File.ReadAllText(Path.Combine(workspace.ModelsFolder(project), "Models", "Generated", "OrderLine.g.cs")));
        // The snapshot is what a hidden OrderId gave before: the same column, and the relation's key.
        var snapshot = File.ReadAllText(Directory.GetFiles(workspace.ModelsFolder(project), "*ModelSnapshot.cs", SearchOption.AllDirectories).Single());
        Assert.Contains("HasForeignKey(\"OrderId\")", snapshot);
        Assert.DoesNotContain("OrderId1", snapshot);
        Ternary.Gears.Data.SqlitePools.Release(connection);
    }

    private static List<string> Tables(string connection)
        => Strings(connection, "SELECT name FROM sqlite_master WHERE type = 'table'");

    private static List<string> Columns(string connection, string table)
        => Strings(connection, $"SELECT name FROM pragma_table_info('{table}')");

    private static List<string> Strings(string connection, string sql)
    {
        using var db = new SqliteConnection(connection);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        List<string> values = [];
        while (reader.Read())
            values.Add(reader.GetString(0));
        return values;
    }

    private static object? Scalar(string connection, string sql)
    {
        using var db = new SqliteConnection(connection);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    private static void Execute(string connection, string sql)
    {
        using var db = new SqliteConnection(connection);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
