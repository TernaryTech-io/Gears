using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Ternary.Data;
using Ternary.Data.Query;
using Ternary.Gears.Modeling;
using Ternary.Gears.Querying;

namespace Ternary.Gears.Views;

/// <summary>A problem with a view: what it refers to doesn't exist or doesn't fit.</summary>
/// <param name="View">The view's name.</param>
/// <param name="Path">Where in it, such as <c>columns[2].field</c>; empty for the whole view.</param>
/// <param name="Message">What's wrong, for people.</param>
public sealed record ViewIssue(string View, string Path, string Message);

/// <summary>Checks views against the model, writes them as JSON, and makes each model's defaults.</summary>
public static partial class ViewRules
{
    /// <summary>The folder views are stored in, relative to the repository.</summary>
    public const string Folder = ".gears/views";

    /// <summary>How view files are written: camelCase, indented, without empty values.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Whether <paramref name="name"/> can name a view: letters, digits, spaces, '-' and '_', at most 80.</summary>
    public static bool IsValidName(string name) => ValidName().IsMatch(name);

    /// <summary>The file a view is stored in, relative to the repository.</summary>
    public static string PathOf(string name) => $"{Folder}/{name}.json";

    /// <summary>Reads a view file.</summary>
    /// <exception cref="GearsException">It isn't a view.</exception>
    public static ViewDefinition Parse(string json, string file)
    {
        try
        {
            return JsonSerializer.Deserialize<ViewDefinition>(json, Json) ?? throw new JsonException("Empty.");
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            throw new GearsException(GearsError.Validation, $"{file} isn't a view: {e.Message}", e);
        }
    }

    /// <summary>A view as its file's text.</summary>
    public static string Serialize(ViewDefinition view) => JsonSerializer.Serialize(view, Json) + "\n";

    #region Validation

    /// <summary>Everything wrong with <paramref name="views"/> for the model; empty when they all fit.</summary>
    public static List<ViewIssue> Validate(IReadOnlyList<ViewDefinition> views, ModelDocument document, DataSourceProvider provider)
    {
        var schema = new Schema(document, provider);
        var byName = new Dictionary<string, ViewDefinition>(StringComparer.OrdinalIgnoreCase);
        List<ViewIssue> issues = [];
        foreach (var view in views)
        {
            if (!IsValidName(view.Name))
                issues.Add(new(view.Name, "name", "Name it with letters, digits, spaces, - or _ (at most 80)."));
            else if (!byName.TryAdd(view.Name, view))
                issues.Add(new(view.Name, "name", $"There's already a view or page named {view.Name}."));
        }
        foreach (var view in views)
        {
            void Add(string path, string message) => issues.Add(new(view.Name, path, message));
            if (view is ModelView modelView)
            {
                if (schema.Model(modelView.Model) is not { } model)
                {
                    Add("model", string.IsNullOrEmpty(modelView.Model) ? "Choose a model." : $"There's no model {modelView.Model}.");
                    continue;
                }
                ValidateModelView(modelView, model, schema, byName, Add);
            }
            else if (view is PageView page)
            {
                ValidatePage(page, schema, byName, Add);
            }
        }
        return issues;
    }

    private static void ValidateModelView(ModelView view, RecordModel model, Schema schema, Dictionary<string, ViewDefinition> views, Action<string, string> add)
    {
        switch (view)
        {
            case TableView table:
                if (table.Columns.Count == 0)
                    add("columns", "Add at least one column.");
                for (var i = 0; i < table.Columns.Count; i++)
                    if (!schema.IsColumn(model, table.Columns[i].Field))
                        add($"columns[{i}].field", $"{model.Name} has no property or relation {table.Columns[i].Field}.");
                if (table.PageSize is < 1 or > 1000)
                    add("pageSize", "Show between 1 and 1000 rows per page.");
                try
                {
                    // Translating checks the fields, the operators and the values.
                    QueryTranslator.Translate(new QueryModel { Source = model.Name, Filter = table.Filter, Sort = table.Sort }, schema.Source(model), QueryDialect.Sqlite);
                }
                catch (QueryException e)
                {
                    add("filter", e.Message);
                }
                CheckLink(table.Form, "form", typeof(FormView), model, views, add);
                CheckLink(table.Detail, "detail", typeof(DetailView), model, views, add);
                break;
            case FormView form:
                CheckSections(form.Sections, model, schema, add);
                break;
            case DetailView detail:
                CheckSections(detail.Sections, model, schema, add);
                CheckLink(detail.Form, "form", typeof(FormView), model, views, add);
                for (var i = 0; i < detail.Related.Count; i++)
                {
                    var related = detail.Related[i];
                    var relation = model.Relations.FirstOrDefault(r => r.Name == related.Relation && r.Kind == RelationKind.HasMany);
                    if (relation is null)
                        add($"related[{i}].relation", $"{model.Name} has no has-many relation {related.Relation}.");
                    else if (schema.InverseKey(relation) is null)
                        add($"related[{i}].relation", $"{relation.Target} doesn't point back to {model.Name}, so its records can't be listed yet. Give {relation.Name} an inverse has-one.");
                    else if (!views.TryGetValue(related.View, out var list) || list is not TableView { } t || t.Model != relation.Target)
                        add($"related[{i}].view", $"Choose a table of {relation.Target}.");
                }
                break;
        }
    }

    private static void CheckSections(List<ViewSection> sections, RecordModel model, Schema schema, Action<string, string> add)
    {
        if (sections.Sum(s => s.Fields.Count) == 0)
            add("sections", "Add at least one field.");
        for (var s = 0; s < sections.Count; s++)
        {
            if (sections[s].Columns is not (1 or 2))
                add($"sections[{s}].columns", "Use one or two columns.");
            for (var f = 0; f < sections[s].Fields.Count; f++)
                if (!schema.IsField(model, sections[s].Fields[f].Field))
                    add($"sections[{s}].fields[{f}].field", $"{model.Name} has no property or has-one relation {sections[s].Fields[f].Field}.");
        }
    }

    private static void CheckLink(string? name, string path, Type kind, RecordModel model, Dictionary<string, ViewDefinition> views, Action<string, string> add)
    {
        if (name is null)
            return;
        if (!views.TryGetValue(name, out var view) || view.GetType() != kind || ((ModelView)view).Model != model.Name)
            add(path, $"There's no {(kind == typeof(FormView) ? "form" : "detail view")} of {model.Name} named {name}.");
    }

    private static void ValidatePage(PageView page, Schema schema, Dictionary<string, ViewDefinition> views, Action<string, string> add)
    {
        if (page.Items.Count == 0)
            add("items", "Add at least one view.");
        for (var i = 0; i < page.Items.Count; i++)
        {
            var item = page.Items[i];
            if (!views.TryGetValue(item.View, out var view) || view is not ModelView itemView)
            {
                add($"items[{i}].view", $"There's no view named {item.View}.");
                continue;
            }
            if (item.Master is null)
                continue;
            var master = page.Items.Take(i).FirstOrDefault(m => string.Equals(m.View, item.Master, StringComparison.OrdinalIgnoreCase));
            if (master is null || !views.TryGetValue(master.View, out var masterView) || masterView is not TableView masterTable)
            {
                add($"items[{i}].master", $"Choose a table above {item.View} on the page.");
                continue;
            }
            if (schema.Model(itemView.Model) is { } model && !schema.Links(model, masterTable.Model).Contains(item.Link ?? ""))
            {
                var links = schema.Links(model, masterTable.Model);
                add($"items[{i}].link", links.Count > 0
                    ? $"{itemView.Model} can follow {masterTable.Model} by {string.Join(" or ", links)}."
                    : $"{itemView.Model} has no relation to {masterTable.Model}, so it can't follow it.");
            }
        }
    }

    /// <summary>The model's names for views: properties, relations, foreign keys.</summary>
    private sealed class Schema(ModelDocument document, DataSourceProvider provider)
    {
        private readonly Dictionary<string, RecordModel> _models = document.Models
            .GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
        private readonly IReadOnlyList<QuerySourceInfo> _sources = QuerySchema.Build(document, provider);

        public RecordModel? Model(string name) => _models.GetValueOrDefault(name);

        public QuerySource Source(RecordModel model) => _sources.First(s => s.Source.Name == model.Name).Source;

        /// <summary>A property, a has-one relation or a multi-select (a one-sided many-to-many): what forms and detail views show.</summary>
        public bool IsField(RecordModel model, string field)
            => model.Properties.Any(p => p.Name == field)
                || model.Relations.Any(r => r.Name == field && (ModelMapper.ForeignKeyOf(r) is not null || ModelMapper.IsOneSidedManyToMany(r)));

        /// <summary>A field, or <c>Id</c>: what tables show.</summary>
        public bool IsColumn(RecordModel model, string field) => field == "Id" || IsField(model, field);

        /// <summary>The foreign key on a has-many's targets that points back, or <see langword="null"/> when they don't.</summary>
        public string? InverseKey(RelationModel relation)
            => Model(relation.Target)?.Relations.FirstOrDefault(r => r.Name == relation.InverseProperty) is { } inverse ? ModelMapper.ForeignKeyOf(inverse) : null;

        /// <summary>How a view of <paramref name="model"/> can follow a table of <paramref name="master"/>.</summary>
        public List<string> Links(RecordModel model, string master)
            => model.Name == master ? ["Id"] : [.. model.Relations.Where(r => r.Target == master).Select(ModelMapper.ForeignKeyOf).OfType<string>()];
    }

    #endregion

    #region Defaults

    /// <summary>
    /// The views a new model starts with: a table that opens a detail view and edits through a
    /// form, and a page showing the table. Names already in <paramref name="taken"/> are skipped.
    /// </summary>
    public static List<ViewDefinition> Defaults(RecordModel model, ModelDocument document, ISet<string> taken)
    {
        var fields = model.Properties.Where(p => p.Name.Length > 0).Select(p => p.Name)
            .Concat(model.Relations.Where(r => ModelMapper.ForeignKeyOf(r) is not null || ModelMapper.IsOneSidedManyToMany(r)).Select(r => r.Name))
            .ToList();
        var plural = Plural(ModelMapper.DisplayName(model.Name));
        var table = new TableView
        {
            Name = $"{model.Name} table",
            Title = plural,
            Model = model.Name,
            Columns = [.. fields.Take(6).Select(f => new ViewColumn(f))],
            Form = $"{model.Name} form",
            Detail = $"{model.Name} detail"
        };
        var form = new FormView
        {
            Name = $"{model.Name} form",
            Model = model.Name,
            Sections = [new ViewSection { Columns = fields.Count > 4 ? 2 : 1, Fields = [.. fields.Select(f => new ViewField { Field = f })] }]
        };
        var targets = document.Models.ToDictionary(m => m.Name);
        var detail = new DetailView
        {
            Name = $"{model.Name} detail",
            Model = model.Name,
            Form = form.Name,
            Sections = [new ViewSection { Columns = fields.Count > 4 ? 2 : 1, Fields = [.. fields.Select(f => new ViewField { Field = f })] }],
            Related =
            [
                .. model.Relations
                    .Where(r => r.Kind == RelationKind.HasMany && targets.TryGetValue(r.Target, out var target)
                        && target.Relations.FirstOrDefault(i => i.Name == r.InverseProperty) is { } inverse && ModelMapper.ForeignKeyOf(inverse) is not null)
                    .Select(r => new RelatedList { Relation = r.Name, View = $"{r.Target} table" })
            ]
        };
        var page = new PageView { Name = Plural(model.Name), Title = plural, Items = [new PageItem { View = table.Name }] };
        return [.. new ViewDefinition[] { table, form, detail, page }.Where(v => !taken.Contains(v.Name))];
    }

    /// <summary>"Product" → "Products", "Category" → "Categories", "Box" → "Boxes".</summary>
    public static string Plural(string name)
    {
        if (name.Length > 1 && name.EndsWith('y') && !"aeiou".Contains(char.ToLowerInvariant(name[^2])))
            return name[..^1] + "ies";
        if (name.EndsWith('s') || name.EndsWith('x') || name.EndsWith("ch") || name.EndsWith("sh"))
            return name + "es";
        return name + "s";
    }

    #endregion

    [GeneratedRegex(@"^[\p{L}\p{Nd}][\p{L}\p{Nd} _-]{0,79}$")]
    private static partial Regex ValidName();
}
