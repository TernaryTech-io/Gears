using Ternary.Data.Query;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Querying;

/// <summary>
/// A relationship a query can join along, from one model (Query-Joins-Plan, step 2): what it joins,
/// whether each row can match many, and the fields it matches.
/// </summary>
/// <param name="Name">
/// What a join names it by (<see cref="QueryJoin.Relation"/>): the relation's name on the model
/// (<c>Customer</c>, <c>Lines</c>), or, for the other side of a relation another model holds without
/// an inverse, <c>{Model}.{Relation}</c> (<c>Order.Customer</c> from Customer: its orders).
/// </param>
/// <param name="Target">The model or dataset it joins.</param>
/// <param name="Many">Whether a row can match several of the target's: the joined rows multiply.</param>
/// <param name="On">The fields that must be equal: the model's, then the target's. Empty when it goes through <paramref name="Link"/>.</param>
/// <param name="Link">For a many-to-many: the join table it goes through.</param>
public sealed record QueryRelation(string Name, string Target, bool Many, IReadOnlyList<JoinMatch> On, QueryLink? Link = null);

/// <summary>A many-to-many's join table, as EF Core made it (<see cref="JoinTables"/>).</summary>
/// <param name="Table">The table (<c>PersonSkill</c>).</param>
/// <param name="Schema">Its schema; <see langword="null"/> where the database has none.</param>
/// <param name="From">The model's key and the table's column holding it (<c>Id</c> = <c>PersonId</c>).</param>
/// <param name="To">The table's column holding the target's key, and that key (<c>SkillsId</c> = <c>Id</c>).</param>
public sealed record QueryLink(string Table, string? Schema, JoinMatch From, JoinMatch To);

/// <summary>
/// The relationships of a project's models as queries join them, and the expansion of a query's
/// relationship joins into the field pairs the translators match.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The Project Database's (<see cref="Of"/>): a has one by its key (<c>Order.CustomerId</c>),
/// a has many by the key its targets hold (the inverse's, or <c>{Model}Id</c> for a single-sided
/// one), a many-to-many through the join table EF made (read from the model snapshot: without
/// one there, it isn't offered), and a dataset property like any has one or multi-select
/// many-to-many. One-to-ones (EF picks the key's side) and lists stored with the
/// record aren't joined.</item>
/// <item>A Database Data Source's (<see cref="OfDatabase"/>): its foreign keys (a has one's
/// <see cref="RelationModel.ForeignKey"/> with the target's key columns), and a has many that's
/// their other side.</item>
/// <item>Relations another model holds without an inverse are offered from the target too, named
/// <c>{Model}.{Relation}</c>.</item>
/// </list>
/// </remarks>
public static class QueryRelations
{
    /// <summary>The name a hidden join through a many-to-many's join table gets: the join's, and a <c>~</c>.</summary>
    public static string LinkJoinName(string join) => join + "~";

    /// <summary>The query source name of a join table: <c>~{Table}</c>, apart from every model's.</summary>
    public static string LinkSourceName(string table) => "~" + table;

    /// <summary>The relationships <paramref name="model"/> (a Project Database model or dataset) can join along.</summary>
    /// <param name="document">The project's model.</param>
    /// <param name="model">The model or dataset.</param>
    /// <param name="joinTables">The join tables the database has (<see cref="JoinTables.Parse"/>), for many-to-manys.</param>
    public static IReadOnlyList<QueryRelation> Of(ModelDocument document, string model, IReadOnlyList<JoinTable> joinTables)
    {
        var own = document.Models.FirstOrDefault(m => m.Source is null && m.Name == model);
        List<QueryRelation> found = [];
        foreach (var relation in own?.Relations ?? [])
        {
            if (Forward(document, own!, relation, joinTables) is { } joined)
                found.Add(joined);
        }
        // The other side of relations other models hold without an inverse.
        foreach (var owner in document.Models.Where(m => m.Source is null && m.Name.Length > 0))
            foreach (var relation in owner.Relations.Where(r => r.Target == model && string.IsNullOrWhiteSpace(r.InverseProperty)))
                if (Backward(owner, relation, joinTables) is { } joined)
                    found.Add(joined);
        return found;
    }

    private static QueryRelation? Forward(ModelDocument document, RecordModel model, RelationModel relation, IReadOnlyList<JoinTable> joinTables)
    {
        if (relation.Name.Length == 0 || relation.Embeds || relation.StoreAsCollection || !Joinable(document, relation.Target))
            return null;
        if (relation.Kind == RelationKind.HasOne)
            return ModelMapper.ForeignKeyOf(relation) is { } key
                ? new QueryRelation(relation.Name, relation.Target, Many: false, [new JoinMatch(key, "Id")])
                : null;
        if (ModelMapper.IsSingleSidedHasMany(relation))
            return new QueryRelation(relation.Name, relation.Target, Many: true, [new JoinMatch("Id", ModelMapper.KeptKeyOf(model.Name))]);
        var inverse = string.IsNullOrWhiteSpace(relation.InverseProperty) ? null
            : document.Models.FirstOrDefault(m => m.Name == relation.Target)?.Relations.FirstOrDefault(r => r.Name == relation.InverseProperty);
        if (inverse is { Kind: RelationKind.HasOne })
            return ModelMapper.ForeignKeyOf(inverse) is { } key
                ? new QueryRelation(relation.Name, relation.Target, Many: true, [new JoinMatch("Id", key)])
                : null;
        // A many-to-many, both sides listing the other or only this one (a multi-select dataset).
        if ((inverse is { Kind: RelationKind.HasMany } || ModelMapper.IsOneSidedManyToMany(relation))
            && Link(joinTables, model.Name, relation) is { } link)
            return new QueryRelation(relation.Name, relation.Target, Many: true, [], link);
        return null;
    }

    private static QueryRelation? Backward(RecordModel owner, RelationModel relation, IReadOnlyList<JoinTable> joinTables)
    {
        if (relation.Name.Length == 0 || relation.Embeds || relation.StoreAsCollection)
            return null;
        var name = $"{owner.Name}.{relation.Name}";
        if (relation.Kind == RelationKind.HasOne)
            return ModelMapper.ForeignKeyOf(relation) is { } key
                ? new QueryRelation(name, owner.Name, Many: true, [new JoinMatch("Id", key)])
                : null;
        if (ModelMapper.IsSingleSidedHasMany(relation))
            return new QueryRelation(name, owner.Name, Many: false, [new JoinMatch(ModelMapper.KeptKeyOf(owner.Name), "Id")]);
        if (ModelMapper.IsOneSidedManyToMany(relation) && Link(joinTables, owner.Name, relation) is { } link)
            // The same table, read from the other end.
            return new QueryRelation(name, owner.Name, Many: true, [],
                link with { From = new JoinMatch(link.To.To, link.To.From), To = new JoinMatch(link.From.To, link.From.From) });
        return null;
    }

    /// <summary>
    /// The join table of a many-to-many from <paramref name="model"/>: the one with keys to both
    /// models. When two many-to-manys join the same models, the one whose column for the target
    /// starts with the relation's name (EF names it by the navigation: <c>TagsId</c>). A model
    /// joined to itself isn't offered: its two columns can't be told apart.
    /// </summary>
    private static QueryLink? Link(IReadOnlyList<JoinTable> joinTables, string model, RelationModel relation)
    {
        if (model == relation.Target)
            return null;
        var candidates = joinTables
            .Where(t => t.Keys.Any(k => k.Model == model) && t.Keys.Any(k => k.Model == relation.Target))
            .ToList();
        var table = candidates.Count == 1 ? candidates[0]
            : candidates.Where(t => t.Keys.First(k => k.Model == relation.Target).Column.StartsWith(relation.Name, StringComparison.Ordinal)).ToList() is [var only] ? only
            : null;
        return table is null ? null
            : new QueryLink(table.Table, table.Schema,
                new JoinMatch("Id", table.Keys.First(k => k.Model == model).Column),
                new JoinMatch(table.Keys.First(k => k.Model == relation.Target).Column, "Id"));
    }

    private static bool Joinable(ModelDocument document, string target)
        => document.Models.Any(m => m.Source is null && m.Name == target) || document.Datasets.Any(d => d.Name == target);

    /// <summary>The relationships a Database Data Source's <paramref name="model"/> can join along, within its database.</summary>
    public static IReadOnlyList<QueryRelation> OfDatabase(IReadOnlyList<RecordModel> models, string model)
    {
        var usable = models.Where(m => !m.Missing && m.Name.Length > 0 && m.StoredName is not null).ToList();
        var own = usable.FirstOrDefault(m => m.Name == model);
        List<QueryRelation> found = [];
        if (own is null)
            return found;
        foreach (var relation in own.Relations.Where(r => !r.Missing && !r.Embeds && r.Name.Length > 0))
        {
            if (usable.FirstOrDefault(m => m.Name == relation.Target) is not { } target)
                continue;
            if (relation.Kind == RelationKind.HasOne && Pairs(own, relation, target) is { } pairs)
                found.Add(new QueryRelation(relation.Name, target.Name, Many: false, pairs));
            else if (relation.Kind == RelationKind.HasMany && !string.IsNullOrWhiteSpace(relation.InverseProperty)
                && target.Relations.FirstOrDefault(r => r.Name == relation.InverseProperty && r.Kind == RelationKind.HasOne && !r.Missing) is { } inverse
                && Pairs(target, inverse, own) is { } back)
                found.Add(new QueryRelation(relation.Name, target.Name, Many: true, [.. back.Select(p => new JoinMatch(p.To, p.From))]));
        }
        foreach (var owner in usable)
            foreach (var relation in owner.Relations.Where(r => r.Target == model && r.Kind == RelationKind.HasOne && !r.Missing && string.IsNullOrWhiteSpace(r.InverseProperty)))
                if (Pairs(owner, relation, own) is { } pairs)
                    found.Add(new QueryRelation($"{owner.Name}.{relation.Name}", owner.Name, Many: true, [.. pairs.Select(p => new JoinMatch(p.To, p.From))]));
        return found;
    }

    /// <summary>A database has one's foreign key properties paired with its target's key properties, in key order; <see langword="null"/> when they don't pair up.</summary>
    private static List<JoinMatch>? Pairs(RecordModel model, RelationModel relation, RecordModel target)
    {
        var keys = (relation.ForeignKey ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var targetKeys = target.Properties.Where(p => p.Key is not null && !p.Missing).OrderBy(p => p.Key).Select(p => p.Name).ToList();
        if (keys.Length == 0 || keys.Length != targetKeys.Count || keys.Any(k => !model.Properties.Any(p => p.Name == k && !p.Missing)))
            return null;
        return [.. keys.Select((k, i) => new JoinMatch(k, targetKeys[i]))];
    }

    /// <summary>
    /// <paramref name="query"/> with its relationship joins as the translators read them: each
    /// join's <see cref="QueryJoin.On"/> (and its source) worked out from its relation, a
    /// many-to-many as two joins through its join table, and <paramref name="sources"/> with those
    /// tables. Without columns chosen, the columns are the main source's fields and the joins' (not
    /// the join tables').
    /// </summary>
    /// <remarks>
    /// A join whose relation is gone (removed, or renamed) keeps the fields it was saved with, if any.
    /// </remarks>
    /// <param name="query">The query; it isn't changed.</param>
    /// <param name="sources">Every source it can name.</param>
    /// <param name="relationsOf">A model's relationships, by its name.</param>
    /// <exception cref="GearsException">A join names a relation its model doesn't have, and has no fields of its own.</exception>
    public static (QueryModel Query, IReadOnlyList<QuerySource> Sources) Expand(QueryModel query, IReadOnlyList<QuerySource> sources,
        Func<string, IReadOnlyList<QueryRelation>> relationsOf)
    {
        if (query.Joins.Count == 0)
            return (query, sources);
        var all = sources.ToList();
        var models = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var joins = new List<QueryJoin>();
        var linked = false;
        foreach (var join in query.Joins)
        {
            var from = string.IsNullOrWhiteSpace(join.From) ? query.Source : models.GetValueOrDefault(join.From.Trim(), join.From.Trim());
            var relation = string.IsNullOrWhiteSpace(join.Relation) ? null
                : relationsOf(from).FirstOrDefault(r => r.Name == join.Relation);
            if (relation is null)
            {
                if (!string.IsNullOrWhiteSpace(join.Relation) && join.On.Count == 0)
                    throw new GearsException(GearsError.Validation, $"{join.Name} follows {join.Relation}, which {from} doesn't have any more. Choose what it joins again.");
                joins.Add(join);
            }
            else if (relation.Link is not { } link)
                joins.Add(Copy(join, relation.Target, join.From, relation.On));
            else
            {
                var table = LinkSourceName(link.Table);
                if (!all.Any(s => s.Name == table))
                    all.Add(new QuerySource(table, link.Table,
                    [
                        new QueryField(link.From.To, link.From.To, QueryFieldType.Key, Nullable: false),
                        new QueryField(link.To.From, link.To.From, QueryFieldType.Key, Nullable: false)
                    ], link.Schema));
                var through = LinkJoinName(join.Name);
                joins.Add(new QueryJoin { Name = through, Source = table, From = join.From, Kind = join.Kind, On = [link.From] });
                joins.Add(Copy(join, relation.Target, through, [link.To]));
                linked = true;
            }
            models[join.Name] = joins[^1].Source;
        }

        var expanded = new QueryModel
        {
            Source = query.Source,
            Joins = joins,
            Columns = query.Columns,
            GroupBy = query.GroupBy,
            Aggregates = query.Aggregates,
            Filter = query.Filter,
            Sort = query.Sort,
            Skip = query.Skip,
            Take = query.Take
        };
        if (linked && query.Columns.Count == 0 && query.GroupBy.Count == 0 && query.Aggregates.Count == 0)
            expanded.Columns =
            [
                .. FieldsOf(all, query.Source).Select(f => f.Name),
                .. query.Joins.SelectMany(j => FieldsOf(all, models[j.Name]).Select(f => $"{j.Name}.{f.Name}"))
            ];
        return (expanded, all);
    }

    private static QueryJoin Copy(QueryJoin join, string source, string? from, IReadOnlyList<JoinMatch> on) => new()
    {
        Name = join.Name,
        Source = source,
        From = from,
        Kind = join.Kind,
        Relation = join.Relation,
        On = [.. on]
    };

    private static IReadOnlyList<QueryField> FieldsOf(IEnumerable<QuerySource> sources, string name)
        => sources.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))?.Fields ?? [];
}
