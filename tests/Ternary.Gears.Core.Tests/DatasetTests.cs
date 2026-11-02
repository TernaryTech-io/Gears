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
        Assert.Equal(["Order", "Value"], priority.Properties.Select(p => p.Name));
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
