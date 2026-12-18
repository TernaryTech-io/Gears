using Microsoft.Extensions.DependencyInjection;

namespace Ternary.Gears.Connectors.Dropbox;

/// <summary>
/// The folders in the form's space (the person's own, or their team's), for a location's Folder,
/// each with its path: the top's folders, or, with what's typed, the folders a search by name
/// finds.
/// </summary>
public sealed class DropboxFolderOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => DropboxConnector.Folders;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        var name = request.Settings["credential"]?.ToString().Trim() ?? "";
        var credentials = services.GetRequiredService<IConnectorCredentials>().Get<DropboxSignInCredentials>(name);
        using var client = DropboxClient.For(credentials, services);
        await SpaceAsync(client, request.Settings["space"]?.ToString(), token);
        var filter = request.Filter?.Trim();
        if (string.IsNullOrEmpty(filter))
        {
            var page = request.Cursor is { Length: > 0 } cursor ? await client.ContinueAsync(cursor, token) : await client.ListFolderAsync("", limit: 500, token: token);
            return new OptionsPage([.. page.Entries.Where(i => i.IsFolder).Select(Item)], page.HasMore ? page.Cursor : null);
        }
        var (folders, next) = await client.SearchFoldersAsync(filter, request.Cursor is { Length: > 0 } c ? c : null, token);
        return new OptionsPage([.. folders.Select(Item)], next);
    }

    /// <summary>Points a client at the team space when <paramref name="space"/> says so.</summary>
    /// <exception cref="GearsException">The account has no team space.</exception>
    internal static async Task SpaceAsync(DropboxClient client, string? space, CancellationToken token)
    {
        if (!(string.Equals(space, nameof(DropboxSpace.Team), StringComparison.OrdinalIgnoreCase) || space == "1"))
            return;
        var account = await client.AccountAsync(token);
        client.PathRoot = account.RootInfo is { Tag: "team", RootNamespaceId: { Length: > 0 } root } ? root
            : throw new GearsException(GearsError.Validation, $"{account.Email ?? "The signed-in account"} has no team space: pick Personal.");
    }

    private static OptionItem Item(DropboxMetadata folder) => new(folder.Id ?? folder.PathDisplay ?? "", folder.Name, folder.PathDisplay);
}
