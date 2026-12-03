using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Ternary.Gears.Expressions;
using Ternary.Gears.Mail;
using Ternary.Gears.Pipelines.Data;
using Expr = Ternary.Gears.Expressions.Expressions;

namespace Ternary.Gears.Pipelines.Standard;

/// <summary>What an email's body is.</summary>
public enum EmailFormat { Text, Html }

/// <summary>The Email node's settings.</summary>
public sealed class EmailSettings
{
    [Required, Picks(SettingPicks.Template)]
    [Display(Name = "To", Description = "Addresses, separated by commas: {{ customer.email }}, orders@example.com. A list of addresses works too.")]
    public string? To { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Cc")]
    public string? Cc { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Bcc", Description = "Copied to, unseen by the others.")]
    public string? Bcc { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Reply to", Description = "Where replies go, when not to the mail server's From address.")]
    public string? ReplyTo { get; set; }

    [Required, Picks(SettingPicks.Template)]
    [Display(Name = "Subject", Description = "Order {{ number }} is on its way")]
    public string? Subject { get; set; }

    [Display(Name = "Format")]
    public EmailFormat Format { get; set; } = EmailFormat.Text;

    [Picks(SettingPicks.Message)]
    [Display(Name = "Body", Description = "Text with {{ }} on the item's values. In HTML, the values are encoded, so they show as text.")]
    public string? Body { get; set; }

    [Display(Name = "Into", Description = "The value what was sent goes in: who it went to, and its message id.")]
    public string Into { get; set; } = "email";
}

/// <summary>
/// External Connections: sends an email through the environment's mail server (Environment ›
/// Mail), with its addresses, subject and body from the item's values. An Execute step doesn't
/// send it: it shows what a run would send.
/// </summary>
[NodeType("Email", Key = "Email", Category = "Connections", Kind = NodeKind.App,
    Description = "Sends an email through the environment's mail server.")]
public sealed class EmailNode(IGearsMail? mail = null, NodeRunOptions? options = null) : Node<EmailSettings>
{
    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var names = Correction.NamesOf(context.State);
        GearsMailMessage message;
        try
        {
            var html = Settings.Format == EmailFormat.Html;
            message = new GearsMailMessage(Addresses(Settings.To, names), Addresses(Settings.Cc, names), Addresses(Settings.Bcc, names),
                Addresses(Settings.ReplyTo, names).FirstOrDefault(), ValuePaths.Text(Settings.Subject, names).ReplaceLineEndings(" ").Trim(),
                Expr.Render(Settings.Body, names, html ? WebUtility.HtmlEncode : null), html);
        }
        catch (ExpressionException e)
        {
            return Failure($"The email doesn't read: {e.Message}");
        }
        if (message.To.Count == 0)
            return Failure("The email has no one to go to: To is empty for this item.");
        if (message.Subject.Length == 0)
            return Failure("The email has no subject for this item.");

        var into = string.IsNullOrWhiteSpace(Settings.Into) ? "email" : Settings.Into.Trim();
        if (options?.DryRun == true)
        {
            ValuePaths.Set(context.State.Values, into, new JsonObject
            {
                ["sent"] = false,
                ["to"] = List(message.To),
                ["cc"] = List(message.Cc),
                ["bcc"] = List(message.Bcc),
                ["replyTo"] = message.ReplyTo,
                ["subject"] = message.Subject,
                ["body"] = message.Body
            });
            return Success($"Not sent: an Execute step doesn't send email. A run sends it to {Who(message)}.");
        }
        if (mail is null)
            return Failure("This host has no mail server to send through.");
        try
        {
            var sent = await mail.SendAsync(message, context.Cancellation);
            ValuePaths.Set(context.State.Values, into, new JsonObject
            {
                ["sent"] = true,
                ["to"] = List(sent.To),
                ["subject"] = message.Subject,
                ["messageId"] = sent.MessageId
            });
            return Success($"Sent to {Who(message)}.");
        }
        catch (GearsException e)
        {
            return Failure(e.Message);
        }
    }

    /// <summary>The addresses in a setting: text split by commas, or a list's items.</summary>
    private static IReadOnlyList<string> Addresses(string? text, Func<string, object?> names)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        var value = Expr.Evaluate(text, names);
        return value is List<object?> list
            ? [.. list.SelectMany(v => MailServers.Addresses(Expr.Display(v)))]
            : MailServers.Addresses(Expr.Display(value));
    }

    private static JsonArray List(IEnumerable<string> values) => [.. values.Select(v => (JsonNode?)JsonValue.Create(v))];

    private static string Who(GearsMailMessage m)
    {
        var all = m.To.Concat(m.Cc).Concat(m.Bcc).ToList();
        return all.Count <= 3 ? string.Join(", ", all) : $"{string.Join(", ", all.Take(2))} and {all.Count - 2} more";
    }
}

/// <summary>A chat service a notification is posted to, through its incoming web hook.</summary>
public enum ChatService { Teams, Slack, Discord, GoogleChat }

/// <summary>The Notify node's settings.</summary>
public sealed class NotifySettings
{
    [Display(Name = "Service")]
    public ChatService Service { get; set; } = ChatService.Teams;

    [Required, Picks(SettingPicks.Secret)]
    [Display(Name = "Web hook", Description = "The Vault secret with the channel's incoming web hook address (it works as a password, so each environment keeps its own).")]
    public string? Address { get; set; }

    [Picks(SettingPicks.Template)]
    [Display(Name = "Title", Description = "Shown in bold above the message: Order {{ number }} needs a look")]
    public string? Title { get; set; }

    [Required, Picks(SettingPicks.Message)]
    [Display(Name = "Message", Description = "Text with {{ }} on the item's values.")]
    public string? Message { get; set; }
}

/// <summary>
/// External Connections: posts a message to a Teams, Slack, Discord or Google Chat channel,
/// through its incoming web hook, whose address is a Vault secret. An Execute step doesn't post.
/// </summary>
[NodeType("Notify", Key = "Notify", Category = "Connections", Kind = NodeKind.App,
    Description = "Posts a message to a Teams, Slack, Discord or Google Chat channel.")]
public sealed class NotifyNode(IGearsSecrets? secrets = null, NodeRunOptions? options = null, IHttpClientFactory? clients = null) : Node<NotifySettings>
{
    /// <summary>The longest message posted; a longer one is cut short (Discord takes 2,000 characters).</summary>
    public const int MaxText = 20_000;

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly HttpClient Shared = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    public override async Task<NodeResult> RunAsync(NodeContext context)
    {
        var names = Correction.NamesOf(context.State);
        string title, text;
        try
        {
            title = ValuePaths.Text(Settings.Title, names).ReplaceLineEndings(" ").Trim();
            text = Expr.Render(Settings.Message, names).Trim();
        }
        catch (ExpressionException e)
        {
            return Failure($"The notification doesn't read: {e.Message}");
        }
        if (text.Length == 0 && title.Length == 0)
            return Failure("The notification has no message for this item.");
        var service = Label(Settings.Service);
        var body = Payload(Settings.Service, title, text);
        if (options?.DryRun == true)
        {
            var preview = title.Length > 0 ? $"{title}: {text}" : text;
            return Success($"Not sent: an Execute step doesn't post. A run posts this to {service}: {(preview.Length > 200 ? preview[..200] + "…" : preview)}");
        }

        if (string.IsNullOrWhiteSpace(Settings.Address))
            return Failure("Notify needs the Vault secret with the web hook's address.");
        if (secrets is null)
            return Failure("This host has no Vault to read the web hook's address from.");
        string address;
        try
        {
            address = secrets.Reveal(Settings.Address.Trim()) is { Length: > 0 } value ? value.Trim()
                : throw new GearsException(GearsError.Conflict, $"The Vault secret {Settings.Address} has no value in this environment.");
        }
        catch (GearsException e)
        {
            return Failure(e.Message);
        }
        // The address is a credential: messages name the service, never the address.
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "https")
            return Failure($"The Vault secret {Settings.Address} isn't an https address.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.Cancellation);
        timeout.CancelAfter(Timeout);
        var client = clients?.CreateClient(HttpRequestNode.ClientName) ?? Shared;
        try
        {
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(uri, content, timeout.Token);
            return response.IsSuccessStatusCode
                ? Success($"Posted to {service}.")
                : Failure($"{service} answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        }
        catch (OperationCanceledException) when (!context.Cancellation.IsCancellationRequested)
        {
            return Failure($"{service} didn't answer within {Timeout.TotalSeconds:0} s.");
        }
        catch (HttpRequestException e)
        {
            return Failure($"{service} couldn't be reached: {e.Message}");
        }
    }

    /// <summary>What each service's incoming web hook takes.</summary>
    public static JsonObject Payload(ChatService service, string title, string text)
    {
        text = Cut(text, service == ChatService.Discord ? 2000 - title.Length - 8 : MaxText);
        return service switch
        {
            // Teams' Workflows web hooks take an Adaptive Card.
            ChatService.Teams => new JsonObject
            {
                ["type"] = "message",
                ["attachments"] = new JsonArray(new JsonObject
                {
                    ["contentType"] = "application/vnd.microsoft.card.adaptive",
                    ["content"] = new JsonObject
                    {
                        ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
                        ["type"] = "AdaptiveCard",
                        ["version"] = "1.4",
                        ["body"] = new JsonArray([.. new[]
                        {
                            title.Length == 0 ? null : new JsonObject { ["type"] = "TextBlock", ["text"] = title, ["weight"] = "Bolder", ["size"] = "Medium", ["wrap"] = true },
                            text.Length == 0 ? null : new JsonObject { ["type"] = "TextBlock", ["text"] = text, ["wrap"] = true }
                        }.Where(b => b is not null)])
                    }
                })
            },
            ChatService.Discord => new JsonObject { ["content"] = Join($"**{title}**", title, text) },
            _ => new JsonObject { ["text"] = Join($"*{title}*", title, text) }
        };

        static string Join(string bold, string title, string text) => title.Length == 0 ? text : text.Length == 0 ? bold : $"{bold}\n{text}";
        static string Cut(string text, int max) => text.Length <= max ? text : text[..Math.Max(0, max - 1)] + "…";
    }

    private static string Label(ChatService service) => service == ChatService.GoogleChat ? "Google Chat" : service.ToString();
}
