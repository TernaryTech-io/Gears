# Page data: plan

Branch `feature/page-data-rethink`, started 2026-12-05. The ideas are in
[page-data-item-rethink.md](page-data-item-rethink.md); this file tracks the decisions and the work.

Status marks: `[ ]` to do, `[~]` under way, `[x]` done, `[?]` waiting on a decision.

## Ground rules

- **Breaking things is fine.** We don't need incremental steps from today's data items to the new
  ones. Nobody else uses Gears yet, so saved pages need no upgrade path.
- **Ternary.Data and Ternary.Code change only when we have to.** When we do: build the feature
  there first, pack it and push it to NuGet, then set the new `TernaryDataVersion` in Gears'
  `Directory.Packages.props`.
- **This file tracks everything.** New branches of work go under [Parking lot](#parking-lot), or
  into the tracker once they're decided.

## The idea in one paragraph

A data item says *what* data a page works with, and nothing about how it's shown. There are three
kinds:
- a **Model** item: rows of a model
- a **Record** item: one record of a model
- a **Query** item: a saved query's rows

Items live on the page only. Components narrow them with their own filters, sort and transform. A
Record item's relations become **child items**: its Client is a Record item, and its Orders a
Model item, each kept to the parent record. Anything that adds a record through a child item gets
the parent's key filled in.

## Decisions

Decided by the user on 2026-12-05, from the review of the rethink notes.

1. **A data item stays a definition.** It holds no rows. Rows come from the components that read
   it (`{{ ordersTable.rows }}`), each reading its own page from the server, as today.
2. **No filters on data items.** Filtering, sorting and transforming happen downstream, where the
   item is used. This applies to Query items too.
3. **Include, by kind:**
   - **On a Model item,** a has-one relation comes with each row (`row.Client`), as today. A table
     of projects shows each project's one client.
   - **On a Record item,** relations become child items. A has-one becomes a Record item (the
     project's Client). A has-many becomes a Model item kept to the parent (the client's Orders).
   - **A Query item** has no include. Its joins bring related fields.
4. **Many-to-many goes to the bottom of the list.** You have ideas for it; it waits.
5. **Reading a record stays `{{ dataItem.record.Name }}`**, with `found`, `loading` and `error`
   beside it.
6. **No primary data source for now.** It may not be needed once the rest works better. A Record
   item still makes its address value (`?id=`) when it's added.
7. **Related tables when the parent isn't saved.** They're mainly for viewing and editing an
   existing record, in a generated form or one a builder made from components. With no parent key,
   such a table is read-only, and adding says why.
8. **Saved pages:** no consideration. Page format 4 replaces 3, with no upgrade.
9. **The AI builder** is updated near the end, once the shape has settled.
10. **Kind names: Model, Record and Query.** "Model" is Gears' term for an entity, and it reads
    naturally here. ("Results" was the other candidate.)

## Decided later

Decided by the user on 2026-12-05, after the first round.

- `[x]` **Q1. Modules and page data.** The notes say a module mirrors a page: placing one maps
  its data to a page item of the same kind and model, or makes one. Agreed:
  - A module declares **data inputs**, each a kind and a model ("a Record of Customer"), next to
    items of its own.
  - The Module component maps each input to a page item, or makes one.
  - The server reads a mapped input as the page's item.
  - The generated form and details modules take one Record input.
- `[x]` **Q2. Container filters,** built after Phase 4. The notes give containers filters and
  transforms of their own. With no item filters, a container filter is how several components
  share one condition (a dashboard's date range). Agreed:
  - A container's filter applies to every component inside it that reads an item of the filter's
    model, on top of the component's own filters.
  - Transforms stay on components only.

- `[x]` **Q3. Setting a Record item's record from a handler** (2026-12-06, from the user's employee
  directory: a row's click should open a side panel with a form on that employee, and the form had
  lost its own record id). Agreed: the method belongs on the data item, so several components (a
  form, a card of Text components, a module given the item) follow one record.
  - A Record item (not a child) has `setRecord(id)`: Control component, or `gears.call` in a script.
  - The id it's given replaces its Record id's until that Record id's value changes, or another is set.
    An empty id reads none.
  - A Record id is no longer required: without one, the item reads none until it's set.
  - A form that makes a record on such an item gives it the new record (the address takes it only
    when the Record id reads the address).
  - A module's data input passes the call on to the page's item.

### Assumptions, confirmed

These follow from the decisions. The user confirmed them on 2026-12-05.

- **A1. Components' filters take over everything item filters did:** several filters, values that
  are fixed, a component's or an expression's, and When empty. Today a component has one filter,
  fixed or a component's value.
- **A2. Sort moves to components too.** An item has no sort.
- **A3. `page.record` goes.** Marking an item as the page's record is a primary classification
  (decision 6). A module gets a record through its inputs (Q1); the footer loses it.
- **A4. A Model item includes has-one relations only.** The has-many lists on rows (`row.Tasks`,
  `row.TasksMore`) go. A has-many is reached through a Record item's child instead.
- **A5. Child items can have children.** A project's Client (Record) can have the client's Orders
  (Model). Refreshing an item refreshes everything under it.
- **A6. Refresh interval:**
  - 0 (never) by default
  - at least 5 seconds, with the warning below 30
  - paused while the browser tab is hidden
  - skipped while a form or Editable table on the item has unsaved changes

## How it works today

This is the part of today's system the rewrite replaces. File names are for finding the code.

- **A data item is a definition.** Each component reading it asks `page-data` for its own page,
  sort, filter or totals. The server finds the item in the saved page by name, so a browser can't
  ask for arbitrary data, and what a browser sends can only narrow it.
- **The kinds are flags:** `model` or `query`; `one` for one record (`recordId`, `recordField`);
  `pageRecord` for `{{ page.record }}`.
- **Items live** on the page, on a container or panel (`PageComponent.data`, `visibleItems`), and in
  modules (read by the module's name). A module's inputs are variables only.
- **An item carries:**
  - filters (fixed, a component's or an expression's value, with When empty)
  - a sort
  - a transformer
  - included relations (`row.Client`, `row.Tasks`)
  - events: load, error, notFound
- **A component's binding** is `{ item, pageSize, filter, sort }`, with one filter.
- **A form** only takes its model from the item. It loads its record itself, by its own `recordId`,
  from the app's API (`pageRuntime.loadForm`).
- **Adding a row** (Editable table, `tableEdits.addRow`) doesn't fill in any relation.
- **The app's API** (`Ternary.Data.Api` `DynamicController`) has insert, update, upsert and delete.
  It has no route to link records through a join table.
- **How far it reaches:**
  - 26 Studio files
  - `PageDocument`, `PageRules` (1.9k lines), `PageExpressions`, `PageDataService` (1.3k),
    `PageService`, `ModuleService`, `ModelForms`, `ComponentCatalog` and `PageEndpoints`
  - `AiToolset` and `AiReference`
  - 12 test files and several e2e specs

## The shape

Page format 4. A draft, to be firmed up in Phase 1.

```jsonc
// A data item, on the page only.
{
  "id": "…", "name": "project",
  "kind": "record",                      // "model" | "record" | "query"
  "source": null,                        // Project Database, or an External Data Source's name
  "model": "Project",                    // model and record
  "query": null,                         // query: the saved query's id
  "recordId": "{{ page.params.id }}",    // record: which one (its address value is made with it)
  "recordField": null,                   // record: found by (Id when null)
  "parent": null, "relation": null,      // a child item: its parent's id and the parent model's relation
  "include": null,                       // model: has-one relations each row carries (row.Client)
  "refreshSeconds": 0,
  "events": []                           // load, error; notFound for a record
}
// A component's binding: what it reads and how it narrows it.
{ "item": "projectTasks", "pageSize": 25, "filters": [], "sort": null, "transform": null }
```

**A child item reads its parent's record.** The server works out the condition from the relation:
- has-one (Record child): the target's key equals the parent's key field (`Client.Id = project.ClientId`)
- has-many (Model child): the key pointing back equals the parent's key (`Order.ClientId = client.Id`),
  or a single-sided has-many's kept key

The page sends the parent's key value with the read, as it sends filter values today. Without a
parent record, a child reads nothing.

**Gone:** container and panel `data`, `visibleItems` scoping, `one`, `pageRecord`,
`{{ page.record }}`, an item's filters, sort and transform, `row.Tasks` lists, and the form's own
`recordId`.

## Work tracker

Tests come with each step, as in the other plans. Fixtures and e2e specs are rewritten as each
step needs them.

### Phase 0: decide
- `[x]` Review the ideas and list the decisions.
- `[x]` The user's answers (2026-12-05): decisions 1 to 10.
- `[x]` Q1, Q2 and assumptions A1 to A6 confirmed.

### Phase 1: the page format and its rules (Core)
- `[x]` **1.1 The format.** `PageDocument` format 4 in C# (`api.ts` moves to 2.1, with the runtime):
  - `DataItem.Kind`, `Parent`, `Relation`, `RefreshSeconds`
  - the binding's `filters` and `transform`
  - remove everything listed under Gone
  - a setting an item doesn't have is kept only to be named, so a format-3 page or an AI's old
    habit fails loudly instead of losing its filters. Each of `filters`, `sort`, `one` and
    `pageRecord` says where it went.
- `[x]` **1.2 Item rules** (`PageRules`):
  - the fields each kind allows
  - Model items include has-one relations only
  - a child's parent is a Record item on the page
  - a child's relation exists on the parent's model, and its kind fits (has-one: Record, has-many: Model)
  - no cycles
- `[x]` **1.3 Component rules:** each data property in the catalog lists the kinds it accepts
  (tables and charts: Model and Query; a form: Record). A component's filters are checked as
  expressions where the component is.
- `[x]` **1.4 Names** (`PageExpressions`):
  - Record items give `record`, `found`, `loading` and `error`
  - Model and Query items give `loading`, `error` and `total`
  - `page.record` goes
- `[x]` **1.5 Reads** (`PageDataService`):
  - by kind
  - a child item's condition from its relation and the parent's key value (sent as `$parent`); a
    Record item's from its Record id (`$record`)
  - a component's filters are worked out in the page and sent as the read's filter, as a table's
    own filters are today. The server doesn't apply saved component filters: they aren't access
    control (model access and File grants are), and they need the page's values anyway. A read for
    a component checks that the component reads the item. Dataset values in a filter
    (`StatusId = "open"`) still become the environment's records, in `QueryService`.
  - item filters, sort and transform go
  - relations offered to child items: one field each side, Project Database and Database
    sources, no many-to-many (Phase 7). The other side of a key is named `Model.Relation`
    (`Task.Project`, `CrmContact.Account`) on both kinds of source. A database's used to be named
    for the table (`CrmContacts`).
- `[x]` **1.6 Generated modules** (`ModelForms`) write format-4 items, until Phase 5 gives them
  inputs: a `record` Record item reading `{{ recordId }}`, and the form bound to it.
- `[x]` **1.7 Tests.** `PageDataItemsTests` (new) covers the kinds, item and component rules,
  children, cycles, the JSON, and relations. Every Core and Server test that used items now uses
  format 4.
  - `IncludeManyTests` became `ChildItemsTests`: a Record item's tasks and notes as child items.
  - `PageRecordsExitTests` reads a project's tasks through a child item.
  - `PageDataTests` lost its container items and item filters.
  - Known failure, not ours: `ConverterRunnerTests` de-CH (this machine's culture data).
  - The Studio unit and e2e specs wait for Phases 2 and 3.

### Phase 2: the runtime (`pageRuntime`)
- `[x]` **2.1 Item state by kind.** A Record item loads its record (as one-record items did), and
  reloads when its Record id's value or its refresh count changes. Model and Query items report
  load and error from their readers; their total is read only when an expression reads it or the
  item has handlers.
- `[x]` **2.2 Children follow their parent.**
  - **The page sends the parent's whole record** as `$parent`, since the app has no relation schema.
    The server takes the relation's key field from it (a plain value works too) and answers with
    `child: { relation, many, key, targetKey, value }`.
  - **Without a parent record,** a child reads nothing.
  - **Refreshing an item** refreshes everything under it, and waits for all of it (A5).
- `[x]` **2.3 Components read with their own filters, sort and transform** (A1, A2).
  - A component's filters (up to 10) are ANDed together.
  - An expression filter is worked out where the component is (`$expr:{component}:{expression}`).
  - A component's chosen sort wins over its binding's sort.
  - Its transformer runs in the app's sandbox, or the builder's, named after the component.
- `[x]` **2.4 Forms on a Record item.**
  - The form shows the item's record, and refills when it changes, unless the form has unsaved
    edits. Saving refreshes the item.
  - **Decided:** after a create in Edit mode, on a Record item (not a child) whose Record id is just
    `{{ page.params.x }}`, the page goes to the new record's address, replacing the history entry, so
    the form keeps showing it. Create mode keeps clearing after a create. In a module, the address
    doesn't change.
  - A form on a has-one child links the new record: the parent's key is set to it, then the parent
    refreshes.
  - The form's own `recordId` and record loading are gone.
- `[x]` **2.5 Adding through a child item.** An Editable table on a Model child fills each new row's
  key pointing back from the read's `child`. Without a parent record it can't add, and says
  "There's no {parent} to add to: a new {model} belongs to one." (decision 7). The key isn't asked
  for as a required column.
- `[x]` **2.6 Refresh intervals** (A6). Each item with 5 or more seconds refreshes on a timer. A tick
  is skipped while the tab is hidden, while the item is still loading, or while a form or an Editable
  table has unsaved edits.
- `[x]` **2.7 The builder compiles** (a stopgap until Phase 3): items on the page only, a component's
  filters as a list and its transformer in its data settings, the item editor's kinds (Model, Record,
  Saved query) with Include and Refresh every, and suggestions without `page.record`. Container
  items, moving items into reach and the item's own filters, sort and transformer are gone.

### Phase 3: the Page Builder
- `[x]` **3.1 The page's data items** in the inspector (`DataItemsSection`): each shows its kind, its
  model or query (a child: the relation it reads through) and how many components read it. Child
  items sit under their parent, here and in the Outline. Add and Edit open the setup modal. Deleting
  an item deletes the items under it, and is refused while a component reads any of them.
- `[x]` **3.2 The setup modal** (`DataItemModal`). It edits a copy, and Save applies everything as
  one undo step (`builder.saveItem`).
  - **Source tab:** the name (from the model until it's typed: `projects`, a Record item's
    `project`), the kind, the data source, the model or query; for a Record item, its Record id,
    Found by and Related items; for a Model item, Include (has-one only).
  - **Events tab:** the item's handlers, and Refresh every.
  - **A child item** shows what it reads through; only its name, handlers and refresh change.
  - **Reading other data** starts its readers' columns, filters and sort over.
  - **On the way:** checkboxes inside a `TFormField` all get the field's id, so a label ticks the
    first box. The related items aren't in one.
- `[x]` **3.3 Related items.** Each relation ticked makes a child item: a has-one a Record child, a
  has-many a Model child. It's named after the parent and the relation (`projectClient`;
  `projectTasks` for `Task.Project`) and can be renamed. Unticking one, changing the model or kind,
  or leaving Record removes the children (and what's under them). Saving says so, and asks first
  when a component reads one.
- `[x]` **3.4 The address value.** A new Record item's Record id is `{{ page.params.id }}`
  (`{model}Id` when `id` is taken), following the model until it's changed by hand. On save, a
  Record item whose Record id is just `{{ page.params.x }}` adds `x` to the page's address values.
- `[x]` **3.5 A component's data.** It chooses from the kinds it takes (a form a Record item, the
  others a Model or Query item; `kindsFor`). An item of another kind says why. New data item… and
  Edit open the modal; a new one is chosen when it's added. Then its own filters (a list, up to
  10), sort and transformer.
- `[x]` **3.6 Suggestions.** An item offers the state of its kind (`record` and `found` for a
  Record item, `total` for the others), and `page.record` is gone. A Record item's record offers its
  fields; a Model item's rows offer what they include. The canvas previews items by kind too.
- **Not yet:** the canvas has no record to preview, so a Record item and its children show empty
  there. Probably fine; revisit with Phase 4's components.
- **Tests:** `e2e/data-items.spec.ts` (new) covers making a Record item with its related items,
  choosing by kind, the saved format-4 page, and unticking a related item that a component reads.
  These specs are now in format 4 too: `suggestions.spec.ts`, `page-records.spec.ts` (a Record item
  and a table's expression filter) and `related-records.spec.ts` (child items read with
  `$parent`, a child Model item's total, `record()`). The e2e suite passes on Linux, apart from the
  `docs.spec.ts` screenshots, which have Windows pictures only.

### Phase 4: the test components
- `[x]` **4.1** A Table on a Model item reads with its own filter and sort; an Advanced table reads a
  Query item (`e2e/page-data-components.spec.ts`).
- `[x]` **4.2** A Form on a Record item shows its record and saves it, and the item is read again.
  Without a record, a form in Edit mode creates one, and the page's address takes it.
- `[x]` **4.3** Editable tables on the Record item's child Model item, in the form and outside it,
  show only its rows. A row added there takes the parent's key from the read's `child`. Without a
  record, Add row is off and says why; once the form makes one, it's on.
  - **Decided along the way:** in a child item's table, the key pointing back to the parent isn't
    edited, since a row changed there would leave the table. Tables don't show key columns by
    default, so no test covers this.
- `[x]` **4.4 Exit test** (`PageDataExitTests`, a real app):
  - the Projects page (a Model item, in a table)
  - the Project page (a Record item by `?id=`) with its Client (a child Record item) and its Tasks
    (a child Model item in an Editable table). A task added with the key the read gives belongs to
    the project.
  - a project with no client reads none; without a project, its children read nothing
  - the Client page listing the client's Orders (through `Order.Client`)
  - a refresh interval of 30 seconds kept; 3 refused
- **Bugs found:** a page with a form on a Record item crashed as it opened. The form's watch ran
  while the runtime was still being set up, before `itemNamed` and the items' state existed. The
  watches start at the end of setup now.

### Phase 5: modules
- **Decided along the way:**
  - **The input** is a module data item with `input: true`. It's a Record or Model item only, with
    no Record id, Found by, Include, Refresh every, events or parent. A Record input can have child
    items in the module.
  - **The mapping** is the Module component's `dataInputs: { input: pageItem }` (property kind
    `ModuleDataInputs`). A page item is given to an input of its kind, model and source.
  - **An input given none** reads nothing (an empty read, not an error).
  - **In the app,** an input is the page's item: the same state (`record`, `found`, `total`), the
    page's refreshes, and a record a module's form makes in Edit mode goes in the page's address.
    The module doesn't read a Record input itself. A Model input's reads go to the server with
    `placement: { page, component }`, which finds the Module component and reads the page's item.
  - **Placing a module** gives each input the page's item of the same name, else the page's one
    item that suits it, else a new one (a Record item reads a new address value). With several,
    the builder chooses.
  - **Save as module:** the page's Record and Model items the container reads (not children) become
    inputs, given the same items when the module takes the container's place.
  - **Detach:** an input given a page item becomes that item. What read the input reads it, and the
    input's children are under it.
- `[x]` **5.1 Data inputs**, mapped or made when a module is placed (Q1).
  - Core: `DataItem.Input`, the rules for inputs, `dataInputs` checked against the module
    (`ModuleDataInputsTests`). Server: the page-data read finds the page's item by `placement`.
  - Studio: the runtime shares a given item's state and refreshes (`give`, `GivenItem`); the setup
    modal has Data input in the Module Builder; the inspector's Data inputs field; placing, renaming,
    Save as module and Detach keep the mapping.
  - `e2e/module-data-inputs.spec.ts`: a module's form, text and child table on a Record input, a
    Model input's placement, a record made through a module, placing (one item mapped, one made),
    renaming, Detach and Save as module.
  - `PageDataExitTests`: a TaskList module's Model input read as a project's tasks on two
    projects, given none, a page item of another model refused, and a placement that isn't there.
- `[x]` **5.2** Generated form and details modules on a Record input (`record`), with no input
  variables. The AI's reference and tools describe `dataInputs`.

### Phase 6: everything else
- `[x]` **6.1 The other data components:** charts, stat and trend cards, Image grid and List view
  already read through the shared read path (`bindingOf`, `readOf`, `filterOf`), so they needed no
  changes. `e2e/page-data-presentation.spec.ts` covers them in the app: a bar chart and a card with
  their own filters, a card on a child Model item (`$parent`), an Image grid and a List view.
  - **Record files and the PDF viewer** keep their own settings: a model and a record id (an
    expression such as `{{ project.record.Id }}`), and a PDF's source. Neither reads a data item.
  - `page.record` examples left in the Studio (a filter's default expression, `record()`'s help)
    were replaced.
  - **Found on the way:** a component's filter couldn't take an expression in the Page Builder
    (A1), though the server and runtime handle it. The filter editor offers it now. Renaming a
    component or a data item now also renames filters' expressions (a data property's, a
    container's).
- `[x]` **6.2 Container filters** (Q2):
  - **Shape:** a `filters` property (kind `ContainerFilters`) on Container, Collapsible, Stepped and
    Tabbed containers. Each filter is a component filter with a `model` (and `source`). Up to 10.
  - **In the page:** a container provides its filters, with those of the containers it's in, to
    what's inside. A component reading a Model item of that model and source adds them before its
    own. A component's or expression's value is worked out where the container is. A table's
    `clearFilter` clears its own filters only. Record and Query items aren't filtered by them.
  - **Rules:** the shape (`PageRules`), components and expressions where the container is, and the
    model, field and comparison (`PageDataService.CheckAsync`). The footer's containers have none.
  - **Builder:** the container's Data tab lists its filters, each on a model, and says which
    components inside it reaches.
  - Tests: `PageDataTests` (refusals), `FooterRulesTests`, the e2e app and builder tests.
- `[x]` **6.3 The footer without `page.record`** (A3): `page.record` went in Phase 1, and the
  footer holds no data items. Its containers can't have filters either.
- `[x]` **6.4 The App docs and the glossary:** the docs' overview, names, transformers (now a
  component's) and Data items (kinds, related items, filters, container filters, refreshing). The
  glossary's Data item is rewritten, with Child item and Container filter added, and the Module
  entry has data inputs. The docs screenshots (`docs.spec.ts`, Windows pictures only) will need
  new pictures.
- `[x]` **6.5 The AI builder:** child items, refresh and container filters in the page
  reference, data inputs in the module reference. The record page example reads the customer's
  jobs through a child item (`Job.Customer`) instead of a filter, and still saves
  (`AiDesignTests`).

### Phase 7: many-to-many (last)
- `[ ]` A Record item's many-to-many child: reading it through the join table (Gears already reads
  joins this way).
- `[ ]` Adding through it: linking the records. The app's API has no route for this today, so this is
  the likely Ternary.Data change (build, pack, push to NuGet, bump the version). Your ideas come
  first.

## Parking lot

- A primary data source for a page (decision 6). Q3's setRecord covers the case that raised it
  again; a primary item would only add a default target.
- An API as a data source.
- A form saving its record and its related rows together.
- Reading rows from a data item directly, if components' rows turn out not to be enough
  (decision 1).

## Log

- 2026-12-05: Plan started from the rethink notes. Read the current data items (Studio, runtime,
  Core) and the Page Records and Related Records plans they build on. Listed twelve decisions.
- 2026-12-05: The user decided ten of them. Rewrote the plan: the decisions, two open questions
  (modules, container filters), assumptions A1 to A6, the format-4 shape, and each phase in steps.
- 2026-12-05: The user agreed to Q1 (module data inputs) and Q2 (container filters, after Phase 4),
  and confirmed A1 to A6. Phase 1 started.
- 2026-12-05: Phase 1 done (Core and Server, tests green but for the unrelated de-CH one). Found
  that unknown item settings were dropped on read, so the AI's old-shape examples "saved" without
  their filters; they're named now. A bug on the way: writing pages, the empty-list skip also wrote
  `null` lists (`"include": null`). Test runs leave work folders in /tmp (about 2 GB a Core run);
  9 GB of them filled the tmpfs once.
- 2026-12-05: Phase 2 done; the Studio type-checks and builds, and the expression checks pass
  (`npm run test:expressions` needs a Node with TypeScript; bundling the script with esbuild into
  `web/studio/scripts` works). Run the .NET tests with `TMPDIR=/home/jacob/.cache/gears-test-tmp`
  so their work folders don't fill /tmp. Known failure, not ours: `MovingFilesExitTests` expects a
  held-open file to stay after a move, which Linux doesn't enforce. Not yet tried in a browser: that
  waits for Phase 4's test components.
- 2026-12-05: Phase 3 done. First browser runs of the format-4 runtime and builder, with the e2e
  specs' fake servers (Playwright's Chromium installed on this machine for it). Found on the way:
  the checkbox ids in a `TFormField` (3.2). In those specs, a component's filter arrives as the
  read's `filter`, already worked out, and a total is a Count aggregate (column `v`).
- 2026-12-05: Phase 4 done. Its browser spec found that forms on Record items crashed the page
  (Phase 2's form watch ran too early). The e2e fake servers need `/api/projects/{id}/app-stub`
  for anything that saves through the app, or the app's address has `undefined` in it. A form with
  no mode set is in Create mode.
- 2026-12-06: Phase 5 done. The decisions above (input shape, mapping, placing, Save as module,
  Detach) were mine, following Q1. The kitchen sink's `catalog.json` was regenerated for the new
  property kind (`GEARS_UPDATE_FIXTURES=1` on `CatalogFixtureTests`). e2e: 60 passed (screenshot
  specs skipped). Core: the de-CH failure only.
- 2026-12-06: Phase 6 done. Container filters were designed from Q2 as written (on a model, for
  Model items inside, on top of the components' own); the details above are mine.
- 2026-12-06: Q3, setRecord, from the user's testing. Also a fix on the way: split panels in the
  Builder canvas pushed off it (the sheet's 1200px minimum is on the row now). Browser spec
  `set-record.spec.ts`: a row's click sets the item and shows a side panel; the form, a card and a
  page text follow it without a reload; New empties it and the form's new record becomes its own.
- 2026-12-06: Bug from the user's testing: editing a record on a Record item always failed with
  "Someone else changed this record". Since Phase 2 a form shows its item's record, and page reads
  carry no Version (the data source keeps it), so the save's check never matched the app's. A form
  in Edit mode now notes the version from the app when it shows a record (and from what a save
  returns), and compares version numbers. Reset reads the item again, as its message says. The
  e2e fake app API now gives versions, as the real one does.
