using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;
using Ternary.Cmd;
using Ternary.Data;

namespace Ternary.Gears.CommandLine;

public class DatabaseCommands : GearsCommand
{
    public DatabaseCommands(IGearsContext context):base(context)
    {

    }
    [Command("connect", Description = "Test general connectivity to connected Databases.")]
    public async Task Connect([Option('d')]string? dataSource = null)
    {
        try
        {
            dataSource = PromptForContext(dataSource);
            var builder = GetDataSourceBuilder(dataSource);
            if(builder != null)
            {
                
                builder.CreateDatabase(true);
                if (builder!.TestConnection())
                {
                    Comsole.InfoBox("Connection successful!");
                }
                else
                {
                    
                }
            }
            else
            {
                using var conn = OpenDataSource(dataSource);
                if (conn == null)
                    throw new Exception("The data source is not registered");
                if(conn.TestConnection())
                {

                }
            }
            
        }
        catch (Exception ex)
        {
            Comsole.ErrorBox(ex?.InnerException?.Message ?? ex.Message);
            Comsole.ErrorLine(ex?.InnerException?.StackTrace ?? ex?.StackTrace);
        }
    }
    [Command("create", Description = "Create the tables if they do not exist & runs panding migrations")]
    public async Task CreateTables()
    {
        
    }
    public async Task DropSchema()
    {
        //foreach (Type dbType in IGearsBase.GetTypesByInterFace<IBaseDbContext>())
        //{
        //    string name = dbType.Name;
        //    try
        //    {
        //        using var db = GetDbContext(dbType);
        //        if (db == null)
        //            throw new Exception($"Could not retrieve the db context, '{name}'.");
        //        if (db is IGearsDbContext b && b.DataAccessType == DataAccessType.ReadOnly)
        //            continue;
        //        await db.Database.EnsureCreatedAsync();
        //        var dbCreator = db.GetService<IRelationalDatabaseCreator>();
        //        if (dbCreator == null)
        //            throw new Exception($"{name} Database Creator is null");
        //        var result = await Comsole.ExecuteAsync($"Building schema for the context: {name}.", async (ctx) =>
        //        {
        //            try { await dbCreator.CreateTablesAsync(); return true; } catch { return false; }
        //        });

        //        if (result)
        //            Comsole.InfoPill($"Schema for the {name} has been created.");
        //        else
        //            Comsole.WarnPill($"There was an error during schema creation for {name}.");
        //    }
        //    catch (Exception ex)
        //    {
        //        Comsole.ErrorBox(ex?.InnerException?.Message ?? ex.Message);
        //        Comsole.ErrorLine(ex?.InnerException?.StackTrace ?? ex?.StackTrace);
        //    }
        //}
    }

    private string PromptForContext(string? context)
    {
        if (context == null)
        {
            var configs = DataSourceTypes;
            var dbTypes = configs.Select(d => d.DataSourceType);
            var names = dbTypes.Select(d => d.Name);
            context = Comsole.SelectionPrompt(names, "Select a data connection to test.");
        }
        return context;
    }
}
