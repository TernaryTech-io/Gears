using System.ComponentModel.DataAnnotations;
using GearsNodes.Integration.Authentication;
using GearsNodes.Integration.Functions;
using Ternary.Gears.Integrations;
using Ternary.Gears.Pipelines;

namespace GearsNodes.Integration.Nodes;

public sealed class GetResourceSettings
{
    /// <summary>The credential, picked from the environment's Vault.</summary>
    [Required, Display(Name = "Credential"), Picks(SettingPicks.Credential, Kinds = "GearsNodes")]
    public string Credential { get; set; } = "";

    /// <summary>The resource's path on the service.</summary>
    [Required, Display(Name = "Path", Description = "The resource's path, such as items/42.")]
    public string Path { get; set; } = "";

    /// <summary>The value the response goes into.</summary>
    [Display(Name = "Into", Description = "The value the response goes into.")]
    public string Into { get; set; } = "response";
}

/// <summary>Reads a resource from the service into the item's state.</summary>
[NodeType("GearsNodes: Get", Category = "GearsNodes", Description = "Reads a resource from the service into the item.")]
public sealed class GetResourceNode(IIntegrationCredentials credentials) : Node<GetResourceSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        using var client = new ServiceClient(credentials.Get<ServiceCredentials>(Settings.Credential));
        context.State.Set(Settings.Into, await client.GetAsync(Settings.Path, context.Cancellation));
        return Success();
    }
}
