using Microsoft.AspNetCore.Http.Features;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using Ternary.Gears.Server.Auth;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Server.Endpoints;

/// <summary>The start of a CSV file and how to read it.</summary>
/// <param name="Text">The file's text, or its start.</param>
/// <param name="Truncated">Whether <paramref name="Text"/> is only the start, so its last line may be cut off.</param>
/// <param name="Csv">How the data source reads it.</param>
public sealed record CsvPreviewRequest(string Text, bool Truncated, CsvSettings Csv);

/// <summary>A database to test: a connection string, or the Vault secret holding the environment's.</summary>
/// <param name="Provider">The database's provider.</param>
/// <param name="ConnectionString">The connection string to try; <see langword="null"/> uses <paramref name="Secret"/>'s value.</param>
/// <param name="Secret">The Vault secret with the environment's connection string (or its connector's settings).</param>
/// <param name="Connector">The database kind of the connector that resolves it; null for a connection string.</param>
/// <param name="Settings">The connector's settings to try; null uses <paramref name="Secret"/>'s.</param>
/// <param name="Credential">The credential the connector signs in with.</param>
public sealed record ConnectionTestRequest(DataSourceProvider Provider, string? ConnectionString, string? Secret, string? Connector = null,
    System.Text.Json.Nodes.JsonObject? Settings = null, string? Credential = null);

/// <summary>Tables of a database to read into models, and what they must be named apart from.</summary>
/// <param name="Provider">The database's provider.</param>
/// <param name="ConnectionString">The connection string; <see langword="null"/> uses <paramref name="Secret"/>'s value.</param>
/// <param name="Secret">The Vault secret with the environment's connection string.</param>
/// <param name="Tables">The tables and views to read.</param>
/// <param name="Taken">Model and dataset names already used (the draft's).</param>
/// <param name="Existing">The data source's models already read, which foreign keys can point to.</param>
/// <param name="Connector">The database kind of the connector that resolves it; null for a connection string.</param>
/// <param name="Settings">The connector's settings to try; null uses <paramref name="Secret"/>'s.</param>
/// <param name="Credential">The credential the connector signs in with.</param>
public sealed record SchemaModelsRequest(DataSourceProvider Provider, string? ConnectionString, string? Secret, IReadOnlyList<Modeling.Import.SchemaTableName>? Tables,
    IReadOnlyList<string>? Taken, IReadOnlyList<Modeling.Import.SchemaModel>? Existing, string? Connector = null,
    System.Text.Json.Nodes.JsonObject? Settings = null, string? Credential = null);

/// <summary>A database's models (perhaps a draft's), to compare with its live schema.</summary>
/// <param name="Provider">The database's provider.</param>
/// <param name="ConnectionString">The connection string; <see langword="null"/> uses <paramref name="Secret"/>'s value.</param>
/// <param name="Secret">The Vault secret with the environment's connection string.</param>
/// <param name="Models">The data source's models.</param>
/// <param name="Connector">The database kind of the connector that resolves it; null for a connection string.</param>
/// <param name="Settings">The connector's settings to try; null uses <paramref name="Secret"/>'s.</param>
/// <param name="Credential">The credential the connector signs in with.</param>
public sealed record SchemaCheckRequest(DataSourceProvider Provider, string? ConnectionString, string? Secret, IReadOnlyList<RecordModel>? Models,
    string? Connector = null, System.Text.Json.Nodes.JsonObject? Settings = null, string? Credential = null);

/// <summary>A connector-resolved database's settings in an environment's Vault.</summary>
/// <param name="Connector">The database kind.</param>
/// <param name="Settings">Its settings.</param>
/// <param name="Description">The Vault secret's description.</param>
public sealed record DatabaseLocationRequest(string Connector, System.Text.Json.Nodes.JsonObject? Settings, string? Description);

/// <summary>What an environment's Vault holds for a Database Data Source: a connector's settings, or not (a connection string, or nothing).</summary>
/// <param name="Secret">The Vault secret.</param>
/// <param name="Connector">The database kind its settings are for; null when they aren't a connector's.</param>
/// <param name="Settings">Its settings; empty when they aren't a connector's.</param>
public sealed record DatabaseLocationView(string Secret, string? Connector, System.Text.Json.Nodes.JsonObject Settings);

internal static class DataSourceEndpoints
{
    /// <summary>
    /// External data sources: <c>/api/projects/{id}/data-sources/preview</c> reads a CSV file's
    /// columns and first rows, and <c>…/data-sources/preview-xlsx</c> a workbook's sheets (the request
    /// body, its header row in <c>?headerRow=</c>) (Builders, for the wizard); <c>…/environments/{kind}/data-source-files</c>
    /// lists an environment's files (anyone on the project) and takes a data source's file
    /// (Builders: the request body, its name in <c>?fileName=</c>); <c>…/environments/{kind}/data-source-loads</c>
    /// are the builder's own loads of those files into memory (list, load, rows, unload), and the
    /// Query Builder's queries on them (<c>…/{source}/schema</c>, <c>…/{source}/query</c>). A
    /// workbook's load holds a model per sheet: <c>?model=</c> says which.
    /// <c>…/environments/{kind}/data-sources/test-connection</c> tries a Database Data Source's
    /// connection, <c>…/data-sources/schema</c> lists its tables and views, and
    /// <c>…/data-sources/schema/models</c> reads models for those picked, and
    /// <c>…/data-sources/schema/check</c> compares a data source's models with the live schema (Builders).
    /// </summary>
    public static RouteGroupBuilder MapDataSourceEndpoints(this RouteGroupBuilder api)
    {
        var project = api.MapGroup("/projects/{id}").RequireAuthorization();

        project.MapPost("/data-sources/preview", (string id, CsvPreviewRequest request, ProjectService projects, HttpContext context) =>
        {
            Access(projects, context, id, ProjectRole.Builder);
            return Results.Ok(CsvPreview.Read(request.Text, request.Csv ?? new(), truncated: request.Truncated));
        });

        project.MapPost("/data-sources/preview-xlsx", async (string id, int? headerRow, ProjectService projects, HttpContext context, CancellationToken token) =>
        {
            Access(projects, context, id, ProjectRole.Builder);
            using var body = await Body(context, token);
            return Results.Ok(XlsxPreview.Read(body, new XlsxSettings { HeaderRow = headerRow ?? 1 }));
        });

        // Models made from a file, for the Model Builder's review (nothing is saved): CSV text (its
        // separator worked out unless given; "tab" for a tab), a workbook's sheets, JSON, YAML or DBML.
        project.MapPost("/models/parse", async (string id, string? format, string? fileName, string? separator, bool? header, int? headerRow,
            ProjectService projects, HttpContext context, CancellationToken token) =>
        {
            Access(projects, context, id, ProjectRole.Builder);
            using var body = await Body(context, token);
            return (format ?? "csv").ToLowerInvariant() switch
            {
                "csv" => Results.Ok(Modeling.Import.ModelImport.FromCsv(System.Text.Encoding.UTF8.GetString(body.ToArray()), fileName ?? "Imported",
                    separator == "tab" ? "	" : separator, header ?? true)),
                "xlsx" => Results.Ok(Modeling.Import.ModelImport.FromXlsx(body, headerRow ?? 1)),
                "json" => Results.Ok(Modeling.Import.ModelImport.FromJson(System.Text.Encoding.UTF8.GetString(body.ToArray()), fileName ?? "Imported")),
                "dbml" => Results.Ok(Modeling.Import.ModelImport.FromDbml(System.Text.Encoding.UTF8.GetString(body.ToArray()))),
                "yaml" or "yml" => Results.Ok(Modeling.Import.ModelImport.FromYaml(System.Text.Encoding.UTF8.GetString(body.ToArray()), fileName ?? "Imported")),
                _ => throw new GearsException(GearsError.Validation, $"Models can't be read from {format} files yet.")
            };
        });

        var files = project.MapGroup("/environments/{kind}/data-source-files");

        files.MapGet("", (string id, string kind, ProjectService projects, DataSourceFiles stored, HttpContext context) =>
            Results.Ok(stored.List(Access(projects, context, id, ProjectRole.Viewer).Project, Kind(kind))));

        files.MapPut("/{source}", async (string id, string kind, string source, string? fileName, ProjectService projects, DatabaseService databases,
            Ternary.Gears.Automation.FileEventOutbox outbox, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            using var body = await Body(context, token);
            var (file, run) = await databases.UploadFileAsync(access.Project, context.CurrentUser(), Kind(kind), source, fileName ?? string.Empty, body.ToArray(), token);
            // File arrived: its event waits in the catalog's outbox, read now.
            outbox.Nudge();
            return Results.Ok(new { file, run = run is null ? null : BuildRunDto.From(run, false) });
        });

        // A Database Data Source's connection, tried from Gears' server: the wizard's before it's
        // saved, or the environment's from its Vault (Builders, who can read the Vault anyway).
        project.MapPost("/environments/{kind}/data-sources/test-connection", async (string id, string kind, ConnectionTestRequest request,
            ProjectService projects, ProjectVault vault, Connectors.DatabaseResolver resolver, Querying.QueryRunner runner, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var connection = await ConnectionAsync(access, kind, vault, resolver, request.Provider, request.ConnectionString, request.Secret, request.Connector,
                request.Settings, request.Credential, token);
            return Results.Ok(await runner.TestConnectionAsync(request.Provider, connection, token));
        });

        // A database's tables and views, then models for those picked (Builders; nothing is saved:
        // the models go to the Models draft). Read live from the environment's connection.
        project.MapPost("/environments/{kind}/data-sources/schema", async (string id, string kind, ConnectionTestRequest request,
            ProjectService projects, ProjectVault vault, Connectors.DatabaseResolver resolver, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var connection = await ConnectionAsync(access, kind, vault, resolver, request.Provider, request.ConnectionString, request.Secret, request.Connector,
                request.Settings, request.Credential, token);
            return Results.Ok(await Task.Run(() => Modeling.Import.DatabaseSchemaReader.Tables(request.Provider, connection), token));
        });

        project.MapPost("/environments/{kind}/data-sources/schema/models", async (string id, string kind, SchemaModelsRequest request,
            ProjectService projects, ProjectVault vault, Connectors.DatabaseResolver resolver, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var connection = await ConnectionAsync(access, kind, vault, resolver, request.Provider, request.ConnectionString, request.Secret, request.Connector,
                request.Settings, request.Credential, token);
            return Results.Ok(await Task.Run(() => Modeling.Import.DatabaseSchemaReader.Models(request.Provider, connection, request.Tables ?? [],
                request.Taken, request.Existing), token));
        });

        // Check again: the models compared with the live schema, and updated (nothing is saved).
        project.MapPost("/environments/{kind}/data-sources/schema/check", async (string id, string kind, SchemaCheckRequest request,
            ProjectService projects, ProjectVault vault, Connectors.DatabaseResolver resolver, HttpContext context, CancellationToken token) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            var connection = await ConnectionAsync(access, kind, vault, resolver, request.Provider, request.ConnectionString, request.Secret, request.Connector,
                request.Settings, request.Credential, token);
            return Results.Ok(await Task.Run(() => Modeling.Import.DatabaseSchemaReader.Check(request.Provider, connection, request.Models ?? []), token));
        });

        // A connector-resolved database's settings in the environment's Vault: read (none of them is a
        // secret: the credential holds those) and saved (Builders).
        project.MapGet("/environments/{kind}/data-sources/connection/{secret}", (string id, string kind, string secret, ProjectService projects,
            ProjectVault vault, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            string? value;
            try
            {
                value = vault.Reveal(access.Project, Kind(kind), secret);
            }
            catch (GearsException e) when (e.Error == GearsError.NotFound)
            {
                value = null;
            }
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(Connectors.DatabaseLocation.Read(value) is { } location
                ? new DatabaseLocationView(secret, location.Kind, location.Settings)
                : new DatabaseLocationView(secret, null, []));
        });

        project.MapPut("/environments/{kind}/data-sources/connection/{secret}", (string id, string kind, string secret, DatabaseLocationRequest request,
            ProjectService projects, ProjectVault vault, Connectors.DatabaseResolver resolver, HttpContext context) =>
        {
            var access = Access(projects, context, id, ProjectRole.Builder);
            if (!Connectors.DatabaseLocation.IsKind(request.Connector?.Trim()))
                throw new GearsException(GearsError.Validation, "Name the connector's database kind.");
            var settings = request.Settings ?? [];
            vault.Set(access.Project, context.CurrentUser(), Kind(kind), secret, request.Description, Connectors.DatabaseLocation.Write(request.Connector.Trim(), settings));
            resolver.Forget();
            return Results.Ok(new DatabaseLocationView(secret, request.Connector.Trim(), settings));
        });

        var loads = project.MapGroup("/environments/{kind}/data-source-loads");

        loads.MapGet("", (string id, string kind, ProjectService projects, DataSourceLoads loaded, HttpContext context) =>
            Results.Ok(loaded.List(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), Kind(kind))));

        // A builder's load reads with the saved Converters; the request's models (perhaps a draft) say which each property uses.
        loads.MapPost("", async (string id, string kind, DataSourceLoadRequest request, ProjectService projects, DataSourceLoads loaded, ProjectWorkspace workspace,
            HttpContext context, CancellationToken token) =>
        {
            var project = Access(projects, context, id, ProjectRole.Builder).Project;
            var converters = workspace.Exists(project) ? Converters.ConverterSettings.Read(workspace.Root(project)) : null;
            return Results.Ok(await loaded.LoadAsync(project, context.CurrentUser(), Kind(kind), request, converters, token));
        });

        loads.MapGet("/{source}/rows", (string id, string kind, string source, string? model, int? skip, int? take, ProjectService projects,
            DataSourceLoads loaded, HttpContext context) =>
            Results.Ok(loaded.Rows(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), Kind(kind), source, model,
                skip ?? 0, take ?? 50)));

        loads.MapGet("/{source}/schema", (string id, string kind, string source, string? model, ProjectService projects, DataSourceLoads loaded,
            HttpContext context) =>
        {
            var schema = loaded.Schema(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), Kind(kind), source, model);
            return Results.Ok(new
            {
                schema.Name,
                fields = schema.Fields.Select(f => new { f.Name, f.Type, f.Nullable, operators = QueryValues.OperatorsFor(f.Type) })
            });
        });

        loads.MapPost("/{source}/query", (string id, string kind, string source, string? model, QueryModel query, ProjectService projects,
            DataSourceLoads loaded, HttpContext context) =>
            Results.Ok(loaded.Query(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), Kind(kind), source, model, query)));

        loads.MapDelete("/{source}", (string id, string kind, string source, ProjectService projects, DataSourceLoads loaded, HttpContext context) =>
        {
            loaded.Unload(Access(projects, context, id, ProjectRole.Builder).Project, context.CurrentUser(), Kind(kind), source);
            return Results.NoContent();
        });

        return api;
    }

    /// <summary>A Database Data Source's connection string: the one given, or the environment's value of the Vault secret.</summary>
    /// <summary>
    /// The connection to use: the one given, a connector's settings resolved, or the environment's
    /// from its Vault (a connection string, or its connector's settings, resolved).
    /// </summary>
    private static async Task<string> ConnectionAsync(ProjectAccess access, string kind, ProjectVault vault, Connectors.DatabaseResolver resolver,
        DataSourceProvider provider, string? connection, string? secret, string? connector, System.Text.Json.Nodes.JsonObject? settings, string? credential,
        CancellationToken token)
    {
        if (!ExternalDataSources.DatabaseProviders.Contains(provider))
            throw new GearsException(GearsError.Validation, $"Gears connects to {ExternalDataSources.ProviderNames} databases, not {ExternalDataSources.ProviderName(provider)}.");
        if (!string.IsNullOrWhiteSpace(connector))
        {
            if (settings is not null)
                return (await resolver.ConnectAsync(access.Project, Kind(kind), provider, connector.Trim(), settings, credential, token: token)).ConnectionString;
            if (string.IsNullOrWhiteSpace(secret))
                throw new GearsException(GearsError.Validation, "Fill in the connection's settings.");
            Exists(access, kind, vault, secret);
            var database = new DatabaseConnection { Provider = provider, Secret = secret.Trim(), Connector = connector.Trim(), Credential = credential };
            return (await resolver.ResolveAsync(access.Project, Kind(kind), "The data source", database, token: token)).ConnectionString;
        }
        if (!string.IsNullOrWhiteSpace(connection))
            return connection;
        if (string.IsNullOrWhiteSpace(secret))
            throw new GearsException(GearsError.Validation, "Enter the connection string.");
        Exists(access, kind, vault, secret);
        return (await resolver.ResolveAsync(access.Project, Kind(kind), "The data source", new DatabaseConnection { Provider = provider, Secret = secret.Trim() },
            token: token)).ConnectionString;
    }

    // A secret the environment's Vault doesn't have at all is not found (404), as the Vault's own
    // endpoints say; one without a value yet is for the resolver to explain (400).
    private static void Exists(ProjectAccess access, string kind, ProjectVault vault, string secret)
        => _ = vault.Reveal(access.Project, Kind(kind), secret.Trim());

    /// <summary>The request body (a file), up to <see cref="DataSourceFiles.MaxBytes"/>.</summary>
    private static async Task<MemoryStream> Body(HttpContext context, CancellationToken token)
    {
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = DataSourceFiles.MaxBytes;
        var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body, token);
        body.Position = 0;
        return body;
    }

    private static ProjectAccess Access(ProjectService projects, HttpContext context, string id, ProjectRole minimum)
        => projects.Get(context.CurrentUser(), Key.TryParse(id, out var key) ? key : throw new GearsException(GearsError.NotFound, "No such project."), minimum);

    private static EnvironmentSlug Kind(string kind)
        => EnvironmentSlug.TryParse(kind, out var value)
            ? value
            : throw new GearsException(GearsError.NotFound, $"No environment {kind}.");
}
