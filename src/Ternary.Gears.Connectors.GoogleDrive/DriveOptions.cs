using Microsoft.Extensions.DependencyInjection;

namespace Ternary.Gears.Connectors.GoogleDrive;

/// <summary>Reading a picker's credential.</summary>
internal static class PickerCredentials
{
    /// <summary>The Google credential the form names (its <c>credential</c> setting).</summary>
    public static IGoogleCredentials Of(OptionsRequest request, IServiceProvider services)
    {
        var name = request.Settings["credential"]?.GetValue<string>() ?? "";
        return services.GetRequiredService<IConnectorCredentials>().Get<IGoogleCredentials>(name);
    }
}

/// <summary>The shared drives a credential is a member of, for a location's Shared drive.</summary>
public sealed class DriveOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => GoogleDriveConnector.Drives;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        using var client = GoogleDriveClient.For(PickerCredentials.Of(request, services), services);
        var page = await client.ListDrivesAsync(request.Filter, request.Cursor, 100, token);
        return new OptionsPage([.. page.Drives.Select(d => new OptionItem(d.Id, d.Name))], page.NextPageToken);
    }
}

/// <summary>
/// The folders on a drive (the form's <c>drive</c>, or My Drive), for a location's Folder: each
/// with its path on the drive. What's typed finds folders by name.
/// </summary>
public sealed class FolderOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => GoogleDriveConnector.Folders;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        using var client = GoogleDriveClient.For(PickerCredentials.Of(request, services), services);
        var drive = request.Settings["drive"]?.GetValue<string>() is { Length: > 0 } d ? d.Trim() : null;
        var query = $"mimeType = '{GoogleDriveClient.FolderType}' and trashed = false";
        if (!string.IsNullOrWhiteSpace(request.Filter))
            query += $" and name contains '{GoogleDriveClient.Escape(request.Filter.Trim())}'";
        var page = await client.ListAsync(query, drive, request.Cursor, 100, "name", token);
        Dictionary<string, (string Name, string? Parent)> known = page.Files.ToDictionary(f => f.Id, f => (f.Name, f.Parents?.FirstOrDefault()));
        List<OptionItem> items = [];
        foreach (var folder in page.Files)
            items.Add(new OptionItem(folder.Id, folder.Name, await PathAsync(client, folder.Id, drive, known, token)));
        return new OptionsPage(items, page.NextPageToken);
    }

    /// <summary>A folder's path on its drive, worked out through its parents (kept in <paramref name="known"/> as they're read).</summary>
    private static async Task<string> PathAsync(GoogleDriveClient client, string id, string? drive, Dictionary<string, (string Name, string? Parent)> known,
        CancellationToken token)
    {
        List<string> names = [];
        var current = id;
        for (var depth = 0; depth < 30 && current != null && current != drive; depth++)
        {
            if (!known.TryGetValue(current, out var folder))
            {
                var found = await client.GetAsync(current, token);
                folder = found is null ? ("…", null) : (found.Parents is { Count: > 0 } ? found.Name : "", found.Parents?.FirstOrDefault());
                known[current] = folder;
            }
            if (folder.Name.Length > 0)
                names.Add(folder.Name);
            current = folder.Parent;
        }
        names.Reverse();
        return "/" + string.Join('/', names);
    }
}
