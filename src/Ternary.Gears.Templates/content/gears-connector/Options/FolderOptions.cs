using Microsoft.Extensions.DependencyInjection;
using MyConnector.Authentication;
using MyConnector.Functions;
using Ternary.Gears.Connectors;

namespace MyConnector;

/// <summary>
/// The folders a credential can see, for a setting's picker
/// (<c>[Picks(SettingPicks.Option, Source = FolderOptions.Key)]</c>). The form's settings so far
/// come with the request: the credential among them.
/// </summary>
public sealed class FolderOptions : IConnectorOptions
{
    /// <summary>The source's key: the connector's key, a dot, and a name.</summary>
    public const string Key = "my-connector.folders";

    /// <inheritdoc/>
    string IConnectorOptions.Key => Key;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        var name = request.Settings["credential"]?.GetValue<string>() ?? "";
        var credentials = services.GetRequiredService<IConnectorCredentials>().Get<ServiceCredentials>(name);
        using var client = new ServiceClient(credentials, inner: services.GetService<HttpMessageHandler>());
        var page = await client.ListAsync(null, request.Cursor, token);
        return new OptionsPage([.. page.Items
            .Where(i => i.IsFolder && (request.Filter is null || i.Name.Contains(request.Filter, StringComparison.OrdinalIgnoreCase)))
            .Select(i => new OptionItem(i.Id, i.Name))], page.Next);
    }
}
