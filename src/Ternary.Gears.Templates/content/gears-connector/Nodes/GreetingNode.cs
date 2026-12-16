using Ternary.Gears.Pipelines;

namespace MyConnector.Nodes;

/// <summary>The Greeting node's settings: what the inspector shows when the node is opened.</summary>
public sealed class GreetingSettings
{
    /// <summary>The value holding the name to greet.</summary>
    public string From { get; set; } = "name";

    /// <summary>The value the greeting goes in.</summary>
    public string Into { get; set; } = "greeting";
}

/// <summary>
/// An example node type: it puts a greeting for one of the item's values into another. Replace it
/// with your own. A node type's constructor can take services, such as <c>GearsModels</c> for the
/// project's records or <c>IHttpClientFactory</c>; register others in a class that implements
/// <see cref="IGearsNodeServices"/>.
/// </summary>
[NodeType("Greeting", Key = "Greeting", Category = "Examples", Kind = NodeKind.Transform,
    Description = "Puts a greeting for a value into another.")]
public sealed class GreetingNode : Node<GreetingSettings>
{
    public override Task<NodeResult> RunAsync(NodeContext context)
    {
        var name = context.State.Values[Settings.From]?.ToString();
        if (string.IsNullOrWhiteSpace(name))
            return Task.FromResult(Failure($"The item has no {Settings.From} to greet."));
        context.State.Values[Settings.Into] = $"Hello, {name}!";
        return Task.FromResult(Success());
    }
}
