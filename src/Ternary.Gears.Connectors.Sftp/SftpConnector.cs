using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Connectors;
using Ternary.Gears.Connectors.Sftp;
using Ternary.Gears.Pipelines;

[assembly: GearsConnector("SFTP", Key = SftpConnector.Key, Icon = "terminal-2",
    Description = "Folders on SSH servers (Linux servers, NAS boxes), signed in with a password or a key; the server's host key is pinned.",
    DocsUrl = "https://www.openssh.com/manual.html")]

namespace Ternary.Gears.Connectors.Sftp;

/// <summary>The SFTP connector's names.</summary>
public static class SftpConnector
{
    /// <summary>The connector's key.</summary>
    public const string Key = "sftp";

    /// <summary>The password credential's key.</summary>
    public const string Password = "sftp-password";

    /// <summary>The key credential's key.</summary>
    public const string PrivateKey = "sftp-key";

    /// <summary>The credential kinds a storage takes.</summary>
    public const string CredentialKinds = Password + "," + PrivateKey;

    /// <summary>The storage kind's key.</summary>
    public const string StorageKind = "Sftp";

    /// <summary>The folder picker's key.</summary>
    public const string Folders = "sftp.folders";

    /// <summary>The help a credential's Host key has.</summary>
    internal const string HostKeyHelp = "The server's host key fingerprint (SHA256:…). Leave it empty and Test fills it in: check it's the server's (ssh-keyscan, or ask its administrator), then save.";
}

/// <summary>An SFTP sign-in, either shape: the server, the user, and the server's host key, pinned.</summary>
[CredentialShapes(typeof(SftpPasswordCredentials), typeof(SftpKeyCredentials))]
public interface ISftpCredentials
{
    /// <summary>The server: a name or an address.</summary>
    string Host { get; }

    /// <summary>The port; 22 for SSH.</summary>
    int Port { get; }

    /// <summary>The user to sign in as.</summary>
    string User { get; }

    /// <summary>The server's host key fingerprint (<c>SHA256:…</c>): connections to a server with another key are refused.</summary>
    string HostKey { get; }
}

/// <summary>An SFTP sign-in with a password.</summary>
[CredentialShape(SftpConnector.Password, "SFTP password", Description = "A user and password on an SSH server, with the server's host key pinned.")]
public sealed class SftpPasswordCredentials : ISftpCredentials
{
    /// <inheritdoc/>
    [Required, Display(Name = "Server", Description = "Its name or address: files.example.com, 192.168.1.20.")]
    public string Host { get; set; } = "";

    /// <inheritdoc/>
    [Display(Name = "Port", Description = "22, unless the server listens elsewhere.")]
    public int Port { get; set; } = 22;

    /// <inheritdoc/>
    [Required, Display(Name = "User name")]
    public string User { get; set; } = "";

    /// <summary>The user's password.</summary>
    [Required, Display(Name = "Password"), CredentialField(Secret = true)]
    public string Password { get; set; } = "";

    /// <inheritdoc/>
    [Display(Name = "Host key", Description = SftpConnector.HostKeyHelp)]
    public string HostKey { get; set; } = "";
}

/// <summary>An SFTP sign-in with a private key.</summary>
[CredentialShape(SftpConnector.PrivateKey, "SFTP key", Description = "A user and private key on an SSH server, with the server's host key pinned.")]
public sealed class SftpKeyCredentials : ISftpCredentials
{
    /// <inheritdoc/>
    [Required, Display(Name = "Server", Description = "Its name or address: files.example.com, 192.168.1.20.")]
    public string Host { get; set; } = "";

    /// <inheritdoc/>
    [Display(Name = "Port", Description = "22, unless the server listens elsewhere.")]
    public int Port { get; set; } = 22;

    /// <inheritdoc/>
    [Required, Display(Name = "User name")]
    public string User { get; set; } = "";

    /// <summary>The private key, as its file has it.</summary>
    [Required, Display(Name = "Private key"),
     CredentialField(Secret = true, Help = "The whole key file (id_ed25519, id_rsa): an OpenSSH key, or a PEM one. Its public key is in the user's ~/.ssh/authorized_keys on the server.")]
    public string PrivateKey { get; set; } = "";

    /// <summary>The key's passphrase, when it has one.</summary>
    [Display(Name = "Passphrase", Description = "Empty for a key without one."), CredentialField(Secret = true)]
    public string Passphrase { get; set; } = "";

    /// <inheritdoc/>
    [Display(Name = "Host key", Description = SftpConnector.HostKeyHelp)]
    public string HostKey { get; set; } = "";
}

/// <summary>Where an SFTP storage is: a folder on the server.</summary>
public sealed class SftpLocation
{
    /// <summary>The folder: in the user's home folder, or a full path.</summary>
    [Display(Name = "Folder", Description = "A folder in the user's home (uploads), or a full path (/srv/files). Empty for the home folder."),
     Picks(SettingPicks.Option, Source = SftpConnector.Folders)]
    public string Folder { get; set; } = "";

    /// <summary>Make the folder when it isn't there (a managed storage).</summary>
    [Display(Name = "Make the folder", Description = "Make it when it isn't there, for a storage the app manages.")]
    public bool CreateFolder { get; set; }

    /// <summary>A folder's path on the server: under <paramref name="home"/> unless it's a full path.</summary>
    /// <exception cref="FileStorageException">A name in it isn't one a file or folder can have.</exception>
    public static string FolderPath(string? folder, string home)
    {
        var text = (folder ?? "").Trim().Replace('\\', '/');
        var absolute = text.StartsWith('/');
        var segments = text.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(PathStorageProvider.CheckName);
        var start = absolute ? "" : home.TrimEnd('/');
        var path = string.Concat(segments.Select(s => "/" + s));
        return start.Length + path.Length == 0 ? "/" : start + path;
    }
}

/// <summary>A folder on an SSH server as a kind of connected storage.</summary>
public sealed class SftpStorageCapability : StorageCapability<SftpLocation, ISftpCredentials>
{
    /// <inheritdoc/>
    public override string Kind => SftpConnector.StorageKind;

    /// <inheritdoc/>
    public override string Name => "SFTP folder";

    /// <inheritdoc/>
    public override string? Description => "A folder on an SSH server (a Linux server, a NAS), signed in with a password or a key.";

    /// <inheritdoc/>
    public override IStorageProvider Create(SftpLocation settings, ISftpCredentials credentials, IServiceProvider services)
        => new SftpStorageProvider(credentials, settings);

    /// <inheritdoc/>
    public override bool CanCreate => true;

    /// <inheritdoc/>
    public override async Task<bool> CreateLocationAsync(SftpLocation settings, ISftpCredentials credentials, IServiceProvider services, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(settings.Folder))
            throw new GearsException(GearsError.Validation, "The home folder is there already: name a folder in it to make.");
        var (client, _) = await SftpConnection.ConnectAsync(credentials, learn: false, token);
        using (client)
            return await SftpStorageProvider.EnsureFolderAsync(client, SftpLocation.FolderPath(settings.Folder, client.WorkingDirectory), create: true, token);
    }
}

/// <summary>
/// The folders on the server, for a location's Folder: those in the folder typed so far, in the
/// user's home unless it starts with <c>/</c> (<c>uploads/20</c> lists <c>uploads</c>' folders
/// with <c>20</c> in their names).
/// </summary>
public sealed class SftpFolderOptions : IConnectorOptions
{
    /// <inheritdoc/>
    public string Key => SftpConnector.Folders;

    /// <inheritdoc/>
    public async Task<OptionsPage> ListAsync(OptionsRequest request, IServiceProvider services, CancellationToken token)
    {
        var name = request.Settings["credential"]?.GetValue<string>() ?? "";
        var credentials = services.GetRequiredService<IConnectorCredentials>().Get<ISftpCredentials>(name);
        var typed = (request.Filter ?? "").Trim().Replace('\\', '/');
        var at = typed.LastIndexOf('/');
        var parent = at < 0 ? "" : typed[..at];
        var part = typed[(at + 1)..];
        var (client, _) = await SftpConnection.ConnectAsync(credentials, learn: false, token);
        using (client)
        {
            var path = SftpLocation.FolderPath(at == 0 ? "/" : parent, client.WorkingDirectory);
            List<OptionItem> items = [];
            try
            {
                await foreach (var entry in client.ListDirectoryAsync(path, token))
                    if (entry.IsDirectory && !entry.Name.StartsWith('.') && (part.Length == 0 || entry.Name.Contains(part, StringComparison.OrdinalIgnoreCase)))
                    {
                        var value = (at < 0 ? "" : parent + "/") + entry.Name;
                        items.Add(new OptionItem(value, value, entry.FullName));
                    }
            }
            catch (Renci.SshNet.Common.SftpPathNotFoundException)
            {
            }
            return new OptionsPage([.. items.OrderBy(i => i.Value, StringComparer.OrdinalIgnoreCase).Take(200)]);
        }
    }
}

/// <summary>
/// Tests an SFTP sign-in: it connects and reads the home folder. With no host key pinned, it
/// says the server's and fills it in (saving keeps it).
/// </summary>
public sealed class SftpCredentialTest : ICredentialTest<ISftpCredentials>
{
    /// <inheritdoc/>
    public async Task<CredentialTestResult> TestAsync(ISftpCredentials credentials, IServiceProvider services, CancellationToken token)
    {
        try
        {
            var (client, hostKey) = await SftpConnection.ConnectAsync(credentials, learn: true, token);
            using (client)
            {
                var home = client.WorkingDirectory;
                var signedIn = $"Signed in to {credentials.Host.Trim()} as {credentials.User.Trim()}; the home folder is {home}.";
                if (SftpConnection.Fingerprint(credentials.HostKey) is not null)
                    return CredentialTestResult.Success(signedIn);
                return CredentialTestResult.Success($"{signedIn} The server's host key is {hostKey}: it's in Host key now. Check it's the server's, then save to keep it.")
                    with { Fill = new Dictionary<string, string> { ["hostKey"] = hostKey } };
            }
        }
        catch (FileStorageException e)
        {
            return CredentialTestResult.Failure(e.Message);
        }
    }
}
