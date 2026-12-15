using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Core.Tests;

/// <summary>The template engine's conditions: symbols, expressions, excluded files and <c>#if</c> blocks, as <c>dotnet new</c> has them.</summary>
public class TemplateEngineTests
{
    private static readonly Dictionary<string, object> Values = new() { ["auth"] = "apikey", ["storage"] = true, ["tests"] = false };

    [Theory]
    [InlineData("(storage)", true)]
    [InlineData("(!storage)", false)]
    [InlineData("(tests)", false)]
    [InlineData("(auth == \"apikey\")", true)]
    [InlineData("(auth == \"APIKEY\")", true)]
    [InlineData("(auth != 'none')", true)]
    [InlineData("(storage && !tests)", true)]
    [InlineData("(tests || auth == \"basic\")", false)]
    [InlineData("((tests || storage) && auth != \"none\")", true)]
    [InlineData("(missing)", false)]
    [InlineData("(!missing && true)", true)]
    public void Expressions_are_evaluated(string expression, bool expected)
        => Assert.Equal(expected, TemplateEngine.Evaluate(expression, Values));

    [Theory]
    [InlineData("(storage")]
    [InlineData("(auth == \"x)")]
    [InlineData("(storage &&)")]
    [InlineData("(storage) tests")]
    public void A_broken_expression_says_so(string expression)
        => Assert.Throws<FormatException>(() => TemplateEngine.Evaluate(expression, Values));

    [Fact]
    public void If_blocks_keep_the_branch_that_holds_and_the_files_own_directives()
    {
        const string text = """
            using A;
            #if (auth == "basic")
            using Basic;
            #elif (auth == "apikey")
            using Key;
            #else
            using Other;
            #endif
            #if DEBUG
            const bool Debug = true;
            #else
            const bool Debug = false;
            #endif
            <!--#if (tests) -->
            <Tests />
            <!--#endif -->
            #if (storage)
            #if (!tests)
            nested;
            #endif
            #endif
            end;
            """;

        Assert.Equal("""
            using A;
            using Key;
            #if DEBUG
            const bool Debug = true;
            #else
            const bool Debug = false;
            #endif
            nested;
            end;
            """, TemplateEngine.Conditional(text, Values));
    }

    [Theory]
    [InlineData("#if (storage)\nx\n")]
    [InlineData("x\n#endif\n")]
    [InlineData("#else\n")]
    public void Unbalanced_blocks_say_so(string text)
        => Assert.Throws<FormatException>(() => TemplateEngine.Conditional(text, Values));

    [Fact]
    public void Symbols_and_modifiers_pick_the_files_and_their_text()
    {
        var template = Directory.CreateTempSubdirectory("gears-template-").FullName;
        var output = Directory.CreateTempSubdirectory("gears-output-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(template, ".template.config"));
            File.WriteAllText(Path.Combine(template, ".template.config", "template.json"), """
                {
                  "sourceName": "Sample",
                  "symbols": {
                    "kind": { "type": "parameter", "datatype": "choice", "defaultValue": "a", "choices": [ { "choice": "a" }, { "choice": "b" } ] },
                    "extra": { "type": "parameter", "datatype": "bool", "defaultValue": "false" },
                    "key": { "type": "parameter", "datatype": "text", "defaultValue": "sample-key", "replaces": "the-key" },
                    "withB": { "type": "computed", "value": "(kind == \"b\" || extra)" }
                  },
                  "sources": [ { "modifiers": [
                    { "condition": "(!extra)", "exclude": [ "Extra/**" ] },
                    { "condition": "(!withB)", "exclude": "B.cs" }
                  ] } ]
                }
                """);
            Directory.CreateDirectory(Path.Combine(template, "Extra", "Deep"));
            File.WriteAllText(Path.Combine(template, "Extra", "Deep", "E.cs"), "extra");
            File.WriteAllText(Path.Combine(template, "B.cs"), "b");
            File.WriteAllText(Path.Combine(template, "Sample.cs"), "namespace Sample;\n#if (kind == \"b\")\n// b, the-key\n#endif\n");

            var plain = TemplateEngine.Instantiate(template, output, "Acme.Thing", new Dictionary<string, string>());
            Assert.Equal(["Acme.Thing.cs"], plain.Select(f => f.Replace('\\', '/')));
            Assert.Equal("namespace Acme.Thing;\n", File.ReadAllText(Path.Combine(output, "Acme.Thing.cs")));

            var all = TemplateEngine.Instantiate(template, Directory.CreateTempSubdirectory("gears-output-").FullName, "Acme.Thing",
                new Dictionary<string, string> { ["kind"] = "B", ["extra"] = "true", ["key"] = "acme-thing" });
            Assert.Equal(["Acme.Thing.cs", "B.cs", "Extra/Deep/E.cs"], all.Select(f => f.Replace('\\', '/')).Order());

            Assert.Throws<ArgumentException>(() => TemplateEngine.Instantiate(template, output, "X", new Dictionary<string, string> { ["kind"] = "c" }));
            Assert.Throws<ArgumentException>(() => TemplateEngine.Instantiate(template, output, "X", new Dictionary<string, string> { ["extra"] = "yes" }));
        }
        finally
        {
            Directory.Delete(template, true);
            Directory.Delete(output, true);
        }
    }

    [Fact]
    public void A_connectors_options_must_go_together()
    {
        Assert.Empty(new ConnectorTemplateOptions().Problems());
        Assert.Empty(ConnectorTemplateOptions.NodesOnly.Problems());
        Assert.Empty(new ConnectorTemplateOptions("apikey", Storage: true).Problems());
        Assert.Contains("one of none, apikey", Assert.Single(new ConnectorTemplateOptions("oauth").Problems()));
        Assert.Contains("--auth", Assert.Single(new ConnectorTemplateOptions("none", Storage: true).Problems()));
        Assert.Contains("--auth", Assert.Single(new ConnectorTemplateOptions("none", Database: true).Problems()));
        Assert.Contains("empty", Assert.Single(new ConnectorTemplateOptions("none", Nodes: false).Problems()));
        Assert.Equal("acme-dropbox", new ConnectorTemplateOptions().Parameters("Acme.Dropbox")["connectorKey"]);
    }
}
