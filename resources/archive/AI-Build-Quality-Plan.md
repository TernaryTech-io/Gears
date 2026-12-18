# Better AI builds: a plan (2026-11-28, decided)

The expense-tracker prompt was tried on three providers:
- **OpenAI:** made a thin app: three pages, each a table or a stack of components, and no dashboard.
- **Gemini:** failed at the end of every try.
- **Claude Opus 5.5:** built the whole app, but the pages were plain.

The Project Tracker (built by hand in the Studio) shows what the same components can do. This
plan makes the AI build like that, makes its builds sturdier, and fixes a filtering bug the
Claude app exposed.

## What the three apps show

| | Project Tracker | XPense (Claude) | Expense Tracking (OpenAI) |
|---|---|---|---|
| Dashboard layout | `columns` (spans 3 / 8 / 4, tablet spans), charts inside titled `container`s | everything flat on the grid; a bold `text` line above each chart as its title | none |
| Cards and charts | stat cards and a trend card; a line chart over time, a donut, a stacked bar, a top-N bar; a "coming up" table | 4 stat cards and 5 charts, nothing over time | — |
| Record page | a `tabbedContainer`: the generated "Project details" module, then related lists as advanced tables | 6 inputs and 10 buttons placed by hand; status shown as `{{ page.record.StatusId }}`, an id | a form, text, a table and 4 buttons, stacked |
| List pages | grid view or advanced table, in columns | a table, some filters | a table |

**Why the AI's pages are plain:**
- **No design guidance.** The references explain the grid and list the components, and the one
  example is a single table. Nothing says how a dashboard, a list page or a record page is put
  together, to put charts in titled containers inside `columns`, or to use the form and details
  modules Gears makes for each model.
- **The AI builds blind.** It never sees what it made, and nothing tells it a page is plain.
- **Weaker models lose track.** The scaffold is one turn of up to 200 tool calls. When it fails
  near the end, nothing says why (no record of the turn) and nothing is kept.
- **The database isn't known when planning.** It's chosen on the plan card but sent only with
  "Make the project".

**The filtering bug.** A filter on a dataset relation (`StatusId`) needs a dataset record's id:
- XPense wrote the value (`"Rejected"`, `["Submitted", "In Review"]`), so nothing matched. The
  reference's own filter example taught it this
  (`{ "field": "Status", "operator": "Equals", "value": "open" }`).
- The Project Tracker's dashboard holds a Development record id. Dataset records get their ids
  in each environment's own database, so that filter breaks when the page is promoted.

It isn't caused by LiteDB.

## Decisions (the user, 2026-11-28)

1. **Dataset filters take the dataset's value, resolved by Gears.**
   - A filter on a dataset relation is written with the value (`"Rejected"`, or a list for
     `In`).
   - Gears turns it into that environment's record id when the query runs: data items, saved
     queries, and values that come from expressions.
   - Filters that already hold record ids keep working.
   - No new attribute is needed: the model already says `StatusId` is a has-one to the dataset
     class.
2. **Design guidance.** It goes in the App Builder's and the scaffold's system prompt, and in a
   `describe design` topic.
3. **Worked examples.** A full dashboard and a full record page, from the Project Tracker.
4. **Design warnings.** The page check warns about pages that are plain or wrong, without
   blocking the save, and the AI fixes what it's warned about.
5. **A turn log.** An admin-only record of each AI turn.
6. **A staged build.** The approved plan is kept in the Gears database and built step by step,
   each step its own turn and change. A step that fails can be retried, skipped or changed, and
   the build continues.
7. **The database before planning,** and **planning as a Q&A.** The planner asks the builder
   multiple-choice questions, as the Studio's own planning does here, before it proposes a plan.

## Proposed

1. **Dataset filters by value.**
   - `PageDataService` and saved queries: a filter on a relation whose target is a dataset maps
     each value to its record. It matches the data value first, then the display value, then
     takes the value as an id.
   - A value with no match matches nothing, and the page check (step 3) says which values the
     dataset has.
   - The Page Builder's filter editor offers the dataset's values in a list for such fields, and
     saves the value.
   - The references' filter example and wording are corrected. The Project Tracker's dashboard
     (Development ids) is changed to values as a test.
2. **Design guidance and worked examples** (`AiReference`).
   - **In the App Builder's and the scaffold's system prompt,** short so that every model reads
     it:
     - lay pages out with `columns`, with charts and lists in titled `container`s (no `text` used
       as a title);
     - show related and dataset fields with `format: relation`, not raw ids;
     - a record page uses its model's generated "details" and "form" modules, in a
       `tabbedContainer` with the related lists.
   - **In `describe design`,** the recipes:
     - **dashboard:** a row of 3 or 4 stat and trend cards; rows of titled charts (something
       over time, a breakdown by a dataset, a top-N); a table of what needs attention;
     - **list page:** an advanced table with search, opening the record page, and New;
     - **record page:** its title from the record, the status, the actions in one row, the tabs;
     - and when each chart type fits.
   - **In `describe pages` and `describe design`:** the Project Tracker's Dashboard and Project
     page, renamed to Job and Customer, as whole JSON examples.
   - `gears_overview` lists the modules Gears made from models, by model, so the AI knows they're
     there.
3. **Design warnings** (`AiChecker`, and the Studio's page check). Warnings, not errors; the AI's
   tool result asks it to fix them:
   - a chart or table not in a titled container, when the page has more than one;
   - a `text` that looks like a heading directly above a chart;
   - a raw `*Id` field in a table column, text or stat without `format: relation`;
   - a record page (one with `pageRecord`) that doesn't place its model's details or form module;
   - a dataset filter value that isn't one of the dataset's values;
   - a dashboard (a page of charts) with no row of cards.
4. **The turn log.**
   - **What's kept:** each AI turn, in the Gears database: who, where, the project, the model, the
     prompt, each tool call (its name, its input and its result, cut to a few KB), the reply, the
     error if it failed, and the tokens.
   - **Where to read it:** Administration › AI › Turns, by person, project and outcome. A failed
     turn opens on its error.
   - **How long:** 30 days, then removed.
5. **The database first, and planning as a Q&A.**
   - "What do you want to build?" asks for the database (and its connection string, unless it's a
     file one) before the plan. The plan and the build are told it and what it can't do (LiteDB
     and MongoDB keep no relations between records; and so on).
   - The planner has an `ask_builder` tool: up to 4 questions, each with 2 to 4 options (one
     marked as recommended), single or multiple choice, and always room for the builder's own
     answer.
   - The Studio shows the questions as cards. The answers go back to the planner, which asks
     again or proposes the plan.
   - The planning instructions say to ask about what changes the app (who uses it, the stages
     something goes through, what the dashboard should show) before proposing.
6. **The staged build.**
   - **The steps:** Gears turns the approved plan into steps, in a fixed order:
     1. the datasets and models;
     2. the sample data;
     3. each list and record page;
     4. the dashboard;
     5. the menu;
     6. each workflow;
     7. a last check.
   - **The record:** the plan, its questions and answers, and its steps are kept in the Gears
     database (`gears_ai_builds`), with each step's state, its turn (in the log) and its change.
     A project note says what the app is for, so later chats know.
   - **Each step is its own turn.** It gets the plan, the project as it is now, and that step's
     instructions, with its own tool budget (40), and it's saved as its own change. A step that
     fails leaves the steps before it saved.
   - **"Making it" becomes the steps' list,** with each step's progress, its outcome and a link to
     its change.
     - A failed step shows its error, with **Retry**, **Skip**, and **Change**, which edits that
       step's instructions and runs it.
     - The build continues from there. It can also be left and resumed later from the project.
   - The build of the app (Gears' own build) runs after the last step, as now.
7. **The exit test.**
   - **Scripted:** a scripted provider runs a staged build of the expense app, with these cases:
     - the Q&A;
     - a step that fails, then a retry;
     - a skip;
     - design warnings fixed after the AI is told;
     - dataset filters by value that work after a promotion.
   - **Real providers:** the user runs the same prompt against Claude, OpenAI and Gemini, and the
     turn log is read for whatever fails.

## Open, small (to settle at step reviews)

- **Changes per build:** one change per step, as proposed, keeps what's done when a later step
  fails. The alternative is squashing the build into one change at the end, as the scaffold does
  today.
- **The prompt's size:** how much of the design guidance goes in the system prompt, and how much
  stays in `describe design`. Weaker models skip optional reading, so the essentials go in the
  prompt.
- **Gemini:** its failure is unknown until the turn log (step 4) shows it. It may need its own
  handling of the tools' schemas.
