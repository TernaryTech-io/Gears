using System.Text;
using System.Text.Json;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Ai;

/// <summary>
/// What the AI is taught about Gears (AI-Studio-Plan step 2, point 3): that it builds in a framework,
/// not in code; how a turn works; and, on demand through the <c>describe</c> tool, how each kind of
/// document is shaped. The lists in it (property types, relation kinds, and in step 2b the
/// components and nodes) come from Gears itself, so the reference can't drift from the code.
/// </summary>
public static class AiReference
{
    /// <summary>Where a chat is, and so which tools it has and what it's for.</summary>
    public static class Places
    {
        public const string ModelBuilder = "model-builder";
        public const string AppBuilder = "app-builder";
        public const string Automations = "automations";
        public const string Scaffold = "scaffold";
    }

    /// <summary>The topics <see cref="Topic"/> knows, for the describe tool's description.</summary>
    public const string TopicList = "gears, models, properties, relations, datasets";

    /// <summary>The system prompt: what Gears is, how a turn works, and what this place is for.</summary>
    public static string Instructions(string place)
    {
        var text = new StringBuilder();
        text.AppendLine("""
            You are the builder's assistant in Gears, a platform for building data applications without writing code.
            You build by calling Gears' tools. You never write code: Gears generates the database, the API and the app from what you build.

            What a Gears project has:
            - Models: the kinds of records it keeps (Customer, Job), with properties (values) and relations (links between models). Datasets are pick lists (a Job's Status) that properties use through a relation.
            - Pages: the app's screens, built from components (tables, forms, charts) that read the models through data items.
            - Modules: reusable groups of components placed on pages. The menu lists the pages.
            - Workflows: automations that run when something happens (a record is saved, a file arrives, a schedule) or are started by hand.

            How a turn works:
            - Read the project first (gears_overview) when you don't know it yet. Look up how something is shaped with describe before you make one.
            - Make changes with the tools. Each change is checked as Gears checks the Studio's; one that isn't right isn't kept, and the issues come back: fix them and send it again.
            - Save what others need first: the models a relation or page reads before the relation or page.
            - Run check_project before you finish. Everything you change in a turn is saved as one change the builder can undo. Nothing is built until they choose Build, so say when a build is needed.
            - Removing a model or property loses its data at the next build: say so, and do it only when asked.

            How to answer:
            - Keep it short: say what you changed, in the builder's words, and anything they should know (a build needed, data that goes).
            - Ask a short question when what's wanted isn't clear. Don't make up requirements the builder didn't ask for, but do fill in the obvious parts of what they did (a Customer has a name and an email).
            - Use plain names: PascalCase for models and properties (WorkOrder, DueDate), singular for models.
            """);
        text.AppendLine(place switch
        {
            Places.ModelBuilder => "You're in the Model Builder: you work on the models and datasets.",
            Places.AppBuilder => "You're in the App Builder: you work on the pages, modules, menu and footer.",
            Places.Automations => "You're in Automations: you work on the workflows.",
            Places.Scaffold => "You're building a new project from what the builder described: its models, then its pages and menu, then its workflows.",
            _ => ""
        });
        return text.ToString();
    }

    /// <summary>The reference on a topic, for the describe tool.</summary>
    public static string Topic(string topic) => (topic ?? "").Trim().ToLowerInvariant() switch
    {
        "gears" => Instructions(""),
        "models" or "model" => Models,
        "properties" or "property" or "property-types" => Properties,
        "relations" or "relation" => Relations,
        "datasets" or "dataset" => Datasets,
        _ => $"There's no topic {topic}. The topics: {TopicList}."
    };

    private static string Example(object value) => JsonSerializer.Serialize(value, new JsonSerializerOptions(AiSpecs.Json) { WriteIndented = true });

    private static string Models => $"""
        A model is a kind of record the project keeps. save_model takes it whole: its name, a description, its properties and its relations.
        Gears adds the Id (and keeps when records were made and changed); don't list them.
        Properties left out of a save are removed (their values go at the next build), so read a model (get_model) before you change it.

        Example, a Job that belongs to a Customer and has a status from the JobStatus dataset:
        {Example(new AiModel
        {
            Name = "Job", Description = "A piece of work for a customer.",
            Properties =
            [
                new() { Name = "Title", Type = PropertyType.String, Required = true, MaxLength = 200 },
                new() { Name = "Notes", Type = PropertyType.String, Nullable = true, MaxLength = 4000, TextFormat = TextFormat.Markdown },
                new() { Name = "Due", Type = PropertyType.Date, Nullable = true },
                new() { Name = "Price", Type = PropertyType.Decimal, Nullable = true, Precision = 18, Scale = 2 }
            ],
            Relations =
            [
                new() { Name = "Customer", Kind = RelationKind.HasOne, Target = "Customer", InverseProperty = "Jobs" },
                new() { Name = "Status", Kind = RelationKind.HasOne, Target = "JobStatus" }
            ]
        })}
        The Customer would have the other side: {Example(new AiRelation { Name = "Jobs", Kind = RelationKind.HasMany, Target = "Job", InverseProperty = "Customer" })}.
        """;

    private static string Properties => $"""
        A property's type is one of: {string.Join(", ", Enum.GetNames<PropertyType>())}.
        - String: text. Give it a maxLength (100 for names, 200 for titles, 4000 for notes); textFormat Markdown for rich notes.
        - Int and Long: whole numbers. Decimal: exact numbers such as money (precision 18, scale 2). Double: measurements.
        - Bool: yes or no. Date: a day. DateTime: a moment. Time: a time of day. Guid: an identifier.
        - array: a list of values of its type (tags). file: a document or picture kept in the project's storage.
        - required: a record must have it. nullable: it may be empty; most optional values are nullable.
        - default, minimum and maximum are written as text ("0", "2026-01-01", "true").
        - unique: no two records have the same value (an email). indexed: often searched or sorted by.
        A choice from a fixed list (a status, a priority) isn't a property: make a dataset and a HasOne relation to it.
        """;

    private static string Relations => $"""
        A relation links a model to another, or to a dataset. Its kind is one of: {string.Join(", ", Enum.GetNames<RelationKind>().Where(k => k.StartsWith("Has", StringComparison.Ordinal)))}.
        - HasOne: this record points at one other (a Job's Customer), or picks one value of a dataset (a Job's Status). Its key is kept on this model.
        - HasMany: this record has a list of others (a Customer's Jobs). Give it inverseProperty, the HasOne on the other model that points back; both sides name each other.
        A many-to-many is a HasMany on both sides, each naming the other. Save the target model before the relation that points at it.
        Some databases (LiteDB, MongoDB) can't store relations between records; the check says so.
        """;

    private static string Datasets => $"""
        A dataset is a pick list: values a property chooses from, such as a job's statuses. save_dataset takes it whole.
        A model uses it through a HasOne relation to it (one value), or with multiple true, several values.
        Example:
        {Example(new AiDataset
        {
            Name = "JobStatus", Description = "Where a job is.",
            Values = [new() { Value = "open", Display = "Open" }, new() { Value = "scheduled", Display = "Scheduled" }, new() { Value = "done", Display = "Done" }]
        })}
        """;
}
