using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Data.Code;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Datasets: records with Order and Value in the spec, their options beside it; relations to them
/// shaped by the dataset (a has one, or a one-sided many-to-many); checked, compiled and compared.
/// </summary>
public class DatasetTests
{
    /// <summary>A shop whose products have a Priority (select one) and Tags (multi-select), and a numeric Rating dataset.</summary>
    private static ModelDocument Shop() => new()
    {
        Interface = "IOnlineShop",
        Models =
        [
            new RecordModel
            {
                Name = "Product",
                Properties = [new() { Name = "Name", Type = PropertyType.String, Required = true, MaxLength = 200 }],
                // The Studio sends any kind; the dataset decides.
                Relations =
                [
                    new() { Name = "Priority", Kind = RelationKind.HasMany, Target = "Priority" },
                    new() { Name = "Tags", Kind = RelationKind.HasOne, Target = "Tag" },
                    new() { Name = "Rating", Kind = RelationKind.HasOne, Target = "Rating" }
                ]
            }
        ],
        Datasets =
        [
            new() { Name = "Priority", ValueType = PropertyType.String, PromoteValues = true },
            new() { Name = "Tag", ValueType = PropertyType.String, Multiple = true, AllowNew = true },
            new() { Name = "Rating", ValueType = PropertyType.Int }
        ]
    };

    private static CodeAssembly Merge(ModelDocument document, DataSourceProvider provider = DataSourceProvider.PgSql)
    {
        Assert.Empty(ModelMapper.Validate(document, provider));
        return ModelMapper.Merge(CodeAssembly.Create("OnlineShop.Models"), Datasets.Expand(document), provider);
    }

    [Fact]
    public void Datasets_are_records_with_order_and_value_and_read_back_with_their_options()
    {
        var document = Shop();
        var spec = Merge(document);
        Assert.True(spec.Validate().Success, spec.Validate().ToString());

        var priority = spec.Classes.Single(c => c.Name == "Priority");
        Assert.Equal(["Order", "Value", "DisplayValue", "Retired"], priority.Properties.Select(p => p.Name));
        var value = priority.Properties.Single(p => p.Name == "Value");
        Assert.Contains(value.Attributes, a => a.Type.Name.StartsWith("MaxLength"));
        Assert.Contains(value.Attributes, a => a.Type.Name.StartsWith("DbIndex"));
        Assert.Equal("int", spec.Classes.Single(c => c.Name == "Rating").Properties.Single(p => p.Name == "Value").Type.Name);

        var read = Datasets.Split(ModelMapper.Read(spec), Datasets.Options(document));
        Assert.Equal(["Product"], read.Models.Select(m => m.Name));
        Assert.Equal(["Priority", "Rating", "Tag"], read.Datasets.Select(d => d.Name));
        var tag = read.Datasets.Single(d => d.Name == "Tag");
        Assert.Equal((PropertyType.String, true, true, false), (tag.ValueType, tag.Multiple, tag.AllowNew, tag.PromoteValues));
        Assert.Equal(PropertyType.Int, read.Datasets.Single(d => d.Name == "Rating").ValueType);

        // Select one is a has one with its key; multi-select a many-to-many the dataset doesn't list.
        var relations = read.Models.Single().Relations;
        var single = relations.Single(r => r.Name == "Priority");
        Assert.Equal((RelationKind.HasOne, InverseKind.SingleSided), (single.Kind, single.InverseRelation!.Value));
        var many = relations.Single(r => r.Name == "Tags");
        Assert.Equal((RelationKind.HasMany, InverseKind.ToMany, null), (many.Kind, many.InverseRelation!.Value, many.InverseProperty));
        Assert.Contains(spec.Classes.Single(c => c.Name == "Product").Properties, p => p.Name == "PriorityId");

        // Saving again changes nothing.
        Assert.Empty(ModelDiff.Compare(ModelMapper.Read(spec), Datasets.Expand(read)));
    }

    [Fact]
    public void The_code_compiles()
    {
        _ = typeof(Ternary.Data.PgSql.PgSqlDataSourceFactory).Assembly;
        _ = typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly;
        _ = typeof(Microsoft.Extensions.Logging.ILogger).Assembly;
        _ = typeof(System.ComponentModel.DataAnnotations.RequiredAttribute).Assembly;
        var result = CodeCompiler.Compile(Merge(Shop()));
        Assert.True(result.Success, result.ToString());
    }

    [Fact]
    public void Datasets_are_checked()
    {
        var document = Shop();
        document.Datasets.Add(new() { Name = "Product" });
        document.Datasets.Add(new() { Name = "Flag", ValueType = PropertyType.Bool });
        var issues = ModelMapper.Validate(document, DataSourceProvider.PgSql);
        Assert.Contains(issues, i => i.Path == "datasets[3].name" && i.Message.Contains("There's a model named Product"));
        Assert.Contains(issues, i => i.Path == "datasets[4].valueType");
        // Relations to datasets aren't "no such model".
        Assert.DoesNotContain(issues, i => i.Path.StartsWith("models[0].relations"));

        var mongo = ModelMapper.Validate(Shop(), DataSourceProvider.MongoDb);
        Assert.Contains(mongo, i => i.Path == "datasets[1].multiple");
    }

    private static string[] Data(IEnumerable<DatasetEntry>? entries) => [.. (entries ?? []).Select(e => e.Value)];

    [Fact]
    public void Values_are_kept_with_the_options_and_synced_by_what_changed()
    {
        var document = Shop();
        var priority = document.Datasets.Single(d => d.Name == "Priority");
        priority.Values = [new() { Value = " Low " }, new() { Value = "Medium" }, new() { Value = "High", Display = "High!" }];
        document.Datasets.Single(d => d.Name == "Rating").Values = [new() { Value = "01", Display = "One" }, new() { Value = "2" }];
        var options = Datasets.Options(document);
        Assert.Equal([new DatasetEntry("Low", "Low"), new("Medium", "Medium"), new("High", "High!")], options.Single(o => o.Name == "Priority").Values);
        // A number's display value is any text; left empty, it's the number.
        Assert.Equal([new DatasetEntry("1", "One"), new("2", "2")], options.Single(o => o.Name == "Rating").Values);
        Assert.True(Datasets.Same(options, Datasets.Options(document)));

        // A new dataset's values are all written.
        var first = Datasets.Sync([], document);
        Assert.Equal(["Low", "Medium", "High"], Data(first.Single(s => s.Name == "Priority").Values));
        Assert.DoesNotContain(first, s => s.Name == "Tag");

        // Read back: Medium renamed Normal, Low removed, High first, Urgent added.
        var read = Datasets.Split(ModelMapper.Read(Merge(document)), options);
        var values = read.Datasets.Single(d => d.Name == "Priority").Values;
        Assert.Equal(["Low", "Medium", "High"], values.Select(v => v.OriginalValue));
        Assert.Equal("High!", values.Single(v => v.Value == "High").Display);
        values.Single(v => v.Value == "Medium").Value = "Normal";
        values.RemoveAll(v => v.Value == "Low");
        values.Reverse();
        values.Add(new() { Value = "Urgent" });
        var sync = Datasets.Sync(options, read).Single();
        Assert.Equal("Priority", sync.Name);
        Assert.Equal(["High", "Normal", "Urgent"], Data(sync.Values));
        Assert.Equal([new DatasetRename("Medium", "Normal")], sync.Renames);
        Assert.Equal(["Low"], sync.Removed);
        var changes = Datasets.CompareOptions(options, read).ToList();
        Assert.Contains(changes, c => c.Risk == ChangeRisk.Safe && c.Description.StartsWith("1 value added; renamed Medium to Normal."));
        Assert.Contains(changes, c => c.Risk == ChangeRisk.Risky && c.Description.StartsWith("Removed Low."));

        // Only a new display value is still a change to write.
        var relabeled = Datasets.Split(ModelMapper.Read(Merge(document)), options);
        relabeled.Datasets.Single(d => d.Name == "Priority").Values[0].Display = "Lowest";
        Assert.Equal(new DatasetEntry("Low", "Lowest"), Datasets.Sync(options, relabeled).Single().Values[0]);

        // Promoting writes the promoted values of datasets with Promote values, and removes what's gone.
        var promotedPriority = Assert.Single(Datasets.Promote(options, Datasets.Options(read)));
        Assert.Equal(["High", "Normal", "Urgent"], Data(promotedPriority.Values));
        Assert.Equal(["Low", "Medium"], promotedPriority.Removed);
    }

    [Fact]
    public void Older_options_files_read_plain_values()
    {
        var options = System.Text.Json.JsonSerializer.Deserialize<List<DatasetOptions>>(
            """[{"name":"Priority","multiple":false,"allowNew":false,"promoteValues":true,"values":["Low",{"value":"High","display":"Top"}]}]""",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        Assert.Equal([new DatasetEntry("Low", "Low"), new("High", "Top")], options[0].Values);
        Assert.Equal(DatasetSort.None, options[0].Sort);
    }

    [Fact]
    public void A_sort_orders_the_values_and_indexes_its_field()
    {
        var document = Shop();
        var rating = document.Datasets.Single(d => d.Name == "Rating");
        rating.Values = [new() { Value = "10", Display = "Ten" }, new() { Value = "2", Display = "two" }, new() { Value = "1", Display = "One" }];

        rating.Sort = DatasetSort.ValueAscending;
        Assert.Equal(["1", "2", "10"], Data(Datasets.Entries(rating)));
        rating.Sort = DatasetSort.ValueDescending;
        Assert.Equal(["10", "2", "1"], Data(Datasets.Entries(rating)));
        rating.Sort = DatasetSort.DisplayAscending;
        Assert.Equal(["One", "Ten", "two"], Datasets.Entries(rating).Select(e => e.Display));
        rating.Sort = DatasetSort.None;
        Assert.Equal(["10", "2", "1"], Data(Datasets.Entries(rating)));

        // The sort's field is indexed in its direction; both values stay unique.
        rating.Sort = DatasetSort.DisplayDescending;
        var record = Datasets.Record(rating);
        var display = record.Properties.Single(p => p.Name == Datasets.DisplayProperty);
        var value = record.Properties.Single(p => p.Name == Datasets.ValueProperty);
        Assert.Equal((true, true, false), (display.Unique, display.IndexDescending, value.IndexDescending));
        var spec = Merge(document);
        var read = ModelMapper.Read(spec).Models.Single(m => m.Name == "Rating").Properties.Single(p => p.Name == Datasets.DisplayProperty);
        Assert.True(read.IndexDescending);
        Assert.Equal(["Order", "Value", "DisplayValue", "Retired"], spec.Classes.Single(c => c.Name == "Rating").Properties.Select(p => p.Name));

        // Changing the sort replaces the index: a settings change the save migrates.
        var saved = Datasets.Split(ModelMapper.Read(spec), Datasets.Options(document));
        saved.Datasets.Single(d => d.Name == "Rating").Sort = DatasetSort.ValueDescending;
        Assert.Contains(ModelDiff.Compare(ModelMapper.Read(spec), Datasets.Expand(saved)), c => c.Target == "Rating › DisplayValue");
        Assert.Contains(Datasets.CompareOptions(Datasets.Options(document), saved), c => c.Description.StartsWith("Now sorted by data value, descending"));
    }

    [Fact]
    public void Values_are_checked()
    {
        var document = Shop();
        document.Datasets.Single(d => d.Name == "Priority").Values =
            [new() { Value = "High" }, new() { Value = "high" }, new() { Value = " " }, new() { Value = "Top", Display = "HIGH" }];
        document.Datasets.Single(d => d.Name == "Rating").Values = [new() { Value = "2.5" }, new() { Value = "five" }];
        var issues = ModelMapper.Validate(document, DataSourceProvider.PgSql);
        Assert.Contains(issues, i => i.Path == "datasets[0].values[1].value" && i.Message == "high is listed twice.");
        Assert.Contains(issues, i => i.Path == "datasets[0].values[2].value" && i.Message == "A data value can't be empty.");
        // Display values are unique too, ignoring case.
        Assert.Contains(issues, i => i.Path == "datasets[0].values[3].display" && i.Message == "HIGH is shown twice: display values are unique too.");
        Assert.Contains(issues, i => i.Path == "datasets[2].values[0].value" && i.Message == "2.5 isn't a whole number.");
        Assert.Contains(issues, i => i.Path == "datasets[2].values[1].value" && i.Message == "five isn't a whole number.");
    }

    [Fact]
    public void Option_changes_show_in_the_diff()
    {
        var before = Datasets.Options(Shop());
        var after = Datasets.Split(ModelMapper.Read(Merge(Shop())), before);
        var tag = after.Datasets.Single(d => d.Name == "Tag");
        tag.Multiple = false;
        tag.AllowNew = false;
        var changes = Datasets.CompareOptions(before, after).ToList();
        Assert.Contains(changes, c => c.Target == "Tag" && c.Risk == ChangeRisk.Risky && c.Description.StartsWith("Now select one"));
        Assert.Contains(changes, c => c.Target == "Tag" && c.Description == "App users can only pick existing values.");
    }
}
