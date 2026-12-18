using Microsoft.Extensions.DependencyInjection;

namespace Ternary.Gears.Connectors.Microsoft365;

/// <summary>Reading a picker's form: its credential and the location's other settings.</summary>
internal static class PickerForm
{
    /// <summary>The Microsoft credential the form names (its <c>credential</c> setting).</summary>
    public static IMicrosoftCredentials Credentials(OptionsRequest request, IServiceProvider services)
    {
        var name = Text(request, "credential") ?? "";
        return services.GetRequiredService<IConnectorCredentials>().Get<IMicrosoftCredentials>(name);
    }

    /// <summary>A setting's text, trimmed; null when it's empty.</summary>
    public static string? Text(OptionsRequest request, string name)
        => request.Settings[name]?.ToString().Trim() is { Length: > 0 } text ? text : null;

    /// <summary>Whether the form is for a OneDrive (else a SharePoint library).</summary>
    public static bool OneDrive(OptionsRequest request)
        => string.Equals(Text(request, "where"), nameof(MicrosoftDriveSource.OneDrive), StringComparison.OrdinalIgnoreCase) || Text(request, "where") == "1";

    /// <summary>What a personal account's storage or picker says when it's set to SharePoint.</summary>
    public const string PersonalHasNoSharePoint = "A OneDrive personal sign-in has no SharePoint: set Where to OneDrive.";

    /// <summary>Whose drives the form is about: the site's (<c>sites/{id}</c>), or the user's (<c>me</c>, <c>users/…</c>).</summary>
    /// <exception cref="GearsException">A SharePoint form names no site, or one that isn't there; an app's OneDrive form names no user.</exception>
    public static async Task<string> OwnerAsync(GraphClient client, OptionsRequest request, IMicrosoftCredentials credentials, CancellationToken token)
    {
        if (OneDrive(request))
        {
            var user = Text(request, "user");
            if (user is null && credentials is MicrosoftAppCredentials)
                throw new GearsException(GearsError.Validation, "An app has no OneDrive of its own: give the user whose OneDrive it is first.");
            return GraphClient.UserPath(user);
        }
        if (credentials is MicrosoftPersonalCredentials)
            throw new GearsException(GearsError.Validation, PersonalHasNoSharePoint);
        var site = Text(request, "site") ?? throw new GearsException(GearsError.Validation, "Pick the SharePoint site first.");
        var found = await client.SiteAsync(site, token) ?? throw new GearsException(GearsError.Validation, $"SharePoint has no site {site}, or the credential can't see it.");
        return $"sites/{found.Id}";
    }

    /// <summary>The library the form names, else its owner's own (a site's Documents, a user's OneDrive: a library left from SharePoint is ignored).</summary>
    public static async Task<string> DriveAsync(GraphClient client, OptionsRequest request, IMicrosoftCredentials credentials, CancellationToken token)
    {
        if (!OneDrive(request) && Text(request, "drive") is { } drive)
            return drive;
        var owner = await OwnerAsync(client, request, credentials, token);
        return (await client.DefaultDriveAsync(owner, token))?.Id
            ?? throw new GearsException(GearsError.Validation, OneDrive(request) ? "There's no OneDrive for that user." : "The site has no Documents library: pick a library first.");
    }
}

/// <summary>The SharePoint sites a credential finds, for a location's Site: what's typed searches by name, or a pasted address finds its site.</summary>
public sealed class SiteOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => Microsoft365Connector.Sites;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        // A OneDrive needs no site, and a personal account has no SharePoint to search.
        var credentials = PickerForm.Credentials(request, services);
        if (PickerForm.OneDrive(request) || credentials is MicrosoftPersonalCredentials)
            return new OptionsPage([], null);
        using var client = GraphClient.For(credentials, services);
        var filter = request.Filter?.Trim();
        if (filter is { Length: > 0 } && filter.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var site = await client.SiteAsync(filter, token);
            return new OptionsPage(site is null ? [] : [Item(site)], null);
        }
        var page = await client.SitesAsync(filter, request.Cursor, token);
        return new OptionsPage([.. page.Value.Select(Item)], page.NextLink);
    }

    private static OptionItem Item(GraphSite site) => new(site.Id, site.DisplayName ?? site.Name ?? site.Id, site.WebUrl);
}

/// <summary>The drives of the form's site (its document libraries) or user (their OneDrive), for a location's Library.</summary>
public sealed class DriveOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => Microsoft365Connector.Drives;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        var credentials = PickerForm.Credentials(request, services);
        using var client = GraphClient.For(credentials, services);
        var owner = await PickerForm.OwnerAsync(client, request, credentials, token);
        var page = await client.DrivesAsync(owner, request.Cursor, token);
        var filter = request.Filter?.Trim();
        return new OptionsPage([.. page.Value
            .Where(d => string.IsNullOrEmpty(filter) || (d.Name ?? "").Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(d => new OptionItem(d.Id, d.Name ?? d.Id, d.WebUrl))], page.NextLink);
    }
}

/// <summary>
/// The folders in the form's drive (its library, else the site's Documents or the user's
/// OneDrive), for a location's Folder, each with its path: the top's folders, or, with what's
/// typed, the folders a search finds.
/// </summary>
public sealed class FolderOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => Microsoft365Connector.Folders;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        var credentials = PickerForm.Credentials(request, services);
        using var client = GraphClient.For(credentials, services);
        var drive = await PickerForm.DriveAsync(client, request, credentials, token);
        var filter = request.Filter?.Trim();
        GraphPage<GraphItem> page;
        if (string.IsNullOrEmpty(filter))
        {
            var root = await client.RootAsync(drive, token);
            page = await client.ChildrenAsync(drive, root.Id, request.Cursor, 200, token);
        }
        else
            page = await client.SearchAsync(drive, filter, request.Cursor, token);
        Dictionary<string, (string Name, string? Parent)> known = [];
        List<OptionItem> items = [];
        foreach (var folder in page.Value.Where(i => i.IsFolder && i.Root is null))
            items.Add(new OptionItem(folder.Id, folder.Name, await PathAsync(client, drive, folder, known, token)));
        return new OptionsPage(items, page.NextLink);
    }

    /// <summary>A folder's path in its drive, worked out through its parents (kept in <paramref name="known"/> as they're read).</summary>
    private static async Task<string> PathAsync(GraphClient client, string drive, GraphItem folder, Dictionary<string, (string Name, string? Parent)> known, CancellationToken token)
    {
        List<string> names = [folder.Name];
        var current = folder.ParentReference?.Id;
        for (var depth = 0; depth < 50 && current != null; depth++)
        {
            if (!known.TryGetValue(current, out var parent))
            {
                var found = await client.GetAsync(drive, current, token);
                parent = found is null ? ("…", null) : found.Root != null ? ("", null) : (found.Name, found.ParentReference?.Id);
                known[current] = parent;
            }
            if (parent.Name.Length > 0)
                names.Add(parent.Name);
            current = parent.Parent;
        }
        names.Reverse();
        return "/" + string.Join('/', names);
    }
}
