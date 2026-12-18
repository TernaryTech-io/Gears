using System.Globalization;
using Microsoft.Extensions.DependencyInjection;

namespace Ternary.Gears.Connectors.Box;

/// <summary>
/// The folders a Box credential sees, for a location's Folder, each with its path: All Files'
/// folders (for an app's service account, what's shared with it), or, with what's typed, the
/// folders a search by name finds.
/// </summary>
public sealed class BoxFolderOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => BoxConnector.Folders;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        var name = request.Settings["credential"]?.ToString().Trim() ?? "";
        var credentials = services.GetRequiredService<IConnectorCredentials>().Get<IBoxCredentials>(name);
        using var client = BoxClient.For(credentials, services);
        var filter = request.Filter?.Trim();
        if (string.IsNullOrEmpty(filter))
        {
            var page = await client.ItemsAsync(BoxConnector.AllFiles, request.Cursor, 200, token);
            return new OptionsPage([.. page.Entries.Where(i => i.IsFolder && i.IsActive).Select(Item)],
                string.IsNullOrEmpty(page.NextMarker) ? null : page.NextMarker);
        }
        var offset = int.TryParse(request.Cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : 0;
        var found = await client.SearchFoldersAsync(filter, offset, 100, token);
        var next = offset + found.Entries.Count;
        return new OptionsPage([.. found.Entries.Where(i => i.IsFolder && i.IsActive).Select(Item)],
            found.Entries.Count > 0 && next < found.TotalCount ? next.ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <summary>A folder as an option: its id, its name, and its path under All Files.</summary>
    internal static OptionItem Item(BoxItem folder)
    {
        var above = (folder.PathCollection?.Entries ?? []).Where(f => f.Id != BoxConnector.AllFiles).Select(f => f.Name ?? f.Id);
        return new OptionItem(folder.Id, folder.Name, "/" + string.Join('/', [.. above, folder.Name]));
    }
}
