using System.Text.Json;
using Spectre.Console;

namespace Ternary.Gears.Cli;

/// <summary>
/// What each <c>gears</c> command does. Commands are thin wrappers over these, so tests can run
/// them against an in-memory server (<paramref name="clientFactory"/>) and read the output.
/// Every method returns the process exit code: 0 for success.
/// </summary>
public sealed class GearsCli(IAnsiConsole console, Func<Uri, string, GearsClient>? clientFactory = null, CliConfig? config = null)
{
    private readonly CliConfig _config = config ?? CliConfig.Load();
    private readonly Func<Uri, string, GearsClient> _clientFactory = clientFactory ?? ((server, token) => new GearsClient(server, token));

    // ---- Account ----

    public async Task<int> LoginAsync(string server, string? token, CancellationToken cancel = default)
    {
        server = CliConfig.Normalize(server);
        token ??= console.Prompt(new TextPrompt<string>($"Personal access token for {Markup.Escape(server)} (create one on the Studio's Account page):").Secret());
        using var client = _clientFactory(new Uri(server + "/"), token.Trim());
        var me = await client.MeAsync(cancel);
        _config.Servers[server] = new ServerCredential(token.Trim(), me.Email);
        _config.DefaultServer = server;
        _config.Save();
        console.MarkupLine($"[green]Signed in[/] to {Markup.Escape(server)} as {Markup.Escape(me.Name)} ({Markup.Escape(me.Email)}).");
        return 0;
    }

    public Task<int> LogoutAsync(string? server)
    {
        server = CliConfig.Normalize(server ?? _config.DefaultServer ?? "");
        if (!_config.Servers.Remove(server))
            throw new CliException($"You aren't signed in to {server}.");
        if (_config.DefaultServer == server)
            _config.DefaultServer = _config.Servers.Keys.FirstOrDefault();
        _config.Save();
        console.MarkupLine($"Signed out of {Markup.Escape(server)}. Revoke the token on the Studio's Account page if you no longer need it.");
        return Task.FromResult(0);
    }

    public async Task<int> ProjectsAsync(string? server, CancellationToken cancel = default)
    {
        using var client = Client(server);
        var table = new Table().AddColumns("Project", "Slug", "Database", "Your role");
        foreach (var p in await client.ProjectsAsync(cancel))
            table.AddRow(Markup.Escape(p.Name), Markup.Escape(p.Slug), p.Provider, p.Role);
        console.Write(table);
        return 0;
    }

    // ---- Repository ----

    public async Task<int> CloneAsync(string project, string? directory, string? server, CancellationToken cancel = default)
    {
        server = ServerOrDefault(server);
        using var client = Client(server);
        var projects = await client.ProjectsAsync(cancel);
        var match = projects.FirstOrDefault(p => p.Slug.Equals(project, StringComparison.OrdinalIgnoreCase) || p.Id == project || p.Name.Equals(project, StringComparison.OrdinalIgnoreCase))
            ?? throw new CliException($"There's no project '{project}' you can see on {server}. Run gears projects to list them.");
        var target = Path.GetFullPath(directory ?? match.Slug);
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            throw new CliException($"{target} exists and isn't empty.");

        var bundle = Path.GetTempFileName();
        try
        {
            var head = await client.DownloadBundleAsync(match.Id, null, bundle, cancel)
                ?? throw new CliException("The project has no commits yet. Save its model in the Studio first.");
            var parent = Directory.CreateDirectory(Path.GetDirectoryName(target)!).FullName;
            var cloned = await Processes.RunAsync("git", ["clone", "-q", "--branch", "main", bundle, target], parent, token: cancel);
            if (!cloned.Succeeded)
                throw new CliException($"git clone failed: {cloned.Text.Trim()}");
            var repo = new LocalRepository(target);
            await repo.GitAsync(["remote", "remove", "origin"], cancel);
            await repo.SetConfigAsync("gears.server", server, cancel);
            await repo.SetConfigAsync("gears.project", match.Id, cancel);
            await repo.SetConfigAsync("gears.base", head, cancel);
            console.MarkupLine($"[green]Cloned[/] {Markup.Escape(match.Name)} into {Markup.Escape(target)} at {head[..7]}.");
            console.MarkupLine("Edit model declarations in [bold]Models/Generated[/], behavior in the partial classes, then [bold]gears push[/].");
            return 0;
        }
        finally
        {
            File.Delete(bundle);
        }
    }

    public async Task<int> PullAsync(string directory, CancellationToken cancel = default)
    {
        var (repo, client, project) = await OpenAsync(directory, cancel);
        using (client)
            return await PullAsync(repo, client, project, cancel);
    }

    private async Task<int> PullAsync(LocalRepository repo, GearsClient client, string project, CancellationToken cancel)
    {
        var @base = await repo.BaseAsync(cancel);
        var bundle = Path.GetTempFileName();
        try
        {
            var head = await client.DownloadBundleAsync(project, @base, bundle, cancel);
            if (head is null)
            {
                console.MarkupLine("Already up to date.");
                return 0;
            }
            await repo.GitAsync(["fetch", "-q", bundle, "+main:refs/gears/server"], cancel);
            var local = await repo.HeadAsync(cancel);
            var merge = local == @base
                ? await Processes.RunAsync("git", ["merge", "-q", "--ff-only", "refs/gears/server"], repo.Root, token: cancel)
                : await Processes.RunAsync("git", ["merge", "-q", "--no-edit", "refs/gears/server"], repo.Root, token: cancel);
            if (!merge.Succeeded)
                throw new CliException($"Merging the server's changes failed. Resolve the conflicts, commit, then gears push.\n{merge.Text.Trim()}");
            await repo.SetConfigAsync("gears.base", head, cancel);
            console.MarkupLine($"[green]Pulled[/] up to {head[..7]}{(local == @base ? "" : " (merged with your commits)")}.");
            return 0;
        }
        finally
        {
            File.Delete(bundle);
        }
    }

    /// <summary>
    /// <c>gears build</c> (D3): builds locally, then has the server read the generated model files
    /// and show what a push would change. 1 when there are problems.
    /// </summary>
    public async Task<int> BuildAsync(string directory, IReadOnlyList<string> renames, bool compile = true, CancellationToken cancel = default,
        bool publish = false, bool tests = true, string configuration = "Release")
    {
        var (repo, client, project) = await OpenAsync(directory, cancel);
        using (client)
        {
            // The project's own build (Project-Build-Plan decision 7): its build script, when it has one.
            var script = Path.Combine(repo.Root, "build", "build-script.ps1");
            if (compile && File.Exists(script))
            {
                List<string> args = ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Configuration", configuration];
                if (!publish) args.Add("-NoPublish");
                if (!tests) args.Add("-NoTests");
                console.MarkupLine($"Running [bold]build/build-script.ps1[/] ({Markup.Escape(configuration)}{(publish ? ", publishing to artifacts/" : "")}{(tests ? "" : ", no tests")})…");
                var built = await PowerShellAsync(args, repo.Root, cancel);
                if (built is null)
                {
                    console.MarkupLine("[red]PowerShell isn't installed[/] (pwsh, or powershell on Windows): the build script needs it. Install PowerShell 7, or build with dotnet build.");
                    return 1;
                }
                if (!built.Succeeded)
                {
                    console.MarkupLine("[red]The build failed.[/]");
                    return 1;
                }
                compile = false;
            }
            else if (publish)
                console.MarkupLine("[yellow]This clone has no build/build-script.ps1 yet[/] (gears pull brings it once the server has refreshed the project), so nothing is published.");
            return (await CheckAsync(repo, client, project, renames, compile, cancel)).Ok ? 0 : 1;
        }
    }

    /// <summary>Runs PowerShell 7 (<c>pwsh</c>), or Windows PowerShell where that's missing, with its output live; null when neither is installed.</summary>
    private async Task<Output?> PowerShellAsync(IReadOnlyList<string> args, string directory, CancellationToken cancel)
    {
        foreach (var shell in OperatingSystem.IsWindows() ? new[] { "pwsh", "powershell" } : ["pwsh"])
        {
            try
            {
                return await Processes.RunAsync(shell, args, directory, line => console.WriteLine(line), token: cancel);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                // Not installed: the next one.
            }
        }
        return null;
    }

    private async Task<(bool Ok, CheckResult? Result)> CheckAsync(LocalRepository repo, GearsClient client, string project, IReadOnlyList<string> renames, bool compile, CancellationToken cancel)
    {
        if (compile)
        {
            console.MarkupLine("Building…");
            var build = await Processes.RunAsync("dotnet", ["build", $"{repo.RootNamespace}.slnx", "-nologo", "-v", "quiet", "-clp:NoSummary", "-nodeReuse:false"], repo.Root, token: cancel);
            if (!build.Succeeded)
            {
                console.WriteLine(build.Text.Trim());
                console.MarkupLine("[red]The build failed.[/]");
                return (false, null);
            }
        }

        var result = await client.CheckAsync(project, repo.GeneratedSources(), renames, cancel);
        foreach (var line in result.Unsupported)
            console.MarkupLine($"[red]Can't be read into the model:[/] {Markup.Escape(line)}");
        if (result.Unsupported.Count > 0)
            console.MarkupLine("Move code like this into the partial class files (Models/*.cs); generated files hold declarations only.");
        foreach (var issue in result.Issues)
            console.MarkupLine($"[red]Problem:[/] {Markup.Escape(issue.Message)}");
        WriteChanges(result.Changes);
        if (!result.CanSave)
            return (false, result);
        if (result.NeedsConfirmation)
            console.MarkupLine("[yellow]Some changes affect existing data.[/] Push with [bold]--confirm[/] to accept them, or use [bold]--rename Model.Old=New[/] if a property was renamed.");
        else
            console.MarkupLine("[green]Ready to push.[/]");
        return (true, result);
    }

    public async Task<int> PushAsync(string directory, bool confirm, IReadOnlyList<string> renames, string? message, bool compile = true, CancellationToken cancel = default)
    {
        var (repo, client, project) = await OpenAsync(directory, cancel);
        using var _ = client;
        if ((await repo.ChangesAsync(cancel)).Length > 0)
            throw new CliException("You have uncommitted changes. Commit them first: gears push sends commits.");
        var @base = await repo.BaseAsync(cancel) ?? throw new CliException("This clone has no gears.base. Clone it again with gears clone.");
        var head = await repo.HeadAsync(cancel);
        if (head == @base)
        {
            console.MarkupLine("Nothing to push.");
            return 0;
        }
        var server = await client.RepositoryAsync(project, cancel);
        if (server.Head != @base)
            throw new CliException("The project changed on the server since you last pulled. Run gears pull, then push again.");

        var (ok, check) = await CheckAsync(repo, client, project, renames, compile, cancel);
        if (!ok)
            return 1;
        if (check!.NeedsConfirmation && !confirm)
            return 1;

        var bundle = Path.GetTempFileName();
        try
        {
            await repo.GitAsync(["bundle", "create", "-q", bundle, $"{@base}..HEAD"], cancel);
            console.MarkupLine($"Pushing {await repo.CountAsync($"{@base}..HEAD", cancel)} commit(s)…");
            var pushed = await client.PushAsync(project, bundle, @base, confirm, renames, message, cancel);
            if (pushed.NothingToPush || pushed.Run is null)
            {
                console.MarkupLine("Nothing to push.");
                return 0;
            }
            var run = await FollowAsync(client, project, pushed.Run, cancel);
            if (run.Status is "Failed")
            {
                console.MarkupLine("[red]The push was rolled back on the server.[/] Fix the problem above and push again.");
                return 1;
            }
            // The server may have committed normalized code and a migration on top: bring it down.
            await repo.SetConfigAsync("gears.base", head, cancel);
            return await PullAsync(repo, client, project, cancel);
        }
        finally
        {
            File.Delete(bundle);
        }
    }

    public async Task<int> StatusAsync(string directory, CancellationToken cancel = default)
    {
        var (repo, client, project) = await OpenAsync(directory, cancel);
        using var _ = client;
        var server = await client.RepositoryAsync(project, cancel);
        var @base = await repo.BaseAsync(cancel);
        var ahead = @base is null ? 0 : await repo.CountAsync($"{@base}..HEAD", cancel);
        var changes = await repo.ChangesAsync(cancel);
        console.MarkupLine($"Project [bold]{Markup.Escape(server.Slug)}[/] ({server.Provider}) on {Markup.Escape(await repo.ServerAsync(cancel) ?? "")}");
        console.MarkupLine(server.Head == @base ? "Up to date with the server." : "[yellow]The server has new commits:[/] run gears pull.");
        console.MarkupLine(ahead == 0 ? "No commits to push." : $"[bold]{ahead}[/] commit(s) to push.");
        if (changes.Length > 0)
            console.MarkupLine($"[yellow]{changes.Length} uncommitted change(s)[/]: commit them before pushing.");
        return 0;
    }

    // ---- Databases ----

    /// <summary>Applies migrations to your own database, with the connection string in the API's settings or <c>TernaryData__DataSources__Database__ConnectionString</c>.</summary>
    public async Task<int> DbMigrateAsync(string directory, CancellationToken cancel = default)
    {
        var repo = await LocalRepository.FindAsync(directory, cancel) ?? throw new CliException("Run this inside a Gears project.");
        var migrations = Path.Combine(repo.Root, "src", $"{repo.RootNamespace}.Models", "Migrations").Replace('\\', '/');
        var result = await Processes.RunAsync("dotnet", ["run", "--project", Path.Combine("src", $"{repo.RootNamespace}.Api"), "--", "gears-db", "migrate", "--migrations-root", migrations],
            repo.Root, line => console.WriteLine(line), token: cancel);
        return result.ExitCode;
    }

    /// <summary>Has the server build the head and update its Development database.</summary>
    public async Task<int> DbUpdateAsync(string directory, CancellationToken cancel = default)
    {
        var (_, client, project) = await OpenAsync(directory, cancel);
        using (client)
        {
            var run = await FollowAsync(client, project, await client.UpdateDevelopmentAsync(project, cancel), cancel);
            return run.Status is "Failed" ? 1 : 0;
        }
    }

    // ---- Pipelines ----

    /// <summary>
    /// Lists the node types an environment's commit was built with (the server's catalog, from
    /// its Worker's build), and its pipelines' problems. With <paramref name="refresh"/>, has the
    /// server build the head of Development first.
    /// </summary>
    public async Task<int> NodesListAsync(string directory, string environment, bool refresh, CancellationToken cancel = default)
    {
        var (_, client, project) = await OpenAsync(directory, cancel);
        using (client)
        {
            if (refresh && (await FollowAsync(client, project, await client.RefreshNodesAsync(project, cancel), cancel)).Status is "Failed")
                return 1;
            var catalog = await client.NodesAsync(project, environment, cancel);
            if (!catalog.Described)
            {
                console.MarkupLine(catalog.Commit is null
                    ? $"Nothing is deployed to {Markup.Escape(environment)} yet."
                    : $"{Markup.Escape(environment)}'s commit {catalog.Commit[..7]} hasn't been built with its Worker yet. Start the Worker, or run gears nodes list --refresh (Development).");
                return 1;
            }
            console.MarkupLine($"Node types at [bold]{catalog.Commit![..7]}[/] ({Markup.Escape(environment)}):");
            var table = new Table().AddColumns("Key", "Name", "Category", "Outputs", "Takes", "Settings", "From");
            foreach (var t in catalog.NodeTypes)
                table.AddRow(Markup.Escape(t.Key), Markup.Escape(t.Name), Markup.Escape(t.Category ?? ""), Markup.Escape(string.Join(", ", t.Outputs)),
                    t.Gather == "Item" ? "one item" : t.Gather == "Batch" ? "a batch" : "the run (barrier)",
                    Markup.Escape(string.Join(", ", t.Settings.Select(s => s.Name))), Markup.Escape(t.Assembly ?? ""));
            console.Write(table);
            var problems = catalog.Pipelines.SelectMany(p => p.Issues.Where(i => i.Severity == "Error").Select(i => $"{p.Name}, {i.Path}: {i.Message}"))
                .Concat(catalog.Unreadable.Select(u => $"{u.GetProperty("file").GetString()}: {u.GetProperty("error").GetString()}")).ToList();
            console.MarkupLine(catalog.Pipelines.Count == 0 ? "No pipelines." : $"Pipelines: {Markup.Escape(string.Join(", ", catalog.Pipelines.Select(p => p.Name)))}.");
            foreach (var problem in problems)
                console.MarkupLine($"[red]{Markup.Escape(problem)}[/]");
            return problems.Count == 0 ? 0 : 1;
        }
    }

    // ---- Node projects ----

    /// <summary>
    /// <c>gears nodes new</c>: writes a node project (node types only) from the server's template
    /// into the clone's <c>nodes/{name}</c> (Project-Build-Plan step 4a). It's sent with the clone's
    /// other commits (<c>gears push</c>); the server then references it from the Worker.
    /// </summary>
    /// <param name="directory">A folder in the clone.</param>
    /// <param name="name">The node project's name.</param>
    /// <param name="cancel">A token to cancel the command.</param>
    public async Task<int> NodesNewAsync(string directory, string name, CancellationToken cancel = default)
    {
        await WriteTemplateAsync(directory, name, (client, project) => client.NodeTemplateAsync(project, name, cancel), cancel);
        console.MarkupLine($"[green]Created[/] the node project nodes/{Markup.Escape(name)}.");
        console.MarkupLine("Write node types in its [bold]Nodes/[/], commit, then run [bold]gears push[/]: the server builds the Worker with it, and [bold]gears pull[/] brings back its reference.");
        console.MarkupLine("For an outside system's credentials, calls and storage, start a connector instead: [bold]gears connectors new[/].");
        return 0;
    }

    /// <summary>
    /// <c>gears connectors new</c>: writes a connector from the server's <c>gears-connector</c>
    /// template into the clone's <c>nodes/{name}</c>, with the parts <paramref name="options"/> ask for.
    /// </summary>
    /// <param name="directory">A folder in the clone.</param>
    /// <param name="name">The connector's name, like a namespace.</param>
    /// <param name="options">Its parts.</param>
    /// <param name="cancel">A token to cancel the command.</param>
    public async Task<int> ConnectorsNewAsync(string directory, string name, ConnectorOptions options, CancellationToken cancel = default)
    {
        var files = await WriteTemplateAsync(directory, name, (client, project) => client.ConnectorTemplateAsync(project, name, options, cancel), cancel);
        console.MarkupLine($"[green]Created[/] the connector nodes/{Markup.Escape(name)}:");
        var table = new Table().AddColumns("Part", "Where");
        void Part(string folder, string what)
        {
            if (files.Any(f => f.Path.StartsWith(folder, StringComparison.Ordinal)))
                table.AddRow(what, Markup.Escape(folder));
        }
        Part("Connector.cs", "Its name and key");
        Part("Authentication/", "Its credentials shape, sign-in and Test");
        Part("Functions/", "Its calls to the service");
        Part("Storage/", "A storage kind (a drive in the File Explorer)");
        Part("Options/", "A pick list for settings");
        Part("Nodes/", "Node types");
        Part($"{name}.Tests/", "Its tests (gears build runs them)");
        console.Write(table);
        console.MarkupLine("Its README says what each part does. Commit it, then run [bold]gears push[/]: the server builds the Worker and the app with it.");
        return 0;
    }

    /// <summary><c>gears connectors list</c>: the connectors an environment can use, and what each brings.</summary>
    /// <param name="directory">A folder in the clone.</param>
    /// <param name="environment">The environment.</param>
    /// <param name="cancel">A token to cancel the command.</param>
    public async Task<int> ConnectorsListAsync(string directory, string environment, CancellationToken cancel = default)
    {
        var (_, client, project) = await OpenAsync(directory, cancel);
        using (client)
        {
            var known = await client.ConnectorsAsync(project, environment, cancel);
            var connectors = known.GetProperty("connectors").EnumerateArray().ToList();
            if (connectors.Count == 0)
            {
                console.MarkupLine($"{Markup.Escape(environment)} has no connectors: start one with [bold]gears connectors new[/].");
                return 0;
            }
            var table = new Table().AddColumns("Key", "Name", "Version", "From", "Credentials", "Storages", "Options", "Node types");
            static string List(JsonElement connector, string property, string? key = null)
                => string.Join(", ", connector.GetProperty(property).EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetProperty(key!).GetString()));
            foreach (var c in connectors)
                table.AddRow(Markup.Escape(c.GetProperty("key").GetString() ?? ""), Markup.Escape(c.GetProperty("name").GetString() ?? ""),
                    Markup.Escape(c.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : ""),
                    c.TryGetProperty("shipped", out var shipped) && shipped.GetBoolean() ? "Gears"
                        : c.TryGetProperty("installed", out var installed) && installed.ValueKind == JsonValueKind.True ? "installed" : "the project",
                    Markup.Escape(List(c, "credentials", "key")), Markup.Escape(List(c, "storages", "kind")),
                    Markup.Escape(List(c, "options")), Markup.Escape(List(c, "nodeTypes")));
            console.Write(table);
            return 0;
        }
    }

    // Writes a template's files into the clone's nodes/{name}, which must be empty or not there.
    private async Task<List<SourceFile>> WriteTemplateAsync(string directory, string name, Func<GearsClient, string, Task<NodeTemplate>> fetch, CancellationToken cancel)
    {
        var repo = await LocalRepository.FindAsync(directory, cancel)
            ?? throw new CliException("Run this inside a clone (gears clone): a node project or connector lives in the project's nodes/ folder.");
        var (server, project) = (await repo.ServerAsync(cancel), await repo.ProjectAsync(cancel));
        if (server is null || project is null)
            throw new CliException("This clone doesn't say which Gears project it's from. Clone it again with gears clone.");
        var folder = Path.GetFullPath(Path.Combine(repo.Root, "nodes", name));
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new CliException($"nodes/{name} exists and isn't empty.");
        using var client = Client(server);
        var template = await fetch(client, project);
        foreach (var file in template.Files)
        {
            var path = Path.GetFullPath(Path.Combine(folder, file.Path));
            // The server names the files; none of them goes outside the folder.
            if (!path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new CliException($"The template has a file outside the project: {file.Path}.");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, file.Content, cancel);
        }
        return template.Files;
    }

    // ---- Helpers ----

    private async Task<BuildRun> FollowAsync(GearsClient client, string project, BuildRun run, CancellationToken cancel)
    {
        var printed = 0;
        while (true)
        {
            run = await client.BuildRunAsync(project, run.Id, cancel);
            var log = run.Log ?? "";
            if (log.Length > printed)
            {
                foreach (var line in log[printed..].TrimEnd().Split('\n'))
                    console.WriteLine("  " + line.TrimEnd('\r'));
                printed = log.Length;
            }
            if (run.Status is not ("Queued" or "Running"))
                break;
            await Task.Delay(1000, cancel);
        }
        var color = run.Status switch { "Succeeded" => "green", "Warning" => "yellow", _ => "red" };
        console.MarkupLine($"[{color}]{run.Status}[/]{(run.Commit is null ? "" : $" at {run.Commit[..7]}")}.");
        return run;
    }

    private void WriteChanges(List<ModelChange> changes)
    {
        if (changes.Count == 0)
        {
            console.MarkupLine("No model changes.");
            return;
        }
        var table = new Table().AddColumns("Risk", "What", "Change");
        foreach (var change in changes)
        {
            var color = change.Risk switch { "Safe" => "green", "Risky" => "yellow", _ => "red" };
            table.AddRow($"[{color}]{change.Risk}[/]", Markup.Escape(change.Target), Markup.Escape(change.Description));
        }
        console.Write(table);
    }

    private async Task<(LocalRepository Repo, GearsClient Client, string Project)> OpenAsync(string directory, CancellationToken cancel)
    {
        var repo = await LocalRepository.FindAsync(directory, cancel) ?? throw new CliException("This isn't a git repository. Run gears clone first.");
        var server = await repo.ServerAsync(cancel);
        var project = await repo.ProjectAsync(cancel);
        if (server is null || project is null)
            throw new CliException("This repository wasn't cloned with gears clone (it has no gears.server/gears.project).");
        return (repo, Client(server), project);
    }

    private string ServerOrDefault(string? server)
        => server is not null ? CliConfig.Normalize(server)
            : _config.DefaultServer ?? throw new CliException("Sign in first: gears login --server <url>.");

    private GearsClient Client(string? server)
    {
        server = ServerOrDefault(server);
        if (!_config.Servers.TryGetValue(server, out var credential))
            throw new CliException($"You aren't signed in to {server}. Run gears login --server {server}.");
        return _clientFactory(new Uri(server + "/"), credential.Token);
    }
}
