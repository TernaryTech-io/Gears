using Ternary.Gears.Server;

// `reset-admin <email>`: a temporary password for an admin who can't sign in, run on the server
// (whoever can run it already controls the instance). Takes the server's settings as usual.
if (args is ["reset-admin", var email, .. var settings])
{
    var tool = WebApplication.CreateBuilder(settings);
    tool.AddGearsServer();
    await using var host = tool.Build();
    return GearsServer.ResetAdmin(host.Services, email, Console.Out, Console.Error);
}
if (args is ["reset-admin", ..])
{
    Console.Error.WriteLine("Usage: reset-admin <admin email>");
    return 2;
}

var builder = WebApplication.CreateBuilder(args);
builder.AddGearsServer();

var app = builder.Build();
app.UseGearsServer();
app.Run();
return 0;

/// <summary>The entry point, visible to integration tests (<c>WebApplicationFactory&lt;Program&gt;</c>).</summary>
public partial class Program;
