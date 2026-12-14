using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using MyConnector.Authentication;
using MyConnector.Functions;
using Ternary.Gears.Connectors;
using Ternary.Gears.Pipelines;

namespace MyConnector.Nodes;

/// <summary>The Get node's settings: what the inspector shows when the node is opened.</summary>
public sealed class GetResourceSettings
{
    /// <summary>The credential, picked from the environment's Vault.</summary>
    [Required, Display(Name = "Credential"), Picks(SettingPicks.Credential, Kinds = "my-connector")]
    public string Credential { get; set; } = "";

    /// <summary>The resource's path on the service.</summary>
    [Required, Display(Name = "Path", Description = "The resource's path, such as items/42.")]
    public string Path { get; set; } = "";

    /// <summary>The value the response goes into.</summary>
    [Display(Name = "Into", Description = "The value the response goes into.")]
    public string Into { get; set; } = "response";
}

/// <summary>
/// Reads a resource from the service into the item's state. A node type's constructor takes
/// services: the Vault's credentials here, and others registered in a class that implements
/// <see cref="IGearsNodeServices"/>.
/// </summary>
[NodeType("MyConnector: Get", Key = "my-connector.get", Category = "MyConnector", Description = "Reads a resource from the service into the item.")]
public sealed class GetResourceNode(IConnectorCredentials credentials, IServiceProvider services) : Node<GetResourceSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        using var client = new ServiceClient(credentials.Get<ServiceCredentials>(Settings.Credential), context.Log,
            services.GetService<HttpMessageHandler>());
        context.State.Set(Settings.Into, await client.GetAsync(Settings.Path, context.Cancellation));
        return Success();
    }
}
