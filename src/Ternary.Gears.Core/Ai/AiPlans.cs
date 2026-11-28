using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Ternary.Gears.Records;

namespace Ternary.Gears.Ai;

/// <summary>A part of a plan: a model, a pick list, a page or a workflow, said in a few words, with its details (a model's fields, a list's values).</summary>
public sealed class AiPlanItem
{
    [Description("Its name (PascalCase for models and pick lists: WorkOrder; a page's as people read it: Work orders).")]
    public string Name { get; set; } = "";

    [Description("What it's for, in a sentence.")]
    public string? Description { get; set; }

    [Description("Its details, a few words each: a model's fields (\"Title, text, required\", \"Customer, one Customer\"), a pick list's values, what a page shows.")]
    public List<string> Details { get; set; } = [];
}

/// <summary>
/// A new project's plan (AI-Studio-Plan step 6), as the AI proposes it and the builder edits it:
/// its name, its models and pick lists, its pages (in the menu's order), its workflows, and whether
/// it starts with sample data.
/// </summary>
[Description("A new project's plan: a good first version of what the builder described.")]
public sealed class AiPlan
{
    [Description("The project's name (Field Desk).")]
    public string Name { get; set; } = "";

    [Description("What it's for, in a sentence or two.")]
    public string? Description { get; set; }

    [Description("The kinds of records it keeps, each with its main fields.")]
    public List<AiPlanItem> Models { get; set; } = [];

    [Description("Pick lists (datasets): a status, a priority, a category, each with its values.")]
    public List<AiPlanItem> PickLists { get; set; } = [];

    [Description("The app's pages, in the menu's order: lists, a record's page, a dashboard.")]
    public List<AiPlanItem> Pages { get; set; } = [];

    [Description("Automations: what happens on its own (an email when a job closes). Only what's asked for or plainly needed.")]
    public List<AiPlanItem> Workflows { get; set; } = [];

    [Description("Whether it starts with sample data to try it with.")]
    public bool SampleData { get; set; } = true;
}

/// <summary>
/// Planning a new project with the AI (AI-Studio-Plan step 6): a chat with no project yet, in which
/// the AI asks what it needs and proposes a plan (<c>propose_plan</c>), which the Studio shows for
/// the builder to edit. Building a plan is a scaffold turn (<see cref="AiTurns"/>) on the new project.
/// </summary>
public sealed class AiPlans(GearsAi ai, AiNotes notes, AiTurnLog log)
{
    /// <summary>What the AI is told while planning.</summary>
    public const string Instructions = """
        You help a builder plan a new project in Gears, a platform that builds data applications without code: models (the kinds of
        records it keeps, with fields and links between them), pick lists, pages (lists, a record's page, forms, dashboards with charts),
        a menu, and workflows (automations such as an email when something happens).

        - If what they want isn't clear, ask at most two or three short questions, together: who uses it, the main things it keeps track of,
          what should happen on its own. If it's clear enough, don't ask: propose.
        - Then call propose_plan with a good first version: the models and their main fields (a few each, the obvious ones), pick lists for
          fixed choices, the pages (a list for each main model, a page for one record where it helps, a dashboard if it suits), the
          workflows they asked for or plainly need, and sample data (yes, unless they say not).
        - Keep it to a first version they can try today; they'll add to it after.
        - After proposing, say in one short sentence that they can change it here or with you, then wait.
        - You can't build anything yet: the project is made from the plan once they approve it.
        """;

    /// <summary>
    /// A turn of the planning chat: the AI's reply streamed as it comes, and the plan it proposes
    /// (if it does) as a <c>plan</c> event. Nothing is saved.
    /// </summary>
    /// <exception cref="GearsException">AI isn't theirs to use.</exception>
    public async Task<AiPlan?> TurnAsync(GearsUser user, IReadOnlyList<AiChatMessage>? history, string message, Func<AiEvent, Task> emit, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(message))
            throw new GearsException(GearsError.Validation, "Say what you'd like to build.");
        AiPlan? proposed = null;
        var propose = AIFunctionFactory.Create(([Description("The plan.")] AiPlan plan) =>
        {
            proposed = plan;
            return "The plan is shown to the builder to change and approve. Say one short sentence, then wait.";
        }, new AIFunctionFactoryOptions { Name = "propose_plan", Description = "Shows the builder the plan for the new project, to change and approve.", SerializerOptions = AiSpecs.Json });
        var describe = AIFunctionFactory.Create(([Description("A topic: one of " + AiReference.TopicList + ".")] string topic) => AiReference.Topic(topic),
            new AIFunctionFactoryOptions { Name = "describe", Description = "Gears' reference on a topic, to know what it can build.", SerializerOptions = AiSpecs.Json });

        using var chat = new ChatClientBuilder(ai.Client(new AiCaller(user, null, AiReference.Places.Scaffold)))
            .UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = 8)
            .Build();
        List<ChatMessage> messages = [new(ChatRole.System, Instructions), new(ChatRole.System, notes.Remembered(user, null))];
        foreach (var said in (history ?? []).Where(m => !string.IsNullOrWhiteSpace(m.Text)).TakeLast(AiTurns.MaxHistory))
            messages.Add(new(said.Role == "assistant" ? ChatRole.Assistant : ChatRole.User, said.Text));
        messages.Add(new(ChatRole.User, message.Trim()));
        AiPlan? shown = null;
        // The turn log (AI-Build-Quality-Plan step 4).
        using var recorder = log.Start(user, null, "plan", ai.Status(user).Model, message.Trim());
        try
        {
            await foreach (var update in chat.GetStreamingResponseAsync(messages, new ChatOptions { Tools = [propose, describe, .. notes.Tools(user, null)] }, token))
            {
                recorder.Read(update);
                foreach (var content in update.Contents)
                    if (content is TextContent text && !string.IsNullOrEmpty(text.Text))
                        await emit(new AiEvent("text", text.Text));
                    // A plan proposed (again): the Studio shows the latest.
                    else if (content is FunctionResultContent && proposed is not null && !ReferenceEquals(proposed, shown))
                    {
                        shown = proposed;
                        await emit(new AiEvent("plan", JsonSerializer.Serialize(proposed, AiSpecs.Json)));
                    }
            }
        }
        catch (Exception e) when (e is not GearsException and not OperationCanceledException)
        {
            recorder.Finish("Failed", e);
            await emit(new AiEvent("error", GearsAi.Describe(e)));
        }
        recorder.Finish("Done");
        await emit(new AiEvent("done"));
        return proposed;
    }

    /// <summary>A plan as the scaffold turn is told it: what to build, in the order to build it.</summary>
    public static string Message(AiPlan plan)
    {
        var text = new StringBuilder();
        text.Append("Build this new project, ").Append(plan.Name.Trim()).AppendLine(", as planned and approved by the builder.");
        if (!string.IsNullOrWhiteSpace(plan.Description))
            text.AppendLine(plan.Description.Trim());
        void Section(string title, IEnumerable<AiPlanItem> items)
        {
            var list = items.Where(i => !string.IsNullOrWhiteSpace(i.Name)).ToList();
            if (list.Count == 0)
                return;
            text.AppendLine().Append(title).AppendLine(":");
            foreach (var item in list)
            {
                text.Append("- ").Append(item.Name.Trim());
                if (!string.IsNullOrWhiteSpace(item.Description))
                    text.Append(": ").Append(item.Description.Trim());
                if (item.Details.Count > 0)
                    text.Append(" (").AppendJoin("; ", item.Details.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim())).Append(')');
                text.AppendLine();
            }
        }
        Section("Pick lists (datasets)", plan.PickLists);
        Section("Models", plan.Models);
        Section("Pages, in the menu's order", plan.Pages);
        Section("Workflows", plan.Workflows);
        text.AppendLine().AppendLine(plan.SampleData
            ? "Sample data: yes. Add realistic samples for each model (a handful to a couple of dozen), linked, after the models."
            : "Sample data: no.");
        text.AppendLine().AppendLine("""
            Build it in this order: the pick lists and models (the ones others link to first), then the sample data, then the pages
            (each list's rows open the record's page where there is one, with goTo) and the menu (every page in it or hidden), then the
            workflows. Look up what you use with describe first. Run check_project at the end, and say in a few lines what you built.
            """);
        return text.ToString();
    }
}
