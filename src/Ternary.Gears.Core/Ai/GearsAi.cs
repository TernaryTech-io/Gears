using System.ClientModel;
using System.ClientModel.Primitives;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Anthropic;
using Microsoft.Extensions.AI;
using OpenAI;
using Ternary.Data;
using Ternary.Gears.Records;
using Ternary.Gears.Workspaces;

namespace Ternary.Gears.Ai;

/// <summary>The APIs Gears speaks to a model.</summary>
public static class AiProtocols
{
    /// <summary>Anthropic's Messages API (<c>/v1/messages</c>).</summary>
    public const string Messages = "Messages";

    /// <summary>OpenAI's Chat Completions API (<c>/v1/chat/completions</c>), which most others speak too.</summary>
    public const string ChatCompletions = "ChatCompletions";

    /// <summary>Each protocol's own address, used when none is set.</summary>
    public static string DefaultAddress(string protocol) => protocol == ChatCompletions ? "https://api.openai.com/v1" : "https://api.anthropic.com";
}

/// <summary>Who may use AI.</summary>
public static class AiAccess
{
    /// <summary>Anyone who can build a project.</summary>
    public const string Builders = "Builders";

    /// <summary>Only administrators.</summary>
    public const string Administrators = "Administrators";
}

/// <summary>The AI settings as Administration shows them: never the key, only whether there is one.</summary>
public sealed record AiSettingsView(bool Enabled, string Protocol, string? BaseAddress, bool HasKey, string Model, int? MaxOutputTokens, string Access, long? MonthlyTokenLimit);

/// <summary>AI settings to keep, or to test: a key of null keeps the saved one, and <c>ClearKey</c> takes it off.</summary>
public sealed record AiSettingsInput(bool Enabled, string Protocol, string? BaseAddress, string? ApiKey, string Model, int? MaxOutputTokens = null,
    string Access = AiAccess.Builders, long? MonthlyTokenLimit = null, bool ClearKey = false);

/// <summary>Whether a person can use AI now, and if not, why.</summary>
public sealed record AiStatus(bool Available, string? Reason, string? Model);

/// <summary>A connection test's outcome: whether the model answered and called a tool, what it said, and what it used.</summary>
public sealed record AiTestResult(bool Answered, bool CalledTool, string? Reply, string? Model, long InputTokens, long OutputTokens, long Milliseconds, string? Problem);

/// <summary>One person's use this month.</summary>
public sealed record AiUserUsage(string UserName, int Requests, long InputTokens, long OutputTokens);

/// <summary>The install's use this month (since <c>From</c>), against its limit, by person.</summary>
public sealed record AiUsageView(DateTime From, int Requests, long InputTokens, long OutputTokens, long? Limit, IReadOnlyList<AiUserUsage> Users);

/// <summary>Who's asking, for which project (none for the connection test or a new project), and where: what their use is recorded as.</summary>
public sealed record AiCaller(GearsUser User, string? ProjectId, string Where);

/// <summary>
/// The install's AI (AI-Studio-Plan step 1): one provider, server-wide, set in Administration › AI.
/// A base address, the protocol it speaks (Anthropic's Messages, or OpenAI's Chat Completions that
/// OpenRouter, Azure, Ollama, LM Studio and vLLM speak too), the key (protected, never shown again)
/// and the model. Gives an <see cref="IChatClient"/> over the official SDKs that records each
/// request's tokens and stops at the monthly limit, and tests a connection with one tool call.
/// The key never leaves the server: the Studio talks to Gears, Gears to the provider.
/// </summary>
public sealed class GearsAi(IDataSourceProvider<IGearsRecord, Key> db, ISecretProtector protector, IHttpClientFactory http)
{
    /// <summary>The HTTP client's name.</summary>
    public const string ClientName = "gears-ai";

    /// <summary>The most a reply may be, in tokens, unless the settings say.</summary>
    public const int DefaultMaxOutputTokens = 16000;

    private GearsAiSettings? Stored() => db.Find<GearsAiSettings>(q => q.ToList()).OrderByDescending(s => s.Updated).FirstOrDefault();

    /// <summary>The settings as Administration shows them.</summary>
    public AiSettingsView View()
    {
        var s = Stored() ?? new GearsAiSettings();
        return new(s.Enabled, s.Protocol, s.BaseAddress, !string.IsNullOrEmpty(s.ApiKey), s.Model, s.MaxOutputTokens, s.Access, s.MonthlyTokenLimit);
    }

    /// <summary>Keeps <paramref name="input"/> as the install's AI settings.</summary>
    /// <exception cref="GearsException">The protocol, address, access or a number isn't one Gears takes, or it's on without a model (or a key the provider needs).</exception>
    public AiSettingsView Save(AiSettingsInput input)
    {
        var stored = Stored();
        var key = KeyFor(input, stored);
        var problems = Problems(input, key, input.Enabled);
        if (problems.Count > 0)
            throw new GearsException(GearsError.Validation, string.Join('\n', problems));
        var record = stored ?? new GearsAiSettings();
        record.Enabled = input.Enabled;
        record.Protocol = input.Protocol;
        record.BaseAddress = string.IsNullOrWhiteSpace(input.BaseAddress) ? null : input.BaseAddress.Trim().TrimEnd('/');
        record.ApiKey = input.ClearKey ? null : !string.IsNullOrEmpty(input.ApiKey) ? protector.Protect(input.ApiKey.Trim()) : stored?.ApiKey;
        record.Model = input.Model.Trim();
        record.MaxOutputTokens = input.MaxOutputTokens;
        record.Access = input.Access;
        record.MonthlyTokenLimit = input.MonthlyTokenLimit;
        record.Updated = DateTime.UtcNow;
        if (stored is null)
            db.Insert(record);
        else
            db.Update(record);
        return View();
    }

    /// <summary>The key <paramref name="input"/> means: its own, the saved one, or none when it's cleared.</summary>
    private string? KeyFor(AiSettingsInput input, GearsAiSettings? stored)
        => input.ClearKey ? null : !string.IsNullOrWhiteSpace(input.ApiKey) ? input.ApiKey.Trim()
            : stored?.ApiKey is { Length: > 0 } saved ? protector.Unprotect(saved) : null;

    private static List<string> Problems(AiSettingsInput input, string? key, bool inUse)
    {
        List<string> problems = [];
        if (input.Protocol is not (AiProtocols.Messages or AiProtocols.ChatCompletions))
            problems.Add("Choose Messages (Anthropic) or Chat Completions (OpenAI and compatible).");
        if (!string.IsNullOrWhiteSpace(input.BaseAddress)
            && !(Uri.TryCreate(input.BaseAddress.Trim(), UriKind.Absolute, out var address) && address.Scheme is "http" or "https"))
            problems.Add("The base address must be an http(s) address.");
        if (input.Access is not (AiAccess.Builders or AiAccess.Administrators))
            problems.Add("Choose who can use AI: Builders or Administrators.");
        if (input.MaxOutputTokens is < 256 or > 1_000_000)
            problems.Add("The most a reply may be is between 256 and 1,000,000 tokens.");
        if (input.MonthlyTokenLimit is <= 0)
            problems.Add("The monthly limit must be more than 0 tokens, or none.");
        if (inUse)
        {
            if (string.IsNullOrWhiteSpace(input.Model))
                problems.Add("Name the model (claude-opus-5-5, say).");
            // A local Chat Completions endpoint (Ollama, LM Studio) may take no key; the hosted APIs do.
            if (string.IsNullOrEmpty(key) && (input.Protocol == AiProtocols.Messages || string.IsNullOrWhiteSpace(input.BaseAddress)))
                problems.Add("Enter the API key.");
        }
        return problems;
    }

    /// <summary>Whether <paramref name="user"/> can use AI now, and if not, why.</summary>
    public AiStatus Status(GearsUser user)
    {
        var s = Stored();
        if (s is not { Enabled: true })
            return new(false, "AI is off. An administrator can turn it on in Administration › AI.", null);
        if (s.Access == AiAccess.Administrators && !user.IsAdmin)
            return new(false, "Only administrators can use AI.", s.Model);
        if (OverLimit(s))
            return new(false, "This month's AI tokens are used up.", s.Model);
        return new(true, null, s.Model);
    }

    private bool OverLimit(GearsAiSettings s) => s.MonthlyTokenLimit is { } limit && Usage() is var used && used.InputTokens + used.OutputTokens >= limit;

    /// <summary>
    /// A chat client for <paramref name="caller"/>: the provider's, recording each request's
    /// tokens as theirs, and refusing once the month's limit is reached.
    /// </summary>
    /// <exception cref="GearsException">AI is off, isn't theirs to use, or the month's tokens are used up.</exception>
    public IChatClient Client(AiCaller caller)
    {
        if (Status(caller.User) is { Available: false } status)
            throw new GearsException(GearsError.Forbidden, status.Reason!);
        var s = Stored()!;
        return Build(s.Protocol, s.BaseAddress, s.ApiKey is { Length: > 0 } k ? protector.Unprotect(k) : null, s.Model, s.MaxOutputTokens, caller, null);
    }

    private IChatClient Build(string protocol, string? baseAddress, string? key, string model, int? maxOutputTokens, AiCaller caller, AiTally? tally)
    {
        var address = string.IsNullOrWhiteSpace(baseAddress) ? AiProtocols.DefaultAddress(protocol) : baseAddress.Trim().TrimEnd('/');
        var max = maxOutputTokens ?? DefaultMaxOutputTokens;
        var client = http.CreateClient(ClientName);
        IChatClient provider = protocol == AiProtocols.ChatCompletions
            ? new OpenAIClient(new ApiKeyCredential(string.IsNullOrEmpty(key) ? "none" : key),
                    new OpenAIClientOptions { Endpoint = new Uri(address), Transport = new HttpClientPipelineTransport(client), NetworkTimeout = TimeSpan.FromMinutes(10) })
                .GetChatClient(model.Trim()).AsIChatClient()
            : new AnthropicClient { ApiKey = key ?? string.Empty, BaseUrl = address, HttpClient = client, Timeout = TimeSpan.FromMinutes(10) }
                .AsIChatClient(model.Trim(), max);
        return new ChatClientBuilder(new RecordingChatClient(provider, this, caller, model.Trim(), tally))
            .ConfigureOptions(o => o.MaxOutputTokens ??= max)
            .Build();
    }

    /// <summary>Records what one request used.</summary>
    internal void Record(AiCaller caller, string model, UsageDetails? usage)
    {
        if (usage is null)
            return;
        db.Insert(new GearsAiUsage
        {
            At = DateTime.UtcNow, UserId = caller.User.Id, UserName = caller.User.Name, ProjectId = caller.ProjectId, Where = caller.Where, Model = model,
            InputTokens = usage.InputTokenCount ?? 0, OutputTokens = usage.OutputTokenCount ?? 0
        });
    }

    /// <summary>This month's use (UTC), by person.</summary>
    public AiUsageView Usage()
    {
        var now = DateTime.UtcNow;
        var from = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        List<GearsAiUsage> rows = [.. db.Find<GearsAiUsage>(q => q.Where(u => u.At >= from).ToList())];
        return new(from, rows.Count, rows.Sum(r => r.InputTokens), rows.Sum(r => r.OutputTokens), Stored()?.MonthlyTokenLimit,
            [.. rows.GroupBy(r => r.UserId).Select(g => new AiUserUsage(g.OrderByDescending(r => r.At).First().UserName, g.Count(), g.Sum(r => r.InputTokens), g.Sum(r => r.OutputTokens)))
                .OrderByDescending(u => u.InputTokens + u.OutputTokens)]);
    }

    /// <summary>
    /// Tests <paramref name="input"/> (the saved settings when none; its key, or the saved one):
    /// asks the model to call a tool and then say a sentence. It works when the model answered and
    /// called the tool with what it was asked to; it needs tools for building, so a model that answers
    /// without calling it isn't enough. What it used is recorded as a test.
    /// </summary>
    public async Task<AiTestResult> TestAsync(GearsUser user, AiSettingsInput? input, CancellationToken token)
    {
        var stored = Stored();
        input ??= stored is null ? null : new AiSettingsInput(stored.Enabled, stored.Protocol, stored.BaseAddress, null, stored.Model, stored.MaxOutputTokens, stored.Access, stored.MonthlyTokenLimit);
        if (input is null)
            return new(false, false, null, null, 0, 0, 0, "Set the provider first.");
        var key = KeyFor(input, stored);
        var problems = Problems(input, key, inUse: true);
        if (problems.Count > 0)
            return new(false, false, null, null, 0, 0, 0, string.Join('\n', problems));

        var tally = new AiTally();
        var called = false;
        var ping = AIFunctionFactory.Create((string word) =>
        {
            called = string.Equals(word?.Trim(), "gears", StringComparison.OrdinalIgnoreCase);
            return $"pong: {word}";
        }, "gears_ping", "Answers a connection test. Call it with the word you were given.");
        using var client = new ChatClientBuilder(Build(input.Protocol, input.BaseAddress, key, input.Model, input.MaxOutputTokens, new AiCaller(user, null, "test"), tally))
            .UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = 3)
            .Build();
        var clock = Stopwatch.StartNew();
        try
        {
            var response = await client.GetResponseAsync(
                [
                    new ChatMessage(ChatRole.System, "You are checking the connection between Gears and its AI provider."),
                    new ChatMessage(ChatRole.User, "Call the gears_ping tool with the word \"gears\". Then reply with one short sentence saying the connection works.")
                ], new ChatOptions { Tools = [ping], MaxOutputTokens = Math.Min(input.MaxOutputTokens ?? DefaultMaxOutputTokens, 2000) }, token);
            var reply = response.Text?.Trim();
            return new(!string.IsNullOrEmpty(reply) || called, called, string.IsNullOrEmpty(reply) ? null : reply, response.ModelId ?? input.Model.Trim(),
                tally.Input, tally.Output, clock.ElapsedMilliseconds,
                called ? null : "The model answered but didn't call the tool. Building needs a model that calls tools.");
        }
        catch (Exception e) when (e is not OperationCanceledException || !token.IsCancellationRequested)
        {
            return new(false, called, null, input.Model.Trim(), tally.Input, tally.Output, clock.ElapsedMilliseconds, Describe(e));
        }
    }

    /// <summary>A provider's failure, as one line a builder can act on.</summary>
    internal static string Describe(Exception e)
    {
        var status = e switch
        {
            ClientResultException c => c.Status,
            HttpRequestException h when h.StatusCode is { } code => (int)code,
            _ => StatusOf(e)
        };
        // An SDK wraps a connection's failure (Anthropic's says only "I/O exception"): its cause says more.
        var unreachable = status == 0 && Causes(e).Any(c => c is HttpRequestException or System.Net.Sockets.SocketException or IOException or TimeoutException or TaskCanceledException);
        var shown = unreachable ? Causes(e).Last() : e;
        // A provider's answer can say why on a later line (OpenAI's: "HTTP 400 (type: code)", a blank line,
        // then the message), so all of it is kept for those; anything else keeps its first line.
        var lines = (shown.Message ?? shown.GetType().Name).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var first = (status != 0 ? string.Join(" ", lines) : lines.FirstOrDefault()) is { Length: > 0 } text ? text : shown.GetType().Name;
        if (first.Length > 500)
            first = first[..500] + "…";
        var hint = status switch
        {
            401 or 403 => "The provider refused the key. ",
            404 => "The provider has no such address or model. ",
            429 => "The provider is limiting requests (or the account is out of credit). ",
            >= 500 => "The provider had a problem. ",
            _ => unreachable ? "Gears couldn't reach the provider. " : ""
        };
        return hint + first;
    }

    /// <summary>An exception and its inner ones, outermost first.</summary>
    private static IEnumerable<Exception> Causes(Exception e)
    {
        for (Exception? at = e; at is not null; at = at.InnerException)
            yield return at;
    }

    /// <summary>The HTTP status an SDK's exception carries, by its <c>StatusCode</c> or <c>Status</c>, if it has one.</summary>
    private static int StatusOf(Exception e)
    {
        var property = e.GetType().GetProperty("StatusCode") ?? e.GetType().GetProperty("Status");
        return property?.GetValue(e) switch
        {
            int i => i,
            System.Net.HttpStatusCode code => (int)code,
            _ => 0
        };
    }
}

/// <summary>Tokens added up across a test's requests.</summary>
internal sealed class AiTally
{
    public long Input;
    public long Output;
}

/// <summary>Records each request's usage (a whole response's, or a stream's usage update) as its caller's.</summary>
internal sealed class RecordingChatClient(IChatClient inner, GearsAi ai, AiCaller caller, string model, AiTally? tally) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        Add(response.Usage, response.ModelId);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        UsageDetails? usage = null;
        string? modelId = null;
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            modelId ??= update.ModelId;
            foreach (var content in update.Contents.OfType<UsageContent>())
            {
                usage ??= new UsageDetails();
                usage.Add(content.Details);
            }
            yield return update;
        }
        Add(usage, modelId);
    }

    private void Add(UsageDetails? usage, string? modelId)
    {
        if (usage is null)
            return;
        if (tally is not null)
        {
            tally.Input += usage.InputTokenCount ?? 0;
            tally.Output += usage.OutputTokenCount ?? 0;
        }
        ai.Record(caller, modelId ?? model, usage);
    }
}
