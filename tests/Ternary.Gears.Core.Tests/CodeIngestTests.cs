using Ternary.Code.Core;
using Ternary.Data;
using Ternary.Gears.Modeling;

namespace Ternary.Gears.Core.Tests;

public class CodeIngestTests
{
    private const DataSourceProvider Provider = DataSourceProvider.PgSql;

    static CodeIngestTests()
    {
        // The parser binds attribute and base types through loaded assemblies.
        _ = typeof(Ternary.Data.PgSql.PgSqlDataSourceFactory).Assembly;
        _ = typeof(Microsoft.EntityFrameworkCore.DbContext).Assembly;
        _ = typeof(Microsoft.Extensions.Logging.ILogger).Assembly;
    }

    private static (CodeAssembly Spec, List<CodeSourceFile> Files) Shop()
    {
        var spec = ModelMapper.Merge(CodeAssembly.Create("OnlineShop.Models"), ModelMapperTests.Shop(), Provider);
        var code = CSharpGenerator.Generate(spec).GetValueOrThrow();
        return (spec, [.. code.Sources.Where(f => f.Path.EndsWith(".g.cs", StringComparison.Ordinal)).Select(f => new CodeSourceFile(f.Path, f.Content))]);
    }

    private static List<CodeSourceFile> Edit(List<CodeSourceFile> files, string file, Func<string, string> edit)
        => [.. files.Select(f => f.Path == file ? new CodeSourceFile(f.Path, edit(f.Content)) : f)];

    [Fact]
    public void UnchangedCode_HasNoChanges()
    {
        var (spec, files) = Shop();

        var result = CodeIngest.Check(spec, files, Provider, [], "IOnlineShop");

        Assert.True(result.CanSave, string.Join("; ", result.Unsupported.Concat(result.Issues.Select(i => i.Message))));
        Assert.Empty(result.Changes);
    }

    [Fact]
    public void AddedProperty_IsANewProperty()
    {
        var (spec, files) = Shop();
        files = Edit(files, "Product.g.cs", c => c.Replace("public string? Sku { get; set; }", "public string? Sku { get; set; }\n\n    public string? Color { get; set; }"));

        var result = CodeIngest.Check(spec, files, Provider, [], "IOnlineShop");

        Assert.True(result.CanSave);
        var change = Assert.Single(result.Changes);
        Assert.Equal((ChangeRisk.Safe, "Product › Color"), (change.Risk, change.Target));
        Assert.Contains(result.Spec!.Classes.Single(c => c.Name == "Product").Properties, p => p.Name == "Color");
    }

    [Fact]
    public void MethodBodies_AreRefused_SoNothingIsLost()
    {
        var (spec, files) = Shop();
        files = Edit(files, "Product.g.cs", c => c.Replace("public string? Sku { get; set; }", "public string? Sku { get; set; }\n\n    public string Describe() => Name;"));

        var result = CodeIngest.Check(spec, files, Provider, [], "IOnlineShop");

        Assert.False(result.CanSave);
        Assert.Contains(result.Unsupported, u => u.Contains("Product.g.cs") && u.Contains("Describe"));
    }

    [Fact]
    public void RenameHint_PinsTheColumn_AndReadsAsARename()
    {
        var (spec, files) = Shop();
        files = Edit(files, "Product.g.cs", c => c.Replace("public string Name { get; set; }", "public string Title { get; set; }"));

        var unhinted = CodeIngest.Check(spec, files, Provider, [], "IOnlineShop");
        Assert.Contains(unhinted.Changes, c => c.Risk == ChangeRisk.Destructive && c.Target.EndsWith("Name", StringComparison.Ordinal));

        var hinted = CodeIngest.Check(spec, files, Provider, [CodeRename.Parse("Product.Name=Title")], "IOnlineShop");
        Assert.False(hinted.NeedsConfirmation);
        Assert.Contains(hinted.Changes, c => c.Target.EndsWith("Title", StringComparison.Ordinal) && c.Description.StartsWith("Renamed", StringComparison.Ordinal));
        Assert.Equal("Name", ModelMapper.Read(hinted.Spec!).Models.Single(m => m.Name == "Product").Properties.Single(p => p.Name == "Title").StoredName);
    }

    [Fact]
    public void ADbColumnPin_WrittenByHand_AlsoReadsAsARename()
    {
        var (spec, files) = Shop();
        files = Edit(files, "Product.g.cs", c => c.Replace("public string Name { get; set; }", "[DbColumn(\"Name\")]\n    public string Title { get; set; }"));

        var result = CodeIngest.Check(spec, files, Provider, [], "IOnlineShop");

        Assert.False(result.NeedsConfirmation, string.Join("; ", result.Changes));
    }

    [Theory]
    [InlineData("Product.Name=Title", "Product", "Name", "Title")]
    [InlineData("Product=Item", null, "Product", "Item")]
    public void Renames_Parse(string text, string? model, string from, string to)
        => Assert.Equal(new CodeRename(model, from, to), CodeRename.Parse(text));
}
