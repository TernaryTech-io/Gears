using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Ternary.Data;
using Ternary.Data.Types;
using Ternary.Gears.Converters;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// Converters on writes to a database, as generated C# (Database Data Sources, step 6c): the code
/// compiles, and each Converter gives what Gears' own <see cref="ConverterRunner"/> gives.
/// </summary>
public class DatabaseConversionsTests
{
    private static readonly ConverterDefinition[] Definitions =
    [
        new() { Name = "EU Money", Output = PropertyType.Decimal, Culture = "de-DE", Replace = [new() { Find = "€" }],
            NumberStyles = ["AllowLeadingWhite", "AllowTrailingWhite", "AllowLeadingSign", "AllowThousands", "AllowDecimalPoint"] },
        new() { Name = "Delivery stamp", Output = PropertyType.DateTime, DatePattern = "dd.MM.yyyy HH:mm" },
        new() { Name = "ISO day", Output = PropertyType.Date, DateFormats = ["yyyy-MM-dd", "dd/MM/yyyy"] },
        new() { Name = "Code", Output = PropertyType.String, Extract = @"^ref-(?<value>\w+)$", Casing = CasingOption.UpperCase },
        new() { Name = "Yes no", Output = PropertyType.Bool },
        new() { Name = "Hash number", Output = PropertyType.Int, Replace = [new() { Find = "#" }] }
    ];

    private static DataSourceOptions Shop(bool readOnly = false)
    {
        var order = new RecordModel
        {
            Name = "ShopOrder", StoredName = "orders", Source = "Shop",
            Properties =
            [
                new() { Name = "OrderNo", StoredName = "order_no", Type = PropertyType.Int, Key = 0 },
                new() { Name = "Total", Type = PropertyType.Decimal, Nullable = true },
                new() { Name = "Delivered", Type = PropertyType.DateTime, Nullable = true },
                new() { Name = "Due", Type = PropertyType.Date, Nullable = true },
                new() { Name = "Reference", Type = PropertyType.String, Nullable = true },
                new() { Name = "Paid", Type = PropertyType.Bool },
                new() { Name = "Customer", Type = PropertyType.Int, Nullable = true }
            ]
        };
        return new DataSourceOptions("Shop", null, DataSourceKind.Database, null, null, null, Models: [order],
            Database: new DatabaseConnection { Provider = DataSourceProvider.SqlLite, ReadOnly = readOnly, Secret = "Shop.ConnectionString" });
    }

    private static ConvertersFile Converters() => new()
    {
        Converters = [.. Definitions],
        Uses =
        [
            new("ShopOrder", "Total", [new() { Converter = "EU Money" }]),
            new("ShopOrder", "Delivered", [new() { Converter = "Delivery stamp" }]),
            new("ShopOrder", "Due", [new() { Converter = "ISO day" }]),
            new("ShopOrder", "Reference", [new() { Converter = "Code" }]),
            new("ShopOrder", "Paid", [new() { Converter = "Yes no" }]),
            new("ShopOrder", "Customer", [new() { Converter = "Hash number", Source = "Other source" }])
        ]
    };

    [Theory]
    [InlineData("EU Money", "1.234,50 €")]
    [InlineData("EU Money", "-12,5")]
    [InlineData("EU Money", "n/a")]
    [InlineData("Delivery stamp", "31.12.2026 23:59")]
    [InlineData("Delivery stamp", "31.02.2026 10:00")]
    [InlineData("ISO day", "2026-11-13")]
    [InlineData("ISO day", "13/11/2026")]
    [InlineData("ISO day", "13.11.2026")]
    [InlineData("Code", "ref-abc12")]
    [InlineData("Code", "other")]
    [InlineData("Yes no", " Yes ")]
    [InlineData("Yes no", "maybe")]
    [InlineData("Hash number", "#42")]
    [InlineData("Hash number", "")]
    public void The_generated_converters_give_what_gears_gives(string converter, string value)
    {
        var expected = new ConverterRunner(Definitions.Single(d => d.Name == converter)).Run(value);
        var generated = Compiled().GetType("Shop.Models.GearsConverters")!.GetFields().Select(f => f.GetValue(null)!).Single(c => (string)c.GetType().GetProperty("Name")!.GetValue(c)! == converter);
        object?[] arguments = [value, null, null];
        var success = (bool)generated.GetType().GetMethod("TryConvert")!.Invoke(generated, arguments)!;

        Assert.Equal(expected.Success, success);
        Assert.Equal(expected.Shown, ConverterRunner.Show(arguments[1]));
        Assert.Equal(expected.Success, arguments[2] is null);
    }

    [Fact]
    public void A_property_reads_text_through_its_converters_and_refuses_what_none_reads()
    {
        var assembly = Compiled();
        // As the generated record has it: the converter on the property.
        var probe = assembly.GetType("Shop.Models.Probe")!;
        decimal? TotalOf(string json) => (decimal?)probe.GetProperty("Total")!.GetValue(JsonSerializer.Deserialize(json, probe));
        Assert.Equal(1234.50m, TotalOf("""{"Total":"1.234,50 €"}"""));
        // A number is read as it is, and written as usual.
        Assert.Equal(7.5m, TotalOf("""{"Total":7.5}"""));
        Assert.Equal("""{"Total":7.5}""", JsonSerializer.Serialize(JsonSerializer.Deserialize("""{"Total":7.5}""", probe), probe));
        var refused = Assert.Throws<JsonException>(() => TotalOf("""{"Total":"n/a"}"""));
        Assert.Contains("ShopOrder.Total doesn't take 'n/a'. EU Money:", refused.Message);
    }

    [Fact]
    public void Only_a_read_write_databases_properties_get_them()
    {
        var code = Ternary.Code.Core.CSharpGenerator.Generate(DatabaseCode.Spec("Shop.Models", [Shop()], Converters())).GetValueOrThrow();
        Assert.Contains("[JsonConverter(typeof(ShopOrderTotalJson))]", code.Sources.Single(f => f.Path == "ShopOrder.g.cs").Content);
        Assert.Null(DatabaseConversions.Code("Shop", [Shop(readOnly: true)], Converters()));
        Assert.DoesNotContain("JsonConverter", Ternary.Code.Core.CSharpGenerator.Generate(DatabaseCode.Spec("Shop.Models", [Shop(readOnly: true)], Converters())).GetValueOrThrow()
            .Sources.Single(f => f.Path == "ShopOrder.g.cs").Content);
        // On a database, a Converter tied to another data source applies too: they're for values written to it.
        Assert.Contains("ShopOrderCustomerJson() : GearsValueJson<int?>", DatabaseConversions.Code("Shop", [Shop()], Converters()));
    }

    private static Assembly? compiled;

    /// <summary>The generated file, compiled against what the app has: the runtime, System.Text.Json and Ternary.Data.Conversion.</summary>
    private static Assembly Compiled()
    {
        if (compiled is not null)
            return compiled;
        var code = DatabaseConversions.Code("Shop", [Shop()], Converters())!;
        _ = typeof(CasingOption).Assembly;
        _ = typeof(JsonSerializer).Assembly;
        _ = typeof(System.Text.RegularExpressions.Regex).Assembly;
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && a.Location.Length > 0)
            .Select(a => MetadataReference.CreateFromFile(a.Location));
        var compilation = CSharpCompilation.Create("ShopConversions",
            [CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Latest), encoding: Encoding.UTF8),
                CSharpSyntaxTree.ParseText("namespace Shop.Models; public sealed class Probe { [System.Text.Json.Serialization.JsonConverter(typeof(ShopOrderTotalJson))] public decimal? Total { get; set; } }",
                    new CSharpParseOptions(LanguageVersion.Latest), encoding: Encoding.UTF8)],
            references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        stream.Position = 0;
        return compiled = new AssemblyLoadContext("ShopConversions", isCollectible: true).LoadFromStream(stream);
    }
}
