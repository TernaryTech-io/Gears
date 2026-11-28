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

/// <summary>A choice for a question the planner asks: what it is, what it means, and whether it's the one the planner would pick.</summary>
public sealed class AiOption
{
    [Description("The choice, in a few words.")]
    public string Label { get; set; } = "";

    [Description("What choosing it means, in a sentence.")]
    public string? Description { get; set; }

    [Description("Whether it's the one you'd pick (at most one per question).")]
    public bool Recommended { get; set; }
}

/// <summary>A question the planner asks the builder, with its choices; the builder can always answer in their own words too.</summary>
public sealed class AiQuestion
{
    [Description("The question, whole and on its own (it's read without the chat).")]
    public string Question { get; set; } = "";

    [Description("A word or two naming it (Users, Stages, Dashboard).")]
    public string? Header { get; set; }

    [Description("Whether several choices can be picked.")]
    public bool Multiple { get; set; }

    [Description("2 to 4 choices, the recommended one first.")]
    public List<AiOption> Options { get; set; } = [];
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

        - Before proposing, ask what changes the app and isn't said, with ask_builder: 1 to 4 multiple-choice questions together (who uses it
          and what each may do, the stages a record goes through, what happens on its own, what the dashboard should show). Give 2 to 4
          choices each, your recommendation first and marked; the builder can always answer in their own words. Then stop: the answers
          come as the next message. Ask in one or two rounds at most; when what they want is clear, don't ask: propose.
        - Plan for the project's database (below): what it can't store, plan around.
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
    public async Task<AiPlan?> TurnAsync(GearsUser user, IReadOnlyList<AiChatMessage>? history, string message, Func<AiEvent, Task> emit, CancellationToken token = default,
        Ternary.Data.DataSourceProvider? provider = null)
    {
        if (string.IsNullOrWhiteSpace(message))
            throw new GearsException(GearsError.Validation, "Say what you'd like to build.");
        AiPlan? proposed = null;
        var propose = AIFunctionFactory.Create(([Description("The plan.")] AiPlan plan) =>
        {
            proposed = plan;
            return "The plan is shown to the builder to change and approve. Say one short sentence, then wait.";
        }, new AIFunctionFactoryOptions { Name = "propose_plan", Description = "Shows the builder the plan for the new project, to change and approve.", SerializerOptions = AiSpecs.Json });
        // Questions (AI-Build-Quality-Plan step 5): shown as cards; the turn ends, and the answers are the next message.
        List<AiQuestion>? asked = null;
        var ask = AIFunctionFactory.Create(([Description("1 to 4 questions, each with 2 to 4 choices.")] List<AiQuestion> questions) =>
        {
            var problems = questions.Count is < 1 or > 4 ? ["Ask 1 to 4 questions."] : questions
                .Where(q => string.IsNullOrWhiteSpace(q.Question) || q.Options.Count is < 2 or > 4).Select(q => $"\"{q.Question}\" needs a question and 2 to 4 choices.").ToList();
            if (problems.Count > 0)
                return string.Join(" ", problems);
            asked = questions;
            if (FunctionInvokingChatClient.CurrentContext is { } context)
                context.Terminate = true;
            return "The questions are shown to the builder. Stop here: their answers come as the next message.";
        }, new AIFunctionFactoryOptions { Name = "ask_builder", Description = "Asks the builder multiple-choice questions, shown as cards, and waits for the answers.", SerializerOptions = AiSpecs.Json });
        var describe = AIFunctionFactory.Create(([Description("A topic: one of " + AiReference.TopicList + ".")] string topic) => AiReference.Topic(topic),
            new AIFunctionFactoryOptions { Name = "describe", Description = "Gears' reference on a topic, to know what it can build.", SerializerOptions = AiSpecs.Json });

        using var chat = new ChatClientBuilder(ai.Client(new AiCaller(user, null, AiReference.Places.Scaffold)))
            .UseFunctionInvocation(configure: f => f.MaximumIterationsPerRequest = 8)
            .Build();
        List<ChatMessage> messages = [new(ChatRole.System, Instructions), new(ChatRole.System, notes.Remembered(user, null))];
        if (provider is { } database)
            messages.Add(new(ChatRole.System, AiReference.Database(database)));
        foreach (var said in (history ?? []).Where(m => !string.IsNullOrWhiteSpace(m.Text)).TakeLast(AiTurns.MaxHistory))
            messages.Add(new(said.Role == "assistant" ? ChatRole.Assistant : ChatRole.User, said.Text));
        messages.Add(new(ChatRole.User, message.Trim()));
        AiPlan? shown = null;
        // The turn log (AI-Build-Quality-Plan step 4).
        using var recorder = log.Start(user, null, "plan", ai.Status(user).Model, message.Trim());
        try
        {
            await foreach (var update in chat.GetStreamingResponseAsync(messages, new ChatOptions { Tools = [ask, propose, describe, .. notes.Tools(user, null)] }, token))
            {
                recorder.Read(update);
                foreach (var content in update.Contents)
                    if (content is TextContent text && !string.IsNullOrEmpty(text.Text))
                        await emit(new AiEvent("text", text.Text));
                    // Questions asked: the Studio shows them as cards.
                    else if (content is FunctionResultContent && asked is not null)
                    {
                        await emit(new AiEvent("questions", JsonSerializer.Serialize(asked, AiSpecs.Json)));
                        asked = null;
                    }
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
        var text = new StringBuilder("Build this new project, ").Append(plan.Name.Trim()).AppendLine(", as planned and approved by the builder.").Append(Describe(plan));
        text.AppendLine().AppendLine("""
            Build it in this order: the pick lists and models (the ones others link to first), then the sample data, then the pages
            (each list's rows open the record's page where there is one, with goTo) and the menu (every page in it or hidden), then the
            workflows. Look up what you use with describe first. Run check_project at the end, and say in a few lines what you built.
            """);
        return text.ToString();
    }

    /// <summary>The plan, said: its name and purpose, its pick lists, models, pages and workflows, and sample data.</summary>
    public static string Describe(AiPlan plan)
    {
        var text = new StringBuilder();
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
        return text.ToString();
    }
}
