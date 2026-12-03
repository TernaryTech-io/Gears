using System.ComponentModel;
using System.Text;
using Microsoft.Extensions.AI;
using Ternary.Data;
using Ternary.Gears.Records;

namespace Ternary.Gears.Ai;

/// <summary>A note as the Studio and the AI see it: what it says, whom or what it's about, and who wrote it when.</summary>
/// <param name="About"><c>me</c> (the builder's own, in every project) or <c>project</c> (the project's, for everyone building it).</param>
public sealed record AiNoteView(string Id, string Text, string About, DateTime Updated, bool ByAi, string WrittenBy);

/// <summary>
/// What the AI remembers between chats (AI-Studio-Plan step 7, decision 3): short notes in the Gears
/// database, on any of its providers, with no embeddings. A note is about the builder (their
/// preferences, in every project) or about a project (its conventions and decisions, for everyone
/// building it). A turn starts with the notes in scope in view; more are found by keyword. The AI
/// writes them as it learns, and builders see, change and delete them (their own on their Account,
/// a project's in its Settings).
/// </summary>
public sealed class AiNotes(IDataSourceProvider<IGearsRecord, Key> db)
{
    /// <summary>The longest a note is.</summary>
    public const int MaxLength = 500;

    /// <summary>The most notes a builder, or a project, keeps.</summary>
    public const int MaxNotes = 200;

    /// <summary>The most notes a turn starts with in view; the rest are found by recall.</summary>
    public const int InView = 40;

    private List<GearsAiNote> All() => [.. db.Find<GearsAiNote>(q => q.ToList())];

    private static AiNoteView View(GearsAiNote note)
        => new(note.Id.ToString(), note.Text, note.ProjectId is null ? "me" : "project", note.Updated, note.ByAi, note.WrittenBy);

    private static bool Mine(GearsAiNote note, GearsUser user) => note.ProjectId is null && note.OwnerId == user.Id.ToString();

    private static bool Of(GearsAiNote note, GearsProject project) => note.ProjectId == project.Id.ToString();

    /// <summary>The builder's own notes, newest first.</summary>
    public IReadOnlyList<AiNoteView> Mine(GearsUser user) => [.. All().Where(n => Mine(n, user)).OrderByDescending(n => n.Updated).Select(View)];

    /// <summary>A project's notes, newest first.</summary>
    public IReadOnlyList<AiNoteView> Of(GearsProject project) => [.. All().Where(n => Of(n, project)).OrderByDescending(n => n.Updated).Select(View)];

    /// <summary>The notes in scope for <paramref name="user"/> (and <paramref name="project"/>, when there's one), newest first.</summary>
    public IReadOnlyList<AiNoteView> InScope(GearsUser user, GearsProject? project)
        => [.. All().Where(n => Mine(n, user) || (project is not null && Of(n, project))).OrderByDescending(n => n.Updated).Select(View)];

    /// <summary>Adds a note: about the builder, or (with <paramref name="project"/>) about the project.</summary>
    /// <exception cref="GearsException">It's empty or too long, or there are as many as are kept.</exception>
    public AiNoteView Add(GearsUser user, GearsProject? project, string text, bool byAi = false)
    {
        var said = Check(text);
        var count = project is null ? All().Count(n => Mine(n, user)) : All().Count(n => Of(n, project));
        if (count >= MaxNotes)
            throw new GearsException(GearsError.Validation, $"There are {MaxNotes} notes already: forget some first.");
        var now = DateTime.UtcNow;
        return View(db.Insert(new GearsAiNote
        {
            OwnerId = project is null ? user.Id.ToString() : null, ProjectId = project?.Id.ToString(),
            Text = said, Written = now, Updated = now, ByAi = byAi, WrittenBy = user.Name
        }));
    }

    /// <summary>Changes a note's text (one of the builder's own, or of <paramref name="project"/>).</summary>
    /// <exception cref="GearsException">There's no such note there, or the text is empty or too long.</exception>
    public AiNoteView Update(GearsUser user, GearsProject? project, string id, string text, bool byAi = false)
    {
        var note = Find(user, project, id);
        note.Text = Check(text);
        note.Updated = DateTime.UtcNow;
        note.ByAi = byAi;
        note.WrittenBy = user.Name;
        db.Update(note);
        return View(note);
    }

    /// <summary>Deletes a note (one of the builder's own, or of <paramref name="project"/>).</summary>
    /// <exception cref="GearsException">There's no such note there.</exception>
    public void Delete(GearsUser user, GearsProject? project, string id) => db.Delete(Find(user, project, id));

    private GearsAiNote Find(GearsUser user, GearsProject? project, string id)
        => All().FirstOrDefault(n => n.Id.ToString() == id && (project is null ? Mine(n, user) : Of(n, project)))
            ?? throw new GearsException(GearsError.NotFound, "There's no such note.");

    private static string Check(string? text)
    {
        var said = (text ?? "").Trim();
        if (said.Length == 0)
            throw new GearsException(GearsError.Validation, "Say what to remember.");
        if (said.Length > MaxLength)
            throw new GearsException(GearsError.Validation, $"A note is at most {MaxLength} characters: keep it to a sentence or two.");
        return said;
    }

    /// <summary>The notes in scope that have the most of <paramref name="words"/> (whole words, three letters or more), best first.</summary>
    public IReadOnlyList<AiNoteView> Search(GearsUser user, GearsProject? project, string words, int take = 10)
    {
        var asked = Words(words);
        if (asked.Count == 0)
            return [];
        return [.. InScope(user, project)
            .Select(n => (Note: n, Hits: Words(n.Text).Count(asked.Contains)))
            .Where(x => x.Hits > 0)
            .OrderByDescending(x => x.Hits).ThenByDescending(x => x.Note.Updated)
            .Take(take).Select(x => x.Note)];
    }

    private static HashSet<string> Words(string text)
        => [.. text.Split((char[])[' ', '\t', '\n', '\r', ',', '.', ';', ':', '!', '?', '(', ')', '"', '\'', '/', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 3).Select(w => w.ToLowerInvariant())];

    /// <summary>What a turn starts with: the notes in scope, newest first, up to <see cref="InView"/>.</summary>
    public string Remembered(GearsUser user, GearsProject? project)
    {
        var notes = InScope(user, project);
        if (notes.Count == 0)
            return "You have no notes yet. Use remember for what's worth knowing next time: the builder's lasting preferences, and the project's conventions and decisions.";
        var text = new StringBuilder("What you remember from before (your notes; the id is in brackets). Follow them unless the builder says otherwise now:\n");
        foreach (var note in notes.Take(InView))
            text.Append("- [").Append(note.Id).Append("] (").Append(note.About == "me" ? "about the builder" : "about this project").Append(") ").Append(note.Text).Append('\n');
        if (notes.Count > InView)
            text.Append($"You have {notes.Count - InView} older notes: recall finds them by words.\n");
        return text.ToString();
    }

    /// <summary>The AI's tools for its notes: remember, recall and forget, in <paramref name="project"/> (or none, before there is one).</summary>
    public IReadOnlyList<AIFunction> Tools(GearsUser user, GearsProject? project)
    {
        AIFunction Tool(Delegate body, string name, string description)
            => AIFunctionFactory.Create(body, new AIFunctionFactoryOptions { Name = name, Description = description, SerializerOptions = AiSpecs.Json });
        object Safely(Func<object> act)
        {
            try
            {
                return act();
            }
            catch (GearsException e)
            {
                return e.Message;
            }
        }
        return
        [
            Tool(([Description("What to remember, in a sentence: \"Pat uses Status, not State, for where a record is.\"")] string text,
                [Description("me (the builder's own preference, in every project) or project (this project's convention or decision, for everyone building it; there's no project while planning a new one).")] string about) =>
                Safely(() => about == "project" && project is null
                    ? "There's no project yet: remember it about the builder, or after the project is made."
                    : Add(user, about == "project" ? project : null, text, byAi: true)), "remember",
                "Keeps a note for next time: a lasting preference of the builder's, or a convention or decision of the project's. Not this chat's passing details."),
            Tool(([Description("Words to look for.")] string words) => Safely(() => Search(user, project, words) is { Count: > 0 } found ? found : "No notes have those words."), "recall",
                "Finds your older notes by words."),
            Tool(([Description("The note's id, from its brackets.")] string id) => Safely(() =>
                {
                    var about = InScope(user, project).FirstOrDefault(n => n.Id == id)?.About ?? throw new GearsException(GearsError.NotFound, "There's no such note.");
                    Delete(user, about == "project" ? project : null, id);
                    return "Forgotten.";
                }), "forget", "Forgets a note that's wrong or no longer so (when the builder says it changed).")
        ];
    }
}
