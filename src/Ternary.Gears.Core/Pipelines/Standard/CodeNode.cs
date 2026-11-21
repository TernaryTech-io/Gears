using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>The Code node's settings.</summary>
public sealed class CodeSettings
{
    [Picks(SettingPicks.Code)]
    [Display(Name = "Code", Description = "C#: a lambda over the node's context, built into the Worker. context.State holds the item's values; context.Services the project's models and services. Return Success(), Output(name), Failure(why), Skip() or Review(why).")]
    public string? Code { get; set; } = CodeNodes.Template;

    [Picks(SettingPicks.Names)]
    [Display(Name = "Outputs", Description = "Outputs besides Success and Failure, for Output(name) and context.Emit(state, name).")]
    public List<string> Outputs { get; set; } = [];
}

/// <summary>
/// Core: runs C# written in the Studio over each item (decision 23). Gears generates a class for
/// each Code node into the Worker (<see cref="CodeNodes.Source"/>), so the code has the node's
/// results, the project's models and the Worker's services, and the Worker's build compiles it.
/// This node finds that class and runs it; an edit takes effect when the Worker is next built.
/// </summary>
[NodeType("Code", Key = Key, Category = "Code", Kind = NodeKind.Core, WorkerOnly = true,
    Description = "Runs C# you write over each item, built into the Worker: the project's models and services, and the node's results.")]
[OutputsFrom(nameof(CodeSettings.Outputs))]
public sealed class CodeNode(CodeBodies? bodies = null) : Node<CodeSettings>
{
    public const string Key = "Code";

    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        if (bodies?.Find(context.Pipeline, context.NodeId) is not { } type)
            return Task.FromResult(Failure(bodies is null
                ? "Code nodes run only in the Worker."
                : "The Worker was built without this Code node's code: build it again (stop and start it) to run it."));
        var body = (CodeBody)ActivatorUtilities.CreateInstance(context.Services, type);
        ((INodeWithSettings)body).Use(Settings);
        return body.RunAsync(context);
    }
}

/// <summary>What Gears generates for a Code node derives from: the node's results, and <see cref="Body(Func{NodeContext, NodeResult})"/>.</summary>
public abstract class CodeBody : Node<CodeSettings>
{
    /// <summary>A lambda that returns its result.</summary>
    protected static Func<NodeContext, Task<NodeResult>> Body(Func<NodeContext, NodeResult> run) => context => Task.FromResult(run(context));

    /// <summary>An async lambda.</summary>
    protected static Func<NodeContext, Task<NodeResult>> Body(Func<NodeContext, Task<NodeResult>> run) => run;
}

/// <summary>Marks the class Gears generated for a pipeline's Code node.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CodeForAttribute(string pipeline, string node) : Attribute
{
    public string Pipeline { get; } = pipeline;
    public string Node { get; } = node;
}

/// <summary>The Code nodes' generated classes in a Worker, by pipeline and node.</summary>
public sealed class CodeBodies
{
    private readonly Dictionary<(string, string), Type> _bodies = [];

    /// <summary>The classes marked <see cref="CodeForAttribute"/> in the assemblies.</summary>
    public static CodeBodies FromAssemblies(params Assembly[] assemblies)
    {
        var bodies = new CodeBodies();
        foreach (var type in assemblies.Distinct().SelectMany(a => a.GetTypes()))
            if (!type.IsAbstract && typeof(CodeBody).IsAssignableFrom(type) && type.GetCustomAttribute<CodeForAttribute>() is { } code)
                bodies._bodies[(code.Pipeline.ToLowerInvariant(), code.Node.ToLowerInvariant())] = type;
        return bodies;
    }

    public int Count => _bodies.Count;

    public Type? Find(string pipeline, string node) => _bodies.GetValueOrDefault((pipeline.ToLowerInvariant(), node.ToLowerInvariant()));
}

/// <summary>
/// The Code nodes' generated C#: a class per node, written into the Worker's <c>CodeNodes</c> folder
/// (<see cref="Workspaces.GeneratedWorker"/>), and checked on the server as a pipeline is saved, so a
/// mistake shows on the node with its line before the Worker is built.
/// </summary>
public static partial class CodeNodes
{
    /// <summary>Where the classes go in the Worker (not under nodes/, which holds the packages: Windows doesn't tell Nodes from nodes).</summary>
    public const string Folder = "CodeNodes";

    /// <summary>A new Code node's code.</summary>
    public const string Template = """
        (NodeContext context) =>
        {
            // context.State.Get<string>("name"), context.State.Set("name", value); the models are Models.{Name},
            // and the services context.Services.GetRequiredService<T>().
            return Success();        // or Output("name"), Failure("why"), Skip(), Review("why")
        }
        """;

    /// <summary>What the generated file is called in compiler messages: the code's own lines are numbered from 1.</summary>
    public static string Marker(string pipeline, string node) => $"{pipeline}.{node}.code";

    /// <summary>The generated file's name.</summary>
    public static string FileName(string pipeline, string node) => $"{ClassName(pipeline, node)}.cs";

    /// <summary>
    /// The generated class's name: <c>Code_{pipeline}_{node}_{hash}</c>, with anything but letters
    /// and digits as _, and a hash of both so that <c>a-b</c> and <c>a_b</c> stay apart.
    /// </summary>
    public static string ClassName(string pipeline, string node)
        => $"Code_{Identifier(pipeline)}_{Identifier(node)}_{Hash(pipeline, node)}";

    private static string Hash(string pipeline, string node)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{pipeline.ToLowerInvariant()}/{node.ToLowerInvariant()}")))[..8]
            .ToLowerInvariant();

    /// <summary>The pipeline's Code nodes, with their code.</summary>
    public static IEnumerable<(NodeDefinition Node, string Code)> Of(PipelineDefinition pipeline)
        => pipeline.Nodes.Where(n => string.Equals(n.Type, CodeNode.Key, StringComparison.OrdinalIgnoreCase))
            .Select(n => (n, n.Settings.TryGetPropertyValue("code", out var code) && code is System.Text.Json.Nodes.JsonValue value
                && value.TryGetValue<string>(out var text) ? text : Template));

    /// <summary>The class Gears generates for a Code node, in the Worker's namespace.</summary>
    public static string Source(string rootNamespace, string pipeline, string node, string code)
    {
        var text = new StringBuilder();
        text.Append("// <auto-generated>\n")
            .Append("//     Written by Gears from the Code node ").Append(node).Append(" in the pipeline ").Append(pipeline).Append(". Changes here are lost:\n")
            .Append("//     edit the node in the Studio.\n")
            .Append("// </auto-generated>\n")
            .Append("#nullable enable\n")
            .Append("using System.Text.Json;\n")
            .Append("using System.Text.Json.Nodes;\n")
            .Append("using Microsoft.Extensions.DependencyInjection;\n")
            .Append("using Microsoft.Extensions.Logging;\n")
            .Append("using Ternary.Gears.Pipelines;\n")
            .Append("using Ternary.Gears.Pipelines.Data;\n")
            .Append("using Ternary.Gears.Pipelines.Standard;\n")
            // The models as Models.Order: importing their namespace would let a model's name (Task, say) clash with a framework type.
            .Append("using Models = ").Append(rootNamespace).Append(".Models;\n\n")
            .Append("namespace ").Append(rootNamespace).Append(".Worker.GeneratedCode;\n\n")
            .Append("[CodeFor(").Append(SymbolDisplay.FormatLiteral(pipeline, true)).Append(", ").Append(SymbolDisplay.FormatLiteral(node, true)).Append(")]\n")
            .Append("internal sealed class ").Append(ClassName(pipeline, node)).Append(" : CodeBody\n")
            .Append("{\n")
            .Append("    private readonly global::System.Func<NodeContext, global::System.Threading.Tasks.Task<NodeResult>> _run;\n\n")
            .Append("    public ").Append(ClassName(pipeline, node)).Append("()\n")
            .Append("    {\n")
            .Append("        _run = Body(\n")
            .Append("#line 1 ").Append(SymbolDisplay.FormatLiteral(Marker(pipeline, node), true)).Append('\n')
            .Append(code.ReplaceLineEndings("\n").TrimEnd()).Append('\n')
            .Append("#line default\n")
            .Append("        );\n")
            .Append("    }\n\n")
            .Append("    public override global::System.Threading.Tasks.Task<NodeResult> RunAsync(NodeContext context) => _run(context);\n")
            .Append("}\n");
        return text.ToString();
    }

    /// <summary>
    /// The pipeline's Code nodes compiled with the project's models (<paramref name="models"/>,
    /// as the server compiled them): an issue on <c>nodes[{id}].settings.code</c> for each error,
    /// with its line in the node's code.
    /// </summary>
    public static IReadOnlyList<PipelineIssue> Check(CSharpCompilation models, string rootNamespace, PipelineDefinition pipeline)
    {
        var nodes = Of(pipeline).ToList();
        if (nodes.Count == 0)
            return [];
        var options = (CSharpParseOptions)models.SyntaxTrees.First().Options;
        var trees = nodes.Select(n => (n.Node, Tree: CSharpSyntaxTree.ParseText(Source(rootNamespace, pipeline.Name, n.Node.Id, n.Code), options,
            FileName(pipeline.Name, n.Node.Id)))).ToList();
        var compilation = models.AddSyntaxTrees(trees.Select(t => t.Tree));
        List<PipelineIssue> issues = [];
        foreach (var (node, tree) in trees)
        {
            var errors = compilation.GetSemanticModel(tree).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            foreach (var error in errors.Take(5))
            {
                var span = error.Location.GetMappedLineSpan();
                var where = span.Path == Marker(pipeline.Name, node.Id) ? $"Line {span.StartLinePosition.Line + 1}" : "The code doesn't fit the node";
                issues.Add(new PipelineIssue(IssueSeverity.Error, $"nodes[{node.Id}].settings.code", $"{where}: {error.GetMessage()} ({error.Id})")
                    { Code = "code" });
            }
            if (errors.Count > 5)
                issues.Add(new PipelineIssue(IssueSeverity.Error, $"nodes[{node.Id}].settings.code", $"And {errors.Count - 5} more errors.") { Code = "code" });
        }
        return issues;
    }

    private static string Identifier(string value) => NotIdentifier().Replace(value, "_");

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex NotIdentifier();
}
