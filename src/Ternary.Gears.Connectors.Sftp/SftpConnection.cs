using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;
using Ternary.Data;

namespace Ternary.Gears.Connectors.Sftp;

/// <summary>
/// Signs in to an SSH server's SFTP with a credential, checking the server's host key against the
/// one the credential pins: an SFTP client, connected. A credential with no host key connects only
/// for its test, which reports the key it saw.
/// </summary>
internal static partial class SftpConnection
{
    /// <summary>How long connecting may take.</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>A connected client, and the server's host key as it was seen (<c>SHA256:…</c>).</summary>
    /// <param name="credentials">The credential.</param>
    /// <param name="learn">Connect whatever the host key, when the credential has none (its test).</param>
    /// <param name="token">A token to cancel connecting.</param>
    /// <exception cref="FileStorageException">The server can't be reached, its host key isn't the one pinned (or none is), or it refused the account.</exception>
    public static async Task<(SftpClient Client, string HostKey)> ConnectAsync(ISftpCredentials credentials, bool learn, CancellationToken token)
    {
        var host = credentials.Host?.Trim() ?? "";
        if (host.Length == 0)
            throw new FileStorageException("Name the server.");
        var user = credentials.User?.Trim() ?? "";
        if (user.Length == 0)
            throw new FileStorageException("Name the user.");
        var port = credentials.Port is > 0 and <= 65535 ? credentials.Port : 22;
        var pinned = Fingerprint(credentials.HostKey);
        if (pinned is null && !learn)
            throw new FileStorageException($"The credential for {host} has no host key: test it, check the key it shows is the server's, and save it.");

        var info = new ConnectionInfo(host, port, user, Authentication(credentials, user)) { Timeout = Timeout };
        var client = new SftpClient(info) { OperationTimeout = TimeSpan.FromMinutes(2) };
        string? seen = null;
        client.HostKeyReceived += (_, e) =>
        {
            seen = "SHA256:" + e.FingerPrintSHA256.TrimEnd('=');
            e.CanTrust = pinned is null ? learn : string.Equals(seen, pinned, StringComparison.Ordinal);
        };
        try
        {
            await client.ConnectAsync(token);
            return (client, seen ?? "");
        }
        catch (Exception e) when (e is not OperationCanceledException || !token.IsCancellationRequested)
        {
            client.Dispose();
            if (seen is not null && pinned is not null && seen != pinned)
                throw new FileStorageException($"{host}'s host key is {seen}, not the {pinned} the credential has: it may not be the same server. "
                    + "If its key changed on purpose, clear Host key, test the credential again, and save it.");
            Exception? said = e switch
            {
                SshAuthenticationException => new FileStorageException($"{host} refused {user}'s {(credentials is SftpKeyCredentials ? "key" : "password")}."),
                SshPassPhraseNullOrEmptyException => new FileStorageException("The private key has a passphrase: give it."),
                SocketException or SshOperationTimeoutException or TimeoutException => new FileStorageException($"{host} couldn't be reached on port {port}: {e.Message}", e),
                SshConnectionException or SshException => new FileStorageException($"{host} didn't connect: {e.Message}", e),
                _ => null
            };
            if (said is null)
                throw;
            throw said;
        }
    }

    /// <summary>The sign-in the credential's shape makes.</summary>
    private static AuthenticationMethod Authentication(ISftpCredentials credentials, string user)
    {
        switch (credentials)
        {
            case SftpPasswordCredentials password:
                return new PasswordAuthenticationMethod(user, password.Password ?? "");
            case SftpKeyCredentials key:
                try
                {
                    using var text = new MemoryStream(Encoding.UTF8.GetBytes(PrivateKeyText(key.PrivateKey)));
                    var file = string.IsNullOrEmpty(key.Passphrase) ? new PrivateKeyFile(text) : new PrivateKeyFile(text, key.Passphrase);
                    return new PrivateKeyAuthenticationMethod(user, file);
                }
                catch (SshPassPhraseNullOrEmptyException)
                {
                    throw new FileStorageException("The private key has a passphrase: give it.");
                }
                catch (Exception e) when (e is SshException or ArgumentException or FormatException or InvalidOperationException
                    or System.Security.Cryptography.CryptographicException)
                {
                    throw new FileStorageException($"The private key couldn't be read (an OpenSSH or PEM key, with its passphrase if it has one): {e.Message}");
                }
            default:
                throw new FileStorageException("The credential isn't an SFTP one.");
        }
    }

    /// <summary>
    /// A private key as SSH.NET reads it. One pasted into a one-line field lost its line breaks:
    /// they're put back, between its first and last lines, and every 64 characters of its body.
    /// </summary>
    public static string PrivateKeyText(string? key)
    {
        var text = (key ?? "").Trim().Replace("\r\n", "\n");
        if (text.Contains('\n'))
            return text + "\n";
        var match = OneLineKey().Match(text);
        if (!match.Success)
            return text;
        var body = Regex.Replace(match.Groups[2].Value, @"\s+", "");
        var lines = Enumerable.Range(0, (body.Length + 63) / 64).Select(i => body.Substring(i * 64, Math.Min(64, body.Length - i * 64)));
        return $"{match.Groups[1].Value}\n{string.Join('\n', lines)}\n{match.Groups[3].Value}\n";
    }

    /// <summary>A host key's SHA-256 fingerprint as OpenSSH shows it (<c>SHA256:…</c>, no padding); null for none.</summary>
    public static string? Fingerprint(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0)
            return null;
        if (value.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase))
            value = value[7..];
        return "SHA256:" + value.Trim().TrimEnd('=');
    }

    [GeneratedRegex(@"^(-----BEGIN [A-Z0-9 ]+-----)\s*(.+?)\s*(-----END [A-Z0-9 ]+-----)$", RegexOptions.Singleline)]
    private static partial Regex OneLineKey();
}
