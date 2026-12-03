using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ternary.Data;
using Ternary.Gears.Licensing;
using Ternary.Gears.Pipelines.Standard;
using Ternary.Gears.Projects;
using Ternary.Gears.Records;
using static Ternary.Gears.Server.Tests.GearsApp;

namespace Ternary.Gears.Server.Tests;

/// <summary>
/// Automation A7, step 4c-2: each environment's mail server (Environment › Mail), with its password
/// in the Vault; a test email; a workflow's Email node sending through it (to a small SMTP server
/// in the test), and its Notify node posting to a chat web hook from the Vault. Execute step sends
/// neither.
/// </summary>
public class MailWorkflowTests
{
    /// <summary>A small SMTP server on the loopback address: it takes PLAIN sign-in and keeps each message.</summary>
    private sealed class SmtpSink : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public SmtpSink()
        {
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public List<(string? Credentials, string From, List<string> To, string Data)> Messages { get; } = [];

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch (Exception) { return; }
                _ = ServeAsync(client);
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var _ = client;
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 sink ready");
            string? credentials = null, from = null;
            List<string> to = [];
            while (await reader.ReadLineAsync() is { } line)
            {
                var verb = line.Split(' ')[0].ToUpperInvariant();
                switch (verb)
                {
                    case "EHLO":
                        await writer.WriteLineAsync("250-sink");
                        await writer.WriteLineAsync("250-AUTH PLAIN");
                        await writer.WriteLineAsync("250 8BITMIME");
                        break;
                    case "AUTH":
                        var plain = line.Split(' ').ElementAtOrDefault(2);
                        if (plain is null)
                        {
                            await writer.WriteLineAsync("334 ");
                            plain = await reader.ReadLineAsync();
                        }
                        credentials = Encoding.UTF8.GetString(Convert.FromBase64String(plain!)).Replace('\0', '|');
                        await writer.WriteLineAsync(credentials == "|shop@example.com|mail-password" ? "235 ok" : "535 wrong password");
                        break;
                    case "MAIL":
                        from = line[(line.IndexOf(':') + 1)..].Trim();
                        to = [];
                        await writer.WriteLineAsync("250 ok");
                        break;
                    case "RCPT":
                        to.Add(line[(line.IndexOf(':') + 1)..].Trim());
                        await writer.WriteLineAsync("250 ok");
                        break;
                    case "DATA":
                        await writer.WriteLineAsync("354 go on");
                        var data = new StringBuilder();
                        while (await reader.ReadLineAsync() is { } body && body != ".")
                            data.AppendLine(body.StartsWith("..") ? body[1..] : body);
                        lock (Messages)
                            Messages.Add((credentials, from!, to, data.ToString()));
                        await writer.WriteLineAsync("250 kept");
                        break;
                    case "QUIT":
                        await writer.WriteLineAsync("221 bye");
                        return;
                    default:
                        await writer.WriteLineAsync("250 ok");
                        break;
                }
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }

    /// <summary>The chat service: keeps what it was posted.</summary>
    private sealed class Chat : HttpMessageHandler
    {
        public List<(string Address, string Body)> Posted { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Posted.Add((request.RequestUri!.ToString(), await request.Content!.ReadAsStringAsync(token)));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task A_workflow_emails_through_the_environments_mail_server_and_notifies_a_channel()
    {
        using var smtp = new SmtpSink();
        var chat = new Chat();
        using var app = new GearsApp(Edition.Enterprise, services => services.AddHttpClient(HttpRequestNode.ClientName).ConfigurePrimaryHttpMessageHandler(() => chat));
        var owner = await app.ActivateAsync();
        var id = (await Ok<JsonElement>(await owner.PostAsJsonAsync("/api/projects", new { name = "Shop Mail", provider = "SqlLite" }, Json))).GetProperty("id").GetString()!;
        await SaveModelAsync(owner, id, new { models = new[] { new { name = "Order", properties = new[] { new { name = "Number", type = "String", maxLength = 20 } } } } });
        var project = app.Services.GetRequiredService<IDataSourceProvider<IGearsRecord, Key>>().Find<GearsProject>(q => q.ToList()).Single(p => p.Id.ToString() == id);
        var stub = app.Services.GetRequiredService<ProjectService>().AppStub(project);
        var mail = $"/api/projects/{id}/environments/development/mail";

        // No mail server yet; one that doesn't read is refused.
        Assert.Equal(JsonValueKind.Null, (await Ok<JsonElement>(await owner.GetAsync(mail))).GetProperty("settings").ValueKind);
        var bad = await owner.PutAsJsonAsync(mail, new { host = "smtp.example.com", port = 587, security = "Auto", fromAddress = "not an address" }, Json);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        // Set up with a password secret that isn't in the Vault yet: saved, with what's missing.
        var settings = new { host = "127.0.0.1", port = smtp.Port, security = "None", user = "shop@example.com", passwordSecret = "MailPassword", fromAddress = "shop@example.com", fromName = "Example Shop" };
        var saved = await Ok<JsonElement>(await owner.PutAsJsonAsync(mail, settings, Json));
        Assert.Contains("no secret named MailPassword", saved.GetProperty("problem").GetString());
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/vault/MailPassword", new { value = "mail-password" }, Json));
        await Ok<JsonElement>(await owner.PutAsJsonAsync($"/api/projects/{id}/environments/development/vault/ChatHook", new { value = "https://chat.example.com/hooks/T1/secret-path" }, Json));
        var info = await Ok<JsonElement>(await owner.GetAsync(mail));
        Assert.Equal((JsonValueKind.Null, "MailPassword"), (info.GetProperty("problem").ValueKind, info.GetProperty("settings").GetProperty("passwordSecret").GetString()));

        // A test email to the signed-in user, signed in with the Vault's password.
        var test = await Ok<JsonElement>(await owner.PostAsync($"{mail}/test", null));
        var first = Assert.Single(smtp.Messages);
        Assert.Equal(("|shop@example.com|mail-password", "<shop@example.com>", $"<{test.GetProperty("to").GetString()}>"), (first.Credentials, first.From, Assert.Single(first.To)));
        Assert.Contains("Subject: A test from Shop Mail (Development)", first.Data);

        var nodes = new object[]
        {
            new { id = "hook", type = "WebHookTrigger", settings = (object)new { path = "orders", reply = "respondNode" } },
            new
            {
                id = "mail", type = "Email", settings = (object)new
                {
                    to = "{{ body.email }}", bcc = "records@example.com", subject = "Order {{ body.number }} is in", format = "html",
                    body = "<p>Thanks, {{ body.name }}.</p>"
                }
            },
            new { id = "tell", type = "Notify", settings = (object)new { service = "slack", address = "ChatHook", title = "Order {{ body.number }}", message = "Emailed {{ email.to[0] }}" } },
            new { id = "reply", type = "Respond", settings = (object)new { status = 202, body = "{{ email.sent }}" } }
        };
        var connections = new[]
        {
            new { from = "hook", output = "Success", to = "mail" }, new { from = "mail", output = "Success", to = "tell" }, new { from = "tell", output = "Success", to = "reply" }
        };
        var workflow = new { name = "orders", nodes, connections };
        await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/workflows", new { workflow }, Json));

        var caller = app.CreateClient();
        var answer = await caller.PostAsync($"/hooks/development/{stub}/orders",
            new StringContent("""{"number": "N-1", "email": "ada@example.com", "name": "<Ada>"}""", Encoding.UTF8, "application/json"));
        Assert.Equal((HttpStatusCode.Accepted, "true"), (answer.StatusCode, await answer.Content.ReadAsStringAsync()));
        var order = smtp.Messages[1];
        Assert.Equal(["<ada@example.com>", "<records@example.com>"], order.To);
        Assert.Contains("Subject: Order N-1 is in", order.Data);
        Assert.Contains("&lt;Ada&gt;", order.Data);
        Assert.DoesNotContain("records@example.com", order.Data); // Bcc isn't in the headers
        var (address, posted) = Assert.Single(chat.Posted);
        Assert.Equal(("https://chat.example.com/hooks/T1/secret-path", "*Order N-1*\nEmailed ada@example.com"), (address, JsonDocument.Parse(posted).RootElement.GetProperty("text").GetString()));

        // No password or hook address in the run kept.
        var runs = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow=orders"));
        var run = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{runs[0].GetProperty("id").GetString()}"));
        Assert.DoesNotContain("mail-password", run.GetRawText());
        Assert.DoesNotContain("secret-path", run.GetRawText());

        // Execute step on each: nothing is sent or posted.
        foreach (var node in new[] { "mail", "tell" })
            await Ok<JsonElement>(await owner.PostAsJsonAsync($"/api/projects/{id}/pipelines/step", new
            {
                pipeline = workflow, node, inputs = new[] { new { values = new { body = new { number = "N-2", email = "bo@example.com" }, email = new { to = new[] { "bo@example.com" } } } } }
            }, Json));
        Assert.Equal(2, smtp.Messages.Count);
        Assert.Single(chat.Posted);

        // Removed: the Email node fails, and says where to set one up.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(mail)).StatusCode);
        var failed = await caller.PostAsync($"/hooks/development/{stub}/orders", new StringContent("""{"number": "N-3", "email": "cy@example.com"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(2, smtp.Messages.Count);
        runs = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs?workflow=orders"));
        var latest = await Ok<JsonElement>(await owner.GetAsync($"/api/projects/{id}/workflows/runs/{runs[0].GetProperty("id").GetString()}"));
        Assert.Contains("has no mail server", latest.GetRawText());
        _ = failed;
    }
}
