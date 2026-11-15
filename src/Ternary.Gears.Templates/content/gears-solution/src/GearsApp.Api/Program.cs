using GearsApp.Api;
// Only ModelLibrary from the models: importing their namespace would let a model's name (Task, say) clash with a framework type.
using ModelLibrary = GearsApp.Models.ModelLibrary;
using Ternary.Data;
using Ternary.Data.Api;
using Ternary.Data.GearsProvider;

var builder = WebApplication.CreateBuilder(args);

// One data source per category, all on the project database.
var migrationsRoot = GearsDb.MigrationsRoot(args);
foreach (var category in ModelLibrary.Categories)
    builder.Services.UseGearsProviderDataSource(category, ModelLibrary.Settings(builder.Configuration, category, migrationsRoot));
builder.Services.AddControllers().AddTernaryDataApi();

// `dotnet run -- gears-db <command>`: database work for Gears (create, add-migration, migrate).
if (GearsDb.IsCommand(args))
    return GearsDb.Run(builder.Build().Services, args);

var app = builder.Build();
app.UseTernaryDataApi();
app.MapControllers();
app.Run();
return 0;
