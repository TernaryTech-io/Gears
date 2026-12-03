using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Ai;

/// <summary>One step of a turn, as the log keeps it: the reply's text, a tool called (and on what), what it gave back, or an error.</summary>
public sealed record AiTurnStep(string Kind, string? Name, string? Text, DateTime At);

/// <summary>A turn in the log's list.</summary>
/// <param name="Outcome">Running, Done, Unsaved (Gears found problems with its changes), Failed (the provider or a tool), or Stopped.</param>
public sealed record AiTurnSummary(string Id, DateTime At, DateTime? Ended, string UserName, string? ProjectId, string? ProjectName, string Where, string? Model,
    string Prompt, string Outcome, int ToolCalls, long InputTokens, long OutputTokens, string? Error);

/// <summary>A turn, whole: what was asked, each step, the reply, and the error.</summary>
public sealed record AiTurnView(AiTurnSummary Turn, IReadOnlyList<AiTurnStep> Steps, string? Reply, string? Commit);

/// <summary>
/// The turn log (AI-Build-Quality-Plan step 4): each AI turn (a chat's, a plan's, a new project's)
/// kept in the Gears database for administrators, so one that failed can be read afterwards: who,
/// where, the model, the prompt, each tool call with its input and result, the reply, the error in
/// full, and the tokens. Kept <see cref="KeepDays"/> days. Long texts are cut.
/// </summary>
public sealed class AiTurnLog(IDataSourceProvider<IGearsRecord, Key> db)
{
    /// <summary>How long turns are kept.</summary>
    public const int KeepDays = 30;

    /// <summary>The longest a prompt, a reply or an error is kept; and a step's text.</summary>
    public const int LongText = 8000, StepText = 4000;

    /// <summary>The most steps a turn keeps (the last is a note of how many more there were).</summary>
    public const int MaxSteps = 400;

    /// <summary>Starts a turn's record, and forgets turns older than <see cref="KeepDays"/>.</summary>
    public AiTurnRecorder Start(GearsUser user, GearsProject? project, string where, string? model, string prompt)
    {
        var cutoff = DateTime.UtcNow.AddDays(-KeepDays);
        var old = db.Find<GearsAiTurn>(q => q.Where(t => t.At < cutoff).ToList()).ToList();
        if (old.Count > 0)
            db.Delete<GearsAiTurn>(old);
        var record = db.Insert(new GearsAiTurn
        {
            At = DateTime.UtcNow, UserId = user.Id.ToString(), UserName = user.Name, ProjectId = project?.Id.ToString(), ProjectName = project?.Name,
            Where = where, Model = model, Prompt = Cut(prompt, LongText), Outcome = "Running", Steps = "[]"
        });
        return new AiTurnRecorder(db, record);
    }

    /// <summary>The turns, newest first: a project's, or those with an outcome, at most <paramref name="take"/>.</summary>
    public IReadOnlyList<AiTurnSummary> List(string? projectId = null, string? outcome = null, int take = 100)
        => [.. db.Find<GearsAiTurn>(q => q.ToList())
            .Where(t => (projectId is null || t.ProjectId == projectId) && (outcome is null || string.Equals(t.Outcome, outcome, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(t => t.At).Take(Math.Clamp(take, 1, 500)).Select(Summary)];

    /// <summary>A turn, whole.</summary>
    /// <exception cref="GearsException">There's no such turn (it may be past <see cref="KeepDays"/>).</exception>
    public AiTurnView Get(string id)
    {
        var turn = db.Find<GearsAiTurn>(q => q.ToList()).FirstOrDefault(t => t.Id.ToString() == id)
            ?? throw new GearsException(GearsError.NotFound, "There's no such turn: turns are kept for 30 days.");
        return new(Summary(turn), JsonSerializer.Deserialize<List<AiTurnStep>>(turn.Steps, AiSpecs.Json) ?? [], turn.Reply, turn.Commit);
    }

    private static AiTurnSummary Summary(GearsAiTurn t)
        => new(t.Id.ToString(), t.At, t.Ended, t.UserName, t.ProjectId, t.ProjectName, t.Where, t.Model, t.Prompt, t.Outcome, t.ToolCalls, t.InputTokens, t.OutputTokens, t.Error);

    internal static string Cut(string? text, int length)
        => text is null ? "" : text.Length <= length ? text : text[..length] + $"… ({text.Length - length:N0} more characters)";
}

/// <summary>
/// Records one turn as it goes: the reply's text (joined), each tool call and result, the tokens,
/// and how it ended. It's saved every few steps, so a turn that never ends (the server stopped)
/// still shows how far it got; a recorder that's let go without <see cref="Finish"/> marks it Stopped.
/// </summary>
public sealed class AiTurnRecorder(IDataSourceProvider<IGearsRecord, Key> db, GearsAiTurn record) : IDisposable
{
    private readonly List<AiTurnStep> steps = [];
    private readonly StringBuilder reply = new();
    private readonly StringBuilder text = new();
    private int dropped;
    private bool finished;

    /// <summary>The turn's id in the log.</summary>
    public string Id => record.Id.ToString();

    /// <summary>More of the reply.</summary>
    public void Text(string? more)
    {
        if (string.IsNullOrEmpty(more))
            return;
        reply.Append(more);
        text.Append(more);
    }

    /// <summary>A step: the reply's text so far goes first, as its own step.</summary>
    private void Add(string kind, string? name, string? value)
    {
        if (text.Length > 0)
        {
            Keep(new("text", null, AiTurnLog.Cut(text.ToString(), AiTurnLog.StepText), DateTime.UtcNow));
            text.Clear();
        }
        Keep(new(kind, name, AiTurnLog.Cut(value, AiTurnLog.StepText), DateTime.UtcNow));
        if (steps.Count % 10 == 0)
            Save();
    }

    private void Keep(AiTurnStep step)
    {
        if (steps.Count < AiTurnLog.MaxSteps)
            steps.Add(step);
        else
            dropped++;
    }

    /// <summary>A tool called, with what it was sent.</summary>
    public void Tool(FunctionCallContent call)
    {
        record.ToolCalls++;
        Add("tool", call.Name, call.Arguments is null ? null : JsonSerializer.Serialize(call.Arguments, AiSpecs.Json));
    }

    /// <summary>What a tool gave back (or how it failed).</summary>
    public void Result(FunctionResultContent result)
        => Add("result", null, result.Exception is { } e ? $"{e.GetType().Name}: {e.Message}" : result.Result switch
        {
            null => null,
            string s => s,
            JsonElement element => element.GetRawText(),
            var other => JsonSerializer.Serialize(other, AiSpecs.Json)
        });

    /// <summary>What a request used.</summary>
    public void Usage(UsageDetails? usage)
    {
        record.InputTokens += usage?.InputTokenCount ?? 0;
        record.OutputTokens += usage?.OutputTokenCount ?? 0;
    }

    /// <summary>Reads a streamed update: its text, tool calls, results and usage.</summary>
    public void Read(ChatResponseUpdate update)
    {
        foreach (var content in update.Contents)
            switch (content)
            {
                case TextContent t:
                    Text(t.Text);
                    break;
                case FunctionCallContent call:
                    Tool(call);
                    break;
                case FunctionResultContent result:
                    Result(result);
                    break;
                case UsageContent usage:
                    Usage(usage.Details);
                    break;
            }
    }

    /// <summary>Ends the turn: Done, Unsaved, Failed or Stopped, with the error in full (its causes and where it was).</summary>
    public void Finish(string outcome, Exception? error = null, string? note = null, string? commit = null)
    {
        if (finished)
            return;
        finished = true;
        if (error is not null || note is not null)
            Add("error", null, note ?? GearsAi.Describe(error!));
        else if (text.Length > 0)
            Add("text", null, null);
        record.Outcome = outcome;
        record.Commit = commit;
        record.Error = error is null ? note : AiTurnLog.Cut($"{GearsAi.Describe(error)}\n\n{error}", AiTurnLog.LongText);
        record.Ended = DateTime.UtcNow;
        Save();
    }

    private void Save()
    {
        var kept = dropped == 0 ? steps : [.. steps, new AiTurnStep("note", null, $"{dropped:N0} more steps weren't kept.", DateTime.UtcNow)];
        record.Steps = JsonSerializer.Serialize(kept.Where(s => s.Kind != "text" || !string.IsNullOrEmpty(s.Text)), AiSpecs.Json);
        record.Reply = AiTurnLog.Cut(reply.ToString(), AiTurnLog.LongText);
        db.Update(record);
    }

    /// <summary>A turn let go without an end was stopped (cancelled, or the request went away).</summary>
    public void Dispose() => Finish("Stopped");
}
