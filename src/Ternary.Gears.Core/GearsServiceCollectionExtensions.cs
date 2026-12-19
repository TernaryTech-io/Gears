using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Ternary.Data;
using Ternary.Gears.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Projects;
using Ternary.Gears.Querying;
using Ternary.Gears.Records;
using Ternary.Gears.Setup;
using Ternary.Gears.Users;
using Ternary.Gears.Modeling;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears;

/// <summary>Registers the Gears domain services.</summary>
public static class GearsServiceCollectionExtensions
{
    /// <summary>The <c>TernaryData:DataSources</c> entry that configures the Gears database.</summary>
    public const string DatabaseName = "Gears";

    /// <summary>
    /// Registers the Gears database (<c>TernaryData:DataSources:Gears</c>), licensing
    /// (<c>Gears:Licensing</c>) and the domain services.
    /// </summary>
    public static IServiceCollection AddGearsCore(this IServiceCollection services, IConfiguration configuration)
        => services.AddGearsCore(DependenctInjectionExtentions.ReadSettings(configuration, DatabaseName),
            configuration.GetSection(LicensingOptions.Section), configuration.GetSection(WorkspaceOptions.Section));

    /// <summary>
    /// Registers the Gears database on <paramref name="database"/>, licensing from <paramref name="licensing"/>,
    /// project workspaces from <paramref name="workspaces"/>, and the domain services. The host registers
    /// <see cref="ISecretProtector"/>.
    /// </summary>
    public static IServiceCollection AddGearsCore(this IServiceCollection services, DatabaseSettings database, IConfiguration licensing, IConfiguration? workspaces = null)
    {
        services.AddGearsDatabase(database);
        services.AddOptions<LicensingOptions>().Bind(licensing);
        var workspaceOptions = services.AddOptions<WorkspaceOptions>();
        if (workspaces is not null)
            workspaceOptions.Bind(workspaces);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IPasswordHasher<GearsUser>, PasswordHasher<GearsUser>>();

        var mode = licensing.GetValue<LicensingMode?>(nameof(LicensingOptions.Mode)) ?? LicensingMode.Platform;
        if (mode == LicensingMode.Dev)
        {
            services.TryAddSingleton(_ => new DevLicenseKey(licensing.GetValue<string?>(nameof(LicensingOptions.DevKeyPath))));
            services.TryAddSingleton<DevLicensingClient>();
            services.TryAddSingleton<ILicensingClient>(sp => sp.GetRequiredService<DevLicensingClient>());
        }
        else
        {
            services.AddHttpClient<ILicensingClient, PlatformLicensingClient>();
        }

        services.TryAddSingleton<LicenseService>();
        services.TryAddSingleton<SetupService>();
        services.TryAddSingleton<UserService>();
        services.TryAddSingleton<SignInLog>();
        services.TryAddSingleton<SessionService>();
        services.TryAddSingleton<IdentityProviderService>();
        services.TryAddSingleton<GroupMappingService>();
        services.TryAddSingleton<GroupMigration>();
        services.TryAddSingleton<ScimService>();
        services.TryAddSingleton<SecondFactorService>();
        services.TryAddSingleton<ExternalSignIn>();
        services.TryAddSingleton<AccessTokenService>();
        services.TryAddSingleton<ProjectService>();
        services.TryAddSingleton<GroupService>();
        services.TryAddSingleton<ProjectWorkspace>();
        services.TryAddSingleton<BuildQueue>();
        services.TryAddSingleton<EnvironmentService>();
        services.TryAddSingleton<ModelService>();
        services.TryAddSingleton<Views.ViewCleanup>();
        services.TryAddSingleton<Views.AppBuilderService>();
        services.TryAddSingleton<ApiBuilder.ApiBuilderService>();
        services.TryAddSingleton<ApiBuilder.ModelAccessService>();
        services.TryAddSingleton<Files.FileCategoryService>();
        services.TryAddSingleton<Files.FileGrantService>();
        services.TryAddSingleton<Files.FileExplorer>();
        services.TryAddSingleton<ApiBuilder.ApiKeyService>();
        services.TryAddSingleton<ApiDocs.ApiDocsService>();
        services.TryAddSingleton<ApiBuilder.ApiAccess>();
        services.TryAddSingleton<Converters.ConverterService>();
        services.TryAddSingleton<Pages.PageDataService>();
        services.TryAddSingleton<Pages.PageFileService>();
        services.TryAddSingleton<Pages.PageService>();
        services.TryAddSingleton<Pages.ModuleService>();
        services.TryAddSingleton<PromotionService>();
        services.TryAddSingleton<Files.ProjectFiles>();
        services.TryAddSingleton<Vault.VaultKeys>();
        services.TryAddSingleton<Vault.ProjectVault>();
        services.TryAddSingleton<Mail.MailServers>();
        services.TryAddSingleton<DataSourceFiles>();
        services.TryAddSingleton<DataSourceLoads>();
        services.TryAddSingleton<DatabaseService>();
        services.TryAddSingleton<Hosting.ProjectWorkers>();
        services.TryAddSingleton<Hosting.NodeCatalogs>();
        services.TryAddSingleton<Automation.PipelineService>();
        services.TryAddSingleton<Automation.ModelLibraries>();
        services.TryAddSingleton<Automation.StepRunner>();
        services.TryAddSingleton<Automation.PipelineRuns>();
        services.TryAddSingleton<Automation.AutomationTriggers>();
        services.TryAddSingleton<Automation.NodeHost>();
        services.TryAddSingleton<Connectors.InstalledConnectors>();
        services.TryAddSingleton<Connectors.ServerConnectors>();
        services.TryAddSingleton<Connectors.ProjectConnectors>();
        services.TryAddSingleton<Connectors.OAuth2Connections>();
        services.TryAddSingleton<Connectors.DatabaseResolver>();
        services.AddHttpClient(Connectors.OAuth2.ClientName, client => client.Timeout = TimeSpan.FromSeconds(100));
        services.TryAddSingleton<Files.ProjectStorages>();
        services.TryAddSingleton<Files.EnvironmentCatalogs>();
        services.TryAddSingleton<Files.FileShareService>();
        services.TryAddSingleton<Files.StorageScans>();
        services.TryAddSingleton<Files.FileTypes>();
        // The HTTP request node's calls, from workflows and Execute step (its timeout is the node's own).
        services.AddHttpClient(Pipelines.Standard.HttpRequestNode.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.TryAddSingleton<Automation.WorkflowService>();
        services.TryAddSingleton<Automation.WorkflowRunner>();
        services.TryAddSingleton<Automation.WebHooks>();
        services.TryAddSingleton<Automation.AutomationEvents>();
        services.TryAddSingleton<Automation.FileEventOutbox>();
        services.TryAddSingleton<Files.StorageCleanups>();
        services.TryAddSingleton<Hosting.AppHostManager>();
        services.TryAddSingleton<QueryRunner>();
        services.TryAddSingleton<QueryService>();
        services.TryAddSingleton<DatabaseReads>();
        services.TryAddSingleton<SavedQueryService>();
        services.TryAddSingleton<Sharing.ProjectExport>();
        services.TryAddSingleton<Sharing.ProjectImport>();
        services.TryAddSingleton<Sharing.PackageFeeds>();
        services.TryAddSingleton<Sharing.NodePackageSources>();
        services.AddHttpClient(Sharing.PackageFeeds.ClientName, client => client.Timeout = TimeSpan.FromMinutes(2));
        services.TryAddSingleton<Ai.GearsAi>();
        services.TryAddSingleton<Ai.AiDrafts>();
        services.TryAddSingleton<Ai.AiChecker>();
        services.TryAddSingleton<Ai.AiToolset>();
        services.TryAddSingleton<Ai.AiTurns>();
        services.TryAddSingleton<Ai.AiTurnLog>();
        services.TryAddSingleton<Ai.AiBuilds>();
        services.TryAddSingleton<Ai.AiPlans>();
        services.TryAddSingleton<Ai.AiNotes>();
        services.TryAddSingleton<Ai.AiSamples>();
        services.AddSingleton<Modeling.IDevelopmentBuilt>(sp => sp.GetRequiredService<Ai.AiSamples>());
        // The SDKs keep their own timeouts (10 minutes a request); the client's mustn't cut them short.
        services.AddHttpClient(Ai.GearsAi.ClientName, client => client.Timeout = System.Threading.Timeout.InfiniteTimeSpan);
        return services;
    }
}
