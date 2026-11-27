using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ternary.Gears.Core.Tests;

/// <summary>
/// An AI provider in memory (AI-Studio-Plan): it speaks Anthropic's Messages (<c>/v1/messages</c>)
/// and OpenAI's Chat Completions (<c>/chat/completions</c>), whole or streamed, and plays back
/// scripted replies in order: a tool call, text, or a failure. Each request is kept (its path,
/// headers and body) so a test can see what the SDKs sent. No key, no cost, the same each run.
/// </summary>
public sealed class FakeAiProvider : HttpMessageHandler, IHttpClientFactory
{
    /// <summary>A scripted reply.</summary>
    public abstract record Reply
    {
        /// <summary>Tokens it says it read and wrote.</summary>
        public int Input { get; init; } = 40;
        public int Output { get; init; } = 10;
    }

    /// <summary>Text.</summary>
    public sealed record Text(string Value) : Reply;

    /// <summary>A call of a tool, with its arguments as JSON.</summary>
    public sealed record Tool(string Name, string Arguments) : Reply;

    /// <summary>A failure: an HTTP status and the provider's error body.</summary>
    public sealed record Failure(HttpStatusCode Status, string Message) : Reply;

    /// <summary>A request as sent.</summary>
    public sealed record Sent(string Path, Dictionary<string, string> Headers, JsonNode Body);

    private readonly Queue<Reply> replies = new();
    private int calls;

    /// <summary>The requests, in order.</summary>
    public List<Sent> Requests { get; } = [];

    public FakeAiProvider(params Reply[] script)
    {
        foreach (var reply in script)
            replies.Enqueue(reply);
    }

    /// <summary>Adds replies to the script.</summary>
    public FakeAiProvider Then(params Reply[] more)
    {
        foreach (var reply in more)
            replies.Enqueue(reply);
        return this;
    }

    public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var path = request.RequestUri!.AbsolutePath;
        var text = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(token);
        var headers = request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(",", h.Value));
        var body = JsonNode.Parse(text) ?? new JsonObject();
        Requests.Add(new(path, headers, body));
        var reply = replies.Count > 0 ? replies.Dequeue() : new Text("(no more scripted replies)");
        var id = ++calls;
        var stream = body["stream"]?.GetValue<bool>() == true;
        var messages = path.EndsWith("/messages", StringComparison.Ordinal);
        if (reply is Failure failure)
            return new HttpResponseMessage(failure.Status)
            {
                Content = Json(messages
                    ? new JsonObject { ["type"] = "error", ["error"] = new JsonObject { ["type"] = "authentication_error", ["message"] = failure.Message } }
                    : new JsonObject { ["error"] = new JsonObject { ["message"] = failure.Message, ["type"] = "invalid_request_error", ["code"] = "invalid_api_key" } })
            };
        var model = body["model"]?.GetValue<string>() ?? "fake";
        if (messages)
            return stream ? Sse(AnthropicEvents(reply, id, model)) : new HttpResponseMessage(HttpStatusCode.OK) { Content = Json(AnthropicMessage(reply, id, model)) };
        return stream ? Sse(OpenAiChunks(reply, id, model)) : new HttpResponseMessage(HttpStatusCode.OK) { Content = Json(OpenAiCompletion(reply, id, model)) };
    }

    private static StringContent Json(JsonNode node) => new(node.ToJsonString(), Encoding.UTF8, "application/json");

    private static HttpResponseMessage Sse(IEnumerable<(string? Event, JsonNode Data)> events)
    {
        var builder = new StringBuilder();
        foreach (var (name, data) in events)
        {
            if (name is not null)
                builder.Append("event: ").Append(name).Append('\n');
            builder.Append("data: ").Append(data is JsonValue v && v.TryGetValue<string>(out var raw) ? raw : data.ToJsonString()).Append("\n\n");
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(builder.ToString(), Encoding.UTF8, "text/event-stream") };
    }

    // ---- Anthropic's Messages ----
    private static JsonObject AnthropicUsage(int input, int output) => new() { ["input_tokens"] = input, ["output_tokens"] = output };

    private static JsonObject AnthropicMessage(Reply reply, int id, string model) => new()
    {
        ["id"] = $"msg_{id}", ["type"] = "message", ["role"] = "assistant", ["model"] = model,
        ["content"] = new JsonArray(reply is Tool tool
            ? new JsonObject { ["type"] = "tool_use", ["id"] = $"toolu_{id}", ["name"] = tool.Name, ["input"] = JsonNode.Parse(tool.Arguments) }
            : new JsonObject { ["type"] = "text", ["text"] = ((Text)reply).Value }),
        ["stop_reason"] = reply is Tool ? "tool_use" : "end_turn", ["stop_sequence"] = null,
        ["usage"] = AnthropicUsage(reply.Input, reply.Output)
    };

    private static IEnumerable<(string?, JsonNode)> AnthropicEvents(Reply reply, int id, string model)
    {
        yield return ("message_start", new JsonObject
        {
            ["type"] = "message_start",
            ["message"] = new JsonObject
            {
                ["id"] = $"msg_{id}", ["type"] = "message", ["role"] = "assistant", ["model"] = model, ["content"] = new JsonArray(),
                ["stop_reason"] = null, ["stop_sequence"] = null, ["usage"] = AnthropicUsage(reply.Input, 1)
            }
        });
        if (reply is Tool tool)
        {
            yield return ("content_block_start", new JsonObject { ["type"] = "content_block_start", ["index"] = 0, ["content_block"] = new JsonObject { ["type"] = "tool_use", ["id"] = $"toolu_{id}", ["name"] = tool.Name, ["input"] = new JsonObject() } });
            yield return ("content_block_delta", new JsonObject { ["type"] = "content_block_delta", ["index"] = 0, ["delta"] = new JsonObject { ["type"] = "input_json_delta", ["partial_json"] = tool.Arguments } });
        }
        else
        {
            yield return ("content_block_start", new JsonObject { ["type"] = "content_block_start", ["index"] = 0, ["content_block"] = new JsonObject { ["type"] = "text", ["text"] = "" } });
            foreach (var part in Parts(((Text)reply).Value))
                yield return ("content_block_delta", new JsonObject { ["type"] = "content_block_delta", ["index"] = 0, ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = part } });
        }
        yield return ("content_block_stop", new JsonObject { ["type"] = "content_block_stop", ["index"] = 0 });
        yield return ("message_delta", new JsonObject
        {
            ["type"] = "message_delta", ["delta"] = new JsonObject { ["stop_reason"] = reply is Tool ? "tool_use" : "end_turn", ["stop_sequence"] = null },
            ["usage"] = new JsonObject { ["output_tokens"] = reply.Output }
        });
        yield return ("message_stop", new JsonObject { ["type"] = "message_stop" });
    }

    /// <summary>Text in a few pieces, as a stream sends it.</summary>
    private static IEnumerable<string> Parts(string text)
    {
        var words = text.Split(' ');
        for (var i = 0; i < words.Length; i++)
            yield return i == 0 ? words[i] : " " + words[i];
    }

    // ---- OpenAI's Chat Completions ----
    private static JsonObject OpenAiUsage(int input, int output) => new() { ["prompt_tokens"] = input, ["completion_tokens"] = output, ["total_tokens"] = input + output };

    private static JsonObject OpenAiToolCall(Tool tool, int id) => new()
    {
        ["index"] = 0, ["id"] = $"call_{id}", ["type"] = "function", ["function"] = new JsonObject { ["name"] = tool.Name, ["arguments"] = tool.Arguments }
    };

    private static JsonObject OpenAiCompletion(Reply reply, int id, string model) => new()
    {
        ["id"] = $"chatcmpl-{id}", ["object"] = "chat.completion", ["created"] = 1_700_000_000, ["model"] = model,
        ["choices"] = new JsonArray(new JsonObject
        {
            ["index"] = 0,
            ["message"] = reply is Tool tool
                ? new JsonObject { ["role"] = "assistant", ["content"] = null, ["tool_calls"] = new JsonArray(OpenAiToolCall(tool, id)) }
                : new JsonObject { ["role"] = "assistant", ["content"] = ((Text)reply).Value },
            ["finish_reason"] = reply is Tool ? "tool_calls" : "stop"
        }),
        ["usage"] = OpenAiUsage(reply.Input, reply.Output)
    };

    private static IEnumerable<(string?, JsonNode)> OpenAiChunks(Reply reply, int id, string model)
    {
        JsonObject Chunk(JsonObject delta, string? finish) => new()
        {
            ["id"] = $"chatcmpl-{id}", ["object"] = "chat.completion.chunk", ["created"] = 1_700_000_000, ["model"] = model,
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish })
        };
        if (reply is Tool tool)
            yield return (null, Chunk(new JsonObject { ["role"] = "assistant", ["tool_calls"] = new JsonArray(OpenAiToolCall(tool, id)) }, null));
        else
            foreach (var part in Parts(((Text)reply).Value))
                yield return (null, Chunk(new JsonObject { ["role"] = "assistant", ["content"] = part }, null));
        yield return (null, Chunk(new JsonObject(), reply is Tool ? "tool_calls" : "stop"));
        yield return (null, new JsonObject
        {
            ["id"] = $"chatcmpl-{id}", ["object"] = "chat.completion.chunk", ["created"] = 1_700_000_000, ["model"] = model,
            ["choices"] = new JsonArray(), ["usage"] = OpenAiUsage(reply.Input, reply.Output)
        });
        yield return (null, JsonValue.Create("[DONE]"));
    }
}
