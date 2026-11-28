using System.Text.Json;
using Microsoft.Extensions.AI;
using Ternary.Gears.Records;

namespace Ternary.Gears.Ai;

/// <summary>A message of a chat so far, as the Studio keeps it: <c>user</c> or <c>assistant</c>, and its text.</summary>
public sealed record AiChatMessage(string Role, string Text);

/// <summary>
/// A turn of a chat: where it is (an <see cref="AiReference.Places"/> value), the chat so far,
/// what the builder says now, and what they have open (the model, the page), for the model to
/// know what "this" means.
/// </summary>
/// <param name="MaxRounds">The most tool calls it makes; the place's own most when none (a staged build's step has its own, AI-Build-Quality-Plan step 6).</param>
public sealed record AiTurnRequest(string Place, IReadOnlyList<AiChatMessage>? History, string Message, string? Context = null, int? MaxRounds = null);

/// <summary>
/// What a turn tells the Studio as it goes: <c>text</c> (more of the reply), <c>tool</c> (a tool
/// called, and on what), <c>result</c> (what it did, or why not), <c>saved</c> (the turn's commit and
/// changes), <c>unsaved</c> (what stopped the commit), <c>error</c>, and <c>done</c>.
/// </summary>
public sealed record AiEvent(string Type, string? Text = null, string? Tool = null, bool? Saved = null, string? Commit = null,
    IReadOnlyList<string>? Changes = null, IReadOnlyList<string>? Issues = null);

/// <summary>How a turn ended: the reply, and its commit (none when nothing changed or it wasn't saved).</summary>
/// <param name="Error">Why it failed or wasn't saved (the provider, a conflict, Gears' checks); none when it worked.</param>
/// <param name="TurnId">The turn in the turn log.</param>
public sealed record AiTurnOutcome(string Reply, string? Commit, IReadOnlyList<string> Changes, string? Error = null, string? TurnId = null);

/// <summary>
/// Runs a chat's turn (AI-Studio-Plan step 3): the model, given the place's tools over a draft of
/// the project, works until it's done (calling tools, reading what they did), its reply streamed
/// as it comes; then what it changed is committed as one commit marked as AI. A turn that's
/// stopped, or whose provider fails, saves nothing.
/// </summary>
public sealed class AiTurns(GearsAi ai, AiDrafts drafts, AiToolset toolset, AiNotes notes, AiTurnLog log)
{
    /// <summary>The most tool calls one turn makes before it must stop and say where it got to.</summary>
    public const int MaxToolRounds = 40;

    /// <summary>The most a new project's scaffold makes.</summary>
    public const int MaxScaffoldRounds = 200;

    /// <summary>The most earlier messages a turn sends.</summary>
    public const int MaxHistory = 30;

    private static readonly HashSet<string> Places =
        [AiReference.Places.ModelBuilder, AiReference.Places.AppBuilder, AiReference.Places.Automations, AiReference.Places.Scaffold];

    /// <summary>Runs a turn, telling <paramref name="emit"/> what happens as it goes.</summary>
    /// <exception cref="GearsException">The place isn't one there is, or AI isn't theirs to use (<see cref="GearsError.Forbidden"/>).</exception>
    public async Task<AiTurnOutcome> RunAsync(GearsUser user, GearsProject project, AiTurnRequest request, Func<AiEvent, Task> emit, CancellationToken token = default)
    {
        if (!Places.Contains(request.Place ?? ""))
            throw new GearsException(GearsError.Validation, $"There's no place {request.Place} to chat in.");
        if (string.IsNullOrWhiteSpace(request.Message))
            throw new GearsException(GearsError.Validation, "Say what you'd like.");
        var client = ai.Client(new AiCaller(user, project.Id.ToString(), request.Place!));
        var draft = await drafts.OpenAsync(project, token);
        List<AIFunction> tools = [.. toolset.For(draft, request.Place!), .. notes.Tools(user, project)];
        using var chat = new ChatClientBuilder(client)
            .UseFunctionInvocation(configure: f =>
            {
                // A new project's scaffold makes everything at once.
                f.MaximumIterationsPerRequest = request.MaxRounds ?? (request.Place == AiReference.Places.Scaffold ? MaxScaffoldRounds : MaxToolRounds);
                // A tool's failure goes back to the model, said plainly, so it can try again.
                f.IncludeDetailedErrors = true;
            })
            .Build();

        List<ChatMessage> messages = [new(ChatRole.System, AiReference.Instructions(request.Place!)), new(ChatRole.System, AiReference.Database(project.Provider)),
            new(ChatRole.System, notes.Remembered(user, project))];
        if (!string.IsNullOrWhiteSpace(request.Context))
            messages.Add(new(ChatRole.System, $"Where the builder is: {request.Context.Trim()}"));
        foreach (var said in (request.History ?? []).Where(m => !string.IsNullOrWhiteSpace(m.Text)).TakeLast(MaxHistory))
            messages.Add(new(said.Role == "assistant" ? ChatRole.Assistant : ChatRole.User, said.Text));
        messages.Add(new(ChatRole.User, request.Message.Trim()));

        var reply = new System.Text.StringBuilder();
        // The turn log (AI-Build-Quality-Plan step 4): each step, and how it ended.
        using var recorder = log.Start(user, project, request.Place!, ai.Status(user).Model, request.Message.Trim());
        try
        {
            await foreach (var update in chat.GetStreamingResponseAsync(messages, new ChatOptions { Tools = [.. tools] }, token))
            {
                recorder.Read(update);
                foreach (var content in update.Contents)
                {
                    switch (content)
                    {
                        case TextContent text when !string.IsNullOrEmpty(text.Text):
                            reply.Append(text.Text);
                            await emit(new AiEvent("text", text.Text));
                            break;
                        case FunctionCallContent call:
                            await emit(new AiEvent("tool", Subject(call.Arguments), call.Name));
                            break;
                        case FunctionResultContent result:
                            var (saved, summary) = Outcome(result.Result);
                            await emit(new AiEvent("result", summary, Tool: null, Saved: saved));
                            break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is not GearsException)
        {
            recorder.Finish("Failed", e);
            await emit(new AiEvent("error", $"{GearsAi.Describe(e)} Nothing was saved."));
            await emit(new AiEvent("done"));
            return new(reply.ToString(), null, [], GearsAi.Describe(e), recorder.Id);
        }

        string? commit = null;
        string? failed = null;
        IReadOnlyList<string> changes = [];
        if (draft.Changed)
        {
            try
            {
                var committed = await drafts.CommitAsync(draft, user, token);
                if (committed.Issues.Count > 0)
                {
                    failed = $"Gears found problems with its changes: {string.Join(" ", committed.Issues)}";
                    recorder.Finish("Unsaved", note: $"Gears found problems with its changes:\n{string.Join("\n", committed.Issues)}");
                    await emit(new AiEvent("unsaved", "These changes weren't saved: Gears found problems with them.", Changes: committed.Changes, Issues: committed.Issues));
                }
                else
                {
                    commit = committed.Commit;
                    recorder.Finish("Done", commit: commit);
                    changes = committed.Changes;
                    await emit(new AiEvent("saved", committed.Message, Commit: commit, Changes: changes));
                }
            }
            catch (GearsException e) when (e.Error == GearsError.Conflict)
            {
                failed = "The project changed while it worked (someone saved), so nothing was saved.";
                recorder.Finish("Unsaved", note: failed);
                await emit(new AiEvent("error", "The project changed while I worked (someone saved), so nothing was saved. Ask again and I'll start from what's there now."));
            }
        }
        recorder.Finish("Done");
        await emit(new AiEvent("done"));
        return new(reply.ToString(), commit, changes, failed, recorder.Id);
    }

    /// <summary>What a tool call is on, for the Studio to show: the name it's given, or its item's.</summary>
    internal static string? Subject(IDictionary<string, object?>? arguments)
    {
        if (arguments is null)
            return null;
        foreach (var (key, value) in arguments)
        {
            if (value is string text && key is "name" or "topic" or "from" or "model")
                return text;
            var element = value switch
            {
                JsonElement e => e,
                _ => (JsonElement?)null
            };
            if (element is { ValueKind: JsonValueKind.Object } item && item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                return name.GetString();
            if (element is { ValueKind: JsonValueKind.String } s && key is "name" or "topic" or "from" or "model")
                return s.GetString();
        }
        return null;
    }

    /// <summary>A tool's result, for the Studio: whether it was kept, and what it says.</summary>
    internal static (bool? Saved, string? Summary) Outcome(object? result)
    {
        if (result is JsonElement { ValueKind: JsonValueKind.Object } element && element.TryGetProperty("saved", out var saved))
        {
            var summary = element.TryGetProperty("summary", out var s) ? s.GetString() : null;
            if (saved.ValueKind == JsonValueKind.False && element.TryGetProperty("issues", out var issues) && issues.ValueKind == JsonValueKind.Array && issues.GetArrayLength() > 0)
                summary = $"{summary} {issues[0].GetString()}";
            return (saved.ValueKind == JsonValueKind.True, summary);
        }
        if (result is AiChangeResult change)
            return (change.Saved, change.Summary);
        return (null, null);
    }
}
