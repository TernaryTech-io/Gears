using Spectre.Console;
using Ternary.Cmd;

namespace Ternary.Gears.Cli;

/// <summary>The <c>gears</c> commands.</summary>
[HasSubCommands(typeof(DbCommands), "db", Description = "Database commands: migrate your own database, or update the server's Development database.")]
[HasSubCommands(typeof(NodesCommands), "nodes", Description = "Node types and node projects: what pipelines can use.")]
[HasSubCommands(typeof(ConnectorsCommands), "connectors", Description = "Connectors: an outside system's credentials, calls, storage and nodes.")]
public sealed class GearsCommands
{
    private static GearsCli Cli => new(AnsiConsole.Console);

    [Command("login", Description = "Sign in to a Gears server: in the browser, with a device code (--device), or with a personal access token from the Studio's Account page (-t, --paste).")]
    public Task<int> Login([Option('s', Description = "The server, e.g. http://localhost:5180")] string server,
        [Option('t', Description = "A personal access token")] string? token = null,
        [Option("device", Description = "Sign in on another device: shows a code to enter in the Studio (for a machine with no browser)")] bool device = false,
        [Option("paste", Description = "Ask for a personal access token to paste")] bool paste = false)
        => Run(() => Cli.LoginAsync(server, token, device, paste));

    [Command("logout", Description = "Forget the token for a server.")]
    public Task<int> Logout([Option('s')] string? server = null) => Run(() => Cli.LogoutAsync(server));

    [Command("projects", Description = "List the projects you can see.")]
    public Task<int> Projects([Option('s')] string? server = null) => Run(() => Cli.ProjectsAsync(server));

    [Command("clone", Description = "Clone a project's repository.")]
    public Task<int> Clone([Argument(Description = "The project's slug, name or id")] string project, [Argument(Description = "The folder; defaults to the slug")] string? directory = null, [Option('s')] string? server = null)
        => Run(() => Cli.CloneAsync(project, directory, server));

    [Command("pull", Description = "Bring down the server's new commits (Studio saves, other pushes).")]
    public Task<int> Pull() => Run(() => Cli.PullAsync(Environment.CurrentDirectory));

    [Command("build", Description = "Build the project (its build/build-script.ps1: build and node tests), then check what a push would change in the model.")]
    public Task<int> Build([Option("rename", Description = "A rename made in code: Model.Old=New, or OldModel=NewModel")] string[]? rename = null, [Option("no-compile")] bool noCompile = false,
        [Option("publish", Description = "Also publish the API and the Worker to artifacts/")] bool publish = false,
        [Option("no-tests", Description = "Skip the node projects' tests")] bool noTests = false,
        [Option('c', Description = "The configuration: Release (default) or Debug")] string configuration = "Release")
        => Run(() => Cli.BuildAsync(Environment.CurrentDirectory, rename ?? [], !noCompile, publish: publish, tests: !noTests, configuration: configuration));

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

    [Command("new", Description = "Create a node project in the clone's nodes/ folder: node types the Worker builds with, sent with gears push. For an outside system, use gears connectors new.")]
    public Task<int> New([Argument(Description = "Its name, like a namespace: Acme.Nodes")] string name)
        => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).NodesNewAsync(Environment.CurrentDirectory, name));
}

public sealed class ConnectorsCommands
{
    [Command("new", Description = "Create a connector in the clone's nodes/ folder: an outside system's credentials, its calls, and the storage, picker, database, nodes and tests asked for.")]
    public Task<int> New([Argument(Description = "Its name, like a namespace: Acme.Dropbox")] string name,
        [Option("auth", Description = "How it signs in: none, apikey, basic, bearer, custom (its own fields; the default), oauth2-client or oauth2-code")] string auth = "custom",
        [Option("storage", Description = "Add a storage kind: a connected storage, and a drive in the File Explorer")] bool storage = false,
        [Option("options", Description = "Add a pick list for settings (a storage has one)")] bool options = false,
        [Option("database", Description = "Add a database kind: a Database Data Source whose connection the service resolves")] bool database = false,
        [Option("no-nodes", Description = "Leave out the example node type")] bool noNodes = false,
        [Option("no-tests", Description = "Leave out the test project")] bool noTests = false)
        => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).ConnectorsNewAsync(Environment.CurrentDirectory, name,
            new ConnectorOptions(auth, storage, options, !noNodes, !noTests, database)));

    [Command("list", Description = "List the connectors an environment can use, and what each brings: credentials, storages, pickers and node types.")]
    public Task<int> List([Option('e', Description = "The environment (development by default)")] string environment = "development")
        => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).ConnectorsListAsync(Environment.CurrentDirectory, environment));
}

public sealed class DbCommands
{
    [Command("migrate", Description = "Apply migrations to your own database (the API project's connection string).")]
    public Task<int> Migrate() => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).DbMigrateAsync(Environment.CurrentDirectory));

    [Command("update", Description = "Have the server build the head and update its Development database.")]
    public Task<int> Update() => GearsCommands.Run(() => new GearsCli(AnsiConsole.Console).DbUpdateAsync(Environment.CurrentDirectory));
}
