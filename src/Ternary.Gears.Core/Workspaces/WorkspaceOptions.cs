namespace Ternary.Gears.Workspaces;

/// <summary>Where project repositories live and what generated projects build with. Section <c>Gears:Workspaces</c>.</summary>
public sealed class WorkspaceOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Gears:Workspaces";

    /// <summary>The folder holding one git repository per project (by slug).</summary>
    public string RepositoriesPath { get; set; } = Path.Combine("data", "repos");

    /// <summary>
    /// The folder for the files uploaded to external data sources, by project slug, environment and
    /// data source: Gears keeps the copy it writes into each Project Database (and writes again after
    /// a recreate).
    /// </summary>
    public string FilesPath { get; set; } = Path.Combine("data", "files");

    /// <summary>The folder for file-based environment databases (SQLite, LiteDB), by project slug.</summary>
    public string EnvironmentsPath { get; set; } = Path.Combine("data", "environments");

    /// <summary>
    /// The folder for each environment's checkout of its pinned commit (a git worktree), by project
    /// slug and environment: what Testing and Production build and run from.
    /// </summary>
    public string DeploymentsPath { get; set; } = Path.Combine("data", "deployments");

    /// <summary>
    /// The folder for the apps Gears runs, by project slug and environment: each start copies the
    /// built API host here and runs the copy, so later builds aren't blocked by a running app.
    /// </summary>
    public string HostsPath { get; set; } = Path.Combine("data", "hosts");

    /// <summary>
    /// The folder for the Workers Gears generates, by project slug and environment: each is
    /// written outside the repository and built with the node packages at the environment's commit.
    /// </summary>
    public string WorkersPath { get; set; } = Path.Combine("data", "workers");

    /// <summary>
    /// The folder for the connectors an administrator installed for the whole install (Connectors
    /// C5): each version's package and the assemblies the server loads it from, by id and version.
    /// </summary>
    public string ConnectorsPath { get; set; } = Path.Combine("data", "connectors");

    /// <summary>How long a starting app may take to answer before the start fails.</summary>
    public TimeSpan AppStartTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The folder holding the <c>dotnet new</c> templates (<c>gears-solution</c>, …).</summary>
    public string TemplatesPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "templates");

    /// <summary>
    /// The NuGet feed generated projects take <c>Ternary.*</c> packages from: a folder (the Docker
    /// image's <c>/app/packages</c>, or <c>build/pack-local.ps1</c>'s) or a URL. It must have
    /// Ternary.Gears.Core and the Ternary.Data packages at <see cref="TernaryDataVersion"/>.
    /// Generated projects get it in their <c>nuget.config</c>.
    /// </summary>
    public string PackageFeed { get; set; } = "https://api.nuget.org/v3/index.json";

    /// <summary>
    /// The Ternary.Data version generated projects use. Empty (the default): the one this Gears was
    /// built with, <c>TernaryDataVersion</c> in its <c>Directory.Packages.props</c>. The feed must
    /// have Ternary.Gears.Core at the same version.
    /// </summary>
    public string? TernaryDataVersion { get; set; }

    /// <summary>The <c>dotnet</c> executable.</summary>
    public string Dotnet { get; set; } = "dotnet";

    /// <summary>
    /// The most MSBuild workers one of Gears' builds, tests or packs uses (<c>-maxCpuCount</c>); 0
    /// for MSBuild's own choice (one per processor). Several builds can run at once (projects,
    /// environments), so each is kept to a few.
    /// </summary>
    public int BuildCpuCount { get; set; } = 4;

    /// <summary>The <c>git</c> executable.</summary>
    public string Git { get; set; } = "git";

    /// <summary>The longest any one build or database command may run.</summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromMinutes(10);
}

/// <summary>Protects secrets at rest, such as environment connection strings. The server implements it with ASP.NET Data Protection.</summary>
public interface ISecretProtector
{
    /// <summary>Encrypts <paramref name="plain"/>.</summary>
    string Protect(string plain);

    /// <summary>Decrypts what <see cref="Protect"/> produced.</summary>
    string Unprotect(string protectedText);
}
