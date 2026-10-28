namespace Ternary.Gears.Workspaces;

/// <summary>Where project repositories live and what generated projects build with. Section <c>Gears:Workspaces</c>.</summary>
public sealed class WorkspaceOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Gears:Workspaces";

    /// <summary>The folder holding one git repository per project (by slug).</summary>
    public string RepositoriesPath { get; set; } = Path.Combine("data", "repos");

    /// <summary>The folder for file-based environment databases (SQLite, LiteDB), by project slug.</summary>
    public string EnvironmentsPath { get; set; } = Path.Combine("data", "environments");

    /// <summary>The folder holding the <c>dotnet new</c> templates (<c>gears-solution</c>, …).</summary>
    public string TemplatesPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "templates");

    /// <summary>
    /// The NuGet feed with the Ternary.Data packages: a folder (see <c>build/pack-local.ps1</c>) or
    /// a URL. Generated projects get it in their <c>nuget.config</c>.
    /// </summary>
    public string PackageFeed { get; set; } = "https://api.nuget.org/v3/index.json";

    /// <summary>The Ternary.Data version generated projects use. Empty: the newest in <see cref="PackageFeed"/> when it's a folder.</summary>
    public string? TernaryDataVersion { get; set; }

    /// <summary>The <c>dotnet</c> executable.</summary>
    public string Dotnet { get; set; } = "dotnet";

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
