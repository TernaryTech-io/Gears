# AI in the Studio: a plan (2026-11-27, decided; all 8 steps built)

The goal: say what you want ("a field service desk: customers, jobs, technicians, a schedule, an
invoice email when a job closes") and get a project that is close to finished: its model, pages,
menu, workflows and sample data. Then refine it by chatting in the Model Builder, the App Builder and
Automations. The AI doesn't write code. It builds in Gears, through the same operations a builder uses.

## Is it feasible?

Yes. The reason it works is something Gears already has: everything a builder makes is a document Gears
validates (the model, pages, modules, the footer, navigation, workflows, queries), and each one has
rules that say what's wrong (PageRules, the model's checks, the node catalog). If the AI's changes go
through those operations, a mistake comes back as an issue it can fix on the next turn, not as a broken
project. That loop is what keeps the results close to final.

What limits it:
- **The model's quality.** Strong models (Claude, GPT class) handle long tool loops well. Small local
  models through an OpenAI-compatible endpoint (Ollama, LM Studio) often lose track partway. They'll
  work for small refinements, and less well for scaffolding a whole app.
- **Cost.** A full scaffold is dozens of tool calls. Gears should log tokens per project and per user,
  and an administrator can set a limit.

## Decisions (the user, 2026-11-27)

1. **Changes are saved, one commit per AI turn.** Each turn's changes are saved as one commit marked
   as AI. You see what changed, and Discard or rollback undoes it. Nothing is built until you Build.
2. **The provider is server-wide,** set in Administration › AI. An administrator decides who may use it.
3. **Memory lives in the Gears database, with no vectors.** Notes (preferences, conventions,
   decisions) are tables in the Gears database, whatever its provider. They're found by their scope
   (the user, the project) and by keywords, with no embeddings. Vector storage is held back for
   something it's more useful for.
4. **Outside agents come later.** The tool layer is designed so it can be served over MCP. The Gears
   CLI could also get skills that suit a CLI-based agent (Claude Code, say). Neither is in this plan.
5. **Sample data is a file, loaded at build** (decided 2026-11-27): the AI writes it to
   `.gears/samples/{Model}.json`, committed with its turn, so the builder can review it and Discard
   undoes it. It loads into Development at the next build, or with Load now in the Model Builder.
   The AI writes the values: realistic records, with relations linked by `ref`. Loading again
   replaces the samples loaded before, which Gears keeps track of, and other records stay.
   Development only.

## Proposed

1. **Providers (Administration › AI).** A base address, an API key, a model name, and a protocol:
   - **Messages**, the Anthropic API (`/v1/messages`);
   - **Chat Completions**, the OpenAI API (`/v1/chat/completions`). OpenRouter, Azure OpenAI, Ollama,
     LM Studio, vLLM and most others speak this one.
   - **Responses**, OpenAI's newer API (`/v1/responses`), could come later. Chat Completions covers the
     same endpoints.

   The key is encrypted the way Gears already protects secrets, and it never reaches the browser:
   the Studio talks to Gears, and Gears talks to the provider. A connection test checks that the model
   answers and can call tools. With AI enabled and a provider set, the chat boxes appear; without
   one, nothing about AI shows.

2. **Gears is the AI's tools.** The model gets tools that run Gears' own operations, as the person
   chatting, with their role:
   - read the project: its model, pages, workflows, queries, navigation, and the schema;
   - change it: add or change models and properties, pages, modules, the menu, workflows, queries;
   - check it: build, and read back the issues.

   Every change goes through the same validation as the Studio, and its issues return to the model.
   Tools can't read Vault values or touch production.

3. **A framework reference, generated from Gears.** The system prompt teaches the model what Gears is
   ("you are building in a framework, not writing code") and its document shapes. The details come from
   what Gears already describes about itself: the component catalog (each component's props, events and
   state), the node types, the property types, the `{{ }}` language's functions, and the glossary. That
   way the reference can't drift from the code: a new component is in it as soon as it's in the catalog.
   Long parts load on demand through a "describe" tool (how a table's props look, say), so the prompt
   stays small.

4. **"What do you want to build?"** On the Projects page. The AI asks a few questions, then **proposes a
   plan** (models and their relations, pages, the menu, roles, workflows, sample data) as a list you can
   edit. Once you approve it, it creates the project and builds each part, showing its progress, then
   opens the project.

5. **Chat in the builders.** One chat panel, in the Model Builder, the App Builder and Automations. It
   knows where you are (the page that's open, the selected component, the workflow), and it gets that
   builder's tools. For example: "add a Status to Job, with a badge in the jobs table", or "email the
   customer when a job closes".

6. **Sample data.** A tool that fills the development environment with generated records that fit the
   model: a few per model, relations linked, dates around today. Development only, as with exports.

7. **Memory.** Notes the AI keeps and reads back:
   - the builder's preferences ("we use Status, not State");
   - a project's conventions;
   - what was decided and why.

   They're stored in the Gears database (decision 3), so they work on any of its providers. A note
   has a scope (a user, a project, or both), a short text, and when it was written. The AI reads the
   notes in scope at the start of a chat, and searches them by keyword when there are many. You can
   see, edit and delete them (Administration for yours, the project's settings for the project's).

8. **Every AI turn is a change you can undo** (decision 1).

## Steps (a first cut)

1. Providers, both protocols, streaming, the connection test, token logging. **Built:** through the official SDKs
   (Anthropic's C# SDK, and OpenAI's .NET SDK) behind Microsoft.Extensions.AI's `IChatClient`, as the
   user chose on 2026-11-27.
2. The tool layer over Gears' operations, with validation feedback, and the generated reference.
   Split in two:
   - **2a (built):** a turn's draft, which commits as one commit marked `AI:`; the model and
     dataset tools; and the reference.
   - **2b (built):** pages, modules, the menu, the footer and workflows, each checked against the
     draft as the Studio checks it. The component and node catalogs are in the reference.
     Saved queries come later: data items filter and sort without them.
3. The chat panel and the Model Builder's chat. This is the smallest surface, and it proves the loop. **Built:** a turn runs the place's tools over a draft, streams its steps and reply, and commits once.
   The Model Builder has Ask AI; it waits while the builder has unsaved changes.
4. App Builder chat (pages, modules, menu, footer) and Automations chat. **Built:** Ask AI in the Page and Module Builder, and in Automations for workflows (Development).
5. Sample data. **Built:** save_samples and the other sample tools; the samples load after a build that updates Development
   (a build with no model changes too), and the Model Builder shows them with Load now and Load again.
6. "What do you want to build?": plan, approve, scaffold. **Built:** on the Projects page. The AI plans by chat and proposes a plan, which the builder edits and approves;
   Gears then makes the project, the AI builds all of it as one change (up to 200 tool calls), and Gears builds it, loading the samples, and opens it.
7. Memory: notes in the Gears database, found by scope and keyword. **Built:** remember, recall and forget; each turn starts with its notes in view.
   Your notes are on your Account page (Administration is admin-only), and a project's are in its Settings.
8. Exit test: a scripted fake provider (no real key, no cost) scaffolds a small app end to end, and the
   result builds and runs. **Built:** AiStudioExitTests, which covers settings and the test, the plan, the scaffold with a refusal and its fix,
   the build and samples, both pages read, a follow-up chat starting from its note, the rebuild, two AI commits, usage, and the limit.

Tests use a fake provider that plays back scripted responses, so they're repeatable and free. A manual
check against a real provider happens before release.
