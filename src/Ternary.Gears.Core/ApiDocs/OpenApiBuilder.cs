using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using Ternary.Data.Conversion.Extensions;
using Ternary.Gears.ApiBuilder;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.ApiDocs;

/// <summary>
/// What an environment's API documentation is built from: the project, the environment and its
/// release, the commit's model and the API Builder's settings (<see cref="ApiSettings.Endpoints"/>).
/// </summary>
/// <param name="Project">The project's name.</param>
/// <param name="Environment">The environment's slug: the API is at <c>/{environment}/api</c>.</param>
/// <param name="EnvironmentName">The environment's name, as people see it.</param>
/// <param name="Version">The environment's release (<c>v12</c>), or the commit's first characters before it has one.</param>
/// <param name="Document">The commit's model (with its External Data Sources).</param>
/// <param name="Endpoints">Every model with what service keys may do with it.</param>
/// <remarks>
/// The commit isn't written into the document (Gears keeps it beside it), so a commit that doesn't
/// change the API, such as a page's, gives the same document.
/// </remarks>
public sealed record ApiDocsSource(string Project, string Environment, string EnvironmentName, string Version,
    ModelDocument Document, IReadOnlyList<ApiEndpoint> Endpoints);

/// <summary>
/// Builds an environment's API documentation, an OpenAPI 3.1 document (API documentation plan,
/// step 1). It covers what a service key may do, as the API Builder allows it: a model left out
/// isn't in it, an operation turned off isn't, and an External Data Source's models are only read.
/// Routes and responses follow Ternary.Data.Api's <c>DynamicController</c> and Gears' proxy
/// (<see cref="ApiCall"/>, <see cref="ApiAccess"/>); addresses follow <see cref="ApiRoutes"/>.
/// Examples are made from the properties' types, never from records, since the documentation can
/// be public, and they're the same on every build, so an unchanged API gives the same document.
/// </summary>
public static class OpenApiBuilder
{
    /// <summary>The most records a page or a list takes (Ternary.Data.Api's <c>MaxPageSize</c>).</summary>
    public const int MaxPageSize = 1000;

    /// <summary>
    /// The builder's revision: raised when what it writes changes, so documents built before are
    /// built again (<c>GearsApiSpec.Source</c>).
    /// </summary>
    public const int Revision = 2;

    private const string Bearer = "apiKey";
    private const string KeyPattern = "^[0-9a-f]{24}$";

    /// <summary>The documentation for <paramref name="source"/>.</summary>
    public static OpenApiDocument Build(ApiDocsSource source)
    {
        var document = new OpenApiDocument
        {
            Info = new OpenApiInfo
            {
                Title = $"{source.Project} API",
                Version = source.Version,
                Description = $"The {source.EnvironmentName} environment's API. "
                    + "Send an Api Key as `Authorization: Bearer gak_…`; a Builder makes them in the Studio (API Builder, Api Keys). "
                    + "Records are JSON with camelCase names."
            },
            Servers = [new OpenApiServer { Url = $"/{source.Environment}/api", Description = source.EnvironmentName }],
            Paths = [],
            Components = new OpenApiComponents
            {
                Schemas = new Dictionary<string, IOpenApiSchema>(), SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>(),
                Responses = new Dictionary<string, IOpenApiResponse>()
            }
        };
        foreach (var (status, name, description) in Problems)
            document.Components.Responses[name] = new OpenApiResponse
            {
                Description = description,
                Content = new Dictionary<string, IOpenApiMediaType> { ["application/problem+json"] = new OpenApiMediaType { Schema = new OpenApiSchemaReference("Problem", document) } }
            };
        document.Components.SecuritySchemes![Bearer] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "Api Key (gak_…)",
            Description = "An Api Key for this environment. A service key acts as the service; a user key acts as its maker, within their role on the project."
        };
        document.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Bearer, document)] = [] }];

        var builder = new Builder(source, document);
        builder.AddShared();
        foreach (var endpoint in source.Endpoints.Where(e => e.Include && (e.Read || e.Create || e.Update || e.Delete)))
            builder.Add(endpoint);
        builder.AddFiles();
        document.Tags = builder.Tags;
        // Redoc's x-tagGroups, which other tools read too: each data source's models under its name.
        if (builder.Groups.Count > 0)
            document.Extensions = new Dictionary<string, IOpenApiExtension>
            {
                ["x-tagGroups"] = new JsonNodeExtension(new JsonArray([.. builder.Groups.Select(g =>
                    (JsonNode)new JsonObject { ["name"] = g.Name, ["tags"] = new JsonArray([.. g.Tags.Select(t => (JsonNode)JsonValue.Create(t)!)]) })]))
            };
        return document;
    }

    /// <summary>The document as JSON (OpenAPI 3.1).</summary>
    public static string ToJson(OpenApiDocument document)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        document.SerializeAsV31(new OpenApiJsonWriter(text));
        return text.ToString();
    }

    /// <summary>The document as YAML (OpenAPI 3.1).</summary>
    public static string ToYaml(OpenApiDocument document)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        document.SerializeAsV31(new OpenApiYamlWriter(text));
        return text.ToString();
    }

    /// <summary>A document kept as JSON (<see cref="ToJson"/>), as YAML.</summary>
    /// <exception cref="InvalidOperationException">It isn't an OpenAPI document.</exception>
    public static string JsonToYaml(string json)
        => ToYaml(OpenApiDocument.Parse(json, "json").Document ?? throw new InvalidOperationException("The API documentation isn't an OpenAPI document."));

    /// <summary>A model's or property's JSON name: camelCase, as the API writes them.</summary>
    public static string JsonName(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private sealed class Builder(ApiDocsSource source, OpenApiDocument document)
    {
        private readonly ModelDocument _model = source.Document;
        private readonly HashSet<string> _interfacesWithFiles = new(StringComparer.Ordinal);
        public HashSet<OpenApiTag> Tags { get; } = [];

        /// <summary>The tags by data source, in the order they're added: the project's, then each External Data Source's.</summary>
        public List<(string Name, List<string> Tags)> Groups { get; } = [];

        private void Group(string name, string tag)
        {
            var index = Groups.FindIndex(g => g.Name == name);
            if (index < 0)
                Groups.Add((name, [tag]));
            else if (!Groups[index].Tags.Contains(tag))
                Groups[index].Tags.Add(tag);
        }

        /// <summary>The name a data source's group has: the project's name for its own models, else the source's words.</summary>
        private string GroupName(string? dataSource) => dataSource is null ? source.Project : ModelMapper.DisplayName(dataSource);

        private IOpenApiSchema Ref(string id) => new OpenApiSchemaReference(id, document);
        private void Schema(string id, OpenApiSchema schema) => document.Components!.Schemas![id] = schema;

        /// <summary>The query, its page and its filters, a file's record, and a problem.</summary>
        public void AddShared()
        {
            Schema("Problem", new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Description = "What went wrong (RFC 9457 problem details).",
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    ["type"] = Text("A URI for the kind of problem."),
                    ["title"] = Text("What went wrong."),
                    ["status"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Description = "The HTTP status." },
                    ["detail"] = Text("More about it, when there's more to say."),
                    ["code"] = Text("Gears' code for it, such as not_found or forbidden.")
                }
            });
            Schema("QuerySort", new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Required = new HashSet<string> { "field" },
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    ["field"] = Text("A property's name."),
                    ["descending"] = new OpenApiSchema { Type = JsonSchemaType.Boolean, Description = "Largest first." }
                }
            });
            Schema("FilterCondition", new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Description = "A condition on one property.",
                Required = new HashSet<string> { "kind", "field", "operator" },
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    ["kind"] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [JsonValue.Create("condition")!] },
                    ["field"] = Text("A property's name."),
                    ["operator"] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.String,
                        Enum = [.. new[] { "Equals", "NotEquals", "Contains", "NotContains", "StartsWith", "EndsWith", "GreaterThan", "GreaterThanOrEqual",
                            "LessThan", "LessThanOrEqual", "Between", "In", "NotIn", "IsEmpty", "IsNotEmpty" }.Select(o => (JsonNode)JsonValue.Create(o)!)]
                    },
                    ["value"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null, Description = "The value compared with, as text." },
                    ["values"] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.Array | JsonSchemaType.Null, Items = new OpenApiSchema { Type = JsonSchemaType.String },
                        Description = "The values, for Between (two), In and NotIn."
                    }
                }
            });
            Schema("FilterGroup", new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Description = "Conditions and groups, all or any of which must hold.",
                Required = new HashSet<string> { "kind", "logic", "children" },
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    ["kind"] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [JsonValue.Create("group")!] },
                    ["logic"] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [JsonValue.Create("And")!, JsonValue.Create("Or")!] },
                    ["children"] = new OpenApiSchema { Type = JsonSchemaType.Array, Items = new OpenApiSchema { OneOf = [Ref("FilterCondition"), Ref("FilterGroup")] } }
                }
            });
            Schema("RecordQuery", new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Description = "Which records, in what order, and which page of them.",
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    ["filter"] = new OpenApiSchema { OneOf = [Ref("FilterGroup"), new OpenApiSchema { Type = JsonSchemaType.Null }], Description = "None for every record." },
                    ["sort"] = new OpenApiSchema { Type = JsonSchemaType.Array, Items = Ref("QuerySort"), Description = "Most significant first." },
                    ["skip"] = Count("Records to skip.", 0),
                    ["take"] = Count($"Records to return, at most {MaxPageSize}.", 1, MaxPageSize)
                },
                Examples = [new JsonObject
                {
                    ["filter"] = new JsonObject
                    {
                        ["kind"] = "group", ["logic"] = "And",
                        ["children"] = new JsonArray(new JsonObject { ["kind"] = "condition", ["field"] = "name", ["operator"] = "Contains", ["value"] = "a" })
                    },
                    ["sort"] = new JsonArray(new JsonObject { ["field"] = "name", ["descending"] = false }),
                    ["skip"] = 0, ["take"] = 25
                }]
            });
            Schema("FileValue", new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Description = "A file a File property holds: upload it first (POST …/files), then set its id here.",
                Required = new HashSet<string> { "id" },
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    ["id"] = KeyText("The stored file's key."),
                    ["name"] = Text("Its file name."),
                    ["size"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64", Description = "Its length in bytes." },
                    ["type"] = Text("Its MIME type.")
                },
                Examples = [new JsonObject { ["id"] = SampleKey, ["name"] = "report.pdf", ["size"] = 52100, ["type"] = "application/pdf" }]
            });
            Schema("FileRecord", new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Description = "A stored file's record.",
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    ["id"] = KeyText("The file's key."),
                    ["fileName"] = Text("Its file name."),
                    ["mimeType"] = Text("Its MIME type."),
                    ["size"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64", Description = "Its length in bytes." },
                    ["uploadedAt"] = new OpenApiSchema { Type = JsonSchemaType.String | JsonSchemaType.Null, Format = "date-time" },
                    ["tags"] = new OpenApiSchema { Type = JsonSchemaType.Array, Items = new OpenApiSchema { Type = JsonSchemaType.String } }
                },
                Examples = [new JsonObject { ["id"] = SampleKey, ["fileName"] = "report.pdf", ["mimeType"] = "application/pdf", ["size"] = 52100, ["uploadedAt"] = "2026-01-31T09:30:00Z", ["tags"] = new JsonArray() }]
            });
        }

        /// <summary>One model: its schema, and its paths for the operations allowed.</summary>
        public void Add(ApiEndpoint endpoint)
        {
            var record = endpoint.Kind == ApiModelKind.Dataset
                ? _model.Datasets.FirstOrDefault(d => d.Name == endpoint.Model) is { } dataset ? Datasets.Record(dataset) : null
                : _model.Models.FirstOrDefault(m => m.Name == endpoint.Model && !m.Embedded);
            if (record is null)
                return;
            var external = endpoint.Kind is ApiModelKind.External;
            var database = endpoint.Kind is ApiModelKind.Database;
            var recordInterface = endpoint.Kind == ApiModelKind.Dataset ? _model.Interface ?? "I" : ApiRoutes.InterfaceOf(_model, record);
            var segment = ApiRoutes.Segment(recordInterface);
            var path = $"/{segment}/{ApiRoutes.ModelSegment(record.Name)}";
            var name = record.Name;
            var label = ModelMapper.DisplayName(name).ToLowerInvariant();

            var tag = new OpenApiTag
            {
                Name = name,
                Description = string.Join(' ', new[]
                {
                    record.Description,
                    external ? $"Read from {endpoint.Source}, a file: read only." : database ? $"From {endpoint.Source}, another application's database." : endpoint.Kind == ApiModelKind.Dataset ? "A list of values." : null
                }.Where(t => !string.IsNullOrWhiteSpace(t))) is { Length: > 0 } description ? description : null
            };
            Tags.Add(tag);
            Group(GroupName(endpoint.Source), name);
            var tags = new HashSet<OpenApiTagReference> { new(name, document) };

            Schema(name, RecordSchema(record, external, database));
            var one = Ref(name);
            var many = new OpenApiSchema { Type = JsonSchemaType.Array, Items = one };
            var page = new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Properties = new Dictionary<string, IOpenApiSchema> { ["items"] = many, ["total"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64", Description = "How many match, on every page." } }
            };
            var example = Example(record, external, database);

            if (record.Properties.Any(p => p.File) && !external)
                _interfacesWithFiles.Add(segment);

            // The model's own address: list, and (not external) create, update several, delete several.
            // Listed first (the model's own address, then one record's), then its query and the rest; dropped at the end when empty.
            var list = new OpenApiPathItem { Operations = [] };
            var item = new OpenApiPathItem { Operations = [] };
            document.Paths[path] = list;
            document.Paths[$"{path}/{{key}}"] = item;
            if (endpoint.Read)
            {
                List<IOpenApiParameter> parameters = [Query("skip", Count("Records to skip.", 0)), Query("take", Count($"Records to return, at most {MaxPageSize}.", 1, MaxPageSize, 100))];
                if (!external)
                    parameters.Add(new OpenApiParameter
                    {
                        Name = "id", In = ParameterLocation.Query, Style = ParameterStyle.Form, Explode = true,
                        Description = "Keys of the records to fetch (repeat it: ?id=…&id=…); skip and take don't apply then.",
                        Schema = new OpenApiSchema { Type = JsonSchemaType.Array, Items = KeyText(null) }
                    });
                list.Operations[HttpMethod.Get] = Operation($"list{name}", $"List {Plural(label)}", tags,
                    external ? $"A page of {Plural(label)}, in the file's order." : $"A page of {Plural(label)}, or the ones whose keys are given.",
                    parameters, null, Ok(many, new JsonArray(example.DeepClone())));
                document.Paths[$"{path}/query"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Post] = Operation($"query{name}", $"Find {Plural(label)}", tags,
                            "The records a filter matches, sorted, a page at a time, with how many match.",
                            [], Body(Ref("RecordQuery"), null), Ok(page, new JsonObject { ["items"] = new JsonArray(example.DeepClone()), ["total"] = 1 }))
                    }
                };
            }
            if (!external)
            {
                var input = Write(record);
                if (endpoint.Create)
                    list.Operations[HttpMethod.Post] = Operation($"create{name}", $"Add {Article(label)}", tags,
                        "Adds a record and answers it with its key (201), or adds several (a list) and answers them.",
                        [], Body(new OpenApiSchema { OneOf = [one, many] }, input),
                        Responses(("201", "Added: the record, with its key.", one, example), ("200", "Added: the records (when a list was sent).", many, new JsonArray(example.DeepClone()))));
                if (endpoint.Update)
                    list.Operations[HttpMethod.Put] = Operation($"update{name}List", $"Change several {Plural(label)}", tags,
                        "Changes the records sent, each by its key.", [], Body(many, new JsonArray(example.DeepClone())), Ok(many, new JsonArray(example.DeepClone())));
                if (endpoint.Delete)
                    list.Operations[HttpMethod.Delete] = Operation($"delete{name}List", $"Delete several {Plural(label)}", tags,
                        "Deletes the records whose keys are given.",
                        [new OpenApiParameter
                        {
                            Name = "id", In = ParameterLocation.Query, Required = true, Style = ParameterStyle.Form, Explode = true,
                            Description = "The keys (repeat it: ?id=…&id=…).", Schema = new OpenApiSchema { Type = JsonSchemaType.Array, Items = KeyText(null) }
                        }], null, Deleted());
                if (endpoint.Create && endpoint.Update)
                    document.Paths[$"{path}/upsert"] = new OpenApiPathItem
                    {
                        Operations = new()
                        {
                            [HttpMethod.Post] = Operation($"upsert{name}", $"Add or change {Article(label)}", tags,
                                "Adds the record when its key is new (or it has none), otherwise changes it; or a list of them.",
                                [], Body(new OpenApiSchema { OneOf = [one, many] }, example), Ok(new OpenApiSchema { OneOf = [one, many] }, example))
                        }
                    };

                // One record by its key.
                var keyParameter = new OpenApiParameter
                {
                    Name = "key", In = ParameterLocation.Path, Required = true,
                    Description = database ? "The record's key as text (its key columns' values, comma-separated for several)." : "The record's key.",
                    Schema = database ? new OpenApiSchema { Type = JsonSchemaType.String } : KeyText(null)
                };
                if (endpoint.Read)
                    item.Operations[HttpMethod.Get] = Operation($"get{name}", $"Get {Article(label)}", tags, "One record, by its key.", [keyParameter], null, Ok(one, example));
                if (endpoint.Update)
                    item.Operations[HttpMethod.Put] = Operation($"update{name}", $"Change {Article(label)}", tags,
                        "Changes the record. Send its timeStamp as it was read: a change made since is refused (409).", [keyParameter], Body(one, example), Ok(one, example));
                if (endpoint.Delete)
                    item.Operations[HttpMethod.Delete] = Operation($"delete{name}", $"Delete {Article(label)}", tags, "Deletes the record.", [keyParameter], null, Deleted());

                // Its relations' records (the related model must be in the API, and readable).
                if (!database)
                    AddRelations(record, path, name, tags, keyParameter, endpoint);
            }
            if (list.Operations.Count == 0)
                document.Paths.Remove(path);
            if (item.Operations.Count == 0)
                document.Paths.Remove($"{path}/{{key}}");
        }

        /// <summary>A has-many relation's records: read them, set them (by keys), and read them for several records.</summary>
        private void AddRelations(RecordModel record, string path, string name, HashSet<OpenApiTagReference> tags, OpenApiParameter keyParameter, ApiEndpoint endpoint)
        {
            foreach (var relation in record.Relations.Where(r => r.Kind == RelationKind.HasMany))
            {
                if (source.Endpoints.FirstOrDefault(e => e.Model == relation.Target) is not { Include: true, Read: true })
                    continue;
                var target = Ref(relation.Target);
                var segment = ApiRoutes.ModelSegment(relation.Name);
                var related = new OpenApiPathItem { Operations = [] };
                if (endpoint.Read)
                    related.Operations[HttpMethod.Get] = Operation($"get{name}{relation.Name}", $"Get its {ModelMapper.DisplayName(relation.Name).ToLowerInvariant()}", tags,
                        $"The {relation.Target} records the relation {relation.Name} holds.", [keyParameter], null, Ok(new OpenApiSchema { Type = JsonSchemaType.Array, Items = target }, null));
                if (endpoint.Update)
                    related.Operations[HttpMethod.Put] = Operation($"set{name}{relation.Name}", $"Set its {ModelMapper.DisplayName(relation.Name).ToLowerInvariant()}", tags,
                        $"Sets the {relation.Target} records the relation {relation.Name} holds, by their keys, and answers them.", [keyParameter],
                        Body(new OpenApiSchema { Type = JsonSchemaType.Array, Items = KeyText(null) }, new JsonArray(SampleKey)), Ok(new OpenApiSchema { Type = JsonSchemaType.Array, Items = target }, null));
                if (related.Operations.Count > 0)
                    document.Paths[$"{path}/{{key}}/{segment}"] = related;
                if (endpoint.Read)
                    document.Paths[$"{path}/related/{segment}"] = new OpenApiPathItem
                    {
                        Operations = new()
                        {
                            [HttpMethod.Post] = Operation($"get{name}{relation.Name}ForMany", $"Get the {ModelMapper.DisplayName(relation.Name).ToLowerInvariant()} of several", tags,
                                $"For each key sent, the {relation.Target} records its {relation.Name} holds.", [],
                                Body(new OpenApiSchema { Type = JsonSchemaType.Array, Items = KeyText(null) }, new JsonArray(SampleKey)),
                                Ok(new OpenApiSchema { Type = JsonSchemaType.Object, AdditionalProperties = new OpenApiSchema { Type = JsonSchemaType.Array, Items = target } }, null))
                        }
                    };
            }
        }

        /// <summary>The file store's routes, for each interface whose models have File properties.</summary>
        public void AddFiles()
        {
            foreach (var segment in _interfacesWithFiles.Order(StringComparer.Ordinal))
            {
                const string tagName = "Files";
                if (Tags.All(t => t.Name != tagName))
                    Tags.Add(new OpenApiTag { Name = tagName, Description = "Files File properties hold: upload one, then set its FileValue on the record." });
                Group(GroupName(null), tagName);
                var tags = new HashSet<OpenApiTagReference> { new(tagName, document) };
                var key = new OpenApiParameter { Name = "key", In = ParameterLocation.Path, Required = true, Description = "The file's key.", Schema = KeyText(null) };
                var upload = new OpenApiRequestBody
                {
                    Required = true,
                    Content = new Dictionary<string, IOpenApiMediaType>
                    {
                        ["multipart/form-data"] = new OpenApiMediaType
                        {
                            Schema = new OpenApiSchema
                            {
                                Type = JsonSchemaType.Object, Required = new HashSet<string> { "file" },
                                Properties = new Dictionary<string, IOpenApiSchema> { ["file"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } }
                            }
                        }
                    }
                };
                var prefix = segment.Replace("-", "");
                document.Paths[$"/{segment}/files"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Post] = Operation($"{prefix}UploadFile", "Upload a file", tags, "Stores a file and answers its record (201).", [], upload,
                            Responses(("201", "Stored: the file's record.", Ref("FileRecord"), null)))
                    }
                };
                document.Paths[$"/{segment}/files/{{key}}"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Get] = Operation($"{prefix}DownloadFile", "Download a file", tags, "The file's content, with its type and name.", [key], null,
                            new OpenApiResponses
                            {
                                ["200"] = new OpenApiResponse
                                {
                                    Description = "The content.",
                                    Content = new Dictionary<string, IOpenApiMediaType> { ["application/octet-stream"] = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } } }
                                }
                            }.WithProblems()),
                        [HttpMethod.Put] = Operation($"{prefix}ReplaceFile", "Replace a file's content", tags, "Stores new content for the file and answers its record.", [key], upload, Ok(Ref("FileRecord"), null)),
                        [HttpMethod.Delete] = Operation($"{prefix}DeleteFile", "Delete a file", tags, "Deletes the file.", [key], null, Deleted())
                    }
                };
                document.Paths[$"/{segment}/files/{{key}}/info"] = new OpenApiPathItem
                {
                    Operations = new()
                    {
                        [HttpMethod.Get] = Operation($"{prefix}FileInfo", "Get a file's record", tags, "The file's record, without its content.", [key], null, Ok(Ref("FileRecord"), null))
                    }
                };
            }
        }

        // ---- A record's schema and example ----

        private OpenApiSchema RecordSchema(RecordModel record, bool external, bool database)
        {
            var properties = new Dictionary<string, IOpenApiSchema>();
            HashSet<string> required = [];
            if (!external)
            {
                properties["id"] = database
                    ? new OpenApiSchema { Type = JsonSchemaType.String, ReadOnly = true, Description = "The record's key as text, for its address." }
                    : ReadOnly(KeyText("The record's key: made when it's added."));
            }
            foreach (var property in Ordered(record))
            {
                properties[JsonName(property.Name)] = PropertySchema(property);
                if (property.Required)
                    required.Add(JsonName(property.Name));
            }
            if (!external && !database)
            {
                foreach (var key in ModelMapper.ForeignKeysOf(_model, record).DistinctBy(k => k.Name))
                    properties.TryAdd(JsonName(key.Name), new OpenApiSchema
                    {
                        Type = JsonSchemaType.String | JsonSchemaType.Null, Pattern = KeyPattern,
                        Description = $"The key of the {key.Target} it's related to ({key.Relation.Name}).", Examples = [JsonValue.Create(SampleKey)]
                    });
                properties["version"] = new OpenApiSchema
                {
                    Type = JsonSchemaType.Object, ReadOnly = true, Description = "Who added and last changed the record, when, and how many times it's been changed.",
                    Properties = new Dictionary<string, IOpenApiSchema>
                    {
                        ["createdBy"] = Text(null), ["createdAt"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time" },
                        ["updatedBy"] = Text(null), ["updatedAt"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time" },
                        ["versionNum"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64" }
                    }
                };
                properties["timeStamp"] = new OpenApiSchema
                {
                    Description = "The record's concurrency token: send it back as read when changing the record.",
                    OneOf = [new OpenApiSchema { Type = JsonSchemaType.Integer }, new OpenApiSchema { Type = JsonSchemaType.String }]
                };
            }
            foreach (var relation in record.Relations.Where(r => r.Embeds && !r.Missing))
            {
                if (_model.Models.FirstOrDefault(m => m.Name == relation.Target && m.Embedded) is not { } embedded)
                    continue;
                if (!document.Components!.Schemas!.ContainsKey(embedded.Name))
                    Schema(embedded.Name, RecordSchema(embedded, external: true, database: false));
                properties[JsonName(relation.Name)] = relation.Kind == RelationKind.EmbedsMany
                    ? new OpenApiSchema { Type = JsonSchemaType.Array, Items = Ref(embedded.Name) }
                    : new OpenApiSchema { OneOf = [Ref(embedded.Name), new OpenApiSchema { Type = JsonSchemaType.Null }] };
            }
            return new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Description = record.Description,
                Properties = properties,
                Required = required.Count > 0 ? required : null,
                Examples = [Example(record, external, database)]
            };
        }

        private static IEnumerable<PropertyModel> Ordered(RecordModel record)
            => record.Properties.Where(p => !p.Missing && p.Name.Length > 0).OrderBy(p => p.Position ?? int.MaxValue);

        private static OpenApiSchema PropertySchema(PropertyModel property)
        {
            OpenApiSchema schema;
            if (property.File)
                // A reference has no type to add null to, so a file that may be missing is one of the two.
                schema = property.Nullable && !property.Array
                    ? new OpenApiSchema { OneOf = [new OpenApiSchemaReference("FileValue"), new OpenApiSchema { Type = JsonSchemaType.Null }] }
                    : new OpenApiSchema { AllOf = [new OpenApiSchemaReference("FileValue")] };
            else
            {
                schema = Typed(property.Type);
                if (property.Type == PropertyType.String)
                {
                    schema.MaxLength = property.MaxLength;
                    schema.MinLength = property.MinLength;
                    if (property.Check == TextCheck.Email) schema.Format = "email";
                    else if (property.Check == TextCheck.Url) schema.Format = "uri";
                    else if (property.Check == TextCheck.Pattern && property.Pattern is { Length: > 0 } pattern) schema.Pattern = pattern;
                }
                else if (IsNumber(property.Type))
                {
                    schema.Minimum = property.Minimum;
                    schema.Maximum = property.Maximum;
                }
                if (property.Default is { } value && Value(property.Type, value) is { } typed)
                    schema.Default = typed;
            }
            if (property.Array)
                schema = new OpenApiSchema { Type = JsonSchemaType.Array, Items = schema };
            if (property.Nullable && schema.Type is { } type)
                schema.Type = type | JsonSchemaType.Null;
            List<string> notes = [];
            if (property.Description is { Length: > 0 } description) notes.Add(description);
            else if (property.Label is { Length: > 0 } label) notes.Add(label + ".");
            if (property.Check == TextCheck.Phone) notes.Add("A phone number.");
            if (property.TextFormat is { } format && format != TextFormat.Plain) notes.Add($"{format} text.");
            if (!IsNumber(property.Type) && (property.Minimum is not null || property.Maximum is not null))
                notes.Add(property.Minimum is not null && property.Maximum is not null ? $"From {property.Minimum} to {property.Maximum}."
                    : property.Minimum is not null ? $"From {property.Minimum}." : $"Up to {property.Maximum}.");
            if (property.Generated is KeyGenerated.Database) notes.Add("Made by the database.");
            schema.Description = notes.Count > 0 ? string.Join(" ", notes) : null;
            var sample = property.File ? null : Sample(property);
            schema.Examples = sample is null ? null : [property.Array ? new JsonArray(sample) : sample];
            return schema;
        }

        private JsonObject Example(RecordModel record, bool external, bool database)
        {
            var example = new JsonObject();
            if (!external)
                example["id"] = database ? "1" : SampleKey;
            foreach (var property in Ordered(record))
            {
                if (property.File)
                    example[JsonName(property.Name)] = new JsonObject { ["id"] = SampleKey, ["name"] = "report.pdf", ["size"] = 52100, ["type"] = "application/pdf" };
                else if (Sample(property) is { } sample)
                    example[JsonName(property.Name)] = property.Array ? new JsonArray(sample) : sample;
            }
            if (!external && !database)
            {
                foreach (var key in ModelMapper.ForeignKeysOf(_model, record).DistinctBy(k => k.Name))
                    example.TryAdd(JsonName(key.Name), SampleKey);
                example["version"] = new JsonObject
                {
                    ["createdBy"] = "jane", ["createdAt"] = "2026-01-31T09:30:00Z", ["updatedBy"] = "jane", ["updatedAt"] = "2026-01-31T09:30:00Z", ["versionNum"] = 1
                };
                example["timeStamp"] = 1;
            }
            return example;
        }

        /// <summary>A record as sent to add it: its example without what the API makes.</summary>
        private JsonObject Write(RecordModel record)
        {
            var example = Example(record, false, false);
            example.Remove("id");
            example.Remove("version");
            example.Remove("timeStamp");
            return example;
        }

        // ---- Operations ----

        private OpenApiOperation Operation(string id, string summary, HashSet<OpenApiTagReference> tags, string description,
            IList<IOpenApiParameter> parameters, OpenApiRequestBody? body, OpenApiResponses responses)
            => new()
            {
                OperationId = id,
                Summary = summary,
                Description = description,
                Tags = tags,
                Parameters = parameters.Count > 0 ? parameters : null,
                RequestBody = body,
                Responses = responses
            };

        private static OpenApiRequestBody Body(IOpenApiSchema schema, JsonNode? example) => new()
        {
            Required = true,
            Content = new Dictionary<string, IOpenApiMediaType> { ["application/json"] = new OpenApiMediaType { Schema = schema, Example = example?.DeepClone() } }
        };

        private static OpenApiResponses Ok(IOpenApiSchema schema, JsonNode? example) => Responses(("200", "OK.", schema, example));

        private static OpenApiResponses Responses(params (string Status, string Description, IOpenApiSchema Schema, JsonNode? Example)[] answers)
        {
            var responses = new OpenApiResponses();
            foreach (var (status, description, schema, example) in answers)
                responses[status] = new OpenApiResponse
                {
                    Description = description,
                    Content = new Dictionary<string, IOpenApiMediaType> { ["application/json"] = new OpenApiMediaType { Schema = schema, Example = example?.DeepClone() } }
                };
            return responses.WithProblems();
        }

        private static OpenApiResponses Deleted() => new OpenApiResponses { ["204"] = new OpenApiResponse { Description = "Deleted." } }.WithProblems();

        private static OpenApiParameter Query(string name, OpenApiSchema schema) => new() { Name = name, In = ParameterLocation.Query, Description = schema.Description, Schema = schema };

        // ---- Types and samples ----

        private static OpenApiSchema Text(string? description) => new() { Type = JsonSchemaType.String, Description = description };

        private static OpenApiSchema ReadOnly(OpenApiSchema schema)
        {
            schema.ReadOnly = true;
            return schema;
        }

        private static OpenApiSchema KeyText(string? description)
            => new() { Type = JsonSchemaType.String, Pattern = KeyPattern, Description = description, Examples = [JsonValue.Create(SampleKey)] };

        private static OpenApiSchema Count(string description, int minimum, int? maximum = null, int? fallback = null) => new()
        {
            Type = JsonSchemaType.Integer, Format = "int32", Description = description,
            Minimum = minimum.ToString(CultureInfo.InvariantCulture), Maximum = maximum?.ToString(CultureInfo.InvariantCulture),
            Default = JsonValue.Create(fallback ?? minimum)
        };

        private static bool IsNumber(PropertyType type) => type is PropertyType.Int or PropertyType.Long or PropertyType.Decimal or PropertyType.Double;

        private static OpenApiSchema Typed(PropertyType type) => type switch
        {
            PropertyType.Int => new() { Type = JsonSchemaType.Integer, Format = "int32" },
            PropertyType.Long => new() { Type = JsonSchemaType.Integer, Format = "int64" },
            PropertyType.Decimal => new() { Type = JsonSchemaType.Number, Format = "decimal" },
            PropertyType.Double => new() { Type = JsonSchemaType.Number, Format = "double" },
            PropertyType.Bool => new() { Type = JsonSchemaType.Boolean },
            PropertyType.DateTime => new() { Type = JsonSchemaType.String, Format = "date-time" },
            PropertyType.Date => new() { Type = JsonSchemaType.String, Format = "date" },
            PropertyType.Time => new() { Type = JsonSchemaType.String, Format = "time" },
            PropertyType.Guid => new() { Type = JsonSchemaType.String, Format = "uuid" },
            _ => new() { Type = JsonSchemaType.String }
        };

        /// <summary>A database default as a JSON value of the property's type; null when it isn't one (an expression).</summary>
        private static JsonNode? Value(PropertyType type, string text) => type switch
        {
            PropertyType.Int or PropertyType.Long => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? JsonValue.Create(n) : null,
            PropertyType.Decimal or PropertyType.Double => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? JsonValue.Create(d) : null,
            PropertyType.Bool => bool.TryParse(text, out var b) ? JsonValue.Create(b) : null,
            _ => JsonValue.Create(text)
        };

        /// <summary>A value of the property's type, the same on every build: by its check, its name, then its type.</summary>
        private static JsonNode? Sample(PropertyModel property)
        {
            var name = property.Name.ToLowerInvariant();
            // A made-up value wouldn't match a pattern.
            if (property.Check == TextCheck.Pattern && property.Type == PropertyType.String)
                return null;
            return property.Type switch
            {
                PropertyType.Int or PropertyType.Long => JsonValue.Create((long)InRange(property, name.Contains("year") ? 2026 : 42)),
                PropertyType.Decimal => JsonValue.Create(InRange(property, 19.99m)),
                PropertyType.Double => JsonValue.Create((double)InRange(property, 3.5m)),
                PropertyType.Bool => JsonValue.Create(true),
                PropertyType.DateTime => JsonValue.Create("2026-01-31T09:30:00Z"),
                PropertyType.Date => JsonValue.Create("2026-01-31"),
                PropertyType.Time => JsonValue.Create("09:30:00"),
                PropertyType.Guid => JsonValue.Create("3f2504e0-4f89-41d3-9a0c-0305e82c3301"),
                _ when property.Check == TextCheck.Email || name.Contains("email") => JsonValue.Create("jane@example.com"),
                _ when property.Check == TextCheck.Url || name.Contains("url") || name.Contains("website") => JsonValue.Create("https://example.com"),
                _ when property.Check == TextCheck.Phone || name.Contains("phone") => JsonValue.Create("+1 555 0100"),
                _ when property.TextFormat == TextFormat.Json => JsonValue.Create("{}"),
                _ => JsonValue.Create(Fit($"Example {ModelMapper.DisplayName(property.Name).ToLowerInvariant()}", property.MaxLength))
            };
        }

        /// <summary><paramref name="typical"/>, or the nearest bound when it's outside the property's range.</summary>
        private static decimal InRange(PropertyModel property, decimal typical)
        {
            static decimal? Bound(string? text) => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;
            if (Bound(property.Minimum) is { } least && typical < least) return least;
            if (Bound(property.Maximum) is { } most && typical > most) return most;
            return typical;
        }

        private static string Fit(string text, int? most) => most is { } m && m > 0 && text.Length > m ? text[..m] : text;
    }

    private static string Plural(string label) => label.EndsWith('s') ? label + "es" : label.EndsWith('y') && label.Length > 1 && !"aeiou".Contains(label[^2]) ? label[..^1] + "ies" : label + "s";

    private static string Article(string label) => ("aeiou".Contains(label[0]) ? "an " : "a ") + label;

    /// <summary>The problems every call can answer: their status, their name in <c>components.responses</c>, and what they mean.</summary>
    private static readonly (string Status, string Name, string Description)[] Problems =
    [
        ("400", "BadRequest", "The request isn't valid: a value of the wrong type, or a page too large."),
        ("401", "Unauthorized", "No Api Key, or one that's invalid or revoked."),
        ("403", "Forbidden", "The key may not do this: the API doesn't allow it, or the key is for another environment."),
        ("404", "NotFound", "No such record, or the model isn't in the API."),
        ("409", "Conflict", "A conflict: the record changed since it was read, or a key or unique value is taken."),
        ("503", "Unavailable", "The environment's app isn't running.")
    ];

    /// <summary>The problems every call can answer, added to <paramref name="responses"/> as references.</summary>
    private static OpenApiResponses WithProblems(this OpenApiResponses responses)
    {
        foreach (var (status, name, _) in Problems)
            responses.TryAdd(status, new OpenApiResponseReference(name));
        return responses;
    }

    /// <summary>A fixed key for examples.</summary>
    private const string SampleKey = "65f1c2a9e4b0a1b2c3d4e5f6";
}
