namespace Ternary.Gears.Pipelines.Data;

/// <summary>An email for the environment's mail server to send.</summary>
/// <param name="To">Who it goes to: addresses, <c>Name &lt;address&gt;</c> or plain.</param>
/// <param name="Cc">Copied to.</param>
/// <param name="Bcc">Copied to, unseen by the others.</param>
/// <param name="ReplyTo">Where replies go, when not to the sender.</param>
/// <param name="Subject">Its subject.</param>
/// <param name="Body">Its body: text, or HTML when <paramref name="Html"/>.</param>
/// <param name="Html">Whether the body is HTML.</param>
public sealed record GearsMailMessage(IReadOnlyList<string> To, IReadOnlyList<string> Cc, IReadOnlyList<string> Bcc, string? ReplyTo,
    string Subject, string Body, bool Html);

/// <summary>What sending an email did: who it went to, through which server, and its message id.</summary>
public sealed record GearsMailSent(string From, IReadOnlyList<string> To, string Server, string MessageId);

/// <summary>
/// The environment's mail server, as the Email node sends through it. Each environment sets up
/// its own (Environment › Mail), with the password in its Vault, so a workflow sends from
/// Development to a test inbox and from Production to customers.
/// </summary>
public interface IGearsMail
{
    /// <summary>Sends <paramref name="message"/>.</summary>
    /// <exception cref="GearsException">The environment has no mail server, an address isn't one, or the server refused it.</exception>
    Task<GearsMailSent> SendAsync(GearsMailMessage message, CancellationToken token);
}
