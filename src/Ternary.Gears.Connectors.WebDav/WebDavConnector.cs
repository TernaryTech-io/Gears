using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Connectors;
using Ternary.Gears.Connectors.WebDav;
using Ternary.Gears.Pipelines;

[assembly: GearsConnector("WebDAV", Key = WebDavConnector.Key, Icon = "world-www",
    Description = "Folders on WebDAV servers (Nextcloud, ownCloud, Synology, Apache), signed in with a user name and password or a token.",
    DocsUrl = "https://www.rfc-editor.org/rfc/rfc4918")]

namespace Ternary.Gears.Connectors.WebDav;

/// <summary>The WebDAV connector's names.</summary>
public static class WebDavConnector
{
    /// <summary>The connector's key.</summary>
    public const string Key = "webdav";

    /// <summary>The user name and password credential's key.</summary>
    public const string Basic = "webdav-basic";

    /// <summary>The token credential's key.</summary>
    public const string Bearer = "webdav-bearer";

    /// <summary>The credential kinds a storage takes.</summary>
    public const string CredentialKinds = Basic + "," + Bearer;

    /// <summary>The storage kind's key.</summary>
    public const string StorageKind = "WebDav";

    /// <summary>The folder picker's key.</summary>
    public const string Folders = "webdav.folders";

    /// <summary>The help a credential's Address has.</summary>
    internal const string AddressHelp = "The WebDAV folder the credential opens: https://cloud.example.com/remote.php/dav/files/USER/ for Nextcloud, "
        + "https://nas.example.com:5006/ for a Synology.";

    /// <summary>The help a credential's Certificate has.</summary>
    internal const string CertificateHelp = "Only for a server whose certificate this machine doesn't trust (a NAS's own, self-signed): its SHA-256 fingerprint. "
        + "Leave it empty and Test fills it in: check it's the server's (the browser's certificate viewer shows it), then save.";

    /// <summary>
    /// A certificate's SHA-256 fingerprint as browsers and <c>openssl</c> show it (<c>8A:AB:…</c>,
    /// 32 bytes in upper-case hex), from that or without the colons, with a <c>SHA256:</c> in front
    /// or as <c>openssl x509 -fingerprint</c> prints it; null for an empty one.
    /// </summary>
    /// <exception cref="FileStorageException">It isn't a SHA-256 fingerprint.</exception>
    public static string? CertificateFingerprint(string? text)
    {
        var value = (text ?? "").Trim();
        // As openssl prints it: "sha256 Fingerprint=8A:AB:…".
        if (value.LastIndexOf('=') is var equals and >= 0)
            value = value[(equals + 1)..].Trim();
        if (value.StartsWith("sha256", StringComparison.OrdinalIgnoreCase))
            value = value[6..].TrimStart(':', '=', ' ');
        var hex = string.Concat(value.Where(c => c is not (':' or ' ' or '-'))).ToUpperInvariant();
        if (hex.Length == 0)
            return null;
        if (hex.Length != 64 || !hex.All(Uri.IsHexDigit))
            throw new FileStorageException($"'{text!.Trim()}' isn't a certificate's SHA-256 fingerprint: 32 bytes in hex, such as 8A:AB:9D:….");
        return string.Join(':', hex.Chunk(2).Select(pair => new string(pair)));
    }

    /// <summary>A credential's address as an http(s) address ending in <c>/</c>.</summary>
    /// <exception cref="FileStorageException">It isn't one.</exception>
    public static Uri AddressOf(string? address)
    {
        var text = (address ?? "").Trim();
        if (text.Length == 0)
            throw new FileStorageException("Give the server's WebDAV address.");
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
            throw new FileStorageException($"'{text}' isn't a WebDAV address: it starts with https:// (or http://).");
        if (uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            throw new FileStorageException("The WebDAV address is the folder's alone: put the user name and password in their own fields, and leave out ? and #.");
        return uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
    }
}

/// <summary>A WebDAV sign-in, either shape: the server's address, and how it signs in.</summary>
[CredentialShapes(typeof(WebDavBasicCredentials), typeof(WebDavBearerCredentials))]
public interface IWebDavCredentials
{
    /// <summary>The WebDAV folder the credential opens (http or https).</summary>
    string Address { get; }

    /// <summary>The SHA-256 fingerprint of the server's certificate, to take it when this machine doesn't trust it; empty for none.</summary>
    string Certificate { get; }
}

/// <summary>A WebDAV sign-in with a user name and password (an app password, for Nextcloud).</summary>
[CredentialShape(WebDavConnector.Basic, "WebDAV password", Description = "A user name and password on a WebDAV server (Nextcloud: an app password).")]
public sealed class WebDavBasicCredentials : IWebDavCredentials
{
    /// <inheritdoc/>
    [Required, Display(Name = "Address", Description = WebDavConnector.AddressHelp)]
    public string Address { get; set; } = "";

    /// <summary>The user to sign in as.</summary>
    [Required, Display(Name = "User name")]
    public string User { get; set; } = "";

    /// <summary>The user's password.</summary>
    [Required, Display(Name = "Password"),
     CredentialField(Secret = true, Help = "For Nextcloud or ownCloud, an app password (Settings › Security), which keeps working when the account has two-factor sign-in.")]
    public string Password { get; set; } = "";

    /// <inheritdoc/>
    [Display(Name = "Certificate", Description = WebDavConnector.CertificateHelp)]
    public string Certificate { get; set; } = "";
}

/// <summary>A WebDAV sign-in with a token, sent as <c>Authorization: Bearer</c>.</summary>
[CredentialShape(WebDavConnector.Bearer, "WebDAV token", Description = "A token a WebDAV server takes as Authorization: Bearer.")]
public sealed class WebDavBearerCredentials : IWebDavCredentials
{
    /// <inheritdoc/>
    [Required, Display(Name = "Address", Description = WebDavConnector.AddressHelp)]
    public string Address { get; set; } = "";

    /// <summary>The token.</summary>
    [Required, Display(Name = "Token"), CredentialField(Secret = true)]
    public string Token { get; set; } = "";

    /// <inheritdoc/>
    [Display(Name = "Certificate", Description = WebDavConnector.CertificateHelp)]
    public string Certificate { get; set; } = "";
}

/// <summary>Where a WebDAV storage is: a folder under the credential's address.</summary>
public sealed class WebDavLocation
{
    /// <summary>The folder, under the credential's address.</summary>
    [Display(Name = "Folder", Description = "A folder under the credential's address (Documents/Invoices). Empty for the address's own folder."),
     Picks(SettingPicks.Option, Source = WebDavConnector.Folders)]
    public string Folder { get; set; } = "";

    /// <summary>Make the folder when it isn't there (a managed storage).</summary>
    [Display(Name = "Make the folder", Description = "Make it when it isn't there, for a storage the app manages.")]
    public bool CreateFolder { get; set; }

    /// <summary>A folder's names, from the credential's address.</summary>
    /// <exception cref="FileStorageException">A name in it isn't one a file or folder can have.</exception>
    public static IReadOnlyList<string> Segments(string? folder)
        => [.. (folder ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(PathStorageProvider.CheckName)];
}

/// <summary>A folder on a WebDAV server as a kind of connected storage.</summary>
public sealed class WebDavStorageCapability : StorageCapability<WebDavLocation, IWebDavCredentials>
{
    /// <inheritdoc/>
    public override string Kind => WebDavConnector.StorageKind;

    /// <inheritdoc/>
    public override string Name => "WebDAV folder";

    /// <inheritdoc/>
    public override string? Description => "A folder on a WebDAV server (Nextcloud, ownCloud, a Synology), signed in with a password or a token.";

    /// <inheritdoc/>
    public override IStorageProvider Create(WebDavLocation settings, IWebDavCredentials credentials, IServiceProvider services)
        => new WebDavStorageProvider(WebDavClient.For(credentials, services), settings);

    /// <inheritdoc/>
    public override bool CanCreate => true;

    /// <inheritdoc/>
    public override async Task<bool> CreateLocationAsync(WebDavLocation settings, IWebDavCredentials credentials, IServiceProvider services, CancellationToken token = default)
    {
        var segments = WebDavLocation.Segments(settings.Folder);
        if (segments.Count == 0)
            throw new GearsException(GearsError.Validation, "The address's folder is there already: name a folder in it to make.");
        using var client = WebDavClient.For(credentials, services);
        return await WebDavStorageProvider.EnsureFolderAsync(client, segments, create: true, token);
    }
}

/// <summary>
/// The folders on the server, for a location's Folder: those in the folder typed so far, under the
/// credential's address (<c>Documents/20</c> lists <c>Documents</c>' folders with <c>20</c> in their names).
/// </summary>
public sealed class WebDavFolderOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => WebDavConnector.Folders;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        var name = request.Settings["credential"]?.GetValue<string>() ?? "";
        var credentials = services.GetRequiredService<IConnectorCredentials>().Get<IWebDavCredentials>(name);
        var typed = (request.Filter ?? "").Trim().Replace('\\', '/').TrimStart('/');
        var at = typed.LastIndexOf('/');
        var parent = at < 0 ? "" : typed[..at];
        var part = typed[(at + 1)..];
        using var client = WebDavClient.For(credentials, services);
        var listing = await client.PropfindAsync(client.At(WebDavLocation.Segments(parent), folder: true), children: true, token);
        var items = (listing?.Children ?? [])
            .Where(i => i.IsFolder && !i.Name.StartsWith('.') && (part.Length == 0 || i.Name.Contains(part, StringComparison.OrdinalIgnoreCase)))
            .Select(i => (at < 0 ? "" : parent + "/") + i.Name)
            .Order(StringComparer.OrdinalIgnoreCase).Take(200)
            .Select(value => new OptionItem(value, value, null));
        return new OptionsPage([.. items]);
    }
}

/// <summary>
/// Tests a WebDAV sign-in: it lists the address's folder, changing nothing. With no certificate
/// pinned and one this machine doesn't trust, it says the certificate's fingerprint and fills it
/// in (saving pins it).
/// </summary>
public sealed class WebDavCredentialTest : ICredentialTest<IWebDavCredentials>
{
    /// <inheritdoc/>
    public async Task<CredentialTestResult> TestAsync(IWebDavCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        try
        {
            using var client = WebDavClient.For(credentials, services, learn: true);
            var listing = await client.PropfindAsync(client.Address, children: true, token);
            if (listing is null)
                return CredentialTestResult.Failure($"There's nothing at {client.Address.AbsolutePath} on {client.Host}: check the address.");
            if (!listing.Item.IsFolder)
                return CredentialTestResult.Failure($"{client.Address.AbsolutePath} on {client.Host} is a file, not a folder: the address is a folder's.");
            var count = listing.Children.Count;
            var signedIn = $"Signed in to {client.Host}: {client.Address.AbsolutePath} has {count} {(count == 1 ? "file or folder" : "files and folders")}.";
            if (client.UntrustedCertificate is not { } certificate)
                return CredentialTestResult.Success(signedIn);
            return CredentialTestResult.Success($"{signedIn} This machine doesn't trust the server's certificate; its fingerprint is {certificate}, and it's in "
                    + "Certificate now. Check it's the server's, then save to keep it.")
                with { Fill = new Dictionary<string, string> { ["certificate"] = certificate } };
        }
        catch (FileStorageException e)
        {
            return CredentialTestResult.Failure(e.Message);
        }
    }
}
