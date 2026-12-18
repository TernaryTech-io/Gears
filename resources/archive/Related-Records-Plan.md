# Related records on pages: a plan (2026-12-01, decided; all 6 steps built)

A page's data gives a relation's key (`ClientId: 7`), never the record it points to. So a
workflow run from the page gets `7`, not the client, and a title can't say
`{{ page.record.Client.Name }}`. Two additions fix this:

- **Include:** a data item (on a page or in a module) can include the records its relations
  point to. Each row then has the whole record next to its key
  (`ClientId: 7, Client: { Id: 7, Name: …, Email: … }`) or, for a has-many relation, the list
  (`Tasks: [ … ]`).
- **`record` in `{{ }}`:** an expression can load one record of a model by its key, such as
  `{{ record('Client', page.record.ClientId) }}`. This works anywhere an expression does, in
  pages and in workflows, so a page action can pass a whole record to a workflow trigger even
  when it isn't one of the page's data items.

## What there is today

- **Data items** read a model's rows (or one record, Page-Records-Plan step 2) as columns and
  values. A relation shows only as its key column (`ClientId`). A has-many relation doesn't show
  at all.
- **Names of related records:** a component can ask for `Related` key columns. The server then
  looks up each key's record by its display property (one `In` query per column, at most 20
  columns, for the Project Database or a Database Data Source) and returns `key → name`.
  Tables use this to show "Acme" instead of `7`. No other fields are returned.
- **Page actions** (`runAutomation`) send `rows` and `values`, which the page works out from
  expressions (`{{ ordersTable.selectedRows }}`). The server passes them to the trigger as they
  are and checks them against the trigger's model (Trigger-Models-Plan step 9).
- **The `{{ }}` language** is synchronous on both sides (the Studio's `expressions.ts`, the
  server's `Expressions.cs`) and works only on what it's given. It has no function that loads
  data.
- **Reading in the app:** the page-data route reads only the items saved on the page, by the
  page's name and the item's. The browser can't ask for an arbitrary model. Any new lookup must
  keep that rule.

## Decisions (the user, 2026-12-01)

1. **Include reaches has-one relations and has-many lists**, one level: Order includes `Client`,
   Project includes `Tasks`, but not `Client.Region`.
2. **The function is `record('Client', id)`**, named for what it does: it reads any record by its
   key, not only a relation's.
3. **Workflows and pipelines get `record` too**, read on the server as the run's user.

## Proposed

1. **Include, on a data item.** A model's item (rows or one record) has **Include**: a list of
   its relations (Client, Owner, Tasks), chosen in the Page Builder. For each one, the server
   reads the related records of the rows it returns, with all of the target's fields, using the
   same rules and access checks as the item's own model:
   - **Has-one:** one `In` query on the target's key. The row gets `Client: {…}`, or `null` when
     the key has no record. The key stays (`ClientId`).
   - **Has-many:** one `In` query on the target's key back to the row (`Task.ProjectId In (…)`),
     or through the join table for a many-to-many (named from the EF model snapshot, as
     Query Joins does). The row gets `Tasks: [ … ]`, at most **100 per row**, in the target's
     natural order. When there are more, the row also gets `TasksMore: true`, so a page can say
     so. An empty list is `[]`.
   - **Returned** as `Included: { Client: { "7": {…} }, Tasks: { "3": [ … ] } }`, by relation and
     then by the row's key, like `Related`. The page sets `row.Client` and `row.Tasks` from it.
   - **Read anywhere rows are read:** `{{ ordersTable.selectedRow.Client.Email }}`,
     `{{ page.record.Client.Name }}`, `{{ count(page.record.Tasks) }}`, a repeater's
     `item.Client.Name`, transforms, and a page action's `rows`. A workflow then gets
     `{ …, ClientId: 7, Client: {…} }` per row.
   - **The trigger's model check** accepts an included relation's record, or list, as that
     relation's value. The relations are already properties of the model.
   - **Saving:** forms and Editable tables send only the model's own fields. Included records
     and lists are dropped before a write, so a save never changes a client or its tasks.
   - **Suggestions:** the expression field lists an included relation's fields
     (`selectedRow.Client.`), as it does a one-record item's.
   - **Sources:** the Project Database and Database Data Sources (whose relations come from their
     foreign keys, both directions). CSV and Excel sources have no relations. A saved query has
     none either, because its joins already do this. Embedded relations (a document database's)
     are already in the row.
   - **Limits:** at most 10 included relations per item. A has-many's reads are capped at
     `QueryRunner.MaxRows` in all, so a page of 500 rows doesn't read 50,000 tasks: past that,
     each row's list stops early and is marked `More`.
2. **`record(model, key)` in `{{ }}`.** This function gives one record of a model by its key, for
   example `{{ record('Client', page.record.ClientId) }}` or
   `{{ record('Client', ordersTable.selectedRow.ClientId).Email }}`. A third argument names an
   External Data Source: `record('Client', id, 'CRM')`. With no key, or no such record, it
   gives `null`. It's a function, so components or fields named `record` (and `page.record`)
   aren't affected.
   - **Checked when saved**, like other expressions: the model is text written as is (`'Client'`,
     not an expression), it exists in that source, and a key is given.
   - **In pages, it loads, then the expression updates:** the first time, it gives `null` and the
     page loads the record. The expression is then worked out again, like a component's value
     changing. Records are kept per page by source, model and key, so the same call doesn't load
     twice. A form's save or a data item's reload of that model clears them.
   - **In page actions, it waits:** before an action runs, the page works out its parameters,
     waits for any `record` still loading, and works them out again. So a workflow trigger gets
     the record, not `null`.
   - **What a page can read:** when the page is saved, Gears records the models its expressions
     name in `record` calls (its modules' and footer's too). The new route
     (`page-data/record`) reads only those models, by key, for that page, with the same access
     checks as a data item. A page can't be used to read every model.
   - **In workflows and pipelines,** a step reads the record as the run's other reads do,
     through the run's models (`GearsModels`, whose read by key is synchronous), from the
     environment's Project Database or the named database. Reads are kept for the step, by model
     and key. (Planned as a pre-read of a step's fields; not needed, since the run's models read
     synchronously. See step 6.)
   - **Completion:** model names inside the quotes, then the model's fields after
     `record('Client', …).`, in pages and in workflows' `{{ }}` fields.

## Steps (proposed)

1. **Include, has-one, on the server.** *Built.*
   - **The item:** `DataItem.Include` (relation names; left out of the page's JSON when none).
   - **What can be included:** the page data schema's models list theirs
     (`PageDataModel.Includes`: name, target, key, many). For the Project Database, these are
     has-ones to another of its models. For a Database Data Source, they're foreign keys to a
     model of the same database with one key. A relation to a dataset isn't offered, because its
     name already comes with `Related`. A file's model has none.
   - **The read:** `PageDataResult.Included` gives `{ relation: { key: { field: value } } }`.
     There's one `In` read of the target per relation, with all its fields, at most 10, and not
     for a chart's groups. The target is read as the item's own model is: the reader's model
     access is checked (a relation they may not read is left out, not refused), and for the
     Project Database a File model's grants narrow it.
   - **Checks when saved:** the item includes only its model's includable relations, at most
     10. A saved query includes none ("its joins add the related fields").
   - **The trigger's model check** (`GearsModels.Misfits`) lets a relation's record or list be;
     anything else there is refused ("it takes a record"). `GearsModels.Set` doesn't set them,
     because the key sets the relation.
   - Tests: `TriggerFitTests` (a ticket's Status record let be and not set), `PageDataTests` (the
     schema's includes, the save checks, a Viewer reading a saved item's suppliers, none for
     groups), `DatabaseDataSourceTests` (a contact's account, from the CRM database).
2. **Include, has-many.** *Built.*
   - **Read as a join:** the item's model joined along the relation (`QueryRelations`, as the
     Query Builder joins), for the rows' keys. This covers the key the targets hold (through an
     inverse, or a single-sided has-many's kept key) and a many-to-many through EF's join table.
     One grouped read counts each row's matches; one read (sorted by the row's key, at most
     `QueryRunner.MaxRows`) gives the records. Each row keeps at most 100, without the join's
     prefix.
   - **Returned** in `Included[relation][row key]` as `{ records: [...], more }`. `more` is true
     when the count is higher than the records given (past 100, or past the overall cap). A row
     with none isn't there.
   - **What's offered:** the Project Database's own has-manys to another of its models (not a
     multi-select dataset's, nor the other side of a relation another model holds: add the
     inverse to the model for that). A Database Data Source's tables rarely list their has-manys,
     so the other side of another table's foreign key is offered, named by that model in the
     plural (`CrmContacts`), plus `By{Relation}` when there are several (`CrmContactsByAccount`).
   - Tests: `IncludeManyTests` (Project's Tasks, Notes and Members; a Person's Projects; 101 tasks
     give 100 and `more`, as a Viewer reads a saved page), `DatabaseDataSourceTests` (an account's
     contacts).
3. **Include in the page.** *Built.*
   - **The result says how to match:** `Included[relation]` is now `{ key, many, values }`, where
     `key` is the row's field its records are found by (`ClientId`, or the row's `Id` for a list).
   - **Rows carry them:** the Studio's `api.pageData` adds each included relation as a column of
     its own (`withIncluded`): `Client` (the record, or null), `Tasks` (the list, or []) and
     `TasksMore`. Every reader of rows then has them: tables' selected rows, `page.record`, a
     one-record item's `record`, a List view's `item`, transformers, scripts' `read`, and a
     page action's `rows`.
   - **Tables** don't show those columns unless one is chosen in the column settings (as with keys).
   - **Saves:** forms and Editable tables already send only the model's fields, over the app's own
     copy of the record, so included values never reach a write. Nothing to drop.
   - **The Page Builder:** a model's item has Include (a multi-select of what its model can
     include), with a hint of how a row reads it. Changing the model clears it.
   - **Suggestions:** after a row, a form's record or values, `page.record`, a one-record item's
     `record` or a List view's `item`, the included relations are offered (a list's `More` too).
     After one of them, a record's fields are offered; after a list, `length`.
   - **The AI builder's reference** (`AiReference`) describes `include`.
   - Tests: `e2e/related-records.spec.ts` (the title from `page.record.Client.Name` and a count of
     `page.record.Tasks`, a table without the included columns, a page action's row carrying
     `Client` and `Tasks` to a workflow), `e2e/suggestions.spec.ts` (included relations and their
     fields), and the server tests reading `{ key, many, values }`.
4. **`record` in the language.** *Built.*
   - **Both evaluators** (`expressions.ts`, `Expressions.cs`) and the page checker
     (`PageExpressions`) have `record('Model', key, 'Data source'?)`. Its model, and its data source
     when given, must be written as text (refused when read: "record's model is written as text").
     A key is text or a number (trimmed); none, or an empty one, gives null.
   - **It reads through a reader the host gives:** in the Studio, `NameReader.records`; on the
     server, `Expressions.Evaluate(text, names, RecordReader)` (held for the synchronous run).
     Without one, `record` gives null. Pages give theirs in step 5, workflows in step 6.
   - **What's named:** `recordsIn(text)` (Studio) lists the models and data sources a text's calls
     name, for step 5's save. `Expressions.RecordCalls(text, names, records?)` (server) lists each
     call's model, source and key as far as they can be worked out, for step 6's reads first.
   - **Completion in the page's expression field:** inside `record('`, the models of the Project
     Database and its databases; in the third value, the databases that have the model; after
     `record(…).`, the model's fields. A workflow's `{{ }}` fields get theirs in step 6, with its reads.
   - Tests: 14 shared cases (`ExpressionCases.json`'s `records`: by key, a number key, none, a
     database's, the text rules), `recordsIn` in `npm run test:expressions`, `RecordExpressionTests`
     (the checker's rules, no reader, `RecordCalls` with a second round), `e2e/suggestions.spec.ts`.
5. **`record` in pages.** *Built.*
   - **What a page may read is worked out from the saved page,** not kept apart:
     `PageDataService.RecordsNamed` walks every text of the saved page (or module, or the footer)
     for `record()` calls (`PageExpressions.RecordsIn`). Saving a page, module or footer checks each
     one names a model of the Project Database or of a database ("record reads Robot, and Project
     Database has no model Robot"; a file's source is refused).
   - **The route** `POST …/page-data/record` (`{ page | module | footer, model, source, keys }`,
     at most 100 keys) gives `{ records: { key: { field: value } } }`, a key without a record (or one
     that can't be an id) left out. For a saved page, module or footer (Viewer, with the page's
     groups, model access and File grants as a data item's), only a model it names (403
     otherwise). Without one, the builder's canvas: Builders, in Development.
   - **The page** (`pageRuntime`): `names(from)` gives expressions their names and `records`. A
     record not read yet gives null and is asked for: the calls of one pass go together, a request
     per model, and the expressions reading it are worked out again when it comes. Records are
     kept for the page; a save to the model (`refreshModel`) forgets them. A module asks as the
     module, the footer as the footer; a module's inputs are the page's.
   - **Actions wait:** a handler's values are worked out; if a record is still being read, the
     handler waits for it and works them out again.
   - **The canvas** reads no records (as it has no `page.record`): `record()` gives null there.
   - Tests: `IncludeManyTests` (pages naming a model there isn't, a file's source, an expression
     for a model; a Viewer reading what the page names, refused what it doesn't or without a page; the
     canvas's; 100 keys at most), `e2e/related-records.spec.ts` (a title from `record('Client', …)`,
     a page action waiting for a slower record and passing both to a workflow, one read per record).
6. **`record` in workflows and pipelines.** *Built.*
   - **No pre-read:** a step's code gets `GearsModels` (the server's workflow runs and the
     Worker's pipelines both have it), whose `Fetch(model, key)` is synchronous. So
     `GearsRecords.Reader` reads as the expression is worked out: the model by name, if it's
     stored and in that data source (the third value, matched to its record interface's
     `[DatabaseDataSource]`), the key as the Project Database's 24 hex digits or a database's key
     column's type; the record as its JSON values; null otherwise. Kept for the step.
   - **Every step has one:** where the engine runs a step (`PipelineRuntime`'s items and sets,
     `NodeHost`'s on the server), `Expressions.UseRecords(GearsRecords.ReaderFor(services))`
     holds it for the step's code (an `AsyncLocal`, so it reaches what the step works out after an
     await), and any `Evaluate`, `Render` or `Test` there reads with it. Without the run's models
     (a check), there's none, and `record` gives null. `Expressions.RecordCalls` (step 4's, for a
     pre-read) is gone.
   - **Completion in workflow `{{ }}` fields** (`FlowExpressionInput`): as in pages, from the
     project's data sources (`projectSchema`, read once per project).
   - **Docs:** the functions' descriptions (completion, the AI builder's list) have `record`; the
     AI reference's workflows section shows it.
   - Tests: `GearsModelsTests` (by key on SQLite, kept; null for a key there isn't or can't be, a
     shape, a model there isn't, another data source; a step's reader across an await, then gone),
     `RecordInWorkflowTests` (a workflow's Set step greeting the customer whose key it starts
     with), `e2e/trigger-models.spec.ts` (completion of a model and its fields).
