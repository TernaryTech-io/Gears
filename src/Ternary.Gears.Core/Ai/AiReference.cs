using System.Text;
using System.Text.Json;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Hosting;
using Ternary.Gears.Modeling;
using Ternary.Gears.Pages;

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
    public const string TopicList = "gears, models, properties, relations, datasets, samples, pages, design, components, actions, expressions, modules, menu, footer, workflows, nodes";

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
            - You have notes from before (shown below): follow them. When the builder says something that lasts (a preference of theirs, a
              convention or decision of the project's), remember it in a sentence. Not this chat's passing details. Forget a note they say is wrong.
            - Sample data makes a new app easy to try: realistic records for its models (describe samples), loaded into Development when it's built.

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
        // Pages that look finished (AI-Build-Quality-Plan step 2): the essentials, for every model to read.
        if (place is Places.AppBuilder or Places.Scaffold)
            text.AppendLine(DesignEssentials);
        return text.ToString();
    }

    /// <summary>The reference on a topic, for the describe tool.</summary>
    public static string Topic(string topic)
    {
        var asked = (topic ?? "").Trim();
        var words = asked.Split([' ', ':'], 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words is ["component", var type])
            return Component(type);
        if (words is ["node", var node])
            return Node(node);
        return asked.ToLowerInvariant() switch
        {
            "gears" => Instructions(""),
            "models" or "model" => Models,
            "properties" or "property" or "property-types" => Properties,
            "relations" or "relation" => Relations,
            "datasets" or "dataset" => Datasets,
            "samples" or "sample" or "sample data" => Samples,
            "pages" or "page" => Pages,
            "design" or "layout" or "dashboard" or "dashboards" => DesignTopic,
            "components" => Components,
            "actions" or "events" => Actions,
            "expressions" or "expression" => Expressions,
            "modules" or "module" => Modules,
            "menu" or "navigation" => Menu,
            "footer" => Footer,
            "workflows" or "workflow" => Workflows,
            "nodes" => Nodes,
            // A component's or node's type on its own.
            _ when ComponentCatalog.Find(asked) is not null => Component(asked),
            _ when NodeCatalogs.Standard.Any(n => string.Equals(n.Key, asked, StringComparison.OrdinalIgnoreCase)) => Node(asked),
            _ => $"There's no topic {topic}. The topics: {TopicList}; or \"component <type>\", \"node <type>\"."
        };
    }


    /// <summary>
    /// The project's database and what it can't store (AI-Build-Quality-Plan step 5), told to the planner
    /// and to every turn on a project, so the models fit it from the start.
    /// </summary>
    public static string Database(Ternary.Data.DataSourceProvider provider)
    {
        var name = provider switch
        {
            Ternary.Data.DataSourceProvider.PgSql => "PostgreSQL", Ternary.Data.DataSourceProvider.MsSql => "SQL Server", Ternary.Data.DataSourceProvider.MySql => "MySQL",
            Ternary.Data.DataSourceProvider.SqlLite => "SQLite", Ternary.Data.DataSourceProvider.LiteDb => "LiteDB", Ternary.Data.DataSourceProvider.MongoDb => "MongoDB",
            _ => provider.ToString()
        };
        var limits = !provider.SupportsReferences()
            ? "It can't store relations between records: no HasOne or HasMany between models, and no datasets (keep a choice as a text property with its values in its description)."
            : !provider.SupportsNavigations()
                ? "It stores HasOne and HasMany relations and single-choice datasets, but not many-to-many relations (use a model between the two) or multi-select datasets."
                : "It stores everything Gears models: relations of every kind and datasets.";
        return $"The project's database is {name}. {limits}";
    }

    /// <summary>What a page needs to look finished, in the system prompt of the places that make pages.</summary>
    private const string DesignEssentials = """

        How pages should look (describe design has the recipes and whole examples; read it before your first page):
        - Lay a page out in rows of "columns" (spans that add up to 12, with a tablet span), not loose components on the grid.
        - Put each chart, list and group of fields in a "container" with a title. Never use a text as a heading above a chart.
        - A dashboard: a row of 3 or 4 stat or trend cards, then rows of titled charts (one over time, one by a dataset, a top few),
          then a titled table of what needs attention.
        - A list page: an advanced table with search, its columns chosen, opening the record's page on a row click, and a New button.
        - A record page: its title from the record; a tabbed container with the model's details module first (Gears makes
          "<Model> details" and "<Model> form" for each model) and the related records' tables after; the form in a modal panel for Edit.
        - Show a relation's or dataset's field (CustomerId, StatusId) with "format": "relation" (or "tag" for a status), never as a raw id.
        """;

    private static string DesignTopic => $$$"""
        How to make pages that look finished. Lay them out in rows, put things in titled cards, and use what Gears made.

        Layout:
        - A "columns" component is a row: { "columns": [ { "id": "col1", "span": 8, "tablet": 12 }, { "id": "col2", "span": 4, "tablet": 12 } ] },
          spans out of 12 ("fill" takes the rest), each column a slot of the same id. Put rows one after another; give a row layout { "x": 0, "y": <n>, "w": 12, "h": 1 } (it grows with what's in it).
        - A "container" is a card: { "title": "Jobs by month" }, its components in its "body" slot. Each chart and list goes in one.
        - Inside a slot, a component's layout is on the slot's own 12 columns: { "x": 0, "y": 0, "w": 12, "h": 40 } (charts and tables 40 rows, cards 10).
        - A "tabbedContainer" has tabs ({ "value": "details", "label": "Details", "icon": "list-details" }), each tab a slot named by its value.
        - A "hero" is a banner of slides at the top of a landing page, always the whole width (w 12, x 0): "slides" are
          { "id": "welcome", "label": "Welcome", "background": "image", "image": { "from": "url", "url": "https://..." }, "fade": "bottom" }
          (background none, color with "color", or image; fade none, bottom, top, left or right, with "fadeColor"), each a slot named by its id,
          a stack by default (text and buttons, centered). "fullWidth": true reaches the window's edges; "autoPlay" with "interval" (seconds) moves on by itself.
          Its click event can be one slide's ("source": the slide's id) or any slide's (no source): { "event": "click", "source": "welcome", "action": "goTo", ... }.

        A dashboard (the app's first page):
        - Row 1: 3 or 4 cards, span 3 (tablet 6): statCard (a Count or Sum of a data item) and trendCard (a total with how it went, by month).
        - Row 2: span 8 and 4: something over time (lineChart, x a date with "bucket": "Month") and a breakdown by a dataset (pieChart with "donut": true).
        - Row 3: span 8 and 4: a comparison (barChart, "orientation": "horizontal", "order": "value", "descending": true, a limit of 8 or 10) and another breakdown.
        - Then a container with a table of what needs attention (due soon, waiting for review), with relation and tag formats.
        - Data items filtered for what each card counts (open jobs: StatusId NotEquals "done"); charts read the whole model and group it.

        A list page: a container with an advancedTable (search on, pageSize 25), its columns chosen and labelled
        (a relation "format": "relation", a dataset "format": "tag", money "format": "currency", dates "format": "date"),
        a rowClick that goes to the record's page with its Id, and a "New" button (in the container's header actions, or a row above) that goes to the record page with no id, or opens the form module in a modal panel.

        A record page: params [{ "name": "id", "type": "text" }], a Record item for the record (customer), the title "{{ customer.record.Name }}".
        - A row of action buttons (Edit, and each step of its status, running a workflow).
        - A tabbedContainer: Details holds the module "<Model> details" ("dataInputs": { "record": "customer" }, the page's Record item); then a tab for each kind of related record,
          an advancedTable on a child Model item of the Record item ({ "name": "customerJobs", "kind": "model", "model": "Job", "parent": "customer", "relation": "Job.Customer" }):
          it reads only this customer's jobs, with no filter of its own.
        - A modalPanel frame holding the module "<Model> form" ("dataInputs": { "record": "customer" }), shown by Edit: { "event": "click", "action": "controlComponent", "target": "editPanel", "method": "show" }.
        Gears makes "<Model> form" (edit the record its data input record is given, or create one when that has none) and "<Model> details" (the same, to read) for every model: use them, don't rebuild their fields.

        Charts: lineChart or areaChart for a value over time; barChart to compare a few things (horizontal for names); pieChart (donut) for the parts of a whole (6 or fewer);
        stackedBarChart to split a comparison by a dataset ("splitBy"). Each: "chart": { "x": { "field": ... }, "series": [ { "field": "Price", "aggregate": "Sum", "label": "Value" } ], "limit": 12 }.
        A Count series has no field.

        Example, a dashboard for jobs (models Customer, and Job with Title, Due, Price, a Customer and a Status from the JobStatus dataset):
        {{{DashboardExample}}}

        Example, a customer's page, with its jobs:
        {{{RecordPageExample}}}
        """;

    /// <summary>The dashboard example: the Project Tracker's, for jobs (a test saves it, so it stays right).</summary>
    public const string DashboardExample = """
        {
          "name": "Dashboard",
          "props": { "title": "Dashboard", "icon": "layout-dashboard" },
          "data": [
            { "name": "jobs", "model": "Job" }
          ],
          "components": [
            { "type": "columns", "name": "kpis", "layout": { "x": 0, "y": 0, "w": 12, "h": 1 },
              "props": { "columns": [ { "id": "col1", "span": 3, "tablet": 6 }, { "id": "col2", "span": 3, "tablet": 6 }, { "id": "col3", "span": 3, "tablet": 6 }, { "id": "col4", "span": 3, "tablet": 6 } ] },
              "slots": {
                "col1": [ { "type": "statCard", "name": "openJobsCard", "layout": { "x": 0, "y": 0, "w": 12, "h": 10 },
                  "props": { "label": "Open jobs", "data": { "item": "jobs", "filters": [ { "field": "StatusId", "operator": "NotEquals", "value": "done" } ] }, "total": { "aggregate": "Count" }, "detail": "Not done yet", "icon": "tool", "color": "primary" } } ],
                "col2": [ { "type": "statCard", "name": "openValueCard", "layout": { "x": 0, "y": 0, "w": 12, "h": 10 },
                  "props": { "label": "Open work", "data": { "item": "jobs", "filters": [ { "field": "StatusId", "operator": "NotEquals", "value": "done" } ] }, "total": { "aggregate": "Sum", "field": "Price" }, "format": "currency", "detail": "Priced, not done", "icon": "coin", "color": "info" } } ],
                "col3": [ { "type": "trendCard", "name": "jobsTrend", "layout": { "x": 0, "y": 0, "w": 12, "h": 10 },
                  "props": { "label": "Jobs", "data": { "item": "jobs" }, "total": { "aggregate": "Count", "trend": { "field": "Due", "bucket": "Month", "periods": 6 } },
                    "detail": "Last six months", "icon": "calendar", "color": "success", "trendLabel": "by month" } } ],
                "col4": [ { "type": "statCard", "name": "dueSoonCard", "layout": { "x": 0, "y": 0, "w": 12, "h": 10 },
                  "props": { "label": "Due this week", "data": { "item": "jobs",
                    "filters": [ { "field": "Due", "operator": "LessThanOrEqual", "expression": "{{ addDays(today, 7) }}" }, { "field": "StatusId", "operator": "NotEquals", "value": "done" } ] }, "total": { "aggregate": "Count" }, "detail": "Open, due in 7 days", "icon": "alarm", "color": "warning" } } ]
              } },
            { "type": "columns", "name": "trends", "layout": { "x": 0, "y": 1, "w": 12, "h": 1 },
              "props": { "columns": [ { "id": "col1", "span": 8, "tablet": 12 }, { "id": "col2", "span": 4, "tablet": 12 } ] },
              "slots": {
                "col1": [ { "type": "container", "name": "jobsByMonthBox", "layout": { "x": 0, "y": 0, "w": 12, "h": 47 }, "props": { "title": "Jobs by month" },
                  "slots": { "body": [ { "type": "lineChart", "name": "jobsByMonth", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 },
                    "props": { "data": { "item": "jobs" }, "chart": { "x": { "field": "Due", "bucket": "Month" }, "series": [ { "aggregate": "Count", "label": "Jobs" } ], "limit": 12 },
                      "area": true, "legend": "hidden" } } ] } } ],
                "col2": [ { "type": "container", "name": "jobsByStatusBox", "layout": { "x": 0, "y": 0, "w": 12, "h": 47 }, "props": { "title": "Jobs by status" },
                  "slots": { "body": [ { "type": "pieChart", "name": "jobsByStatus", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 },
                    "props": { "data": { "item": "jobs" }, "chart": { "x": { "field": "StatusId" }, "series": [ { "aggregate": "Count", "label": "Jobs" } ], "limit": 12 },
                      "donut": true, "labels": "value" } } ] } } ]
              } },
            { "type": "columns", "name": "customers", "layout": { "x": 0, "y": 2, "w": 12, "h": 1 },
              "props": { "columns": [ { "id": "col1", "span": 6, "tablet": 12 }, { "id": "col2", "span": 6, "tablet": 12 } ] },
              "slots": {
                "col1": [ { "type": "container", "name": "topCustomersBox", "layout": { "x": 0, "y": 0, "w": 12, "h": 47 }, "props": { "title": "Top customers by value" },
                  "slots": { "body": [ { "type": "barChart", "name": "topCustomers", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 },
                    "props": { "data": { "item": "jobs" }, "chart": { "x": { "field": "CustomerId" }, "series": [ { "field": "Price", "aggregate": "Sum", "label": "Value" } ],
                      "limit": 8, "order": "value", "descending": true }, "orientation": "horizontal", "valueFormat": "currency" } } ] } } ],
                "col2": [ { "type": "container", "name": "dueSoonBox", "layout": { "x": 0, "y": 0, "w": 12, "h": 47 }, "props": { "title": "Due this week" },
                  "slots": { "body": [ { "type": "table", "name": "dueSoonTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 },
                    "props": { "data": { "item": "jobs", "pageSize": 10, "sort": { "field": "Due" },
                      "filters": [ { "field": "Due", "operator": "LessThanOrEqual", "expression": "{{ addDays(today, 7) }}" }, { "field": "StatusId", "operator": "NotEquals", "value": "done" } ] }, "emptyText": "Nothing due this week", "columns": [
                      { "field": "Title" }, { "field": "CustomerId", "label": "Customer", "format": "relation" }, { "field": "Due", "format": "date" },
                      { "field": "StatusId", "label": "Status", "format": "tag" } ] },
                    "events": [ { "event": "rowClick", "action": "goTo", "params": { "page": "Job", "values": { "id": "{{ dueSoonTable.selectedRow.Id }}" } } } ] } ] } } ]
              } }
          ]
        }
        """;

    /// <summary>The record page example: the Project Tracker's Project page, for a customer (a test saves it, so it stays right).</summary>
    public const string RecordPageExample = """
        {
          "name": "Customer",
          "props": { "title": "{{ customer.record.Name }}", "icon": "building-store" },
          "params": [ { "name": "id", "type": "text" } ],
          "data": [
            { "id": "customer", "name": "customer", "kind": "record", "model": "Customer", "recordId": "{{ page.params.id }}" },
            { "name": "customerJobs", "kind": "model", "model": "Job", "parent": "customer", "relation": "Job.Customer" }
          ],
          "components": [
            { "type": "columns", "name": "actions", "layout": { "x": 0, "y": 0, "w": 12, "h": 1 },
              "props": { "columns": [ { "id": "col1", "span": "fill" }, { "id": "col2", "span": 3, "tablet": 6 } ] },
              "slots": {
                "col2": [ { "type": "button", "name": "editButton", "layout": { "x": 0, "y": 0, "w": 12, "h": 5 }, "props": { "label": "Edit customer", "icon": "pencil" },
                  "events": [ { "event": "click", "action": "controlComponent", "target": "editPanel", "method": "show" } ] } ]
              } },
            { "type": "tabbedContainer", "name": "customerTabs", "layout": { "x": 0, "y": 1, "w": 12, "h": 120 },
              "props": { "tabs": [ { "value": "details", "label": "Details", "icon": "list-details" }, { "value": "jobs", "label": "Jobs", "icon": "tool" } ] },
              "slots": {
                "details": [ { "type": "module", "name": "customerDetails", "layout": { "x": 0, "y": 0, "w": 12, "h": 60 },
                  "props": { "module": "Customer details", "dataInputs": { "record": "customer" } } } ],
                "jobs": [ { "type": "advancedTable", "name": "jobsTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 48 },
                  "props": { "data": { "item": "customerJobs", "pageSize": 25, "sort": { "field": "Due", "descending": true } }, "columns": [
                    { "field": "Title" }, { "field": "Due", "format": "date" }, { "field": "Price", "format": "currency" }, { "field": "StatusId", "label": "Status", "format": "tag" } ] },
                  "events": [ { "event": "rowClick", "action": "goTo", "params": { "page": "Job", "values": { "id": "{{ jobsTable.selectedRow.Id }}" } } } ] } ]
              } }
          ],
          "frames": [
            { "type": "modalPanel", "name": "editPanel", "props": { "title": "Edit customer", "size": "large" },
              "slots": { "body": [ { "type": "module", "name": "customerForm", "layout": { "x": 0, "y": 0, "w": 12, "h": 60 },
                "props": { "module": "Customer form", "dataInputs": { "record": "customer" } } } ] } }
          ]
        }
        """;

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
        What the project's database can't store is in the instructions (LiteDB: no many-to-many; MongoDB: no relations); the check says so too.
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

    private const string Samples = """
        Sample data: records for trying the app, kept with the project and loaded into Development at the next build (in place of the
        samples loaded before; other records stay). save_samples takes a model's records, all of them:
        [
          { "ref": "acme", "Name": "Acme Plumbing", "Email": "office@acme.example" },
          { "ref": "birch", "Name": "Birch & Co", "Email": "hello@birch.example" }
        ]
        and for a Job that belongs to a Customer and has a Status from a dataset:
        [ { "Title": "Fix the boiler", "Due": "2026-12-03", "Customer": "acme", "Status": "open" } ]
        - Values by property name, as their type takes them: text in quotes, numbers, true or false, dates as YYYY-MM-DD, moments as ISO with Z.
        - ref: a name for the record that other samples link to. A has-one relation takes the ref of a sample of its model, or a dataset's value.
          Has-many sides follow from the has-one on the other model. Gears gives each record its Id.
        - Make them realistic and varied: names, places, amounts and dates (around today) that fit what the app is for; a handful to a few
          dozen per model, enough to see lists, filters and charts work. Save the samples of the models others link to first.
        - Required values must be there. Files are left out.
        """;

    // ---- Pages and what's on them ----

    private const string JobsExample = """
        {
          "name": "Jobs",
          "props": { "title": "Jobs" },
          "data": [ { "name": "jobs", "model": "Job" } ],
          "components": [
            {
              "type": "table", "name": "jobsTable", "layout": { "x": 0, "y": 0, "w": 12, "h": 40 },
              "props": { "data": { "item": "jobs", "pageSize": 25, "sort": { "field": "Due" } } },
              "events": [ { "event": "rowClick", "action": "goTo", "params": { "page": "Job", "values": { "id": "{{ jobsTable.selectedRow.Id }}" } } } ]
            }
          ]
        }
        """;

    private static string Pages => $$$"""
        A page is a screen of the app. save_page takes it whole:
        - name: its name (letters, digits, spaces), also its address.
        - props: { "title": "..." } (the title can hold {{ }} expressions).
        - params: values its address gives it ([{ "name": "id", "type": "text" }]), read as {{ page.params.id }}.
        - data: data items, what its components read. A data item names what it reads; it has no filters or sort. Each: a name, a kind, and
          - "kind": "model" (the default): a model's rows (of the Project Database). "include": ["Customer"] (its has-one relations, at most 10):
            each row also carries the related record ({{ jobsTable.selectedRow.Customer.Name }}).
          - "kind": "record": one record, "recordId": "{{ page.params.id }}"; read anywhere on the page as {{ job.record.Title }} (and job.found).
            Without a recordId it reads none until a handler sets it: { "event": "rowClick", "action": "controlComponent", "target": "job", "method": "setRecord",
            "params": { "id": "{{ jobsTable.selectedRow.Id }}" } } (then show a sidePanel with a form on it). Everything reading it follows; "id": "" empties it,
            for a form that makes a new one, which the item then takes.
          - "kind": "query": a shared saved query ("query": its id).
          - A child item reads through a Record item's relation: "parent" (the Record item's id: give it one, "id": "job") and "relation", the parent model's.
            A has-one is a Record item ({ "name": "jobCustomer", "kind": "record", "model": "Customer", "parent": "job", "relation": "Customer" }); a has-many
            a Model item, named for the other side (Note's Job: { "name": "jobNotes", "kind": "model", "model": "Note", "parent": "job", "relation": "Note.Job" }).
            It reads only the parent record's (nothing while there's none), and a row added through it (an editableTable) belongs to the parent.
          - "refreshSeconds": read again every so many seconds (5 to 86400; at least 30 unless it must be live). Its children are read with it.
        - components: a data component reads a data item, and filters and sorts its own rows:
          { "data": { "item": "jobs", "pageSize": 25, "sort": { "field": "Due", "descending": true }, "filters": [ ... ] } }.
          filters: [{ "field": "Due", "operator": "LessThan", "expression": "{{ today }}" }] (and "whenEmpty": Skip, None or Empty), or a fixed "value" ("values" for In and NotIn).
          A relation is filtered on its key field: CustomerId by a Customer's Id ({{ customer.record.Id }}); a dataset's, StatusId, by the dataset's
          values as they're written in it: { "field": "StatusId", "operator": "In", "values": ["open", "scheduled"] }. Gears finds their records.
          Operators: {{{string.Join(", ", Enum.GetNames<FilterOperator>())}}}.
          A container's "filters" are shared: each names a "model", and every component inside reading a Model item of that model adds it to its own
          ({ "filters": [ { "model": "Job", "field": "Due", "operator": "GreaterThanOrEqual", "component": "fromDate" } ] } on a dashboard's container).
        - components: what's on it, each with a type (describe components), a name (camelCase, unique on the page: jobsTable), a layout, props and events.
          The layout is on a grid of {{{ComponentCatalog.Columns}}} columns, in rows of {{{ComponentCatalog.RowHeight}}}px: { "x": 0, "y": 0, "w": 12, "h": 40 }. Place them so they don't overlap.
          Containers hold others in slots: { "slots": { "content": [ ... ] } }.
        - events: what happens, on the page or a component (describe actions).
        Ids are given to what has none. Look a component up (describe "component table") for its props, events and what others read of it.

        How pages should look, with whole examples of a dashboard and a record page: describe design.

        Example, a list of jobs that opens a job:
        {{{JobsExample}}}
        And the Job page it goes to: params [{ "name": "id", "type": "text" }], a data item
        { "name": "job", "kind": "record", "model": "Job", "recordId": "{{ page.params.id }}" },
        a form that reads it ({ "data": { "item": "job" } }), and the title "{{ job.record.Title }}".
        """;

    private static string Components
    {
        get
        {
            var text = new StringBuilder("The components, by group (type: what it is). Look one up with describe \"component <type>\" before you use it.\n");
            foreach (var group in ComponentCatalog.Types.Where(t => t.Placement != ComponentPlacement.Page).GroupBy(t => t.Group))
            {
                text.Append(group.Key).Append(":\n");
                foreach (var type in group)
                    text.Append("- ").Append(type.Type).Append(": ").Append(type.Label)
                        .Append(type.Placement == ComponentPlacement.Frame ? " (a panel of the page: it goes in the page's frames, not its components)" : "")
                        .Append(". ").Append(type.Description).Append('\n');
            }
            return text.ToString();
        }
    }

    private static string Component(string name)
    {
        if (ComponentCatalog.Find(name) is not { } type)
            return $"There's no component {name}. describe components lists them.";
        var text = new StringBuilder();
        text.Append(type.Type).Append(" (").Append(type.Label).Append("): ").Append(type.Description).Append('\n');
        text.Append("Its size when placed: ").Append(type.Width).Append(" columns by ").Append(type.Height).Append(" rows. Its names start ").Append(type.NamePrefix).Append('.').Append('\n');
        if (type.Properties.Count > 0)
        {
            text.Append("Props:\n");
            foreach (var property in type.Properties)
            {
                text.Append("- ").Append(property.Key).Append(" (").Append(property.Kind);
                if (property.Options is { Count: > 0 } options)
                    text.Append(": ").AppendJoin(", ", options.Select(o => o.Value));
                text.Append(')');
                if (property.Default is { } value)
                    text.Append(", default ").Append(value.ToJsonString());
                if (property.Bindable)
                    text.Append(", takes {{ }}");
                text.Append(": ").Append(property.Label);
                if (property.Help is { Length: > 0 } help)
                    text.Append(". ").Append(help);
                text.Append('\n');
            }
        }
        if (type.Events.Count > 0)
            text.Append("Events: ").AppendJoin("; ", type.Events.Select(e => $"{e.Name} ({e.Description})")).Append('\n');
        if (type.State.Count > 0)
            text.Append("What others read of it, by its name: ").AppendJoin("; ", type.State.Select(s => $"{s.Name} ({s.Type}): {s.Description}")).Append('\n');
        if (type.Methods.Count > 0)
            text.Append("What a handler can make it do: ").AppendJoin("; ", type.Methods.Select(m => $"{m.Name}: {m.Description}")).Append('\n');
        if (type.Slots.Count > 0)
            text.Append("Slots: ").AppendJoin(", ", type.Slots.Select(s => $"{s.Name} ({s.Label})")).Append('\n');
        return text.ToString();
    }

    private static string Actions
    {
        get
        {
            var text = new StringBuilder("""
                An event handler: { "event": "click", "action": "...", "target": "...", "params": { ... } }, with "onSuccess" and "onFailure" handlers
                after it, and "when": an expression it runs only while it's true. The actions:

                """);
            foreach (var action in ComponentCatalog.ActionTypes)
            {
                text.Append("- ").Append(action.Name).Append(": ").Append(action.Description);
                if (action.Target is { } target)
                    text.Append(" Its target: a ").Append(target).Append("'s name.");
                if (action.Parameters.Count > 0)
                    text.Append(" Params: ").AppendJoin(", ", action.Parameters.Select(p => $"{p.Name}{(p.Required ? "" : " (optional)")}"));
                text.Append('\n');
            }
            return text.ToString();
        }
    }

    private static string Expressions
    {
        get
        {
            var text = new StringBuilder("""
                Values in {{ }} are expressions, worked out in the page: names and members (jobsTable.selectedRow.Title), text in quotes, numbers, lists,
                + - * / %, comparisons, && || ! ?? and ? :. What they read:
                - page.params.<name>.
                - A component by its name, and what it gives (describe a component); a data item by its name (loading, total; a Record item's record and found).
                - A variable by its name. user.id, user.name, user.email, user.groups. today and now.
                The functions:

                """);
            foreach (var function in PageExpressions.Functions)
                text.Append("- ").Append(function.Signature).Append(": ").Append(function.Description).Append('\n');
            return text.ToString();
        }
    }

    private const string Modules = """
        A module is components to place on pages, like a page without an address. save_module takes
        { "name", "description", "width", "height", "components", "data", "variables" }. Its inputs are variables with "input": true
        ({ "name": "customerId", "type": "text", "input": true }), which a page that places it gives values; inside, they're read by name.
        Its data inputs are data items with "input": true, a Record or Model item the page gives it, with no recordId, include, refresh or events
        ({ "id": "record", "name": "record", "kind": "record", "model": "Customer", "input": true }): inside, a form reads it and child items follow it.
        A page places it with a component { "type": "module", "props": { "module": "CustomerCard", "inputs": { "customerId": "{{ page.params.id }}" },
        "dataInputs": { "record": "customer" } } } (each data input given one of the page's items of its kind and model; one given none reads nothing),
        and reads its components as {{ customerCard1.ordersTable.selectedRow }}.
        """;

    private const string Menu = """
        The app's menu (save_menu takes it whole): { "menu": [ { "name": "Jobs", "children": [ { "name": "Schedule" } ] } ], "hidden": [ "Job" ], "access": { "Reports": [ "Managers" ] } }.
        Each item names a page; children nest under it. hidden: pages left out of the menu, opened only by going to them (a record's page).
        access: the User Groups that may open a page (none: everyone in the project). Every page should be in the menu or hidden.
        """;

    private static string Footer => $$"""
        The footer shows under every page: { "components": [ ... ], "props": { "padding": "..." } }, laid out like a page's.
        It takes these components: {{string.Join(", ", FooterRules.Types.Order(StringComparer.Ordinal))}}.
        """;

    // ---- Workflows and nodes ----

    private const string Workflows = """
        A workflow is an automation: nodes joined by connections, run by Gears when its trigger fires (or by hand). save_workflow takes it whole:
        {
          "name": "Job closed",
          "description": "Tells the customer when their job is done.",
          "nodes": [
            { "id": "trigger", "type": "<a trigger's type>", "settings": { ... } },
            { "id": "mail", "type": "<a node's type>", "settings": { ... } }
          ],
          "connections": [ { "from": "trigger", "output": "success", "to": "mail" } ]
        }
        The first node is its trigger. describe nodes lists them by category; look each up (describe "node <type>") for its settings and outputs
        before you use it. Settings can hold {{ }} expressions over the item that reaches the node ({{ item.Title }}),
        and read a record by its key: {{ record('Customer', CustomerId).Email }} (a third value names a database: record('Contact', id, 'CRM')).
        A connection goes from a node's output (success, or another it names) to the next node.
        """;

    private static string Nodes
    {
        get
        {
            var text = new StringBuilder("The nodes, by category (type: what it does). Look one up with describe \"node <type>\" for its settings and outputs.\n");
            foreach (var group in NodeCatalogs.Standard.Where(n => !n.WorkerOnly).GroupBy(n => n.Category ?? "Other"))
            {
                text.Append(group.Key).Append(":\n");
                foreach (var node in group)
                    text.Append("- ").Append(node.Key).Append(": ").Append(node.Name).Append(node.Description is { Length: > 0 } d ? ". " + d : "").Append('\n');
            }
            return text.ToString();
        }
    }

    private static string Node(string name)
    {
        if (NodeCatalogs.Standard.FirstOrDefault(n => string.Equals(n.Key, name, StringComparison.OrdinalIgnoreCase)) is not { } node)
            return $"There's no node {name}. describe nodes lists them.";
        var text = new StringBuilder();
        text.Append(node.Key).Append(" (").Append(node.Name).Append(')');
        if (node.Description is { Length: > 0 } description)
            text.Append(": ").Append(description);
        text.Append('\n');
        if (node.WorkerOnly)
            text.Append("It runs only in pipelines, not in workflows.\n");
        text.Append("Outputs: ").AppendJoin(", ", node.Outputs).Append('\n');
        if (node.Settings.Count > 0)
        {
            text.Append("Settings:\n");
            foreach (var setting in node.Settings)
            {
                text.Append("- ").Append(setting.Name).Append(" (").Append(setting.Type).Append(setting.Required ? ", required" : "");
                if (setting.Options is { Count: > 0 } options)
                    text.Append(": ").AppendJoin(", ", options);
                text.Append("): ").Append(setting.Label);
                if (setting.Description is { Length: > 0 } help)
                    text.Append(". ").Append(help);
                if (setting.When is { } when)
                    text.Append(" (when ").Append(when.Setting).Append(" is ").AppendJoin(" or ", when.Values).Append(')');
                text.Append('\n');
            }
        }
        if (node.Sends is { } sends)
            text.Append("It sends items like: ").Append(sends.ToJsonString()).Append('\n');
        return text.ToString();
    }
}
