using Ternary.Gears.Converters;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

public class ConverterUsesTests
{
    private static readonly List<ConverterDefinition> Converters =
    [
        new() { Name = "EU Money", Output = PropertyType.Decimal },
        new() { Name = "Plain number", Output = PropertyType.Decimal },
        new() { Name = "Names", Output = PropertyType.String }
    ];

    private static ModelDocument Document(params PropertyConversion[] conversions) => new()
    {
        DataSources = [new DataSourceModel { Name = "Customer List", OriginalName = "Customer List" }],
        Models =
        [
            new RecordModel
            {
                Name = "Order", OriginalName = "Order",
                Properties =
                [
                    new PropertyModel { Name = "Total", OriginalName = "Total", Type = PropertyType.Decimal, Conversions = [.. conversions] },
                    new PropertyModel { Name = "Tags", OriginalName = "Tags", Type = PropertyType.String, Array = true }
                ]
            }
        ]
    };

    private static PropertyConversion Use(string converter, string? source = null) => new() { Converter = converter, Source = source };

    [Fact]
    public void Good_uses_have_no_issues()
        => Assert.Empty(ConverterUses.Validate(Document(Use("EU Money", "Customer List"), Use("Plain number")), Converters));

    [Fact]
    public void Each_use_is_checked()
    {
        var document = Document(Use(""), Use("Missing"), Use("Names"), Use("EU Money"), Use("EU Money"), Use("Plain number", "Nowhere"));
        document.Models[0].Properties[1].Conversions = [Use("Names")];
        var issues = ConverterUses.Validate(document, Converters);
        Assert.Equal(
        [
            "models[0].properties[0].conversions[0].converter",
            "models[0].properties[0].conversions[1].converter",
            "models[0].properties[0].conversions[2].converter",
            "models[0].properties[0].conversions[4].converter",
            "models[0].properties[0].conversions[5].source",
            "models[0].properties[1].conversions"
        ], issues.Select(i => i.Path));
        Assert.Contains("Names gives a String, but Total is a Decimal.", issues.Select(i => i.Message));
    }

    [Fact]
    public void A_sources_converters_come_first_then_the_rest()
    {
        List<PropertyConversion> uses = [Use("Plain number"), Use("EU Money", "Customer List"), Use("Names", "Other"), Use("Fallback")];
        Assert.Equal(["EU Money", "Plain number", "Fallback"], ConverterUses.Chain(uses, "Customer List").Select(c => c.Converter));
        Assert.Equal(["Plain number", "Fallback"], ConverterUses.Chain(uses, null).Select(c => c.Converter));
    }

    [Fact]
    public void Uses_go_to_the_file_and_back_by_current_names()
    {
        var document = Document(Use(" EU Money ", " Customer List "));
        document.Models[0].Name = "Purchase";
        var uses = ConverterUses.Options(document);
        var use = Assert.Single(uses);
        Assert.Equal(("Purchase", "Total"), (use.Model, use.Property));
        Assert.Equal(("EU Money", "Customer List"), (use.Converters[0].Converter, use.Converters[0].Source));

        var read = Document();
        read.Models[0].Name = "Purchase";
        read.Models[0].Properties[0].Conversions = null;
        ConverterUses.Apply(read.Models, uses);
        Assert.Equal("EU Money", Assert.Single(read.Models[0].Properties[0].Conversions!).Converter);
    }

    [Fact]
    public void Changes_are_compared_by_original_names()
    {
        List<ConverterUse> before = [new("Order", "Total", [Use("EU Money")])];
        var same = Document(Use("EU Money"));
        same.Models[0].Properties[0].Name = "Amount";
        Assert.Empty(ConverterUses.CompareOptions(before, same));

        var changed = Document(Use("Plain number"));
        Assert.Equal("Order.Total", Assert.Single(ConverterUses.CompareOptions(before, changed)).Target);
        var removed = Document();
        Assert.Equal("Its Converters were removed.", Assert.Single(ConverterUses.CompareOptions(before, removed)).Description);
    }

    [Fact]
    public void Renamed_sources_are_followed_and_removed_ones_dropped()
    {
        var document = Document(Use("EU Money", "Customer List"), Use("Plain number", "Gone"));
        document.DataSources[0].Name = "Customers";
        ConverterUses.Remap(document);
        Assert.Equal("Customers", Assert.Single(document.Models[0].Properties[0].Conversions!).Source);

        var only = Document(Use("EU Money", "Gone"));
        ConverterUses.Remap(only);
        Assert.Null(only.Models[0].Properties[0].Conversions);
    }

    [Fact]
    public void Renamed_converters_keep_their_uses_and_removed_ones_are_dropped()
    {
        List<ConverterUse> uses = [new("Order", "Total", [Use("EU Money", "Customer List"), Use("Old")]), new("Order", "Tax", [Use("Old")])];
        var (kept, dropped) = ConverterUses.Follow(uses, new Dictionary<string, string> { ["EU Money"] = "Euro" }, new HashSet<string> { "Euro" });
        var use = Assert.Single(kept);
        Assert.Equal(("Euro", "Customer List"), (use.Converters.Single().Converter, use.Converters.Single().Source));
        Assert.Equal(2, dropped);
    }
}
