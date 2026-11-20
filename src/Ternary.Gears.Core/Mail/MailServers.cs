using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Pipelines.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Vault;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Mail;

/// <summary>How the connection to a mail server is secured.</summary>
public enum MailSecurity
{
    /// <summary>TLS from the start on port 465; otherwise STARTTLS when the server offers it.</summary>
    Auto,
    /// <summary>STARTTLS, required (port 587).</summary>
    StartTls,
    /// <summary>TLS from the start (port 465).</summary>
    Tls,
    /// <summary>None: only for a mail catcher on the same machine or network.</summary>
    None
}

/// <summary>An environment's mail server, as the Studio edits it. The password is a Vault secret's name, never its value.</summary>
/// <param name="Host">The SMTP server: smtp.example.com.</param>
/// <param name="Port">Its port: 587, 465, or 25.</param>
/// <param name="Security">How the connection is secured.</param>
/// <param name="User">The user it signs in as; none for a server that needs no sign-in.</param>
/// <param name="PasswordSecret">The Vault secret with the password.</param>
/// <param name="FromAddress">The address emails come from.</param>
/// <param name="FromName">The name they come from.</param>
public sealed record MailServerSettings(string Host, int Port, MailSecurity Security, string? User, string? PasswordSecret, string FromAddress, string? FromName);

/// <summary>An environment's mail server for the Studio: its settings (none until set up) and what's missing.</summary>
/// <param name="Settings">Its settings; null until it's set up.</param>
/// <param name="UpdatedAt">When it was last changed (UTC).</param>
/// <param name="UpdatedBy">Who last changed it.</param>
/// <param name="Problem">Why it can't send yet, such as a password secret with no value.</param>
public sealed record MailServerInfo(MailServerSettings? Settings, DateTime? UpdatedAt, string? UpdatedBy, string? Problem);

/// <summary>
/// An environment's mail server (Environment › Mail): kept by Gears, not in git, since each
/// environment sends through its own. The password is in the environment's Vault.
/// </summary>
[DbTable("gears_mail_servers")]
public class GearsMailServer : RecordBase, IGearsRecord
{
    /// <summary>The project.</summary>
    public Key ProjectId { get; set; } = Key.NewKey();

    /// <summary>The environment's slug.</summary>
    public string Environment { get; set; } = string.Empty;

    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;

    /// <summary>A <see cref="MailSecurity"/>, by name.</summary>
    public string Security { get; set; } = nameof(MailSecurity.Auto);

    public string? User { get; set; }

    /// <summary>The Vault secret with the password.</summary>
    public string? PasswordSecret { get; set; }

    public string FromAddress { get; set; } = string.Empty;
    public string? FromName { get; set; }

    /// <summary>When it was last changed (UTC), and by whom.</summary>
    public DateTime UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>
/// Each environment's mail server: setting it up, and sending through it (the Email node, and a
/// test email from the Studio).
/// </summary>
public sealed class MailServers(IDataSourceProvider<IGearsRecord, Key> db, LicenseService licenses, ProjectVault vault, EnvironmentService environments)
{
    /// <summary>The most addresses an email goes to (To, Cc and Bcc together).</summary>
    public const int MaxRecipients = 50;

    /// <summary>How long connecting, signing in and sending may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>The environment's mail server; no settings until it's set up.</summary>
    public MailServerInfo Get(GearsProject project, EnvironmentSlug slug)
    {
        if (Find(project, slug) is not { } record)
            return new(null, null, null, null);
        var settings = SettingsOf(record);
        return new(settings, Files.ProjectFiles.Utc(record.UpdatedAt), UserName(record.UpdatedBy), Problem(project, slug, settings));
    }

    /// <summary>Sets up the environment's mail server, or changes it.</summary>
    /// <exception cref="GearsException">A setting isn't acceptable.</exception>
    public MailServerInfo Save(GearsProject project, GearsUser user, EnvironmentSlug slug, MailServerSettings settings)
    {
        licenses.EnsureWritable();
        var host = (settings.Host ?? "").Trim();
        if (host.Length == 0 || host.Length > 253 || host.Any(char.IsWhiteSpace) || host.Contains('/'))
            throw new GearsException(GearsError.Validation, "The server is a host name, such as smtp.example.com.");
        if (settings.Port is < 1 or > 65535)
            throw new GearsException(GearsError.Validation, "The port is 1 to 65535: usually 587, or 465.");
        var from = (settings.FromAddress ?? "").Trim();
        if (!MailboxAddress.TryParse(from, out var mailbox) || !mailbox.Address.Contains('@') || mailbox.Address != from)
            throw new GearsException(GearsError.Validation, "The From address is one address, such as orders@example.com.");
        var userName = string.IsNullOrWhiteSpace(settings.User) ? null : settings.User.Trim();
        var secret = string.IsNullOrWhiteSpace(settings.PasswordSecret) ? null : settings.PasswordSecret.Trim();
        if (secret is not null && !ProjectVault.IsSecretName(secret))
            throw new GearsException(GearsError.Validation, $"{secret} can't name a Vault secret.");
        if (userName is not null && secret is null)
            throw new GearsException(GearsError.Validation, "Signing in needs the Vault secret with the password.");

        var record = Find(project, slug);
        var added = record is null;
        record ??= new GearsMailServer { ProjectId = project.Id, Environment = slug.Value };
        record.Host = host;
        record.Port = settings.Port;
        record.Security = settings.Security.ToString();
        record.User = userName;
        record.PasswordSecret = userName is null ? null : secret;
        record.FromAddress = from;
        record.FromName = string.IsNullOrWhiteSpace(settings.FromName) ? null : settings.FromName.Trim();
        record.UpdatedAt = DateTime.UtcNow;
        record.UpdatedBy = user.Id;
        if (added) db.Insert(record);
        else db.Update(record);
        return Get(project, slug);
    }

    /// <summary>Removes the environment's mail server: its workflows' emails fail until one is set up again.</summary>
    public void Delete(GearsProject project, EnvironmentSlug slug)
    {
        licenses.EnsureWritable();
        if (Find(project, slug) is { } record)
            db.Delete(record);
    }

    /// <summary>Sends an email through the environment's mail server.</summary>
    /// <exception cref="GearsException">It has no mail server, an address isn't one, or the server refused it.</exception>
    public async Task<GearsMailSent> SendAsync(GearsProject project, EnvironmentSlug slug, GearsMailMessage message, CancellationToken token = default)
    {
        var record = Find(project, slug)
            ?? throw new GearsException(GearsError.Conflict, $"{environments.Info(project, slug).Name} has no mail server. A Builder sets one up on Environment › Mail.");
        var settings = SettingsOf(record);
        var mime = Compose(settings, message);
        var server = $"{settings.Host}:{settings.Port}";
        string? password = null;
        if (settings.User is not null)
        {
            password = vault.Reveal(project, slug, settings.PasswordSecret!);
            if (string.IsNullOrEmpty(password))
                throw new GearsException(GearsError.Conflict, $"The Vault secret {settings.PasswordSecret} (the mail server's password) has no value in {environments.Info(project, slug).Name}.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Timeout);
        using var client = new SmtpClient { Timeout = (int)Timeout.TotalMilliseconds };
        try
        {
            await client.ConnectAsync(settings.Host, settings.Port, settings.Security switch
            {
                MailSecurity.StartTls => SecureSocketOptions.StartTls,
                MailSecurity.Tls => SecureSocketOptions.SslOnConnect,
                MailSecurity.None => SecureSocketOptions.None,
                _ => SecureSocketOptions.Auto
            }, timeout.Token);
            if (password is not null)
                await client.AuthenticateAsync(settings.User!, password, timeout.Token);
            await client.SendAsync(mime, timeout.Token);
            await client.DisconnectAsync(true, timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new GearsException(GearsError.Unavailable, $"{server} didn't answer within {Timeout.TotalSeconds:0} s.");
        }
        catch (AuthenticationException e)
        {
            throw new GearsException(GearsError.Conflict, $"{server} didn't accept the user {settings.User} and its password: {e.Message}");
        }
        catch (SmtpCommandException e)
        {
            throw new GearsException(GearsError.Conflict, $"{server} refused the email ({(int)e.StatusCode}): {e.Message}");
        }
        catch (Exception e) when (e is SmtpProtocolException or SslHandshakeException or SocketException or IOException or NotSupportedException)
        {
            throw new GearsException(GearsError.Unavailable, $"{server} couldn't be reached: {e.Message}");
        }
        return new GearsMailSent(mime.From.ToString(), [.. mime.To.Mailboxes.Concat(mime.Cc.Mailboxes).Concat(mime.Bcc.Mailboxes).Select(m => m.Address)],
            server, mime.MessageId ?? string.Empty);
    }

    /// <summary>Sends a test email to <paramref name="user"/>, to check the environment's mail server.</summary>
    public Task<GearsMailSent> TestAsync(GearsProject project, GearsUser user, EnvironmentSlug slug, CancellationToken token = default)
    {
        var environment = environments.Info(project, slug).Name;
        return SendAsync(project, slug, new GearsMailMessage([user.Email], [], [], null, $"A test from {project.Name} ({environment})",
            $"This is a test email from Gears: {project.Name}'s {environment} mail server works.\n\nThe Email nodes of its workflows send through it.", false), token);
    }

    /// <summary>The message as MimeKit sends it.</summary>
    /// <exception cref="GearsException">An address isn't one, there's no one to send it to, or there are too many.</exception>
    internal static MimeMessage Compose(MailServerSettings settings, GearsMailMessage message)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(settings.FromName, settings.FromAddress));
        Add(mime.To, message.To, "To");
        Add(mime.Cc, message.Cc, "Cc");
        Add(mime.Bcc, message.Bcc, "Bcc");
        if (!string.IsNullOrWhiteSpace(message.ReplyTo))
            Add(mime.ReplyTo, [message.ReplyTo], "Reply to");
        var count = mime.To.Count + mime.Cc.Count + mime.Bcc.Count;
        if (mime.To.Count == 0)
            throw new GearsException(GearsError.Validation, "The email has no one to go to.");
        if (count > MaxRecipients)
            throw new GearsException(GearsError.Validation, $"An email goes to at most {MaxRecipients} addresses; this one has {count}.");
        mime.Subject = message.Subject.ReplaceLineEndings(" ").Trim();
        mime.Body = message.Html ? new BodyBuilder { HtmlBody = message.Body }.ToMessageBody() : new TextPart("plain") { Text = message.Body };
        mime.MessageId = MimeKit.Utils.MimeUtils.GenerateMessageId(settings.FromAddress.Split('@')[^1]);
        return mime;

        static void Add(InternetAddressList list, IEnumerable<string> addresses, string field)
        {
            foreach (var text in addresses.Select(a => a.Trim()).Where(a => a.Length > 0))
            {
                if (!MailboxAddress.TryParse(text, out var mailbox) || !mailbox.Address.Contains('@'))
                    throw new GearsException(GearsError.Validation, $"{text} ({field}) isn't an email address.");
                list.Add(mailbox);
            }
        }
    }

    /// <summary>Splits text into addresses: by commas, semicolons and line breaks.</summary>
    public static IReadOnlyList<string> Addresses(string? text)
        => string.IsNullOrWhiteSpace(text) ? [] : [.. text.Split([',', ';', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

    private string? Problem(GearsProject project, EnvironmentSlug slug, MailServerSettings settings)
    {
        if (settings.User is null)
            return null;
        try
        {
            return string.IsNullOrEmpty(vault.Reveal(project, slug, settings.PasswordSecret!))
                ? $"The Vault secret {settings.PasswordSecret} has no value here yet, so signing in fails."
                : null;
        }
        catch (GearsException e)
        {
            return e.Error == GearsError.NotFound ? $"The Vault has no secret named {settings.PasswordSecret}. Add it there." : e.Message;
        }
    }

    private GearsMailServer? Find(GearsProject project, EnvironmentSlug slug)
        => db.Find<GearsMailServer>(q => q.ToList()).FirstOrDefault(m => m.ProjectId == project.Id && m.Environment == slug.Value);

    private static MailServerSettings SettingsOf(GearsMailServer r)
        => new(r.Host, r.Port, Enum.TryParse<MailSecurity>(r.Security, out var security) ? security : MailSecurity.Auto, r.User, r.PasswordSecret, r.FromAddress, r.FromName);

    private string? UserName(string? id)
        => id is null ? null : db.Find<GearsUser>(q => q.ToList()).FirstOrDefault(u => (string)u.Id == id) is { } u ? (string.IsNullOrWhiteSpace(u.Name) ? u.Email : u.Name) : id;
}
