using Ternary.Gears.Server;

var builder = WebApplication.CreateBuilder(args);
builder.AddGearsServer();

var app = builder.Build();
app.UseGearsServer();
app.Run();

/// <summary>The entry point, visible to integration tests (<c>WebApplicationFactory&lt;Program&gt;</c>).</summary>
public partial class Program;
