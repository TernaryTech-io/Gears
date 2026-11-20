using Spectre.Console;
using Ternary.Cmd;

namespace Ternary.Gears.Cli;

/// <summary>The <c>gears</c> commands.</summary>
[HasSubCommands(typeof(DbCommands), "db", Description = "Database commands: migrate your own database, or update the server's Development database.")]
[HasSubCommands(typeof(NodesCommands), "nodes", Description = "Node types and node projects: what pipelines can use.")]
public sealed class GearsCommands
{
    private static GearsCli Cli => new(AnsiConsole.Console);

    [Command("login", Description = "Sign in to a Gears server with a personal access token (create one on the Studio's Account page).")]
    public Task<int> Login([Option('s', Description = "The server, e.g. http://localhost:5180")] string server, [Option('t', Description = "The token; asked for when left out")] string? token = null)
        => Run(() => Cli.LoginAsync(server, token));

    [Command("logout", Description = "Forget the token for a server.")]
    public Task<int> Logout([Option('s')] string? server = null) => Run(() => Cli.LogoutAsync(server));

    [Command("projects", Description = "List the projects you can see.")]
    public Task<int> Projects([Option('s')] string? server = null) => Run(() => Cli.ProjectsAsync(server));

    [Command("clone", Description = "Clone a project's repository.")]
    public Task<int> Clone([Argument(Description = "The project's slug, name or id")] string project, [Argument(Description = "The folder; defaults to the slug")] string? directory = null, [Option('s')] string? server = null)
        => Run(() => Cli.CloneAsync(project, directory, server));

    [Command("pull", Description = "Bring down the server's new commits (Studio saves, other pushes).")]
    public Task<int> Pull() => Run(() => Cli.PullAsync(Environment.CurrentDirectory));

    [Command("build", Description = "Build, then check what a push would change in the model.")]
    public Task<int> Build([Option("rename", Description = "A rename made in code: Model.Old=New, or OldModel=NewModel")] string[]? rename = null, [Option("no-compile")] bool noCompile = false)
        => Run(() => Cli.BuildAsync(Environment.CurrentDirectory, rename ?? [], !noCompile));

    [Command("push", Description = "Check, then send your commits; the server regenerates, migrates and commits.")]
    public Task<int> Push(
        [Option("confirm", Description = "Accept changes that affect existing data")] bool confirm = false,
        [Option("rename", Description = "A rename made in code: Model.Old=New, or OldModel=NewModel")] string[]? rename = null,
        [Option('m', Description = "The message for the server's commit")] string? message = null,
        [Option("no-compile", Description = "Skip the local build")] bool noCompile = false)
        => Run(() => Cli.PushAsync(Environment.CurrentDirectory, confirm, rename ?? [], message, !noCompile));

    [Command("status", Description = "Compare this clone with the server.")]
    public Task<int> Status() => Run(() => Cli.StatusAsync(Environment.CurrentDirectory));

    [Command("new", Description = "Add an item from a template (runner, worker, service). Arrives with workers.")]
    public int New([Argument] string? item = null)
    {
        AnsiConsole.MarkupLine("No item templates yet: runner, worker and service templates arrive with the work engine. Add models in the Studio or in Models/Generated.");
        return 1;
    }

    /// <summary>Runs a command, showing expected failures as messages instead of stack traces.</summary>
    internal static async Task<int> Run(Func<Task<int>> action)
    {
        try
        {
            return await action();
        }
        catch (CliException ex)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
            return 1;
        }
        catch (GearsApiException ex)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
            return ex.Status == 401 ? 3 : 1;
        }
    }
}

public sealed class NodesCommands
{
    [Command("list", Description = "List the node types an environment's commit was built with, and its pipelines' problems.")]
    public Task<int> List(
        [Option('e', Description = "The environment (development by default)")] string environment = "development",
        [Option("refresh", Description = "Have the server build the head of Development first")] bool refresh = false)
        => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).NodesListAsync(Environment.CurrentDirectory, environment, refresh));

    [Command("new", Description = "Create a node project: node types you build and push to the server.")]
    public Task<int> New(
        [Argument(Description = "Its name, like a namespace: Acme.Nodes")] string name,
        [Argument(Description = "The folder; defaults to the name")] string? directory = null,
        [Option('p', Description = "The project it's for (slug, name or id); the clone's when run inside one")] string? project = null,
        [Option('s')] string? server = null)
        => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).NodesNewAsync(Environment.CurrentDirectory, name, directory, project, server));

    [Command("push", Description = "Pack the node project here and send it; the server keeps it once its Worker builds with it.")]
    public Task<int> Push([Option("package", Description = "Send this .nupkg instead of packing")] string? package = null)
        => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).NodesPushAsync(Environment.CurrentDirectory, package));

    [Command("packages", Description = "List the node packages the project has, and their node types.")]
    public Task<int> Packages() => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).NodesPackagesAsync(Environment.CurrentDirectory));

    [Command("remove", Description = "Remove a node package from the project.")]
    public Task<int> Remove([Argument(Description = "The package id")] string id)
        => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).NodesRemoveAsync(Environment.CurrentDirectory, id));
}

public sealed class DbCommands
{
    [Command("migrate", Description = "Apply migrations to your own database (the API project's connection string).")]
    public Task<int> Migrate() => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).DbMigrateAsync(Environment.CurrentDirectory));

    [Command("update", Description = "Have the server build the head and update its Development database.")]
    public Task<int> Update() => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).DbUpdateAsync(Environment.CurrentDirectory));
}
