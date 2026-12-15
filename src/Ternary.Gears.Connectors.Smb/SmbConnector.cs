using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Connectors;
using Ternary.Gears.Connectors.Smb;
using Ternary.Gears.Pipelines;

[assembly: GearsConnector("SMB", Key = SmbConnector.Key, Icon = "server",
    Description = "Windows shares, NAS boxes and Samba, signed in with an account: nothing to mount, the same on Windows, Linux and in containers.",
    DocsUrl = "https://learn.microsoft.com/windows-server/storage/file-server/file-server-smb-overview")]

namespace Ternary.Gears.Connectors.Smb;

/// <summary>The SMB connector's names.</summary>
public static class SmbConnector
{
    /// <summary>The connector's key.</summary>
    public const string Key = "smb";

    /// <summary>The credential shape's key.</summary>
    public const string Credential = "smb";

    /// <summary>The storage kind's key.</summary>
    public const string StorageKind = "Smb";

    /// <summary>The share picker's key.</summary>
    public const string Shares = "smb.shares";

    /// <summary>The folder picker's key.</summary>
    public const string Folders = "smb.folders";
}

/// <summary>An account on an SMB server, with the server: a credential is for one server, so Test can sign in.</summary>
[CredentialShape(SmbConnector.Credential, "SMB account", Description = "An account on a Windows share, a NAS or a Samba server, with the server it's for.")]
public sealed class SmbCredentials
{
    /// <summary>The server: a name or an address.</summary>
    [Required, Display(Name = "Server", Description = "Its name or address: nas.local, fileserver.corp.example, 192.168.1.134.")]
    public string Server { get; set; } = "";

    /// <summary>The port; 445 for SMB over TCP.</summary>
    [Display(Name = "Port", Description = "445, unless the server listens elsewhere.")]
    public int Port { get; set; } = 445;

    /// <summary>The account's domain (or workgroup); empty for an account on the server itself.</summary>
    [Display(Name = "Domain", Description = "The account's Windows domain (CORP). Empty for an account on the server itself.")]
    public string Domain { get; set; } = "";

    /// <summary>The account's user name; empty to sign in as a guest.</summary>
    [Display(Name = "User name", Description = "Empty to sign in as a guest, where the server allows it.")]
    public string User { get; set; } = "";

    /// <summary>The account's password.</summary>
    [Display(Name = "Password"), CredentialField(Secret = true)]
    public string Password { get; set; } = "";
}

/// <summary>Where an SMB storage is: a share, and a folder in it.</summary>
public sealed class SmbLocation
{
    /// <summary>The share's name.</summary>
    [Required, Display(Name = "Share", Description = @"The share's name: shares, for \\server\shares."), Picks(SettingPicks.Option, Source = SmbConnector.Shares)]
    public string Share { get; set; } = "";

    /// <summary>A folder in the share the storage keeps to; empty for all of it.</summary>
    [Display(Name = "Folder", Description = "Keep to one folder of the share (gears, or Invoices/2026); empty for all of it."),
     Picks(SettingPicks.Option, Source = SmbConnector.Folders)]
    public string Folder { get; set; } = "";

    /// <summary>Make the folder when it isn't there (a managed storage).</summary>
    [Display(Name = "Make the folder", Description = "Make it when it isn't there, for a storage the app manages.")]
    public bool CreateFolder { get; set; }

    /// <summary>A share's name as it's typed: <c>shares</c>, or <c>\\server\shares</c>'s last part.</summary>
    /// <exception cref="FileStorageException">There's none.</exception>
    public static string ShareName(string? share)
    {
        var name = (share ?? "").Trim().Trim('\\', '/');
        var at = name.LastIndexOfAny(['\\', '/']);
        name = at < 0 ? name : name[(at + 1)..];
        return name.Length > 0 ? name : throw new FileStorageException("Name the share.");
    }

    /// <summary>A folder's names, from <c>/</c> or <c>\</c>-separated text.</summary>
    /// <exception cref="FileStorageException">A name isn't one a file or folder can have.</exception>
    public static string[] FolderSegments(string? folder)
        => [.. (folder ?? "").Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(PathStorageProvider.CheckName)];
}

/// <summary>A folder on an SMB share as a kind of connected storage.</summary>
public sealed class SmbStorageCapability : StorageCapability<SmbLocation, SmbCredentials>
{
    /// <inheritdoc/>
    public override string Kind => SmbConnector.StorageKind;

    /// <inheritdoc/>
    public override string Name => "SMB share";

    /// <inheritdoc/>
    public override string? Description => "A Windows share, a NAS or a Samba server, signed in with an account.";

    /// <inheritdoc/>
    public override IStorageProvider Create(SmbLocation settings, SmbCredentials credentials, IServiceProvider services)
        => new SmbStorageProvider(credentials, settings);

    /// <inheritdoc/>
    public override bool CanCreate => true;

    /// <inheritdoc/>
    public override async Task<bool> CreateLocationAsync(SmbLocation settings, SmbCredentials credentials, IServiceProvider services, CancellationToken token = default)
    {
        var segments = SmbLocation.FolderSegments(settings.Folder);
        if (segments.Length == 0)
            throw new GearsException(GearsError.Validation, "A share is made on the server: name a folder in it to make.");
        using var connection = new SmbConnection(credentials);
        return await connection.RunAsync(() =>
        {
            connection.Open(SmbLocation.ShareName(settings.Share));
            var path = "";
            var made = false;
            foreach (var segment in segments)
            {
                path = path.Length == 0 ? segment : path + '\\' + segment;
                if (connection.Find(path) is { } item)
                {
                    if (!item.IsFolder)
                        throw new FileStorageException($"{path} is a file, not a folder.");
                    continue;
                }
                connection.CreateFolder(path);
                made = true;
            }
            return made;
        }, token);
    }
}

/// <summary>Reading a picker's credential.</summary>
internal static class PickerCredentials
{
    /// <summary>The SMB credential the form names (its <c>credential</c> setting).</summary>
    public static SmbCredentials Of(OptionsRequest request, IServiceProvider services)
    {
        var name = request.Settings["credential"]?.GetValue<string>() ?? "";
        return services.GetRequiredService<IConnectorCredentials>().Get<SmbCredentials>(name);
    }
}

/// <summary>The server's shares, for a location's Share.</summary>
public sealed class SmbShareOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => SmbConnector.Shares;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        using var connection = new SmbConnection(PickerCredentials.Of(request, services));
        var shares = await connection.RunAsync(connection.Shares, token);
        return new OptionsPage([.. shares
            .Where(s => request.Filter is null || s.Contains(request.Filter, StringComparison.OrdinalIgnoreCase))
            .Select(s => new OptionItem(s, s, $@"\\{connection.Server}\{s}"))]);
    }
}

/// <summary>
/// The folders in the form's share, for a location's Folder: those in the folder typed so far
/// (<c>Invoices/20</c> lists <c>Invoices</c>' folders with <c>20</c> in their names).
/// </summary>
public sealed class SmbFolderOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => SmbConnector.Folders;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        var share = request.Settings["share"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(share))
            return new OptionsPage([]);
        var typed = (request.Filter ?? "").Replace('\\', '/');
        var at = typed.LastIndexOf('/');
        var parent = at < 0 ? [] : SmbLocation.FolderSegments(typed[..at]);
        var part = typed[(at + 1)..].Trim();
        using var connection = new SmbConnection(PickerCredentials.Of(request, services));
        var folders = await connection.RunAsync(() =>
        {
            connection.Open(SmbLocation.ShareName(share));
            return connection.List(string.Join('\\', parent)) ?? [];
        }, token);
        var prefix = parent.Length == 0 ? "" : string.Join('/', parent) + "/";
        return new OptionsPage([.. folders
            .Where(f => f.IsFolder && !f.Name.StartsWith('.') && (part.Length == 0 || f.Name.Contains(part, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .Select(f => new OptionItem(prefix + f.Name, prefix + f.Name))]);
    }
}

/// <summary>Tests an SMB account by signing in to its server and listing the shares.</summary>
public sealed class SmbCredentialTest : ICredentialTest<SmbCredentials>
{
    /// <inheritdoc/>
    public async Task<CredentialTestResult> TestAsync(SmbCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        try
        {
            using var connection = new SmbConnection(credentials);
            List<string>? shares = null;
            await connection.RunAsync(() =>
            {
                try
                {
                    shares = connection.Shares();
                }
                catch (FileStorageException)
                {
                    // Signed in, but the account may not list shares: that's still a working sign-in.
                }
            }, token);
            return CredentialTestResult.Success(shares is null
                ? $"Signed in to {connection.Server}."
                : $"Signed in to {connection.Server}: it has {shares.Count} share{(shares.Count == 1 ? "" : "s")}{(shares.Count is > 0 and <= 5 ? $" ({string.Join(", ", shares)})" : "")}.");
        }
        catch (FileStorageException e)
        {
            return CredentialTestResult.Failure(e.Message);
        }
    }
}
