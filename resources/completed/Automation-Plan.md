# Automation: a plan (draft, 2026-11-17)

Two kinds of automation, built in the Studio on a canvas and run by a .NET worker host that
Gears generates with the app:

- **Pipelines** (bulk, ETL style): a trigger starts a long-running, multi-step process over a
  large amount of data. Work is queued and batched. It can pause for a person to review between
  phases, and every record's state is kept at each step, so a step can be rolled back or run
  again after a correction. This is the work engine of the earlier Migrator framework, rebuilt
  for Gears.
- **Workflows** (n8n style): a trigger runs a few steps for one request or one record, at once.
  There's no queue or batching. Each run keeps a trace of what every step received and returned.
  Workflows run on the Gears server, not in the worker host.

Both log what they do and keep an audit history. This draft replaces Phase 8 of
[Gears-Plan.md](Gears-Plan.md#phase-8-work-engine-and-linear-workflows), and the "visual workflow
builder" item under v2. Decisions D11 and D11a there are revised below. The decisions settled
so far are under [Decisions](#decisions); everything else is a recommendation until the review.

## What there is today

- **The archived work engine** (`archive/src/Ternary.Gears.Core`, about 1,400 lines; the
  `Ternary.Gears.Worker` beside it is a shell). It's the start of a rewrite of the Migrator
  framework:
  - `WorkerBase` is a `BackgroundService`. It reads its steps from configuration
    (`GearsConfiguration.WorkSteps`, filtered by the worker's class name), polls every
    `WorkerIntervalMinutes`, claims up to `DefaultBatchSize` items per step, and runs them
    `MaxLevelConcurrency` at a time.
  - `WorkItem` holds `RecordType` and `RecordId`, not a relation, so the engine doesn't need to
    know the models. A `WorkBatch` groups the items claimed together, with a correlation id.
  - `WorkStep` names a runner (activated by name) and its worker, with `OnSuccessSteps`,
    `OnFailureSteps`, `BreakOnSuccess`/`BreakOnFailure` and `Delay`.
  - `WorkRunner.RunAsync(service, record, context)` returns `Success`, `Skip`, `Cancel`, `Error`
    or `Faulted`. `AddCustomNextSteps<TRunner, TWorker>(record)` queues next steps from code.
  - `ExecutionLog`, `LogRecord` and `ReviewItem` (`PendingApproval`, `PendingReview`,
    `PendingCorrection`, `Hold`, `Resolved`) are the logs.
  - `MigrationStatus` names the phases of a migration: Mapping, Transform, Validation, Import,
    Correction, Verify, each with Ready, InProgress and Review. A commented-out `ISourceMap`
    records a source record's migration status.
  - **Bugs to leave behind.** Carry the ideas over, not the code:
    - `WithOnSuccessStep` adds to the failure list, and `WithOnFailureStep` to the success list.
    - The runner's `WorkResult` is ignored, so an item's status never follows it.
    - `ResolveWorkItemAsync` fetches by the work item's `Id`, not its `RecordId`.
    - A claim reads the items and then marks them Processing, with nothing in between to stop
      another worker reading the same items.
    - `ServiceBase` never stores its configuration.
- **Gears today:**
  - **Models** from the Model Builder, generated as C# in the app's Models library.
  - **External Data Sources:** CSV and XLSX files, live databases (SQL providers, MongoDB,
    LiteDB), and an API stub.
  - **Converters:** a property's conversions, tried in turn and tied to data sources. They're
    generated as C# for the app (`GearsConversions.g.cs`).
  - **Vault:** secrets per environment, encrypted, read in the app through `IGearsVault`.
  - **The app template** (`gears-solution`): Models and Api projects. Gears builds the app and
    runs it as a child process per environment (`AppHostManager`), behind its proxy.
  - **Studio stubs:** Event Triggers (Schema Builder), Web Hooks (API Builder), and a page
    builder that can run scripts in a sandbox.
  - **The `{{ }}` expressions** of the Page Builder, in TypeScript only.
- **On the canvas library:** xyflow's own packages are React Flow and Svelte Flow. For Vue, the
  library is **Vue Flow** (`@vue-flow/core`, MIT). It's a separate project, modelled on React
  Flow, with the same ideas: custom nodes as components, handles, edges, a minimap and controls.
  The plan assumes Vue Flow.

## One engine or two

**Decided: one definition format and one set of nodes, with two ways of running them.**

They differ in how they run, not in what a step is. A "Map Customer to Contact" step or a
"Read from SharePoint" connector should work in both. So they share:
- the canvas and its node catalog;
- node types (runners), their settings forms, connectors, Converters and expressions;
- logging, audit and permissions.

They differ here:

| | Pipeline | Workflow |
|---|---|---|
| Started by | manual, schedule, a page's selected rows, a file arriving, a record change | a webhook, a page button, a record change, a schedule |
| Unit of work | a **work item**: its source record (by type and id, stored in a model table) and its **state**, JSON passed from node to node | a **payload**: JSON passed from step to step in memory |
| Runs on | the worker host, one or more instances | the Gears server |
| Where state lives | the queue tables in the environment's database | the run, in memory, with a trace saved at the end in the Gears database |
| Runs | batched, polled by workers, many at once, for hours or days | at once, one at a time, in seconds |
| A step fails | the item follows the failure branch, or waits to be corrected | the run stops, or follows its error branch |
| Review | gates between phases; items wait for approval | none (a "wait for approval" step later, maybe) |
| History | each item's state after each node, and the links between source and target records | each step's input and output, for a while |
| Replay | rerun items from a node with the state they had there, roll a node back | rerun the whole run with the same input |

## How a pipeline handles data

The approach the pipelines are built around (from the user, 2026-11-17).

**The 80/20 rule.** About 80% of the bulk data should go through without help, and about 20%
will need something; sometimes the share that goes through is higher. A pipeline is built to
move the 80% quickly and to find, hold and fix the rest. Every stage shows how many records
passed, and why the others didn't.

**The stages.** A pipeline usually follows five:
1. **Extract & Analyze**
2. **Organize:** splitting, combining, classifying
3. **Transform & Map**
4. **Correction & Validation**
5. **Import to Target**

On the canvas these are lanes that nodes sit in, with an optional Gate between any two. A new
pipeline starts with the five lanes, empty, and a Builder can rename, remove or add lanes. They
replace the Migrator's `MigrationStatus` phases (Mapping, Transform, Validation, Import,
Correction, Verify).

**The source record: the data as it is.**
- Extract brings the data into the Project Database as a model (a class), even when it's
  stored elsewhere. The pipeline then works from a quick local copy that doesn't depend on the
  source staying up.
- The extracted data stays static. Only the conversions needed to store it accurately (types,
  and usually dates) are applied on the way in. Nothing in the pipeline changes it afterwards.
- These **source models** are ordinary project models, perhaps in their own Category, so the
  Query Builder, pages and the API can see them. A connector can bring its own.
- **Analyze** profiles what was extracted, per property:
  - empty and null counts;
  - distinct values and the most common ones;
  - the formats seen (dates especially);
  - values that failed to convert;
  - lengths and ranges compared with the target.

  It's the first measure of the 80/20.

**The target model: the data as it must end up.** It's known up front, and it informs every
stage after Extract & Analyze. It can be:
- a Project Database model;
- an External Data Source's model (a target system's schema, read live);
- a **shape:** a model in the Model Builder that only describes the final structure, with no
  table or migrations.

Decided 2026-11-17: **shapes are models in the Model Builder.**
- When the target is an external connection, the Builder pulls its structure in as a model, as
  the Model Builder already does from CSV files and databases, or designs a new shape.
- A shape can also be a file's: the pipeline may extract to CSV or another format instead of
  sending the data to a system.
- Gears helps build a shape wherever it can: from the target system's schema, from a sample
  file, or from an API's response. The fallback is the Builder confirming and correcting it in
  the Model Builder.

**States: the data in transit.**
- A work item points to its source record and carries a **state**: the in-transit data as
  JSON, passed from node to node.
- After each node, the item's state is stored and linked to that node in the run. A model or
  class per state isn't needed.
- **Only changes are stored** (decided 2026-11-17), to keep the size manageable:
  - the first state is the source record itself, which is already stored;
  - each node stores a patch: what it changed from the state before (JSON Merge Patch, or
    JSON Patch where a list changed in place);
  - a node that changes the shape, such as Map, stores the whole new state, and so does every
    tenth node, so rebuilding a state never replays a long chain;
  - going back to a point is rebuilding the state there: the nearest whole state, plus the
    patches after it.
- A state has a declared shape: the source model's before the data is mapped, and the target
  model's after. In between it may be a shape of its own, such as the result of a split.
  - Built-in nodes work on the JSON.
  - A C# node type receives it typed, as the model's class or the shape's generated class.
- **A state carries field results** (decided 2026-11-17: inside the state, not as rows of their
  own like the Migrator's `KeywordTypeMap`, which was limited and clunky) beside its values: for each target field, its source,
  its value, a status (OK, Ignored, Needs review) and a message. A record goes through when none
  needs review. Reviews and Analyze count them, so the 80/20 is visible per field.

**Organize.**
- **Split:** one source record becomes several items. A document becomes its pages; a customer
  row becomes a person and an address.
- **Combine:** several become one, such as rows that share an account number.
- **Classify:** sets a category on the state for later nodes to branch on.
- Items keep their parents, so every state can be traced back to its source records.

**Mapping in code and in the Studio.**
- **In code:** the Migrator uses attributes to assign converters, to split and combine
  properties and classes, and to map. Its connectors have mapping attributes that can also
  assign conversions. That's the code-first way, and it's worth keeping.
- **In the Studio:** the same mappings are JSON in `.gears/`.
- **Decided 2026-11-17: the JSON mapping comes first.** The mapping is JSON in `.gears/`,
  built in the Studio, and the code is generated from it. The current attributes (`Db*`,
  `[Key]`, Converters' `[JsonConverter]`) are a good base. New attributes come later, only for
  what those don't cover, such as splitting and combining in code.

## What the Migrator shows

Read 2026-11-17 from `examples/FirstCitizens.Migrator`: Core, the BmoServices implementation,
and the OnBase connector. It's close to its final version. The customer may use and change
BmoServices; the framework and connector code isn't theirs. These are the patterns the plan
has to keep, and what each one changes.

**How work actually flowed.**
- **Most routing was in code, not configuration.** The `WorkSteps` chains in `appsettings.json`
  are nearly all empty (`OnSuccessSteps: []`). Runners queued the next step themselves, with
  `WorkItem.Create<MapDocumentTypeAttributes, OnBaseMapWorker>(set)` or
  `AddCustomNextSteps<TransformKeywordData, OnBaseTransformWorker>(entity)`. So the canvas has to
  be where routing lives, and a node's outputs must be cheap to declare. Otherwise developers
  will route in code again, and the canvas won't show the real path.
- **A work item was often a whole file.** `BmoTsvFileIntake` gets one item for a TSV file,
  parses thousands of rows and saves them itself. `BmoZipFileIntake` works on a folder of
  extracted files. Extract nodes must make the source records and their work items in bulk,
  set-based, rather than one runner looping inside one item.
- **Some steps need the whole set.** `BmoDuplicateCheck` groups every row by `SourceId` to build
  migration sets. That only works once extraction is finished. So Combine and Deduplicate need
  a **barrier**: they wait until every item of the run (or of a stage) has reached them.
- **An item carried on as another record.** `item.Success(nextEntity)` sets `NextEntityId`, and
  the next step works on the migration set instead of the row. Split, Combine and Map do this.
- **Retrying was self-queueing.** On failure most runners re-queue themselves delayed
  (`AddCustomNextSteps<Self, SameWorker>(entity, delay: true)`). Delayed items run again when the
  worker has no other work. That's the engine's retry with backoff, plus "retry when the queue
  is quiet", and it should be a node setting rather than code.
- **Triggers were folder polling and queries.**
  - Workers' `OnBeforeExecute` read the intake folder, stored each file's bytes in the
    database, and moved the file to `.completed`.
  - `JobToQueue` queued the records a SQL query returned.

  These become the File arrived trigger and a Query trigger.
- **The workers matched your stages.** The `WorkerType` enum is Extract, Analyze, Organize,
  Transform, Map, Validate, Import and Custom, so the five lanes fit how the work was really
  split.

**How data was mapped and checked.**
- **Status was kept per field, not just per record.** The OnBase connector makes a map row for
  every source property and target keyword pair (`KeywordTypeMap`). Each row has its source
  value, transformed value, status (Pending, Review needed, Ignore, Validated) and message. A
  record is ready when all its rows are Validated or Ignored. That's the 80/20 at field level,
  and it's what reviewers looked at. So a state carries **field results**, and Reviews show
  them.
- **One property mapped to several targets, and several to one.** `CustomerOrAccountNumber` goes
  to five keyword types; `DocumentEffectiveDate` and `AddedOn` both map to DocDate, in order
  (the first with a value wins). Mappings also used:
  - templates (`"Plan Number: {0}"` into one keyword);
  - fixed values (`AcquisitionCode => "BM"`);
  - a converter per mapping (`OnBaseKeywordType<ConvertedLoanProvider>`).
- **The target's rules came from the target system.** The connector loads OnBase's document
  types, keyword types (data type, maximum length, mask) and which keywords each document type
  requires. A keyword not on the record's document type is ignored; a required one that's
  missing is a review. So a shape's rules can depend on a classification (required *for this
  document type*), and a connector supplies them.
- **Settings were policies.** `IgnoreRequiredKeywords`, `TrimValuesToMaxLength` and
  `DocumentsMustHaveKeywords` decide whether a problem stops the record or is only logged. They
  belong on nodes, as choices per pipeline.
- **Reference data drove classification.** A seed CSV (category, document type, document name,
  OnBase document type) was loaded into crosswalk tables first, and intake classified every row
  by looking it up. Crosswalks are inputs a Builder maintains: models or Datasets, loaded by a
  pipeline of their own, and used by Look up and Classify.
- **Combine picked a primary.** A migration set groups rows by `SourceId`. The first is the
  primary record; the rest are kept as data only (`DataOnly`).
- **Flags on the source record tracked progress** (`Extracted`, `PathVerified`, `SizeVerified`).
  In Gears the source record stays static, so these belong in the state.

**Files, output and verification.**
- **Files were central.** Intake files were stored in the database, zips extracted, each file
  matched to its row by a GUID file name, and checked by path and size. A size mismatch or
  duplicate file raised a review item. So the open question about files is answered: a source
  record has a file property (File Storage), and pipelines need file nodes (unzip, match,
  verify size or hash, move).
- **The output was a file in the target's format.** Validated records became a tagged DIP index
  file in OnBase's format, written per batch, then imported by OnBase. A connector supplies
  output formats like this, and Write file uses them.
- **Import was followed by verification** (`VerifyDocumentImport`), and lineage (`SourceMap`, by
  `SourceId`) kept readiness flags per source: has a document type, a path, keywords. Import to
  Target gets a Verify node, and lineage carries readiness.

**Running it.**
- **Services were installed as Windows services** across machines and registered in the
  database (`RegisteredService`: name, machine, core version, status). Gears needs the same: each
  worker host registers itself and reports a heartbeat, for the Workers page.
- **Test groups** (`ITest`, run from the CLI) tried converters and transforms on samples. In
  the Studio, a node's inspector should be able to try the node on a few real records.

**Not carried over** (issues noticed while reading):
- `WithOnSuccessStep` and `WithOnFailureStep` are swapped here too.
- `BmoDuplicateCheck` queues a work item for the set once per member, so a set of three is
  mapped three times.
- `BmoDateTimeTypeConverter` reads seconds from the hours group.
- `BmoZipFileIntake` adds file sizes from parallel threads without a lock.
- Exceptions used as control flow for "needs review": a review is an outcome, not an error.

## Concepts (for the glossary)

- **Node type:** what a step can do. Built-in ones ship with Gears; a developer writes others as
  C# classes, and a connector brings its own. This is the old `WorkRunner`.
- **Node:** a node type placed on a canvas, with its settings and connections. This is the old
  `WorkStep`.
- **Output:** a node's named exits, drawn as handles: Success and Failure by default, plus any
  the node type declares (`Matched`/`Unmatched`, `Document`/`Folder`). These replace
  `AddCustomNextSteps`: code sends a record to a declared output instead of naming a runner, so
  the canvas can still draw every path.
- **Worker:** a pool that runs some of a pipeline's nodes, with its own concurrency, batch size
  and polling interval. A node is assigned to a worker. A worker host runs one or more workers.
- **Run:** one start of a pipeline or a workflow. It owns its work items, batches, logs and
  reviews. The Migrator had no run; Gears needs one, so a run can be watched, approved, rerun or
  rolled back as a whole.
- **Gate:** a pipeline node where items wait for a person to approve them.
- **Stage:** a lane of a pipeline (Extract & Analyze, Organize, Transform & Map, Correction &
  Validation, Import to Target).
- **Source record / source model:** the data as extracted, stored as a model and never changed.
- **Target model:** what the data must become. It's a project model, an External Data Source's
  model, or a shape.
- **Shape:** a model that only describes a structure, with no table.
- **State:** a work item's in-transit data as JSON, stored after each node.
- **Lineage:** the link from source records to the records imported from them. This is the old
  `ISourceMap`.

### On combining WorkStep and WorkRunner

**Recommended: combine them for the person writing code, and keep them apart in the model.**
A developer writes one class: its settings, its outputs and its `RunAsync`. That class is the
node type. A node is an instance of it on the canvas, with values for those settings. That
split is what lets one node type appear twice in a pipeline with different settings, and it's
the split every canvas tool has.

```csharp
[NodeType("Split PDF", Category = "Documents", Description = "One record per page.")]
[Outputs("Page", "Skipped")]
public sealed class SplitPdf : RecordNode<ScannedDocument, SplitPdf.Settings>
{
    public sealed class Settings
    {
        [Display(Name = "Minimum pages")] public int MinimumPages { get; set; } = 2;
        [VaultSecret] public string? OcrApiKey { get; set; }   // the name of a Vault secret
    }

    public override async Task<NodeResult> RunAsync(ScannedDocument doc, NodeContext context)
    {
        if (doc.PageCount < Settings.MinimumPages) return Output("Skipped");
        foreach (var page in await Pages(doc, context))
            context.Emit(page, "Page");                         // a new work item per page, each with its own state
        return Success();
    }
}
```

## Where things live

**Decided: definitions in git, run state in the environment's database.** This revises
D11a, which kept numbered versions in the Gears database. Since D11a, pages, modules and
`.gears/api.json` all moved to the repository and are promoted with the commit, so automations
should too:

- **`.gears/pipelines/{name}.json` and `.gears/workflows/{name}.json`:** nodes, settings,
  connections and worker assignments. They're saved from the Studio (or written by hand) and
  promoted with the commit, as pages are. Promote refuses a definition that uses a node type the
  commit doesn't have.
- **`.gears/workers.json`:** the workers and what they're for.
- **Per environment, not in git:**
  - each worker's concurrency, batch size, number of instances and whether it runs;
  - whether triggers are on. A schedule shouldn't fire in Development because it fires in
    Production.
- **The environment's database** holds the queue and history, in Gears-owned tables beside
  `gears_vault`:

  | Table | Holds |
  |---|---|
  | `gears_run` | the pipeline or workflow, the commit, who or what started it, status, counts |
  | `gears_work_item` | run, node, source record type and id, current state, status, attempt, lease (owner, until), parent items |
  | `gears_work_batch` | the items a worker claimed together, timings |
  | `gears_state` | item, node, shape, whole or patch, the JSON (compressed), a hash |
  | `gears_profile` | run, source model, property, Analyze's counts and samples |
  | `gears_lineage` | run, source type and id, target type and id |
  | `gears_review` | item or batch, gate, status, reviewer, note |
  | `gears_run_log` | log lines with level, node, item and correlation id |

- **The Gears database** holds workflows' runs and traces (`WorkflowRun`, `WorkflowTrace`: each
  step's input, output, time and error), by project and environment, since the server runs them.
- **Appsettings** keep only what the host needs to start: the database, the vault key, and
  which workers this instance runs. The Migrator configured steps in `appsettings.json`; here the
  Studio does, and the host reads the definitions it was built with.

## The worker host

- **A third project in the template:** `GearsApp.Worker`, optional, like the Application
  (Gears-Features: "Domain and API always; Worker and Application optional"). It references the
  Models library and `Ternary.Gears.Core` (the engine, which replaced D20's
  `Ternary.Gears.Runtime` on 2026-11-19), and any connector packages.
- **Revised 2026-11-19:** Gears generates and builds the Worker in the background; a Builder
  doesn't edit it. A developer's node types live in a node project of their own and are pushed
  with the CLI (see [Revised 2026-11-19](#revised-2026-11-19-the-engine-in-core-and-node-projects)).
- **It runs pipelines only.** Its workers are hosted services. Workflows run on the Gears server
  (see [Workflows on the server](#workflows-on-the-server)).
- **Gears starts it per environment** with `AppHostManager`, as it starts the API, with the same
  logs page. A Builder can also deploy it elsewhere and run several instances, each told which
  workers to run (`Gears:Workers=Extract,Load`). This is how the Migrator's services split the
  work.
- **Node types are found on build.** The server inspects the built Worker assembly and its
  connector packages for node types, and records each one's name, category, settings (from the
  settings class, as for model forms) and outputs. That's the canvas's palette. `gears runners
  list` becomes `gears nodes list`.
- **It reads the Vault, the Converters and the data sources** the API reads: the same generated
  code, the same `IGearsVault`.

## Workflows on the server

Decided 2026-11-17: the Gears server runs workflows itself. A workflow starts at once, without
a host to start or wake, and web hooks already arrive at the server.
- **The executor** lives in Gears Core, beside the Converters engine, and shares the node
  definitions, expression evaluator and trace format with the runtime.
- **Data:** a workflow reads and writes the environment's models through the environment's
  connection, as the Query Builder and page data do. It reads the environment's Vault and
  External Data Sources the same way. Converters apply with the Gears Core engine.
- **Limits:** each run has a time limit and a cap on steps, set per project (like
  `scriptSeconds`), so one workflow can't hold the server. Runs share a bounded queue per
  project; when it's full, a trigger gets 429.
- **Which node types a workflow can use:**
  - the built-in nodes;
  - Script (Jint, sandboxed);
  - connectors that ship with Gears.
- **A developer's own C# node types don't run on the server,** because the server doesn't load
  a project's code. To use one, a workflow hands off to the worker host. A "Run in worker" node
  queues the payload as a work item, and the workflow ends or waits for the result. Which of
  those it does is open (see below).

## The engine (in `Ternary.Gears.Core`)

The Migrator's model, with the refinements that ROADMAP Phase 4 listed:
- **Claims with leases.** A worker claims a batch with a lease. It uses `FOR UPDATE SKIP LOCKED`
  on PostgreSQL and MySQL, `READPAST` on SQL Server, and a version check elsewhere. It renews
  the lease while working. An expired lease means the worker died, and the items go back to the
  queue. Two workers never hold the same item.
- **Retries with backoff** per node: how many attempts, and how long between them. Then the item
  follows Failure.
- **Statuses follow the node's result.** Success, Failure or a named output queues the next nodes
  along that connection. When no connection leaves an output, the item ends there.
- **Delayed items** (the old `Delay`): an item waits until a time, or until the queue is empty.
- **Per item or per set.** Most nodes run once per item. A node can instead take a batch at
  once (bulk Extract, bulk Import), or wait at a **barrier** until every item of the run or
  stage has arrived (Combine, Deduplicate, Analyze).
- **Hand-off.** A node can finish an item as another record (a combined set, a mapped target),
  as `Success(nextEntity)` did, and emit new items to any of its outputs.
- **Worker hosts register themselves:** machine, version, workers, last heartbeat. That's the
  Workers page, as `RegisteredService` was.
- **Cancel** a run, a node or an item. Running items finish their current node.
- **Idempotent writes.** Lineage tells a write node whether the target record exists already, so
  rerunning an item updates rather than duplicates.
- **Metrics** per node: queued, running, done, failed, waiting for review, items a minute.
- **States** are stored after every node as patches, compressed. A node that changes nothing
  stores nothing. A node can be set not to keep them, and they're deleted after a retention
  period set per pipeline.
- **Runners from DI,** not by name lookup.
- **Providers:** the queue works on every provider the project database can use. PostgreSQL and
  SQL Server get tested at 100k items and more.

## Built-in nodes

| Group | Nodes |
|---|---|
| Triggers | Manual, Schedule, Page action (selected rows), Record changed, File arrived, Query (the records a query returns), Web hook |
| Read | Query a model (the Query Builder's filters), External Data Source (file, database, API), Read file |
| Extract & Analyze | Extract (into a source model, with type conversions, in bulk), Analyze (profile), Unzip, Match files, Verify file (size or hash), Move file |
| Organize | Split, Combine (by a key, with a primary), Classify (by a crosswalk or a rule), Filter, Deduplicate |
| Transform & Map | **Map** (to the target, with Converters), Set values, Look up |
| Correction & Validation | Validate (against the target model's rules), Correct (a Gate with a form for the failing values) |
| Import | Import to a model (create, update or upsert, by lineage or a key), Write to an External Data Source, Write file (CSV, JSON, or a connector's format), Verify (the target has it) |
| Flow | Branch (if or switch), Merge, Wait, **Gate** (review), Run another pipeline |
| Code | Script (JavaScript, sandboxed), and the developer's own node types |
| Out | HTTP request, Notify, Email, Respond (a workflow's reply to its web hook) |

**The Map node** is the conversion node:
- It reads a state shaped like the source (or a shape from Organize) and gives a state shaped
  like the target model. Nothing is written until Import.
- It shows the target's properties in a grid. Each is filled from:
  - a source property (matched by name to start with);
  - several source properties in order, the first with a value winning;
  - a template (`Plan Number: {0}`);
  - a fixed value or an expression.

  One source property can fill several targets.
- A target field that doesn't apply to the record (a keyword not on its document type) is
  Ignored, not failed. Policies such as "trim to the maximum length" or "a missing required
  value only warns" are set on the node.
- Each property uses its Converters for that data source, so a property's conversions are set
  once, on the model, and used everywhere. A mapping may name a different Converter for itself.
- It writes a field result for every target field.
- A property that converts to nothing is reported on the item, which can stop at a Gate for
  correction.
- It's generated as C# with the Converters (as `GearsConversions.g.cs` is), so a million rows
  don't run through an interpreter.
- Import records the lineage.

**Expressions and scripts** on the server:
- Node settings take the same `{{ }}` expressions as pages, so the language needs a C#
  evaluator, tested against the TypeScript one with shared cases.
- Script nodes run JavaScript in Jint (pure .NET) with time and memory limits, and an API like
  the pages' `gears` object (`get`, `set`, `log`, `emit`).
- Heavy work belongs in C# node types.

## Connectors

A connector is a NuGet package that the Worker project references. It's how FileNet,
SharePoint and OnBase work moves over. It holds:
- **Node types**, such as "Read SharePoint list" or "Export OnBase documents", which appear in the
  palette under the connector's name.
- **Models and a data source**, if it keeps its own tables. Its record interface gets its own
  database context, as `gears_vault` does, so it doesn't mix with the project's models. This
  replaces adding the connector's `DbContext` into the implementation's.
- **Connection settings**, declared as a class and filled in the Studio. Secrets are Vault
  names, never values.
- **An External Data Source kind**, optionally, so its data can also be read by the Query
  Builder and pages.

Connectors are found on build, as node types are (an assembly attribute,
`[assembly: GearsConnector]`). A `gears-connector` template and `gears new connector` start one.
The built-in sources (CSV, XLSX, the database providers, REST) are connectors themselves, which
proves the design.

## Authentication

Automations authenticate in both directions. External connections that use REST APIs aren't
built yet, so this is designed here for them as well.

**Gears calling other systems (credentials).**
- **A credential** is a named, typed entry in the environment's Vault. It can hold several
  secrets, and each environment holds its own values.
- **Nodes and External Data Sources pick a credential by name.** A definition in git never
  holds a value.
- **Kinds:**

  | Kind | What it holds | Notes |
  |---|---|---|
  | API key | the key; where it goes (a header or the query) and under what name | |
  | Basic | user name and password | |
  | Bearer token | a fixed token | |
  | OAuth 2 client credentials | client id and secret, token URL, scopes | the token is fetched and cached until it expires |
  | OAuth 2 authorization code | client id and secret, the authorize and token URLs, scopes | a person connects an account in the Studio |
  | Custom | settings declared by a connector's class | for systems with their own scheme, such as FileNet or OnBase |

- **The authorization code flow** needs a redirect address on the Gears server
  (`/oauth/callback`). The Studio's "Connect" button opens the system's sign-in page, and the
  token and refresh token that come back are stored in the Vault.
- **Service and personal credentials** (decided 2026-11-17). Both are allowed; service ones are
  preferred and recommended:
  - **A service credential** belongs to the environment: a system account, an app registration
    or an API key. Automations should use these, so they don't depend on one person.
  - **A personal credential** is a person's own connected account, for systems that only allow
    that, or for data only that person may see. It belongs to that person and that environment,
    and others can use it but not see it.
  - When a Builder picks a personal credential, the Studio says why a service one is better.
    The run's audit shows whose account was used.
  - When its owner leaves the project, or their connection expires, the nodes using it are
    flagged, and the pipeline's checks warn before a run.
- **Tokens are refreshed in one place,** so the server (workflows) and the worker host
  (pipelines) don't both refresh one token and invalidate each other's.
- **Every use is logged** against the run, without the value.

**Other systems calling Gears (triggers).**
- A web hook trigger has its own address per environment, and one of these checks:
  - **a secret in the address or a header**, compared in constant time;
  - **a signature** (HMAC of the body with a shared secret), the scheme GitHub- and Stripe-style
    senders use, with the header and algorithm set per trigger;
  - **an Api Key** (an API Builder service key).
- A request that fails its check gets 401, and is logged without its body.
- *Later:* allowed IP ranges, and replay protection by timestamp.

## Node templates

Connectors to well-known systems shouldn't each need C#. As n8n does with its declarative
nodes, a **node template** describes a REST service as JSON:
- the base address, and the credential kind it takes;
- **resources and operations** (Contact: Get, Create, Update, Search). For each:
  - its method and path;
  - its parameters, which become fields in the node's inspector;
  - how the state becomes the request body;
  - how the response becomes the state.
- **pagination** (page number, offset, cursor or link header) and **rate limits** (requests a
  second, and honoring `Retry-After`).

A generic HTTP node type runs any template, so:
- **a templated connector runs in both places.** It runs on the server in workflows and in the
  worker host in pipelines, because no project code is involved. That's the gap a developer's
  C# node type leaves in workflows (see [Workflows on the server](#workflows-on-the-server)).
- **the API External Data Source kind (now a stub) is built on it.** A data source is a
  template's read operations, so the Query Builder and pages read the same service.
- **an operation's response can become a shape** in the Model Builder.

Where templates come from:
- Gears ships a library of templates for well-known systems.
- A project can add its own, in `.gears/connectors/{name}.json`.
- A `gears-node` template and `gears new node` start one.
- A system that needs code (FileNet, OnBase) is still a C# connector package.

## The Studio

- **A menu group, Automation:** Pipelines, Workflows, Workers, Runs and Reviews. Event Triggers
  moves here from the Schema Builder.
- **The canvas** (Vue Flow, in the Studio rather than Gears UI to start with):
  - a palette of node types by group and connector, with a search;
  - nodes drawn with their outputs as handles;
  - an inspector built from the node type's settings, with the Monaco editor for expressions
    and scripts;
  - automatic layout (elkjs), and checks as you build: an unconnected output, a missing setting,
    a node type the build no longer has;
  - read-only in environments other than Development, showing that environment's counts on
    each node.
- **A run** draws on the same canvas: counts per node, live, with errors and waiting items
  marked. Opening a node lists its items.
- **An item** shows its source record, its path through the nodes, its state at each one with
  what changed, its logs and its lineage. From there: retry, send to a node, or roll back to
  before a node.
- **Analyze's profile** of each source model, with the values that need attention.
- **Reviews:** items waiting at a Gate, with the reason, a sample, and the values to correct.
  Approve or reject one item, a selection or the whole gate, or send items to the correction
  branch. Who did what is recorded.
- **Workflows' runs:** the list of runs, and one run's trace, as in n8n: each step's input and
  output.

## Audit, rollback and rerun

- **Audit:** who started, cancelled, approved, retried or rolled back what, and when, against the
  run. The same events go to the environment's History.
- **Rerun from a node:** for a run, a node, or chosen items. The items go back to that node with
  the state they had there. Nodes after it run again.
- **Roll back a node:** the items return to the state they had before it. The source records
  never change, so there's nothing to restore in them.
- **Roll back an import:** records it made in Gears-owned targets (by lineage) are deleted, and
  records it updated get their earlier values back.
  - An external target can't be rolled back by Gears (decided 2026-11-17). A write node to one
    may declare an undo node, run on rollback. It's off unless set.
- **Retention:** states and workflow traces are deleted after the time each pipeline or
  workflow keeps them. Run summaries and the audit stay.

## Phases

Each phase has steps with a review after each, as before. Pipelines come first, because they
carry the Migrator work. Workflows reuse almost everything by Phase A7.

### A1: Engine

`Ternary.Gears.Runtime` with the tables, claims and leases, runs, node results and outputs,
retries, states with field results, lineage, per-set nodes and barriers, hand-off, worker
host registration, and the node type SDK (`RecordNode<TRecord, TSettings>`, typed states). No
Studio.

The test is the BMO shape rebuilt as code node types: a TSV extracted into three source models,
combined into sets by `SourceId`, field-mapped to a document with keywords, with required
fields per document type, and written as a file. It uses generated data, not the client's.

**Exit:** a pipeline defined in a test, with code node types, processes 100k records on PostgreSQL
and on SQL Server. Two hosts never claim the same item, and a killed host's items are resumed.

**Where the work tables come from.** A generated app references only its own provider
(`Ternary.Data.PgSql`, by the template's `GearsProvider` placeholder), and Ternary.Data finds a
record interface's data sources only in that interface's assembly. So the Runtime can't carry a
data source per provider, as Gears Core does. Instead:
- the Runtime defines the engine against a storage interface, `IWorkStore`;
- a Gears-owned file in the Worker project (`GearsWork.cs`, as `GearsVault.cs` is in the API)
  declares the work records' interface and binds them to the app's provider;
- the claim is the same on every relational provider: a conditional update (see step 2). It
  was going to be a query per provider (`SKIP LOCKED`, `READPAST`); those can still come as an
  optimization if step 4's numbers ask for one.

**Steps** (a review after each):
1. **The model and SDK, in memory.**
   - Pipeline definitions (JSON) and their checks.
   - The node type SDK: `[NodeType]`, `[Outputs]`, `Node<TSettings>`,
     `RecordNode<TRecord, TSettings>`, results and outputs, and discovery.
   - States as JSON, with field results, stored as merge patches with whole states where needed.
   - `IWorkStore`, with an in-memory store.
   - The worker loop: claims with leases, retries with backoff, routing by output, emitting new
     items.
   - Unit tests.

   *Built 2026-11-17, awaiting review:* `src/Ternary.Gears.Runtime` (namespace
   `Ternary.Gears.Pipelines`) and `tests/Ternary.Gears.Runtime.Tests` (15 tests). Since
   2026-11-19 these are `src/Ternary.Gears.Core/Pipelines` and `tests/Ternary.Gears.Pipelines.Tests`.
   - Each hop to another node is a new work item whose parent is the one before, so an item's
     path is its chain of parents.
   - Each item stores what its node changed, as a merge patch over the state it was given.
   - Retries apply to exceptions only: an explicit Failure is a decision, and isn't retried.
   - A value set to null is the same as a missing one, because merge patches use null to remove.
2. **The database store.** Work records on Ternary.Data, `GearsWork.cs` for the template, and the
   claim per provider. Tested on SQLite, PostgreSQL and SQL Server, with two workers racing.

   *Built 2026-11-17, awaiting review:* `DatabaseWorkStore` and the record bases
   (`WorkRunRecord`, `WorkItemRecord`, `WorkStateRecord`); 15 store tests on each of the three
   providers (30 tests in all, with step 1's).
   - **A claim is a conditional update,** the same SQL shape on every relational provider. The
     oldest queued items are read, then set Running for this owner only where they're still
     Queued. Each row goes to one worker, and a worker reads back only what it got. Racing
     workers each claim fewer; none claims twice.
   - **A completion** updates the item only while its owner still holds it, and adds the new
     items and states in the same transaction.
   - **The tables:** `gears_work_run`, `gears_work_item` and `gears_work_state`. Records refer to
     each other by Guid, never by navigation. `WorkTables.EnsureCreated()` adds any that are
     missing.
   - **Relational providers only for now:** MongoDB and LiteDB get a clear error. Their store
     comes later.
   - **`GearsWork.cs` goes into the template in A2,** with the Worker project. The tests declare
     the same records and data sources themselves.
3. **The rest of the engine.**
   - Per-set nodes and barriers, and hand-off to another record.
   - Lineage, delayed items, cancel, and running counts per node and field.
   - Worker host registration.

   *Built 2026-11-17, awaiting review:* 58 tests, run on memory, SQLite, PostgreSQL and SQL
   Server.
   - **Sets:** `SetNode<TSettings>` takes several items at once. With `Gather = Batch` it gets
     each claimed batch (a bulk import). With `Gather = Run` it's a barrier: it waits until no
     item of the run is queued, running or delayed at any node before it, then takes all the
     run's items there. It sets each item's result, and `Emit(state, from)` makes a combined
     item. Items that reach a barrier later (from a review) run as a set of their own.
   - **Hand-off and lineage:** `HandOff(target)` carries an item on as another record, and
     `RecordImport(target)` records where it was written. Combine, hand-off and import links
     are kept in `gears_work_lineage`. `PreviousImportsAsync()` finds where a source record
     went in earlier runs, so a rerun can update rather than duplicate.
   - **Waits:** `Wait(after)` returns an item to the queue on the same try. With a time it
     waits that long; without one it's Delayed until its node has nothing else queued, as the
     Migrator's delayed items were. `Retry.WhenQuiet` makes retries wait the same way.
   - **Cancel:** a run, a node or an item. What's queued or delayed is cancelled; what's
     running finishes its node, and its next items are cancelled. A run with nothing left to
     do is marked Completed.
   - **Counts:** by node and status from the items themselves, and by node, field and status
     in `gears_work_count`. Each worker keeps its own count rows, so workers never write the
     same one, and a run's total is their sum.
   - **Saving in groups:** workers save finished items `SaveEvery` (100) at a time, in one
     transaction with what they made and their counts. An item whose lease was lost is left
     out, counts included.
   - **Worker registration:** each cycle heartbeats to `gears_work_host` (owner, worker,
     machine, process, version, last seen).
4. **The exit test.** The BMO-shaped pipeline at 100k records on PostgreSQL and SQL Server, with
   a host killed mid-run.

   *Built 2026-11-17, awaiting review; the exit test passes.* `BmoScaleTests` (61 tests in all).
   - **The test:** generated TSV files of commercial loans, retail loans and retail deposits
     (about 20% of documents scanned twice; 1% unknown forms, 3% missing accounts, 2%
     missing loan numbers, 2% bad dates).
     - The data is extracted, then combined into sets by `SourceId` (a barrier; the primary is
       the earliest row).
     - Each set is mapped to a DIP document with keywords required by document type, with
       field results, then written as tagged DIP files.
     - Two workers run it, while a third host claims 200 items at Map and dies.
     - It checks every count, field count, lineage link and written document, and that each
       document was mapped and written once.
     - `GEARS_PIPELINE_ROWS` sets the size: 3,000 by default, so every test run includes it.
   - **100,000 rows** (83,292 documents, 5,591 for review), on this machine:

     | | PostgreSQL (container) | SQL Server (LocalDB) |
     |---|---|---|
     | End to end | 266 s (375 rows/s) | 638 s (157 rows/s) |
     | Extract (200k rows written) | 45 s | 59 s |
     | Combine (the 100k set; 266k rows written) | 87 s | 124 s |
     | Map and Write (83k documents) | 118 s | 424 s |

   - **What the runs changed:**
     - **Reading states** is batched for a claimed batch, a level of parents at a time.
     - **Saving:** items that finished alike (a set) are updated 500 at a time. The rest are
       read and saved together, their row versions guarding them, falling back to one
       update each.
     - **Large inserts** go in chunks.
     - **A set's emissions** are looked up by item: the first version compared every item with
       every emission, which took 17 minutes at 100k.
     - **A barrier claims under a per-run lock**, so two workers never split a set.
     - **Failed saves are retried** (deadlocks, timeouts) up to three times.
     - **Stopping:** a driver's own "cancelled" error isn't logged as a failure.
   - **What a Worker project's `GearsWork.cs` must set** on the work data source:
     `MaxBatchSize = 1000` (Ternary.Data's default is 42: four times slower) and
     `ExecutionTimeout = 300`.
   - **SQL Server needs care:** its readers wait for writers' locks, which PostgreSQL's don't.
     - Claims and waiting-run lookups use `READPAST`.
     - `WorkTables.EnsureCreated()` turns off lock escalation on the work tables, so a large
       save doesn't lock a whole table.
     - Counts still wait, since a barrier mustn't miss an item.
     - Even so, at 100k a few work cycles were deadlock victims. They're retried on the next
       poll and lose nothing, but they slow the Map stage.
     - **Next for SQL Server:** a one-statement claim, `UPDATE TOP (n) … WITH (READPAST,
       UPDLOCK, ROWLOCK) OUTPUT inserted.*`. It's also worth trying `READ_COMMITTED_SNAPSHOT`
       on the project database.
   - **Not needed:** `SKIP LOCKED` on PostgreSQL. Claims never showed up in the timings.
   - **Where the time goes:** inserts through EF, at about 3,500–5,000 rows a second. A
     provider's bulk copy (PostgreSQL `COPY`, `SqlBulkCopy`) is the next step if a migration
     needs more.
   - **Nodes run at least once.** If a worker loses an item (its host died, or its lease ran
     out while blocked), the item is run again. So node types that write outside Gears must
     be idempotent, as Import is through lineage.

### A2: Worker host and discovery

- The `GearsApp.Worker` template, and the Worker as an optional part of a project.
- Gears builds and runs it per environment, with its logs.
- Node types found on build, and `gears nodes list`.
- Per-environment worker settings on the Environment pages.

**Exit:** a developer pushes two node types, and a pipeline written as JSON in `.gears/pipelines`
runs them in Development.

**How Gears reaches the worker host.** As the API host has `gears-db` commands that Gears runs
(`dotnet run -- gears-db create`), the Worker has `gears-work` commands:
- `describe`: the node types it was built with, and its pipelines' checks;
- `start`: starts a run;
- `status`: a run's counts;
- `drain`: runs until there's nothing to do (for the CLI and tests).

Gears, the CLI and tests all use them. So the server needs no copy of the work tables yet;
the Studio's Runs pages (A5) will read them directly.

**Steps** (a review after each):
1. **The Worker in the template.**
   - `src/GearsApp.Worker`, added to a project only when it wants one. Its files:
     - `Program.cs`, the developer's;
     - `GearsWorker.cs`: the host and the `gears-work` commands;
     - `GearsWork.cs`: the work records and their registration, with `MaxBatchSize` 1000 and
       `ExecutionTimeout` 300;
     - `GearsWork.Data.cs`: the data source for the project's provider, written by Gears as
       `GearsVault.Data.cs` is.
   - The Worker reads `.gears/pipelines/*.json`, copied into its build output, and registers
     the project's models so node types can use them.
   - `Ternary.Gears.Runtime` goes into the local package feed (`pack-local.ps1`) at the
     Ternary.Data version.
   - **Test:** a generated project with two node types and a pipeline builds; `describe` lists
     them; `start`, `drain` and `status` run it to Completed.

   *Built 2026-11-17, awaiting review:* the template's `src/GearsApp.Worker`,
   `WorkerProject` (`Add`, `Refresh`), `ProviderDataFile` (the vault's data file now uses it,
   byte for byte as before) and `WorkerProjectTests`.
   - **New projects:** made without the Worker. `RefreshInfrastructure` refreshes a Worker's
     Gears-owned files when there is one.
   - **Packages:** `UpdatePackages` moves `Ternary.Gears.Runtime` with Ternary.Data, and
     `pack-local.ps1` packs it.
   - **Node types** are found in the Worker's own assembly, and in any DLL beside it that
     references the runtime: connector packages.
   - **Pipelines with errors don't run:** the host logs them, and `describe` lists their issues.
2. **Gears hosts it.**
   - Adding a Worker to a project (a Settings switch). `RefreshInfrastructure` keeps its
     Gears-owned files current.
   - Gears builds and runs it per environment beside the API, with its logs, start and stop,
     and the vault key and connection strings.
   - Per-environment worker settings: which workers run, their concurrency and batch size.

   *Built 2026-11-17, awaiting review:* `ProjectWorkers`, the `HostedPart` in `AppHostManager`,
   `WorkerEndpoints`, the Studio's `WorkerCard` and the Settings row, and `WorkerHostingTests`.
   - **Adding a Worker:** Settings › Options › **Add a Worker** (Builders). It commits the Worker
     project to Development, which has it at once (no database change). There's no removing it
     yet.
   - **One manager for both:** `AppHostManager` runs both parts per environment, keyed by part.
     They share the build, copies, logs, start and stop, restarts on a new commit, resuming
     with Gears, and the vault key and connection strings. Pausing for a database recreate
     stops both.
     - The Worker has no port or host key. It's ready when its host logs "Application
       started".
     - Its copies are in `hosts/{project}/{environment}-worker`, and whether it's wanted is
       kept in `worker.json`.
   - **Workers' settings per environment** (`gears_worker_settings`): on or off, items at once
     (1–256) and claimed at once (1–100,000). The workers are the ones the pipelines at the
     environment's commit name, and settings apply when the Worker next starts.
   - **The Environment page's Worker card:** status, start, restart and stop, the pipelines,
     the workers' settings table, and the Worker's output.
   - **Quieter logs:** the Worker logs EF at Warning and above, since its polling would fill
     the output.
3. **Discovery and the exit.**
   - The node catalog read on build (`describe`), kept by commit.
   - An API for it, and `gears nodes list`.
   - Pipelines in `.gears/pipelines` checked on save and promote: promote refuses an unknown
     node type.
   - Starting a run and reading its status through the server.
   - **Exit test:** through the server, a project with two pushed node types and a pipeline in
     `.gears/pipelines` runs to Completed in Development.

   *Built 2026-11-17, awaiting review; the A2 exit test passes* (`PipelineRunTests`).
   - **The catalog** (`gears_node_catalogs`, `NodeCatalogs`): a commit's node types and
     pipelines' checks, as its Worker's `gears-work describe` printed them. It's described when
     Gears builds the Worker: starting it, promoting it, or on a refresh (`POST
     /projects/{id}/nodes/refresh`, which builds the head of Development).
     `GET /projects/{id}/nodes?environment=` gives an environment's commit's catalog.
   - **`gears nodes list [-e environment] [--refresh]`:** the node types (key, name, category,
     outputs, what they take, settings, assembly), the pipelines, and their errors. It exits 1
     when there are errors.
   - **Promotion refuses** a commit with pipelines but no Worker, or with a pipeline that can't
     run with its node types (an unknown type, a missing output, settings that don't fit). The
     preview and the promotion both check, and the log names each problem.
   - **Runs through the server:**
     - `POST /environments/{kind}/runs` (Builders) starts a run: a pipeline, the values its
       first item starts with, an entry node, and a source record.
     - `GET .../runs/{id}` gives its status and counts by node and field.
     - Both run the Worker's `start` and `status` commands with the running Worker's build and
       configuration, so a run needs the Worker running.
   - **Workers poll every 5 seconds by default** (it was a minute), so a new run starts within
     seconds.
   - **The exit test** clones with the CLI and pushes two node types and a pipeline (`gears
     push`), then:
     - lists them (`gears nodes list --refresh`);
     - runs the pipeline to Completed, with its counts and field counts;
     - pushes a pipeline using a node type the code doesn't have, and sees promotion to
       Testing refuse it.

### A3: The canvas

- The Automation group.
- Pipelines on Vue Flow: the palette, inspector, checks and layout.
- Saving to `.gears/pipelines`, promoting, and the read-only view in other environments.

**Exit:** a Builder draws, saves and promotes the A2 pipeline without touching JSON.

**Steps** (a review after each):
1. **Pipelines on the server.** List, read, save (renaming when the name changes) and delete
   the pipelines in `.gears/pipelines`, each a commit to Development (no build, as pages). Read
   at another environment's commit. Checked against the node catalog; an unsaved check for the
   canvas.

   *Built 2026-11-17, awaiting review:* `PipelineService`, `PipelineEndpoints`
   (`/projects/{id}/pipelines`, `…/{name}`, `…/check`) and `PipelineEndpointTests`.
   - **What refuses a save:** a pipeline that's broken as a file. That means a name that
     can't be a file (letters, digits, `-` and `_`, up to 64), no nodes, a duplicate or bad
     node id, a node with no type, a connection to a node that isn't there, a name already
     taken, or retry settings out of range.
   - **What's reported but saved:** node types the catalog doesn't have, and outputs they
     lack. These issues carry a code (`node-type`, `output`). The catalog may be older than
     the code, and promotion refuses a pipeline that can't run.
   - **The catalog without a build:** on Development, `GET /nodes` falls back to the last
     described catalog (`builtAt` names its commit), since saving a pipeline moves
     Development past the last build.
   - **In the Runtime:** `PipelineChecks` checks against a lookup of node types (the
     catalog's) as well as loaded types. `PipelineChecks.IsName` is the name rule.
   - **A flaky scale test, fixed:** the BMO scale test could wait half an hour when the live
     workers took every Map item before the dying host could. Map now has its own worker,
     started after the dying host has its items, and the waits scale with the row count.
2. **The canvas.**
   - The Automation menu group: Pipelines; Workflows, Runs and Reviews as stubs for now.
   - The pipelines list.
   - The canvas on Vue Flow:
     - lanes for the stages;
     - a palette from the catalog;
     - nodes with their outputs as handles, and drawing connections;
     - an inspector from the node type's settings, plus the node's worker, stage and retry;
     - save, rename and delete;
     - read-only in other environments.

   *Built 2026-11-17, awaiting review:* `PipelinesPanel.vue` and `components/pipelines/`
   (`PipelineCanvas`, `PipelineNodeCard`, `PipelineInspector`), on `@vue-flow/core` 1.48.2 with
   its background and controls.
   - **Layout:** the stages are lanes of a fixed width. A node sits where it was put
     (`NodeDefinition.Position`, saved only once it's moved or dropped; the engine ignores it),
     otherwise next in its lane. Dragging a node into another lane changes its stage.
   - **Editing:** drag a node type from the palette, or click it to add it to the selected
     node's lane. Connect an output's handle to a node; Delete removes the selected node or
     connection. Renaming a node's id moves its connections with it.
   - **The palette** comes from the catalog. Before the Worker is built, a node is added by its
     type's key, and its settings are edited as JSON.
   - **The inspector** shows the catalog's settings as a form (text, number, switch, date,
     JSON), plus the node's stage, worker and retries. With nothing selected it shows the
     pipeline's name, description and stages (add, rename, reorder, and remove when empty).
   - **Problems:** issues from the last read or save mark their nodes and connections. A
     refused save runs the check to show why.
   - **Read-only** in other environments and for non-Builders. Narrow screens stack the
     canvas over the inspector.
   - **Known:** on phones the top bar crowds when a builder puts Save in it. The Model Builder
     and Navigation Builder do the same; it isn't new.
3. **Building it well, and the exit.** Automatic layout, the checks shown as you build,
   keyboard and dark mode, and the exit test: draw the A2 pipeline, save it, run it, promote
   it.

   *Built 2026-11-17, awaiting review; the A3 exit passes.*
   - **Layout:** `arrange` in `components/pipelines/layout.ts`.
     - Nodes go lane by lane, in the order items reach them, each level with the nodes that
       feed it where there's room.
     - Nodes without a position (such as a pipeline pushed from code) are laid out this way.
     - **Tidy up** lays every node out again.
     - Positions keep to the canvas's 8-pixel grid, so what's saved is what's drawn.
   - **Checks while drawing:** on Development, the pipeline is checked half a second after it
     changes. The problem count opens a list, and each problem selects and shows its node.
   - **Keys:**
     - Ctrl+S saves.
     - Ctrl+Z undoes; Ctrl+Shift+Z or Ctrl+Y redoes. These work outside text fields, keep up to
       100 snapshots, and reset when another pipeline opens.
     - Arrow keys move the selected node (Shift for bigger steps).
     - Escape lets go of the selected node; Delete removes it.
   - **Stages:** a pipeline with no stages (one pushed from code) gets a **Use the five stages**
     button.
   - **Fixed along the way:**
     - Starting a new pipeline while the list was still loading lost it.
     - Clicking a node sometimes didn't select it. Vue Flow let go of it when the nodes were
       drawn again, so selection now follows the click, and the pane or Escape lets go.
   - **The exit** (a Playwright run against a server of its own):
     1. The A2 node types are in the working tree, as a push would bring them.
     2. A Builder draws `greetings` in the Studio: a new pipeline, two node types dropped into
        Organize and Transform & Map, connected by Name, ids, the worker and the Greeting setting
        set.
     3. They tidy up, undo and redo it.
     4. They add an unknown node type, see the problem appear, and delete it.
     5. They save with Ctrl+S. The file matches A2's.
     6. Through the API, the Worker is started and a run greets 3 names (Greeting Ok × 3).
     7. They promote to Testing through the Promote dialog.
     8. Testing shows the pipeline read-only.
     - There were no console errors.

### A4: Standard nodes

Revised 2026-11-18 (the user): the stages get **standard nodes**, built into Gears, that give each
one its baseline. They ship in the engine (`Ternary.Gears.Core` since 2026-11-19), so every Worker's palette has them
beside the developer's own node types. The list isn't complete: more can come later in the plan.

| Stage | Standard nodes |
|---|---|
| Extract | **Data Source** (a CSV or XLSX External Data Source), **External Database** (a Database Data Source), **External API** (a stub until A6's API sources) |
| Organize | Split and Combine, once that functionality exists (later) |
| Transform & Map | **Conversion** (a model's properties, with Converters assigned), **Map** (to the final shape or model, with Converters too) |
| Correction & Validation | **Validate** (the target's rules) and **Rule** (an expression that passes, fails or holds an item) |
| Import | **Import** (into a model, by lineage or a key) |
| Any | **Code** (the body of `RunAsync`, written in the Studio) |

**The Extract nodes:**
- They tie into the External Data Sources already set up. A picker lists them. When there's none
  (or none of the kind), the node links to External Data Sources to set one up.
- **Models:** a source with several models (a workbook's sheets, a database's tables) lets the node
  pick one or more of them.
  - **Decided:** each picked model gets **an output of its own**. Its records flow down their
    own connection to their own Conversion and Map nodes.
  - The engine gains **outputs from settings**: a node type's outputs can come from what its
    settings pick, as well as from `[Outputs]`.
- **Per model on the data source** (the user's addition, clarified 2026-11-18): when an
  External Data Source is built, each of its models has an option to **add it to the Project
  Database as well**.
  - Gears then creates a project model to match: the same properties and types, with its own class
    and table. That's the source model Extract writes into (decision 19), made where the data source
    is made.
  - It's per model, not all or nothing.
  - The pair stays linked: the project model knows which data source model it copies, so the Extract
    node knows where each model's records go, and the Model Builder shows the link.
- **What's read:** a file's rows come from the environment's File Storage (decision 18). A
  database's rows come through its connection, with a filter.
  - Each row is written to the model's project copy as a source record, when it has one, and each
    becomes a work item.
  - A model without a copy is passed on as it's read, with nothing stored.

**Conversion and Map:**
- **Conversion** lists the model's properties and assigns Converters to each.
  - **Decided:** the assignments live **on the node**. They start from the property's own
    Conversions tab for that data source, and can be changed for this pipeline only. The model
    doesn't change.
  - A value no Converter reads gets a field result that needs review.
- **Map** maps to the final shape (or a model). Each target property is filled from:
  - a source property, matched by name first;
  - several source properties in order, the first with a value winning;
  - a template;
  - a fixed value;
  - an expression.

  Converters can be added on the way. It writes a field result for every target field.

**The Code node:**
- The Studio holds the body of `RunAsync` in a C# editor, starting from a template:
  ```csharp
  (NodeContext context) =>
  {
      // context.State.Get<string>("name"), context.State.Set(...), context.State.SetField(...)
      return Success();        // or Failure("why"), Skipped(), Review("why")
  }
  ```
- **Decided:** it's **generated into the Worker**. Saving the pipeline writes a `Node<>` class
  per Code node into `Nodes/Generated`. Its constructor sets a
  `Func<NodeContext, Task<NodeResult>>` from your code, and `RunAsync(context) => run(context)`
  calls it. So the code has the node's `Success()` and the rest, the project's models, and DI.
- The Worker's build compiles it, so a mistake is a compile error with its line, shown on the
  node. An edit takes effect when the Worker is next built.

**Exit:**
1. A CSV file is extracted, by the Data Source node, into a source model.
2. Its values are converted.
3. They're mapped to a target shape or model.
4. Rules are evaluated and the target validated, with the failures held for correction.
5. The rest is imported.
6. A Code node adds a value along the way.

**Steps** (a review after each):
1. **Groundwork.**
   - **Shapes:** a model's Shape switch in the Model Builder. A shape gets its class but no
     table or migrations.
   - **The shared engine:** the Converters engine and the file readers (CSV first) move out of
     Gears Core into a library the Worker also references.
   - **What the Worker reads:** the Converters, the data sources and the models' structure
     travel with its build, as the pipelines do.
   - **The project's models in the Worker:** by name, to read, insert and update, through
     their category's data source.
   - **Settings that pick things:** node settings can be a model, a property, a data source, a
     file or an expression, and the inspector shows a picker for each.

   *Built 2026-11-18, awaiting review:*
   - **Shapes:**
     - `RecordModel.Shape`, and `Shapes` in Core (`.gears/shapes.json`).
     - Classes are generated in the Models library's `Shapes/Generated`. That's a folder of their
       own, because the database code writer clears `Data/Generated`.
     - Shapes are kept out of the spec, migrations, renames and the stored-model views.
     - Only the Model Builder's read includes them (`ReadAsync(shapes: true)`).
     - In the Model Builder they're a **Shapes** entry in the data source switch, made with New
       model or New from file. A shape has values only: no relations, keys, indexes or files.
     - `Shape` isn't written when false, so `datasources.json` doesn't change.
     - Tested by `ShapeTests`.
   - **The shared engine:**
     - These moved into `Ternary.Gears.Runtime`, keeping their namespaces: the model definitions
       (`ModelDocument.cs`, `DataSourceOptions`), and the Converter types and `ConverterRunner`.
     - `ConverterSettings`, which reads, writes and checks the file, stays in Core.
     - `ConvertersJson.Parse` and `ConverterCulture` serve the Worker.
     - **Changed:** the CSV reader moves in step 2 instead. The Studio's in-memory load isn't the
       reader Extract needs; that one streams.
   - **Definitions with the build:**
     - A Gears-owned `Directory.Build.targets` in the Worker copies `converters.json`,
       `datasources.json` and `shapes.json` into `gears/` beside it.
     - `GearsDefinitions` reads them, including `ConvertersFor(model, property, source)`, which
       uses the Conversions tab's order.
   - **Models by name:** `GearsModels`.
     - It covers records through their category's provider class (insert, update, fetch, find
       by a property) and shapes, which have a class and no storage.
     - It moves values between records and JSON. Both it and `GearsDefinitions` are registered by
       `GearsWorker.cs`.
   - **Pickers:**
     - `[Picks(SettingPicks.Model | Shape | ModelOrShape | Property (Of =) | DataSource | File |
       Expression)]`, carried in the catalog as `picks` and `of`.
     - The inspector offers the project's models and shapes, a model's properties, the data
       sources, and Development's files. A value that's gone stays listed, marked as not found.
   - **Tests:**
     - `GearsModelsTests` (Runtime, SQLite).
     - `WorkerDefinitionsTests`: in a real Worker, a node type finds `Account` by name, inserts a
       record whose balance went through its German Converter, finds it again, tells the shape
       from a model, and the catalog shows the pickers.
2. **The Extract nodes.**
   - **Standard nodes in the palette:** the Runtime's own node types join the catalog, under
     their stages.
   - **Outputs from settings,** for an output per picked model.
   - **Add to the Project Database:** per model, when building an External Data Source (the
     wizard and the Model Builder). It creates a linked project model with its class and
     table.
   - **Data Source** (CSV and XLSX):
     - It's read by a streaming reader in the Runtime, from File Storage, with the data source's
       options, its models' columns and their Converters. The Studio's load moves onto the
       same reader.
     - Its rows go into source records.
   - **External Database:** the picked tables and views through their connection, with a
     filter.
   - **External API:** a stub that says A6 brings it.
   - **For a model without a copy:** the node's inspector offers the same Add to the Project
     Database.
   - **Links** to External Data Sources when there's nothing to pick.

   **Split 2026-11-18** into 2a (files) and 2b (databases). The External Database node needs the
   Worker to read the Vault: a database's connection string is a Vault secret, and the Worker
   has no Vault yet.

   *2a built 2026-11-18, awaiting review:*
   - **Standard nodes:** they live in `Ternary.Gears.Runtime` (`Pipelines/Standard`). The Worker's
     `NodeAssemblies` now includes the Runtime, so every palette has them.
   - **Outputs from settings:**
     - `[OutputsFrom(nameof(Settings.Models))]`, carried in the catalog as `outputsFrom`.
     - `PipelineChecks` accepts a connection from one of the setting's values.
     - The canvas draws a handle for each.
   - **Pickers:**
     - `SettingPicks.SourceModels` (`Of` = the data source setting) shows checkboxes, with each
       model's Project Database copy or a link to add one.
     - `[Picks(DataSource, Kinds = "Csv,Xlsx")]` filters the data sources. When there's none of the
       kind, a Set one up link goes to External Data Sources.
   - **Add to the Project Database:**
     - `RecordModel.ProjectModel` on a data source's model, in `datasources.json`. It isn't written
       when null, so existing files don't change.
     - It's checked on save, and it follows a rename of the copy.
     - **In the Studio:**
       - The wizard: a switch for a CSV, and a checkbox per chosen sheet.
       - The Model Builder: Add to the Project Database, open the copy, Update it, and Unlink.
       - The copy is named `{Model}Record`. Until it's first saved it follows its data source
         model, whose types are usually still being set.
   - **The shared reader:**
     - `SourceRows` in the Runtime: CSV and XLSX, streaming, typed by the model and its
       Converters, with the same problems for the same values. The Runtime now references
       Ternary.Data.Csv and Ternary.Data.Spreadsheet, which `pack-local` packs.
     - The Studio's load (`DataSourceLoads`) reads through it now. `CsvPreview.Options`,
       `XlsxPreview.Locate` and `ModelMapper.ClrType` call it.
   - **File Storage in the Worker:** `IGearsFiles`, implemented by `FileStoreFiles` over the
     project database's file store, and registered by `GearsWorker.cs`.
   - **The Data Source node:**
     - **Which file:** a start value `file`, else the File setting, else the data source's own
       file in that environment.
     - **Models:** each picked model's rows go out of the output named for it.
     - **With a Project Database copy:** rows are stored there, 500 at a time (one by one if a
       batch fails), and their items point to them.
     - **A row with a value that won't read** isn't stored. It goes on with the value as it was
       and a field result needing review, with its line.
   - **External API:** a stub that fails with "comes with A6".
   - **Tests:**
     - `DataSourceNodeTests` (Runtime): a CSV with Converters into its copy, a bad row held, a
       named file, a workbook with an output per sheet, and the output checks.
     - `ExtractTests` (Server, a real Worker): the catalog, a CSV in Development's File Storage
       read into `CustomerRecord`, one row needing review, and every row reaching the next node.

   *2b built 2026-11-18, awaiting review:*
   - **No Vault in the Worker after all:** Gears already gives the Worker each database's
     connection string (and the Vault key) when it starts it, as it does the app.
   - **The Worker's registration:** it registers the databases itself with `GearsWorkDatabases.cs`.
     - Gears writes it (`DatabaseCode.WorkerRegistration`) beside the API's `GearsDatabases.cs`:
       on a model save, when a Worker is added, and when an older Worker is refreshed.
     - The template has an empty one.
     - `GearsModels` includes the databases' models.
   - **Querying:** `GearsModels.Query` reads a model through `LinqTranslator` with the Query
     Builder's filters, a page at a time in key order.
     - An external table's own `[Key]` columns give that order. Unmapped (`[DbIgnore]`) properties
       aren't values.
     - A helper's exceptions arrive unwrapped, so a filter that doesn't fit fails the node.
   - **The External Database node:**
     - Settings: Database (`Kinds = "Database"`), Tables (an output each), and Filters (one per
       table).
     - Rows go into the model's Project Database copy when it has one. Otherwise each item points
       to the database's record.
     - Without a connection string in that environment, it fails and names the Vault secret.
   - **Shared with the Data Source node:** `SourceRecords` (store, then send).
   - **The inspector:** a filter per picked table, with the Query Builder's own editor and fields.
   - **Tests:**
     - `ExternalDatabaseNodeTests` (Runtime): 2,500 rows over three pages, a filter, a copy, and a
       filter that doesn't fit.
     - `ExternalDatabaseTests` (Server, a real Worker): a SQLite CRM through the Vault, the ten
       "west" accounts into `CrmAccountRecord`.
   - **Fixed in the UI check:** the model checkboxes inside a form field shared the field's id, so
     ticking one toggled the first. Each now has its own id. This also fixes a workbook's sheets on
     the Data Source node.
3. **Conversion and Map.**
   - **Conversion:** a grid of the model's properties, with Converters assigned on the node.
   - **Map:** a grid of the target's properties and what fills each, with Converters.
   - **Field results** for every field.

   *Built 2026-11-18, awaiting review:*
   - **Conversion** (`ConversionNode`):
     - `Conversions: [{ property, converters[] }]`, kept on the node.
     - Its grid offers any Converter, since this is where text becomes a number or a date.
     - **Use the model's** fills it from the properties' Conversions tabs.
     - A text value is converted in place. One no Converter reads keeps its text and needs review.
   - **Map** (`MapNode`, which changes the shape):
     - **Settings:** From, To (a shape or model), Mappings, Trim long text, and Match by name (on
       by default).
     - **What fills a property:** source properties (the first with a value wins), a template
       with `{Property}`, a fixed value, or "doesn't apply" (Ignored). Converters are filtered to
       the target's type.
     - **Typing:** values become the target's types, and required fields and max lengths are
       checked.
     - **The state:** every target field gets OK, Ignored or Needs review. The state becomes the
       target's, with the earlier field results replaced.
     - Expressions come in step 4.
   - **Setting defaults:** `NodeSettingField.Default` carries a settings class's initial values,
     so the inspector shows an unset switch or number as its default.
   - **Tests:**
     - `TransformNodeTests` (Runtime): conversion, sources in order, template, fixed value,
       ignore, too long, trimmed, missing required.
     - `ExtractTests` (Server, a real Worker) now runs Data Source → Map to a shape, and checks
       Map's field counts.
   - **Field counts** are recorded at the node that finishes an item, so they show the state's
     results there. Map replaces Extract's.
4. **Rules and validation.**
   - **The expression language** in C#: the pages' `{{ }}` language, with cases shared with the
     TypeScript. Map and Rule use it.
   - **Rule:** passes, fails or holds an item.
   - **Validate:** against the target's rules (required, lengths, patterns, ranges).
   - **Held items:** these wait at the node (the engine's Review outcome). Correcting them is
     A5.

   *Built 2026-11-18, awaiting review:*
   - **The expression language in C#:** `Ternary.Gears.Expressions.Expressions` in the Runtime.
     - It's a port of the Studio's `expressions.ts`, with the same operators, members, functions
       and messages.
     - Unknown functions and wrong argument counts are found when reading, so `Check` finds them.
     - `format` and `date` use the invariant culture on the server.
   - **Shared cases:** `tests/Ternary.Gears.Pipelines.Tests/ExpressionCases.json`.
     - 80 cases, run by `ExpressionTests` (C#) and by `npm run test:expressions` (the TypeScript,
       through Node's type stripping).
     - Both pass all of them.
   - **Rule:**
     - **Settings:** Holds when (an expression), Field, Message (can hold expressions), and
       Otherwise.
     - **Otherwise:** Review (held), Fail, Broken (an output), or Skip.
     - **Names it reads:** the item's values, `fields` (each field's status) and `shape`.
   - **Validate:**
     - It checks against the target (or the item's shape) through the target's class:
       DataAnnotations (required, lengths, patterns, ranges and the Form tab's checks) and the
       values' types.
     - Each failing field needs review. An item with any field needing review (Map's too) goes
       the Otherwise way.
     - A run completes with held items in it.
   - **Map** fills a property from an expression too.
   - **Choice settings:** `NodeSettingField.Options` lists an enum's values, and the inspector
     shows a select.
   - **Expression settings** show a reading error as they're typed, from the Studio's reader.
   - **Tests:**
     - `CorrectionNodeTests` (Runtime): held, Broken with messages, a rule that doesn't read, a
       Map expression, choice options.
     - `ExtractTests` (Server, a real Worker): Data Source → Map (trimming) → Validate holds Grace
       and passes Ada and Alan.
5. **Code, Import and the exit.**
   - **The Code node:** the C# editor and template, the generated class, and compile errors
     shown on the node.
   - **Import:** create, update or upsert, by lineage or a key. *Built in A7 step 5 by a key
     (2026-11-19); lineage remains here.*
   - The exit test.

   *The Code node was built in node projects step 5. Lineage and the exit built 2026-11-20,
   awaiting review:*
   - **Import by lineage:**
     - **Find by:** a new setting for Update and Upsert, either Key (as before) or Lineage.
     - **What Lineage finds:** the record this item's source record was saved as before, in
       any run (`PreviousImportsAsync`), so a rerun updates it rather than making another. A key
       that changed (a new account number) doesn't matter.
     - **Every save is recorded:** a real save is recorded in lineage (`RecordImport`), whatever
       Find by says. A dry run's made-up record isn't.
     - **What fails, and says why:**
       - Update with no earlier save;
       - an item with no source record;
       - a record that was saved but is gone;
       - a source record saved as more than one record of the model.
     - **Upsert creates** when lineage finds nothing.
     - **Where it applies:**
       - an item retried or rerun;
       - rows whose source is their key elsewhere (a database's rows, without a project copy).
     - **Where a key is the match:**
       - A file read again is stored as new source records, so lineage won't match its rows.
       - Workflows keep no lineage between runs (each has its own work store).
   - **Settings that depend on a hidden one hide too:** Import's Key shows only when Find by
     does (Update or Upsert) and is Key. The inspector now follows a condition's own condition.
   - **The exit test** (`A4ExitTests`, Server, Integration, a real Worker):
     - a CSV with four customers is read by Data Source into CustomerRecord, with German money
       converted;
     - Map trims holders to StatementLine's 10 characters;
     - Validate holds Grace (her balance doesn't read), and a Rule holds Joan (negative);
     - a Code node adds a reference, using `Models.StatementLine`;
     - Import saves Ada and Alan, with their references.
   - **Tests:** `ImportNodeTests` (Pipelines) gains Find by lineage across two runs: creating,
     then updating Ada's record despite a new account number, and the two Update failures.

**Later** (after A5, or when the functionality exists):
- Organize's Split, Combine, Classify, Filter and Deduplicate.
- Analyze's profile.
- Set values and Look up.
- Branch and Merge.

### Revised 2026-11-19: the engine in Core, and node projects

The user's direction, after the "Build the Worker" step proved hard to follow (no node types
showed until the Worker was built against a fed package):
- **The engine is in `Ternary.Gears.Core`.** `Ternary.Gears.Runtime` is gone; its code moved
  into Core with the same namespaces. The Worker references the `Ternary.Gears.Core` package,
  which `pack-local.ps1` packs along with Ternary.Data.Code and Ternary.Code.Core.
  `tests/Ternary.Gears.Runtime.Tests` is now `tests/Ternary.Gears.Pipelines.Tests`.
  - *Done 2026-11-19:* existing Workers move off the old package by themselves
    (`WorkerProject.Refresh` and `UpdatePackages`). The suites pass, and so do the
    real-Worker tests against a freshly packed feed.
- **Custom nodes live in a node project.** It comes from a template (`gears-node`, with one or
  more node types), is built outside the Worker, and is pushed to the server with the CLI.
- **The Worker is generated in the background.** Gears creates it, refreshes it and builds it
  with the pushed node packages when a pipeline needs it. The Builder never handles it.
- **Standard nodes don't need a Worker.** The server knows them because they're in Core. They
  show in the palette at once and work in both Pipelines and Workflows.
- **Stages are optional.** A new pipeline doesn't lay out Extract → … → Import by default. The
  stages can be separate pipelines that call each other, so a pipeline can start another one.
- **The nodes aren't complete yet.** That's taken up with Workflows (A7).

**Steps:**
1. The node project template (`gears-node`), and `gears nodes push` to send its package to the
   server. The server keeps the packages per project and records their node types.

   *Built 2026-11-20, awaiting review (decisions 29 and 30):*
   - **The template** (`Ternary.Gears.Templates/content/gears-node`):
     - a class library referencing `Ternary.Gears.Core` at the project's version;
     - its own `Directory.Build.props`, `Directory.Packages.props` (no central versions) and
       `nuget.config` with the Gears feed, so it builds the same inside a clone or outside;
     - an example node type (`Nodes/GreetingNode.cs`) and a README.
   - **`IGearsNodeServices`** (Core): a package's way to register the services its node types
     take, now that the Worker's `Program.cs` isn't the developer's. The Worker calls each one
     it finds before it runs anything.
   - **The CLI:**
     - `gears nodes new <Name> [folder] [--project]` asks the server for the template's files
       (so the engine version and feed are the server's) and writes `gears-node.json` with the
       server and project. Inside a clone, it's the clone's project. No token is kept there.
     - `gears nodes push [--package file]` finds `gears-node.json` here or above, runs
       `dotnet pack -c Release`, sends the package and follows the run.
     - `gears nodes packages` lists them with their node types; `gears nodes remove <id>`.
   - **What the server checks** (`NodePackageFile`), without loading anything:
     - a `.nupkg` of at most 25 MB, at most 5,000 files and 200 MB unpacked;
     - a NuGet id and version;
     - assemblies for net10.0 (or net9.0, net8.0, netstandard2.1 or 2.0);
     - a dependency on `Ternary.Gears.Core`;
     - no id or assembly named like Gears' own packages (`Ternary.Gears.*`, `Ternary.Data.*`,
       `Ternary.Code.*`) or the project's (`{Namespace}.Models`, `.Worker`, `.Api`).
   - **Kept in git:** `.gears/nodes/{Id}.nupkg`, one per package; pushing it again (any version)
     replaces it, and git keeps the history. The commit is "Push the node package {Id}
     {Version}" on Development, which has it at once (no database change).
   - **Kept only once it works:** the push's run writes the file, builds the Worker with it and
     lists the node types. If the build or the listing fails, or the package has no node types,
     the working copy is put back and the run says "Nothing was kept."
   - **The generated Worker** (`GeneratedWorker`, decision 30):
     - written under `Gears:Workspaces:WorkersPath` (`data/workers/{slug}/{environment}`);
     - the template's `GearsWorker.cs` and `GearsWork.cs`, the data and databases files, and a
       generated `Program.cs`;
     - it references the checkout's Models project, its pipelines and definitions, and the
       packages' assemblies directly (`nodes/{Id}/*.dll`), with their other dependencies as
       package references. A package pushed again at the same version is never NuGet's cached
       copy;
     - stopper `Directory.*` files, so nothing above the folder applies;
     - only changed files are written, and a package is unpacked again only when it changed.
   - **Listing node types now uses the generated Worker:** after a push or a removal, and on
     `nodes/refresh` (`gears nodes list --refresh`), so a project with no Worker of its own gets
     its packages' node types in the palette. A Worker still in the repository has its own code
     compiled in (without its Gears-owned files and `Program.cs`) until step 2 moves it.
   - **Endpoints:** `GET /api/projects/{id}/nodes/packages` (Viewers); `POST` (the package's
     bytes) and `DELETE …/packages/{packageId}` (Builders), each answering 202 with the run;
     `GET …/nodes/template?name=` (Builders).
   - **Tests:**
     - `NodePackageTests` (Core): a package read from its nuspec, nine refusals each saying
       why, only `lib/{framework}` assemblies taken out, and the generated Worker's project,
       with incremental writes, a removed package, and an in-repository Worker.
     - `NodePackageTests` (Server, Integration): `gears nodes new`, then `push` with two node
       types, committed and in the catalog with the standard ones; Viewers refused; a package
       with no node types not kept; 1.1.0 replacing 1.0.0; `remove`.
   - **Still on the in-repository Worker until step 2:** starting the Worker, runs, and
     promotion's build.
   - **Fixed on the way (workflows):**
     - Under load (several builds at once), a promoted workflow's first web hook ran out of its
       30 seconds while the Testing commit's models compiled.
     - A run's 30 seconds now start once its services are ready. The compile has its own
       2-minute limit and says so when it's passed.
     - A promotion also compiles the commit's models in the background when it has workflows
       (`ModelLibraries.WarmAt`), as a save does for Development.
2. The Worker in the background: no Build button. Gears generates it when it's missing, and
   builds it with the pushed packages when one of them or the definitions change.

   *Built 2026-11-20, awaiting review (decisions 31 and 32):*
   - **Every project with a repository has a Worker:** "Add a Worker" is gone (`POST
     /api/projects/{id}/worker` with it). `GET …/worker` answers `hasWorker` (the project has a
     repository), `inRepository` (a Worker from before decision 30 is still in its code) and
     `movesTo`.
   - **Starting it** (the Environment page, and a wanted Worker after a new commit or a Gears
     restart) writes and builds the generated Worker for the environment's checkout:
     Development's working copy, or the environment's commit. It runs from its output, and
     what it lists is that commit's catalog. Runs still need it running (decision 32).
   - **Promotion** builds the target's generated Worker when the commit has pipelines, and
     checks them against its node types. A commit with no pipelines needs no Worker; before,
     one with pipelines and no Worker in its code wasn't promoted.
   - **The move** (`POST …/worker/move`, Builders; Settings › Worker, "Move to a node project"):
     - It lists the node types as they are, with the Worker's code compiled in.
     - It writes `nodes/{Namespace}.Nodes` from the template, without the example. The project
       references the Models project, so its node types keep using the models by type (the
       generated Worker leaves out the package's dependency on them, since it has their
       project).
     - It copies the Worker's own `.cs` files (not Gears' files, `Program.cs`, the project file,
       `bin` or `obj`). Other files are named in the log and left out.
     - When `Program.cs` registered services, `NodeServices.cs` gets an empty
       `IGearsNodeServices` with the old `Program.cs` in a comment, and the log says to move
       the registrations.
     - It packs the project on the server into `.gears/nodes`, and removes
       `src/{Namespace}.Worker` and its solution line.
     - It's committed only once the generated Worker lists every node type it had. Otherwise
       the working copy is put back, the new folder is removed, and the log says "Nothing was
       changed."
   - **`gears nodes push` in a clone** works without `gears-node.json`: the clone's project, and
     the `.csproj` in the current folder.
   - **The server's data folder** now holds the generated Workers (`{DataPath}/workers`), like
     its other folders.
   - **The Studio:**
     - Settings › Worker describes the Worker Gears makes, and offers the move when one is in
       the code.
     - The Environment page's Worker card no longer points to Settings.
     - The node list says the project's own node types come from node packages.
   - **Tests:**
     - `WorkerHostingTests` (Server): no Worker to move at first; a Worker in the code (with a
       service in `Program.cs`) runs in the generated one; the move keeps Greet and SplitNames,
       commits the package and the node project, takes the Worker out of the code, and the
       Worker starts again.
     - `PipelineRunTests` now uses a node project in the clone (`gears nodes new`, `push`, then
       `pull`).
     - `WorkerDefinitionsTests` keeps a Worker in the code. `ExtractTests` and
       `ExternalDatabaseTests` need no Worker added.
     - A browser check:
       - Settings › Worker with no Add button;
       - the move offer, with the answer stubbed, and a refused move showing the server's
         reason;
       - the Worker card's Start, and the node list's note;
       - dark theme, and no page errors.
       - Fixed on the way: the move button was squeezed off the card.
3. The palette from Core's standard nodes and the pushed packages, with no build needed.

   *Built 2026-11-20, awaiting review:*
   - **A package's node types are recorded once:** each time a Worker build is kept (a push, a
     move, a refresh, a start, a promotion), the node types of each package at that commit go
     in `gears_node_packages`. They're keyed by the package file's git blob id, which changes
     exactly when the file does.
   - **The palette** (`NodeCatalogs.PaletteAsync`; `GET …/nodes`) needs no build. It's built
     from:
     - Gears' own node types;
     - the node types recorded for each package file at the environment's commit (Development's
       head), so the same file at any commit, or committed again, is listed at once;
     - a Worker still in the repository's own types, from the commit's catalog (Development:
       the last one).
   - **What it says:**
     - each node type names its package (`package`);
     - each package lists its node types, or says no Worker has been built with it yet (`read`
       false: committed with a code push, say);
     - `complete` is false while a package, or a Worker in the repository, waits for a build.
   - **Pipeline checks** use the palette, so a pipeline with a package's node type checks clean
     at a commit no Worker was built for. Node types aren't checked while the palette isn't
     complete, as before a first build.
   - **The Studio's node list** shows each node type's package under it. Its footer lists the
     packages with their node type counts, or "not read yet" with a **Read them** button (the
     refresh, which builds the Worker).
   - **Tests:** `NodePackageTests` (Server, Integration) also covers:
     - each node type's package, and the package's version and node types;
     - after a removal, the same file committed again directly is listed at once, and a
       pipeline using its node type checks clean;
     - another build of the package, committed directly, is "not read yet" until a refresh
       reads it.
   - **A changed check:** a project with no node packages and no Worker in its code has only
     Gears' own node types. A pipeline's other node types are now reported when it's saved,
     where before the first build they weren't checked. It's still saved
     (`PipelineEndpointTests`).
   - **Browser check:** the node list with a package's node type, one package read and one
     not, with the footer and Read them; dark theme; no page errors. With the answer stubbed;
     the real flow is in `NodePackageTests`.
4. Pipelines without default stages, and a "Run pipeline" node.

   *Built 2026-11-20, awaiting review (decision 33):*
   - **No default stages:** a new pipeline already started without them (A7's canvas), and
     "Use the five stages" stays an option. The empty page no longer describes the stages.
   - **Add to pipeline** (`AddToPipeline`, Core, `Pipelines/Standard/AddToPipelineNode.cs`):
     - **Settings:** Pipeline (a picker of Development's pipelines), Start at (an entry node;
       the only one by default), From (a value such as a web hook's `body`; the item's own
       values when empty), and Into (`added` by default).
     - **What it does:** the item's values join the other pipeline's queue, with the item's
       source record. The item goes on at once, with `added` holding the pipeline and the run.
     - **Execute step** adds nothing. A missing value, an unknown pipeline, or a Worker that
       isn't running fails and says why.
   - **The queue** (`PipelineRuntime.AddAsync`):
     - Added items join the pipeline's open run of added items (started by `gears:added`), and
       its workers take them with their next claim.
     - Once that run has finished everything, the next items start a new run. A run that
       finished just as items arrived is set running again.
     - Adds to one pipeline are made one at a time within a Worker, so items added together
       share a run. Two Worker processes adding at the same moment could still start a run
       each.
     - `IWorkStore.GetOpenRunAsync` finds the open run (in memory and in the database).
   - **Where it adds** (`IGearsPipelines`):
     - in the Worker, its own runtime (`RuntimePipelines`, registered by `GearsWorker.cs`);
     - in a workflow, the environment's running Worker, through a new `gears-work add`
       command.
   - **Tests:**
     - `AddToPipelineTests` (Pipelines):
       - added items share the open run, and a new run starts after it finishes;
       - a pipeline adds both its items to another, which keeps their sources, in one run;
       - Execute step, a missing value, and unreachable pipelines.
     - `AddToPipelineTests` (Server, Integration, a real Worker):
       - with the Worker stopped, the node fails with "Worker isn't running";
       - started, a web hook replies 202 with the run, and the Worker saves both orders.
   - **Browser check:**
     - the empty page's new text;
     - the node's modal: the Pipeline picker lists Development's pipelines and keeps the pick,
       with Start at, From and Into below it;
     - dark theme, and no page errors.
     - Into shows empty when unset, though it's `added`, as Import's Into does: text settings
       don't show their default yet.
   - **Also:** `ImportNodeTests`' upsert failed once in a full run and passed six times
     alone. It runs two items at once on SQLite, which can refuse a write while another holds
     the file. The test now says the node's messages when it fails.
5. The A4 step 5 Code node is generated into the background Worker, as before.

   *Built 2026-11-20, awaiting review (decision 23):*
   - **The node** (`CodeNode`, Core, key `Code`):
     - **Settings:** Code (C#, a lambda over the node's context, starting from the template) and
       Outputs (besides Success and Failure, as Script's).
     - **In the palette at once:** it's in Core, so it needs no build. It's marked `WorkerOnly`.
     - **What it does:** it finds the class Gears generated for it in the Worker and runs it.
     - **Without that class it fails and says why:**
       - outside the Worker: "Code nodes run only in the Worker";
       - in a Worker built before the node was added: build it again.
   - **The generated class** (`CodeNodes.Source`):
     - **Where:** one per Code node, in the generated Worker's `CodeNodes` folder; the ones for
       removed nodes are deleted.
     - **Not `Nodes/Generated`:** Windows doesn't tell that from the packages' `nodes/`, whose
       cleanup deleted it.
     - **Its shape:**
       - `[CodeFor(pipeline, node)]`, deriving from `CodeBody`;
       - its constructor sets a `Func<NodeContext, Task<NodeResult>>` from the code, and
         `RunAsync` calls it;
       - a plain lambda and an `async` one both work.
     - **What the code has:**
       - the node's `Success()`, `Output()`, `Failure()`, `Skip()` and `Review()`;
       - `context.State`;
       - `context.Services` for DI;
       - the project's models as `Models.{Name}`. That's an alias, because importing their
         namespace would let a model named Task clash.
     - **Line numbers:** `#line 1 "{pipeline}.{node}.code"` numbers the code's own lines from 1,
       in the Worker's build too.
     - **Class names:** `Code_{pipeline}_{node}_{hash}`, so `a-b` and `a_b` stay apart.
     - **Registration:** the Worker template registers `CodeBodies.FromAssemblies`.
   - **Compile errors on the node:**
     - **When:** a pipeline's save and check compile its Code nodes with the models, as the
       server compiled them. `CompiledModels.Compilation` is kept for this, so it's quick once
       the models are compiled.
     - **Where they show:** each error is an issue on `nodes[{id}].settings.code`, such as
       "Line 3: The name 'x' does not exist… (CS0103)", at most five per node. The node's modal
       shows it with its parameters.
     - **The save:** a pipeline with errors is still saved, as one with an unknown node type is.
       The Worker's build won't compile it, though.
     - **Models that don't compile:** the code isn't checked, and the node gets a warning.
   - **Where it doesn't run:**
     - **Execute step:** refuses it with "runs only in the Worker… Start a run to try it". The
       modal says why.
     - **Workflows:** the server runs them, so Code isn't in their palette. A workflow with one
       gets an error on the node: "use Script".
   - **Tests:**
     - `CodeNodeTests` (Pipelines):
       - the generated classes compiled and run: a sync body using a model, an async one
         routing to an output;
       - the check's line and message;
       - a body that returns nothing, and the template compiling as it is;
       - the failures without a class;
       - class names.
     - `NodePackageTests` (Core): a class per Code node in `CodeNodes`, and a removed node's class
       deleted.
     - `CodeNodeTests` (Server, Integration, a real Worker):
       - a mistake shows on the node with its line;
       - Execute step and a workflow refuse it;
       - fixed, the Worker's build compiles it, and runs size and save two orders.
   - **Browser check:**
     - the modal shows the error with its line above the C# editor;
     - Execute step is disabled, and the output pane says it runs only in the Worker;
     - the palette marks Code as standard and Worker-only;
     - dark theme, and no page errors.
   - **Two small things seen, not changed:**
     - the first-step input's "Starting values (JSON)" runs into its hint with no space;
     - in dark theme the active tab stays light.

### A5: Watching and correcting

- Runs on the canvas, items and their states, Analyze's profiles, and Reviews.
- Rerun and roll back, and the audit.
- Triggers: Manual, Schedule and Page action (D11c's "run a workflow on the selected rows").

**Exit:** 100k rows, a Gate where 2% are corrected and approved, a mistake in a Map fixed and that
node rerun, and the run's history shows each person's part.

**Steps** (a review after each; decisions 34–37):
1. **Runs in the Studio.**
   - **Where they're read:** the server reads an environment's work tables directly
     (decision 34).
   - **Pages:**
     - a pipeline's runs;
     - a run drawn on its canvas, with live counts per node and errors and held items marked;
     - a node's items;
     - an item: its source record, its path, its state at each node with what changed, its
       messages and its lineage.
   - **Actions:** Run (with starting values) and Cancel, from the Studio.

   *Built 2026-11-20, awaiting review:*
   - **The server opens the work tables itself** (`PipelineRuns`, Core):
     - **The classes:** the work tables' classes are per project, so `ModelLibraries` compiles
       the template's `GearsWork.cs` and its data source with the models.
       `CompiledModels.RegisterWorkStore` registers Core's database store, as the Worker does.
     - **The store:** one is kept open per environment, and opened again when the models or the
       connection change.
     - **Before anything has run:** an environment has no work tables then, so it lists no runs,
       and a run or item there is "not found".
   - **The store gains:**
     - `ListRunsAsync` (newest first);
     - `GetOutputCountsAsync` (by node and output: the canvas's counts);
     - `GetNodeItemsAsync` (a page of a node's items, in a status or any).
   - **Endpoints** (`/projects/{id}/environments/{kind}/runs`):
     - `GET ?pipeline=`: the runs;
     - `GET /{runId}`: counts by node and status, by output, and field results. It used to ask
       the Worker; it reads the database now, in the same shape plus `outputs`.
     - `GET /{runId}/items?node=&status=&skip=&take=`: a page of items, each with the state it
       arrived with;
     - `GET /items/{itemId}`: its path, each node with the state it arrived and left with, and
       its source record's lineage;
     - `POST /{runId}/cancel`, for Builders.
     - Starting a run still goes through the running Worker (decision 32).
   - **The Studio (pipelines):**
     - **Run:** starts a saved pipeline in the environment's Worker, with starting values.
     - **Runs:** lists the environment's runs of the pipeline.
     - **A run on the canvas:**
       - each node shows its counts per output and its state (ok, held, failed);
       - a bar shows how many went through, are held, failed, or are to go;
       - it reads the counts again every 2 s while there's work;
       - Refresh, Cancel and Clear.
     - **A node's window, with a run shown:** the Output side lists the node's items in the run,
       filtered by status with counts, 50 at a time, each with its message and values.
     - **An item:** opens its path in place of the list, with Back. Each node shows its status,
       output, try, times and what it changed (before and after), with fields needing review
       and its values as JSON. Lineage shows where its source record went. The Input side says
       to open an item, instead of offering Execute step's input.
     - **Browser check** (a real Worker):
       - Run with starting values: the bar counts the held item;
       - the Runs list has both runs;
       - the canvas shows a run's counts;
       - Import's items show one done from Row 1, and its path shows both nodes and the import
         in its lineage;
       - dark theme, and no page errors.
     - **Seen, not changed:** a run whose only item is held reads Running at first, and
       Completed once a worker sees nothing left to do. Held items are acted on in step 2.
   - **Tests:** `PipelineRunsTests` (Server, Integration, a real Worker):
     - nothing listed before anything has run;
     - two runs, read with the Worker stopped:
       - the list;
       - the counts by output;
       - the held item, with its message and values;
       - an unknown status refused;
       - the saved item's path, its source record, and its lineage to the Order it became;
       - cancelling a finished run.
2. **Reviews and the Gate node.**
   - **Reviews:** every held item (decision 35), with its reason, its values and the fields to
     correct.
   - **Actions:** approve, reject or correct, for one item, a selection or all at a node.
   - **The Gate node:** holds every item, or those matching a condition.
   - **The audit:** who did what, against the run.

   *Built 2026-11-20, awaiting review:*
   - **The Gate node** (Core, Correction & Validation):
     - **Settings:** Holds when (an expression; empty holds every item) and Reason (a
       template).
     - **What it does:** it holds what its condition picks for review; the rest go on by
       Success. A condition that doesn't read fails the item.
   - **Decisions** (`HeldItems`, Core):
     - **Approve:** the item leaves by Success, or another connected output.
       - The values it left its node with go on, with any corrections.
       - Corrected fields are Ok, "corrected by"; fields still needing review are Ok,
         "approved by", so a later Validate doesn't hold it again.
     - **Reject:** it fails by Failure, with "Rejected by {name}: {why}".
     - **Correct and run again:** the item leaves its node as `Corrected`, and arrives there
       again with its corrected values, so Validate or Rule checks it again.
     - **How a decision is saved:**
       - The server takes the items first (`TakeHeldAsync`: Review to Running under its own
         lease), then saves them through the store's usual complete, as a worker would.
       - An item someone else decided meanwhile is skipped.
       - If the server stops in between, the lease runs out and the node runs the item again.
       - The new items carry their state as their input, so the held item's own stays as it
         was.
     - **The run:** running again when items go on; completed when nothing is left to do.
   - **Server:**
     - `GET /environments/{kind}/held?pipeline=`: held items by run and node;
     - `POST …/runs/{runId}/held` (Builders): a decision on chosen items, or every one held at
       a node (at most 100,000), with corrections, a reason and an output;
     - `GET …/runs/{runId}/history`: who started, cancelled or decided what.
   - **The audit:** `GearsRunEvent`, in the Gears database, since every action goes through the
     server.
     - **What's recorded:** Started (from the Studio or the API), Cancelled, Approved, Rejected
       and Corrected, with the node, how many, the corrections and the reason, by name.
     - **Run lists:** they name the person who started a run, not their id.
   - **The Studio:**
     - **"N held":** a button on the pipeline lists its held items in the environment, by run and
       node. One opens that run, and that node's window.
     - **The node's items, with a run shown:** held ones can be checked. The actions are Approve
       or Reject the chosen ones, or Approve all or Reject all held here, with an optional why.
     - **A held item's path:** its values can be edited. The actions are Approve (corrected), or
       Correct and run the node again, or Reject.
     - **History:** a button on the run bar lists its history.
   - **Tests:**
     - `HeldItemsTests` (Pipelines):
       - the Gate holds what its condition picks;
       - approved with a correction, it goes on and is saved, and nobody else can take it;
       - rejected, it fails by Failure with the reason;
       - corrected, the Rule runs it again and it passes, its field Ok;
       - approving by Failure is refused.
     - `ReviewTests` (Server, Integration, a real Worker):
       - two orders held at the gate, listed by run;
       - one approved with its number corrected and saved; one rejected (all held at its gate);
       - deciding again skips it;
       - a decision without items or a node is refused;
       - each run's history.
   - **Browser check** (a real Worker):
     - "2 held" lists both;
     - one opened, its number corrected and approved;
     - "1 held" left, and that one checked and rejected from the list with a why;
     - the saved orders are N-1 and the corrected one;
     - the rejected run's history;
     - dark theme, and no page errors.
   - **Fixed along the way:** the history's times were UTC shown as local time (read back from
     the database without their kind). They're sent as UTC now, and `ReviewTests` checks it.
   - **Seen, not changed:** an expression setting's hint ("Worked out for each item…") sits
     above its box, right-aligned. Rule's does the same.
   - **Open (who may do what):** decisions are for Builders, as starting and cancelling are. A
     reviewer role may come with the plan's open question on roles.
3. **Rerun and roll back.**
   - **Rerun from a node:** a run's, a node's, or chosen items, with the state they had there.
   - **Roll back a node:** items return to their state before it.
   - **Roll back an import:** created records are deleted, and updated ones get their earlier
     values back (decision 37).
   - **History:** these and the step 2 actions also go to the environment's History.
   - **Retention:** states are deleted after each pipeline's time.

   *Built 2026-11-21, awaiting review:*
   - **Two new item statuses:**
     - **Replaced:** a rerun took its place at its node, or it came after one that did.
     - **Rolled back:** its node, or one before it, was undone.
     - Neither counts on the canvas or in the field totals: the server takes back the field
       results the workers counted for them, so a run's numbers count only what stands.
   - **Rerun** (`Replays`, Core):
     - **What it covers:** a node's items in a run (those chosen, or every finished one: done,
       failed, skipped, cancelled, held or rolled back), and every item made from them after.
     - **What it does:** those items are replaced. New items arrive at the node with the state the
       old ones arrived with, and the nodes after run again in the Worker.
     - **An item a person corrected** (step 2's "run again") isn't rerun: the newer copy at the
       node stands for it.
     - **Refused** while an item after them is running.
   - **Rollback:**
     - **What it does:** the same items are marked rolled back and their lineage removed. A
       rolled-back item keeps its state from before the node, so it can be rerun.
     - **The records** (decision 37), undone by the server in the Project Database:
       - **Created ones:** deleted.
       - **Changed ones:** get their earlier values back. Import keeps a record's values from
         before it changed them, with its lineage (two new lineage columns: created, before).
       - **Newest first,** so a record written twice ends with its values from before the first.
       - **Left as they are:** records in a Database Data Source (Gears can't roll them back),
         and records changed before Gears kept earlier values. The result lists them.
       - **Refused** when another import wrote the record since (another run, or a later item):
         that one is rolled back first.
   - **Reruns don't write twice:**
     - **Import set to Create:** on a rerun, it updates the record this run already made for
       that source record, rather than making another.
     - **What the run first did stands:** the new import keeps the first try's "created" and
       "values before". Rolling back after a rerun deletes a record the run made, or restores
       its values from before the run.
     - **The replaced tries' links:** a rollback removes them with the record, so Find by
       Lineage finds one record afterwards.
   - **Retention:**
     - **The setting:** Keep states for (days), in the pipeline's settings. Empty keeps them for
       good.
     - **What's deleted:** an idle Worker deletes, once an hour, the states of runs that are
       over (not running, with nothing to do or held) and older than that.
     - **What stays:** the run, its items' outcomes, counts and lineage, and its history.
     - **The run says so:** "States deleted" on the run bar. Rerun and rollback are refused
       for it.
   - **Server:**
     - `POST …/runs/{runId}/rerun` and `…/rollback` (Builders), with a node and optional items;
     - `GET /environments/{kind}/run-history`: what people did to the environment's runs, newest
       first;
     - **The run's history** gains Reran and Rolled back, with how many items after, and the
       records deleted, restored or left.
     - **Older work tables:** the server adds the new columns to tables an older Worker made
       when it opens them.
   - **The Studio:**
     - **The node's items, with a run shown:** any finished item can be chosen.
       - Run again N / Roll back N for the chosen ones;
       - Run all N again / Roll back all at the node.
       - A rollback asks first. The toast says what was deleted, restored or left.
     - **An item's path:** each finished step offers "Run again from here" and "Roll back to
       before this".
     - **History › Automation:** what people did to the current environment's runs (started,
       cancelled, decided, reran, rolled back), with the run and the details.
   - **Tests:**
     - `ReplaysTests` (Pipelines, in memory):
       - a rerun from a node: what came after is replaced, the new item arrives with the old
         one's state, and the counts stay at two;
       - a rollback of every item at a node, with its imports to undo, then a rerun;
       - a change keeps the values before;
       - running items after refuse it, and an item from another node is refused;
       - old runs' states deleted after the pipeline's days, and newer ones kept.
     - `WorkStoreTests` (SQLite and SQL Server; PostgreSQL wasn't running): the same on the
       database store, with the lineage queries and deleting states.
     - `RerunTests` (Server, Integration, a real Worker):
       - a Map saves ten times the total; fixed, and rerun, the order is updated, not made
         twice;
       - rolled back from the Map, the order is deleted; rerun, it's made again;
       - another pipeline's update is rolled back, and the order has its total back; the first
         run's rollback is refused meanwhile;
       - an unknown node is refused;
       - each run's history and the environment's.
   - **Not done:**
     - **Record changed workflows:** a rollback's deletes and restores don't start them.
     - **Items without a source record:** for them, a rerun of Import set to Create makes the
       record again. Find by Key or Lineage avoids that.
4. **Analyze's profile:** per source model, the values that need attention (decisions 38–40).

   *Built 2026-11-21, awaiting review:*
   - **What's measured** (`ValueProfiler`, Core), per property:
     - how many items had it, and how many were missing (null) or empty;
     - its values, most common first: up to 100 distinct ones each, and past that counted as
       "more", so a column of ids doesn't make a row per value;
     - its formats: digits as 9, a run of capitals as A and of small letters as a (2026-01-31 is
       9999-99-99), up to 30;
     - its range (numbers, numbers in text, and dates), and its shortest and longest text;
     - **against a target** (decision 39), the values that won't fit it, by why: longer than its
       max length, not a whole number, a number, a date (and so on), missing or empty but
       required, or not in the target at all.
   - **What needs attention:** values that won't fit; some empty or missing; mixed formats (the
     most common under 90%). Those properties are listed first.
   - **The Analyze node** (Core, Extract):
     - **Settings:** Target (a model or shape; empty profiles the values only) and From (a value
       holding them, such as a web hook's body).
     - **What it does:** it profiles each item and sends it on unchanged.
     - **How counts are kept:** workers add the counts to the run's profile as they save items,
       as with field results.
   - **Where a run's profile is kept** (decision 40): `gears_work_profile` in the environment's
     database, a row per worker, node, property and measure. Counts are added; Min, Max and the
     lengths keep the furthest seen. The template's `GearsWork.cs` declares it.
   - **A model's profile** (decision 38): the server reads a Project Database model's table (the
     first 50,000 rows), against a model or shape when one is chosen.
   - **Server:**
     - `GET …/runs/{runId}/profile?node=`: each Analyze node's profile, with its target;
     - `GET /environments/{kind}/profile?model=&target=`: a model's.
   - **The Studio:**
     - **An Analyze node's window, with a run shown:** Profile and Items tabs.
       - Profile lists each property: how full, how many distinct, the most common value, its
         format, range and length, and how many won't fit.
       - Open one for its values, formats and reasons.
     - **Queries:** Profile beside Run, for a Project Database model, in a wide window: a table of
       the same, with "Compare with" (any model or shape) and Profile again.
   - **Tests:**
     - `ProfilingTests` (Pipelines): formats; why values won't fit; values past the limit;
       Analyze over four items against a shape.
     - `WorkStoreTests` (SQLite and SQL Server): a profile over several batches, adding up and
       keeping the extremes.
     - `ProfileTests` (Server, Integration, a real Worker): three rows through Analyze against
       Order. The bad row's run profile says why each value won't fit. The saved rows'
       model, profiled with and without Order, and unknown models refused.
   - **Browser check** (a real Worker):
     - the bad row's run: the Analyze node's profile shows three properties that won't fit;
       Total opens to "not a whole number"; Items lists its item;
     - Queries: Row's profile read 3 rows, and compared with Order marks all three properties;
     - dark theme, and no page errors.
   - **Fixed along the way:**
     - The table didn't fit the node window's Output pane, so the window shows a stacked list
       instead.
     - A date without a time showed with its midnight.
   - **Not done:**
     - A rerun through Analyze counts its items again: the profile isn't taken back as field
       results are.
     - A model's profile covers Project Database models, not Database Data Sources' (read them
       live in Queries).
5. **Triggers.**
   - **Schedule**, for pipelines and workflows, fired by the server (decision 36).
   - **Page action:** D11c's "run a workflow on the selected rows".
   - **Manual** for pipelines: the Run of step 1, from the canvas.

   *Built 2026-11-21, awaiting review (decisions 36, 41–43):*
   - **The Schedule trigger** (Core, Triggers):
     - **Every:** so many minutes or hours (on the clock: every 15 runs at :00, :15, :30, :45); a day,
       weekdays, a day of the week or of the month (a shorter month's last day), at a time; or a
       cron expression (five fields, with lists, ranges and steps).
     - **Time zone:** as Europe/London; UTC when empty. Summer time is followed: a time the
       clock skips doesn't happen.
     - **The item it sends on** holds `scheduledFor`, the time it was due.
     - **Problems** (a time that isn't one, a bad cron field, an unknown zone) are named, and
       such a schedule doesn't fire.
   - **The server fires them** (`AutomationTriggers`, `ScheduleService`):
     - **When:** every 20 seconds it checks every project's environments whose Schedules are on
       (Development included, decision 41).
     - **What it starts:** a workflow runs on the server; a pipeline starts in the environment's
       running Worker, from that node, and its history says "By its schedule".
     - **Counting:** a schedule seen for the first time counts from then.
     - **Missed:** a time missed by more than five minutes (the server was stopped) isn't made
       up; it's kept as missed. A pipeline's time with the Worker stopped is missed too, with why.
     - **Its state** (last due, last run, what happened) is kept in the Gears database
       (`gears_schedules`).
   - **The Schedules switch:** per environment, on by default, kept by Gears rather than in git.
   - **The Page action trigger** (Core, Triggers): Who may run it (a role, Viewer by default,
     decision 43).
   - **Running one from a page** (decision 42):
     - **The action:** Run automation, a page action: the automation (Development's pipelines
       and workflows with a Page action trigger, listed), Rows (such as
       `{{ ordersTable.selectedRows }}`), the rows' model, and Result in.
     - **A workflow** runs on the server with `rows` and the values. Its result (a Respond
       node's body, or the last step's first item) goes in the variable for Then.
     - **A pipeline** starts in the running Worker with an item per row. With a model, each
       row's Id is its source record. The Worker's `start` takes `--rows-file`, so many rows fit.
     - **Who may:** the server checks the caller's role against the trigger's (403 below it).
     - **What the person sees:** a failure shows a notification, and If it fails runs.
   - **Server:**
     - `GET/PUT /environments/{kind}/schedules`: the schedules (next three times, last result)
       and the switch (Builders);
     - `POST …/schedules/run`: Run now, for Builders, recorded as its last run, by hand;
     - `GET …/page-actions` and `POST …/page-actions/run`.
   - **The Studio:**
     - **Automation › Schedules:** each schedule with what it says, its next times and its last
       result (missed ones marked), Run now, and the environment's switch.
     - **The App Builder:** the Run automation action's form.
   - **Tests:**
     - `ScheduleTests` (Pipelines): minutes and hours on the clock; days, weekdays, weeks and
       months; a time zone and summer time; cron; problems.
     - `TriggerTests` (Server, Integration, a real Worker):
       - a workflow's schedule ticked: counted from first sight, fired when due (its record
         saved with the time), then a missed time kept;
       - the switch off stops it;
       - a pipeline's schedule run by hand misses while the Worker is stopped;
       - a page action: refused for a Viewer, run for an Editor with two rows (an item each),
         and its history;
       - a workflow's page action gives back its rows.
   - **Browser check** (a real Worker):
     - Schedules lists the workflow with its next times; Run now runs it and shows it as its
       last run; the switch stops them;
     - an app page's button runs the pipeline on the two chosen orders, and Then's notification
       shows; the Worker saves those two;
     - dark theme, and no page errors.
   - **Fixed along the way:** Run now wasn't shown as the schedule's last run.
   - **Not done:** a page action can't start a pipeline while the Worker is stopped (as with Run);
     it fails with why.
6. **The exit test:**
   - 100k rows;
   - a Gate where 2% are corrected and approved;
   - a mistake in a Map fixed, and that node rerun;
   - the run's history showing each person's part.

   *Built 2026-11-21, awaiting review; the A5 exit test passes at 100,000 rows:*
   - **`A5ExitTests`** (Server, a Scale test, run on its own; `GEARS_EXIT_ROWS` for fewer rows):
     - a CSV of 100,000 rows is extracted, mapped (the Map's label lacking the account), put
       through a Gate holding every 50th row, and saved;
     - a fixer corrects the Map and reruns it on every row: the lines are updated, not made
       twice;
     - a reviewer corrects the held lines' reference and approves them all;
     - the history shows Started, Reran (by the fixer, 100,000 items, 198,000 after them
       replaced) and Approved (by the reviewer, 2,000, with the correction).
   - **At 100,000 rows, on SQLite:**

     | Stage | Took |
     |---|---|
     | First pass: 98,000 saved, 2,000 held | 16 min |
     | Rerun of the Map (the request) | 65 s |
     | Second pass: the lines updated | 29 min |
     | Approval: 2,000 saved | 30 s |

   - **Found and fixed on the way:**
     - **SQLite readers locked out:** an environment's SQLite database is put in WAL mode when its
       work tables are made. A large write (an extract, a batch of saves) locked the Gears
       server's reads out until they gave up.
     - **Import retries a busy database:** "database is locked" and deadlocks are tried again
       (up to 8 times) rather than failing the item.
     - **A rerun covers up to 1,000,000 items:** it was 200,000. A Map's 100,000 rows have
       300,000 items with those after them.
     - **A rerun at scale is ten times faster** (747 s to 65 s):
       - a node's items are read in one query (paging by offset grew with the square of them);
       - for many, the run's items and links are read once and followed in memory, rather than
         a level and a slice at a time.
       - `ReplayScaleTests` (Pipelines, Scale, with `GEARS_REPLAY_ROWS`) times each part.
     - **The Gears database gains a newer Gears' columns at start:** it only added missing
       tables. Step 5's Schedules switch broke every read of an environment's settings on an
       existing database, and with it the node list. `GearsDatabaseUpgradeTests` (Core).
     - **An old Worker in the code moves off `Ternary.Gears.Runtime` when an app starts,** in its
       project as well as the package versions (it failed to build with NU1010).
   - **Seen, not changed:**
     - A model save brings an in-repository Worker's Gears files up to the template even when
       the package feed's `Ternary.Gears.Core` is older than the template needs. The build then
       fails on types it doesn't have; `build/pack-local.ps1` fixes it.
     - The second pass is slower than the first: Import updates (a read and a write per
       record) rather than inserting.

### A6: Connectors and credentials

- Credentials in the Vault, with every kind, including the OAuth 2 flows and token refresh.
- Node templates, the generic HTTP node type, and the API External Data Source kind built on
  them. A first template for a well-known system.
- The connector package format, `[assembly: GearsConnector]`, its own models and context, and
  settings with credentials.
- The `gears-connector` and `gears-node` templates, with the built-in sources moved onto them.
- The proof is generic, not ported (decided 2026-11-17): first a **CSV file connector**, then the
  External Data Sources already built (the database connections, MongoDB and LiteDB) moved onto
  the connector format. A Migrator connector such as OnBase comes after, once the format has
  settled.

**Exit:**
- A connector package added to a project brings its nodes to the palette and its tables to the
  environment's database, and a pipeline uses it.
- A node template for a REST service, signed in with OAuth 2, extracts records in a pipeline,
  and its data shows in the Query Builder.

### A7: Workflows

Next, revised 2026-11-19 (the user): Workflows come after the engine's move into Core, ahead
of A4 step 5 and A5. The canvas work below applies to Pipelines too.

- **The canvas:**
  - **More room:** the left nav folds while a workflow or pipeline is open, as it does in the
    App Builder.
  - **Data on both sides:** the left and right edges preview the data going in and coming out.
  - **The node list is in the right nav bar,** which folds itself away when not in use. No
    second left nav.
  - **Add:** a round (+) in the bottom-right corner, larger than the zoom buttons. It opens a
    "Add a next step" list by kind: External Connections, Map & Transform, Rules & Routing, Core,
    Validations, Timers & Triggers, and AI (names chosen 2026-11-19 rather than n8n's; they may
    change).
  - **Groups:** draw a group around nodes, as a labelled divider. It's only for looks and
    doesn't change how anything runs.
  - **Zoom:** the canvas should feel infinite. Raise Vue Flow's zoom limits (`min-zoom`,
    `max-zoom`) and don't bound the panning (`translate-extent`).
- **Node configuration in a large modal,** as n8n's, in place of the side inspector:
  - Input on the left, the node's Parameters and Settings tabs in the middle, Output on the right.
  - **Execute step** runs the node on the input shown, and fills the output.
- **Core nodes:** the list is the user's, still being compiled.
- Workflows on the same canvas, run by the Gears server's executor, with its limits and queue.
- Triggers: Web hook (the API Builder's stub becomes real, with its checks), Record changed
  (Event Triggers), and File arrived.
- Node templates on the server.
- HTTP request, Notify, Email, Respond, Script (Jint).
- Run in worker: hand off to a pipeline, or to a developer's node type in the worker host.
- Traces, and rerun with the same input.

**Exit:** a web hook from another system creates a record, calls an API and replies, in under a
second, and the run's trace shows every step.

**Steps** (2026-11-19), each with a review:
1. **The canvas, for both builders.**
   - The standard nodes come from Core on the server, with no Worker or build.
   - The left nav folds; the node list moves into a right nav bar that folds itself away.
   - The round (+) opens "Add a next step".
   - Groups; unbounded zoom and panning.
   - A new pipeline starts without stages.

   *Built 2026-11-19, awaiting review:*
   - **Standard nodes without a Worker:** `NodeCatalogs.Standard` describes Core's own node
     types. `GET /nodes` always lists them (marked `standard`), with the Worker's own after them
     once it's built.
   - **Kinds:** `[NodeType(Kind = NodeKind.…)]` places a node type in an "Add a next step"
     list. The enum and the lists it shows:
     - App (the default): External Connections;
     - Transform: Map & Transform;
     - Flow: Rules & Routing;
     - Core: Core;
     - HumanReview: Validations;
     - Trigger: Timers & Triggers;
     - Ai: AI, listed last.

     The standard nodes are:
     - Data Source: Core;
     - External Database and External API: App;
     - Conversion and Map: Transform;
     - Rule: Flow;
     - Validate: HumanReview.
     
     A Worker built before kinds is placed by its category.
   - **The right nav bar:** the node list (`NodePanel.vue`) and the inspector.
     - The node list lies over the canvas's right edge. The (+) or N opens it. It folds after
       a node is added or once the pointer leaves it, unless it's pinned.
     - The inspector opens when a node is selected, and can be hidden.
     - The left palette is gone.
   - **Adding from the list** puts the node after the selected one, connected from its Success.
   - **The canvas:**
     - The Studio's menu folds on Pipelines and Workflows.
     - Zoom runs from 0.05 to 4.
     - Lanes are drawn only when the pipeline has stages; without them, Tidy up lays out a
       column per step.
   - **Groups** (`groups` in the pipeline file, left out when there are none):
     - drawn with Group;
     - renamed by double-clicking the label;
     - six colors, resized from the corner;
     - moved with the nodes inside them.
   - **Tests:**
     - `PipelineTests`: groups round-trip, and the standard kinds.
     - `PipelineEndpointTests`: standard nodes before a build, and with one.
     - A browser check: the folded menu, the kinds, the fold after adding, auto-connect, a
       group drawn, named and dragged with its nodes, zoom from 0.05 to 4, and the saved file.
2. **The node modal.** Input, Parameters and Settings, Output. Execute step runs a standard node
   on the server against the input shown (sample rows, or the output of the step before).

   Decided 2026-11-19 (the user): Execute step runs **on the server**, as a **dry run**.
   - **The server's models:** the standard nodes need the project's model classes for Map's
     types, Validate's rules, and the extract nodes' copies. So the server compiles the Models
     project's own source (Gears' generated classes and the developer's partials) in memory with
     Roslyn, from Development's working copy, and loads it in a collectible context, cached until
     the source changes. The database registrations the Worker generates (`GearsWorkDatabases`)
     are compiled with it, so External Database reads the same databases, with connection
     strings from the Vault.
   - **Dry run:** `GearsModels.DryRun` stores nothing. Inserts get made-up keys, and the result
     says what would have been written ("would add 30 CrmAccountRecord").
   - **A developer's own node types** run only in the Worker, so they can't be executed here.

   - **2a, the server:** `ModelLibraries` (the compile), `StepRunner` (one node over the input
     states, with the item's result and what it emitted), `POST /pipelines/step`, and tests.
     *2a built 2026-11-19, awaiting review:*
     - `ModelLibraries` compiles `src/{Ns}.Models` (without its build output) and the generated
       `GearsWorkDatabases.cs` with Roslyn. It uses the server's own framework and Ternary.Data
       assemblies, and the same implicit usings and nullable settings as the template. The
       library is kept, by a hash of its source, in a collectible load context; a new compile
       unloads the old one. Source that doesn't compile is a 400 with its first errors.
     - `StepRunner` builds the services the Worker registers:
       - the `.gears` definitions;
       - `GearsModels.Of(…, dryRun: true)`;
       - Development's File Storage through `ProjectFiles`;
       - the Database Data Sources with Development's Vault connection strings.

       It then runs the node over each input state, or once with an empty state for a first
       step. It returns each input's outcome, the items sent on (each with its output, and
       whether it was emitted), what would have been written, the warnings logged, and the
       time. It caps at 200 inputs and 200 items returned, with a 60-second limit. A
       developer's node type or a set node is a 400.
     - `POST /api/projects/{id}/pipelines/step` (Builders): `{ pipeline, node, inputs }`.
     - **Fixed on the way:** `WorkState.Of(values)` resolved to the generic `Of<TRecord>`, so the
       extract nodes' states were shaped "JsonObject". They now have no shape until Map gives
       them one.
     - **Tests:** `StepTests` (Server, no Worker) covers the CSV read with its Converters and the
       dry-run count (nothing stored), Map over that output, Validate holding Grace, a
       developer's node type refused, and an unknown node.
   - **2b, the modal:**
     - Double-clicking a node opens it: Input on the left, Parameters and Settings in the
       middle with Execute step, Output on the right.
     - The input is the output of the step before, from its last execution, or the sample
       values typed for a first step.
     - Each step's last output is kept for the session, and the canvas shows each node's count.

     *2b built 2026-11-19, awaiting review:*
     - **Opening a node:** `NodeModal.vue` opens on a double-click, or Enter on the selected
       node. It has three panes:
       - Input, from the steps before it, with a source picker when there are several;
       - Parameters and Settings tabs: `PipelineInspector` in `section` mode, `embedded`;
       - Output: a badge per outcome, the messages, "Would add 2 in CustomerRecord", any
         warnings, then the items.
       
       `StepItems.vue` shows the items per output as a table or as JSON. A field that needs
       review is shaded, with its message on hover.
     - **Execute step** first executes any step before this one that hasn't been. Executions
       are kept until another pipeline is opened. A first step runs once, with optional
       starting values (JSON).
     - **The canvas** shows the item count on each output, and a mark for how the step went
       (all through, some held, some failed). The mark is faded once the node's settings
       change since it ran, and the modal shows "Changed since".
     - **The side panel** now holds only the pipeline's own settings: name, description and
       stages. It's closed by default, and nodes open in the modal.
     - **Browser check** (no Worker):
       - Opening Validate says Map has to be executed first.
       - Execute step runs Data Source, Map and Validate: 2 Success, 1 Review. The input is
         Map's three rows, with the holders trimmed; the output is the two that went on.
       - The counts on the canvas, then Enter on the Data Source: "Would add 2", and nothing
         stored.
       - Dark theme, and no page errors.
3. **Workflows.**
   - `.gears/workflows`, the Workflows page on the same canvas.
   - The server's executor with its limits and queue, a Manual trigger.
   - Runs with their traces, and the data previews on the canvas's sides.

   - **3a, the server.**
     *Built 2026-11-19, awaiting review:*
     - **Files:** `AutomationFiles` is the shared base, over a folder and a noun.
       `PipelineService` uses `.gears/pipelines`, and `WorkflowService` uses `.gears/workflows`.
       Workflows have the same format, checks, commits and promotion as pipelines.
     - **The Manual trigger** (`ManualTrigger`, Timers & Triggers) is a standard node. The
       item it sends on holds the values the run started with.
     - **`NodeHost`** is shared by Execute step and workflow runs. It sets up the node
       services (`NodeScope`) and runs one node over one item. A run that writes also gets the
       Project Database, on Development's database, as an existing one: nothing is migrated or
       created. It's registered by a generated `GearsServerDatabases`, compiled with the models.
     - **`WorkflowRunner`:**
       - It checks the workflow against the standard node types (a developer's type is a
         problem here).
       - It needs a node nothing comes into, and orders the nodes so each runs after every
         node feeding it. A loop is refused for now.
       - It runs each node over every item that reached it, and sends the items on along the
         connections from their outputs, emitted items included.
       - **Limits:** 30 seconds, 1,000 steps (a node over one item), and per project 2 runs at
         once with 8 waiting. Beyond that it's 429 (`GearsError.Busy`).
       - Runs are on Development, with the workflow as drawn, and they write for real.
       - Each run is a `GearsWorkflowRun` (`gears_workflow_runs`): its trigger, status
         (Running, Completed or Failed), who started it, its times, its error, and its trace.
         The trace keeps each step's input and output, up to 50 items each. The newest 50
         runs of a workflow are kept.
     - **Endpoints:** `/api/projects/{id}/workflows`:
       - list, get, check, save and delete, as pipelines have;
       - `POST /run` with `{ workflow, values }` (Builders);
       - `GET /runs?workflow=` (without the traces) and `GET /runs/{runId}` (with its trace).
     - **Tests:** `WorkflowTests` (Server, no Worker):
       - The workflow is saved in its own folder.
       - A Manual, Data Source, Map and Validate run stores Ada and Alan for real. Its trace
         has four steps, with Grace held.
       - The run is kept, and read back with its trace.
       - A Rule fails a negative Amount from the starting values.
       - A loop and a developer's node type are refused.
   - **3b, the Studio:**
     - The Workflows page, on the pipeline canvas and node modal.
     - Run with starting values. The run's counts are drawn on the canvas, and opening a
       node shows its trace.
     - A runs list, with one run's trace.
     - The canvas's sides preview the data: the trigger's input on the left, the last
       step's output on the right.

     *Built 2026-11-19, awaiting review:*
     - **One panel, two kinds:** `PipelinesPanel` takes `kind="workflow"` for the Workflows
       page, and uses the same canvas, node modal and Execute step.
       - The files go through `api.automation('workflows')`.
       - A new workflow starts at a Manual trigger.
       - The node list has only Gears' own node types, and says so.
     - **Run** asks for starting values (JSON) and runs the workflow as drawn. The trace is
       drawn on the canvas: each step becomes that node's execution, so the counts and the
       node modal's Input and Output show the run. A bar above the canvas says how it went
       (Clear removes it).
     - **Runs** opens a slide-over with the kept runs (status, time, trigger, length, error).
       Picking one draws it on the canvas.
     - **In and Out** (the right nav bar, for pipelines too) open panels over the canvas's
       sides. In is what the first steps sent; Out is what reached the last steps, from the
       executions or the run shown.
     - **Fixed on the way:**
       - Escape closes the node modal when the focus is still on the canvas.
       - A kept run's times come back as UTC: they read as local time in the runs list.
     - **Browser check** (no Worker):
       - The menu folds, and there's no "add by key".
       - Run completes, with these counts on the nodes: Manual 1, Data Source 1 and 3, Map 3,
         Validate 2. Ada and Alan are stored for real.
       - In shows the trigger's item; Out shows the two that Validate let through.
       - Map's modal shows its three rows in and out, from the run.
       - The kept run is listed and drawn again, and a new workflow has its Manual trigger.
       - Dark theme, and no page errors.
4. **Triggers and core nodes:** Web hook, Record changed and File arrived; HTTP request, Respond,
   Script (Jint), Notify and Email, the user's core node list, and Run in worker / Run pipeline.

   Split 2026-11-19:
   - **4a, workflows in every environment, the Web hook trigger, and Respond.**
     - **Environments:** a triggered run uses its environment's commit: the workflow file,
       the `.gears` definitions and the Models source there, compiled for that environment.
       It also uses the environment's database, Vault and File Storage.
     - **The address:** `/hooks/{environment}/{stub}/{path}`, beside `/apps/` and `/docs/`. The
       Web hook trigger sets the path and method, and one check:
       - none;
       - a secret in a header, compared in constant time;
       - a signature (HMAC SHA-256 or SHA-1 of the body, in a header, `sha256=` allowed);
       - an Api Key (an API Builder key of the project).
       
       The secrets are named Vault secrets. A request that fails its check gets 401, and is
       logged without its body.
     - **The run's values:** `body` (JSON, or the text), `query`, `headers` (without
       Authorization and Cookie), and `method`.
     - **Replying:** the trigger's Respond setting decides it.
       - When it's done (the default): 200 with the last step's first item. A failed run gets
         500 with the error.
       - At once: 202, and the run goes on in the background.
       - From a Respond node: its status and body (an expression), taken from the first one
         reached; 204 when none is reached.

     *4a built 2026-11-19, awaiting review:*
     - **Any environment:**
       - `NodeHost.CreateAsync(project, environment, …)` reads another environment's
         definitions at its commit.
       - `ModelLibraries.GetAtAsync` compiles its Models source there, cached per environment
         by commit.
       - The run uses the environment's own database, Vault and File Storage.
       - `GearsDefinitions.From` reads definitions from any source.
     - **`WorkflowRunner`** runs in an environment from one trigger (`startAt`). A
       `WorkflowReply` is registered in the run's services for the Respond node. Runs record
       their environment.
     - **New standard nodes:**
       - `WebHookTrigger` (Timers & Triggers), with path, method, check, secret, header,
         algorithm and reply;
       - `Respond` (Core), with a status, a body expression (the item's values when it's
         empty), and a content type. The first one reached answers.
     - **`WebHooks`** finds the environment's workflow with that path and method (the method
       is a 404 when only the path matches) and checks the call:
       - a secret, in constant time;
       - an HMAC, hex with an optional `sha256=` prefix, or base64;
       - an Api Key of that project and environment.
       
       A refusal is logged without the body. The run's values are `body`, `query`, `headers`
       (without Authorization, Cookie or Proxy-Authorization) and `method`. Bodies are capped
       at 1 MB.
     - **The endpoint:** `/hooks/{environment}/{stub}/{**path}`, anonymous, beside
       `/apps/` and `/docs/`.
     - **The Studio:** the Web hook trigger's modal shows its address in the current
       environment, with a copy button.
     - **Tests:**
       - `WebHookTests` (no Worker):
         - a secret check with Rule and two Respond nodes (201 with 10, and 422);
         - a wrong or missing secret gives 401, a wrong method or unknown path gives 404;
         - a signed GitHub-style hook echoes the call when done (no Authorization in the
           headers), and a bad signature gives 401;
         - at once gives 202, and the run is kept;
         - the runs are named by their trigger.
       - `WebHookEnvironmentTests` (Integration, a promotion):
         - Testing's address and Testing's secret work, and Development's secret is refused;
         - Map and Validate against Order as compiled at Testing's commit give 201, or 422
           for a number that's too long;
         - the runs record Testing.
       - A browser check: the address in the modal, and calling it gives 201 with "A-7".
     - **Noted:** in expressions, nested members match case exactly (`body.Amount`), while
       top-level names don't.

   - **4b, Record changed and File arrived.** A file uploaded to File Storage, or a record
     written through the app's API, starts the workflows that listen for it.

     Decided 2026-11-19 (the user): **proxy now, app hook later.** Record changed fires for the
     writes Gears sees: API calls through its proxy (Api Keys, the App Builder's pages) and
     workflows' own writes. A save hook in Ternary.Data, reporting every write the app makes,
     comes later. The core nodes start with the planned set, and the user's list follows.

     *4b built 2026-11-19, awaiting review:*
     - **The File arrived trigger** filters by a name or a `*`/`?` pattern, and by a data
       source. Its values hold `file`: id, name, size, data source, and who uploaded it. It's
       raised by uploads to File Storage and by External Data Source file uploads.
     - **The Record changed trigger** takes a model (its class name; the API route's `order-line`
       matches `OrderLine`) and a change (any, created, updated or deleted). Its values are
       `model`, `change`, `ids` and `records` (the records only for Gears' own writes). It's
       raised:
       - by the proxy, after a write it forwarded succeeds (not a relation's; the id from the
         path when there is one);
       - by `GearsModels.Written`, which runs that write have, for workflows' inserts and
         updates, one event per write with all its records.
     - **`AutomationEvents`** starts every matching workflow in the environment, in the
       background. A run's events carry its depth, and beyond 3 runs deep an event starts
       nothing, so a workflow writing what it listens for stops.
     - **Fixed on the way:** saving a workflow (or a pipeline) restarted the running app,
       because a new commit restarts what's running unless only files it doesn't read changed.
       Now the app skips workflows and pipelines, and the Worker skips workflows
       (`AppHostManager.Unread`).
     - **Tests:**
       - `EventTriggerTests` (no Worker):
         - a CSV upload starts the `*.csv` workflow, with the file in its values, and a
           `.txt` starts nothing;
         - a workflow's two copies start a Created workflow, with both ids and records;
         - a workflow that writes its own trigger's model runs three times and stops;
         - file name patterns.
       - `AppHostingTests` (Integration): saving a workflow leaves the app running, and a
         product created through the proxy starts the Record changed workflow.

   - **4c, the core nodes:** HTTP request, Script (Jint), Set values, Branch, Notify and Email,
     Run pipeline (hand off to the Worker), and the user's core node list. Split 2026-11-19:
     - **4c-1, nodes that need nothing new from the server:**
       - **Set values** (Map & Transform): a list of names (`customer.name` reaches inside),
         each with a value, a `{{ }}` expression or text. *Keep the rest* is on by default;
         turning it off keeps only the values set.
       - **Branch** (Rules & Routing): named cases, each with a condition. The item leaves
         by the first case that holds, or by Otherwise. Each case is an output.
       - **Script** (Core): JavaScript in Jint, with a time limit, a memory limit and a cap
         on statements. The item's values are `item`. `gears` gives `log`, `output(name)`,
         `fail(message)` and `emit(values, output)`. It has no access to the network, files
         or .NET.
       - **HTTP request** (External Connections):
         - a method, an address, query values, headers and a body, all of which take `{{ }}`;
         - authentication from a Vault secret: Bearer, Basic, or a header;
         - the response kept in a value (`response` by default) with its status, headers and
           body;
         - a status outside 2xx is a Failure unless that's turned off;
         - a timeout.

         Execute step (a dry run) sends only GET and HEAD. The other methods show the
         request they'd send.
       *4c-1 built 2026-11-19, awaiting review:*
       - **The nodes** are in Core (`Pipelines/Standard/CoreNodes.cs`), so the server and the
         Worker both run them:
         - **Set values** (`SetValues`): the values are worked out on the item as it came in.
           A name matches one that's already there, ignoring case.
         - **Branch** (`Branch`): First or All. With All, a copy of the item leaves by each
           case that holds. A case's output exists as soon as it's named
           (`OutputsFrom` now also reads objects' `name`).
         - **Script** (`Script`): Jint 4.18, strict mode.
           - Limits: 1–30 s (5 by default), 32 MB, 5 million statements, recursion depth 256.
           - No CLR access, no `require`, and no network or files.
           - `gears.log` lines are the step's message.
           - Errors give the script's own line number.
         - **HTTP request** (`HttpRequest`):
           - Credentials come from `IGearsSecrets` (the environment's Vault).
           - `NodeRunOptions.DryRun` marks an Execute step.
           - The server's pooled `IHttpClientFactory` client is named `Gears.HttpRequest`.
           - Responses are capped at 5 MB. A JSON body is parsed; anything else is kept as
             text.
           - Authorization, Cookie and the auth header never appear in a trace.
       - **Settings:**
         - New pickers: assignments, cases, script, pairs, secret, names and template (text
           with optional `{{ }}`).
         - `[ShownWhen]` shows a setting only for some values of another; for example, User
           only for Basic.
       - **The Studio:**
         - `NamedRows` edits values, cases, headers, query values and outputs, checking each
           expression.
         - Script uses the Monaco code field.
         - Secrets are picked from Development's Vault.
         - Fields hide by `when`. A Branch card's handles follow its cases.
       - **Tests:**
         - `CoreNodeTests` (Pipelines):
           - Set values, keeping or dropping the rest;
           - Branch, First and All, and the check that an output isn't a case;
           - Script changing, replacing, routing and emitting;
           - ten failures, including the sandbox, the time limit and memory;
           - HTTP with a Bearer secret, query, headers and a JSON template;
           - error statuses, kept or allowed;
           - bad addresses and missing secrets;
           - a dry run.
         - `CoreNodeWorkflowTests` (Server, no Worker):
           - a web hook through all four nodes to a fake CRM and back;
           - the trace has Branch's output and the script's log, and no token;
           - Execute step doesn't send the POST.
         - A browser check:
           - the HTTP request calls a second workflow's hook on the same server: 201 "CRM-N-1
             large", and a small order goes by Otherwise;
           - the modals' rows, cases and Script editor;
           - Header authentication hides User;
           - Execute step shows the POST unsent;
           - dark theme, and no page errors.
       - **Noted:** the HTTP request can reach any address the server can, including internal
         ones. A list of allowed hosts per environment can come later if that's needed.
     - **4c-2, nodes that need the server's help:** Notify, Email (a mail server set up for
       each environment), and Run pipeline (hand off to the Worker). The user's list follows.
       Decided at 4c-1's review (2026-11-19):
       - **Email:** each environment has its own mail server (SMTP), set up on a new
         Environment › Mail page, with the password as a secret in its Vault.
       - **Notify:** posts to a chat channel's incoming web hook (Teams, Slack, Discord or
         Google Chat), whose address is a Vault secret. No Studio inbox.
       - **Run pipeline** moves to the background Worker step, so it's built where pipelines
         are run.

       *4c-2 built 2026-11-19, awaiting review:*
       - **Mail servers** (`Mail/MailServers.cs`, table `gears_mail_servers`):
         - kept by Gears, not in git, one per environment, so promotion doesn't bring them;
         - server, port, security (Automatic, STARTTLS, TLS or None), an optional user with
           the password's Vault secret, and the From address and name;
         - sent with MailKit 4.18.2 (MIT), with a 30 s limit and at most 50 addresses;
         - a test email goes to the signed-in user;
         - `GET`, `PUT` and `DELETE /api/projects/{id}/environments/{env}/mail`, and
           `POST …/mail/test`: Viewers read, Builders change and test.
       - **Email** (`Email`, External Connections):
         - To, Cc, Bcc and Reply to take `{{ }}`: text split by commas, or a list's items;
         - a subject, and a body in text or HTML; in HTML, values are encoded, so an item
           can't add markup;
         - what was sent goes in a value (`email` by default) with its message id;
         - Execute step doesn't send: it shows the email a run would send.
       - **Notify** (`Notify`, External Connections):
         - a title and a message, each with `{{ }}`;
         - Teams gets an Adaptive Card; Slack, Discord and Google Chat get their text
           formats;
         - the web hook's address works as a password, so messages name the service, never
           the address;
         - only https addresses; Execute step doesn't post.
       - **Messages:** `Expressions.Render` works out text up to 100,000 characters (an
         expression is at most 2,000), with each value optionally encoded. The new
         `message` picker is a larger box that checks each `{{ }}` in it.
       - **The Studio:** the Mail page under Environment, after Vault.
       - **Tests:**
         - `CoreNodeTests` (Pipelines): Email composed from the item, with long HTML
           encoded; Execute step; no recipients and a refusal; Notify's formats for each
           service, the Teams card, failures that don't show the address, and Execute step.
         - `MailWorkflowTests` (Server), against a small SMTP server in the test:
           - a bad From address is refused, and a missing password secret is reported;
           - the test email signs in with the Vault's password;
           - a web hook's order is emailed (Bcc kept out of the headers) and posted to
             a chat web hook;
           - no password or hook address in the run kept;
           - Execute step sends and posts nothing;
           - with the mail server removed, the Email node fails and says where to set one up.
         - A browser check, against an SMTP sink in the script:
           - the Mail page set up with sign-in off, saved, and a test email received;
           - a web hook's order emailed with the name HTML-encoded;
           - the Email modal's large Body box flags an expression that doesn't read;
           - Execute step sends nothing;
           - the Notify modal shows its service and Vault secret;
           - a reload keeps sign-in off; dark theme, and no page errors.
5. **The exit test.** No standard node wrote a record yet, so Import comes forward from A4
   step 5 (without lineage, which stays there with the Code node).

   *Built 2026-11-19, awaiting review; the A7 exit test passes.*
   - **Import** (`Import`, Core, `Pipelines/Standard/ImportNode.cs`):
     - saves the item's values (or a value's, such as a web hook's `body`) as a record of a
       Project Database model;
     - Create, Update or Upsert; Update and Upsert find the record by a key property, and
       more than one match is a Failure;
     - the saved record, with its Id, goes in a value (`record` by default), and the item
       points to it (`HandOff`);
     - the write starts Record changed workflows (the depth guard of 4b still applies);
     - Execute step writes nothing: a created record gets a made-up Id, and Update or
       Upsert says what a run would do.
   - **No compile wait on the first run:** the server compiles a project's models the first
     time a workflow needs them (2–7 s). `ModelLibraries.Warm` now does it in the background
     after a model build and after a workflow's save, for projects with workflows.
   - **Tests:**
     - `ImportNodeTests` (Pipelines, SQLite): create from `body`, with the item pointing to
       the record; update and upsert by a key; six failures, each saying why; Execute step.
     - `WorkflowExitTests` (Server, no Worker): a web hook upserts an Order, posts it with a
       Vault token to a shipping API, and replies 201 with the order's number and the tracking
       number. Both calls answer in under a second (521 ms and 81 ms here, after the save's
       warm-up); the records are in the Project Database, the API got each one's Id, and the
       trace shows hook, save, ship and reply, each Success, without the token. The same
       order again updates its record.

### Later

- A Workflow step that waits for a person, or for a time, measured in days.
- Pipelines started by a workflow (the Run pipeline node, with the background Worker; moved
  from 4c-2), and the other way around.
- Moving the canvas into Gears UI, if pages ever need it.
- States in File Storage instead of the database, for very large runs.

## Decisions

Decided 2026-11-17:
1. **Names:** Pipelines (bulk, ETL style) and Workflows (single runs, n8n style).
2. **One engine with two modes:** one definition format and one set of node types, run two ways.
3. **Definitions in git,** in `.gears/pipelines` and `.gears/workflows`, promoted with the
   commit. This replaces D11a's numbered versions in the Gears database, and matches pages and
   `.gears/api.json`.
4. **Workflows run on the Gears server.** Pipelines run in the worker host.

5. **Pipelines use both a stored record and passed data.** The source record is stored as a
   model and never changes. The in-transit data is a state, JSON passed from node to node, and
   it's stored after each node against that point in the run. See
   [How a pipeline handles data](#how-a-pipeline-handles-data).
6. **Rollback reaches only Gears-owned data.** It returns items to an earlier state and removes
   or restores what an import wrote to Gears-owned targets. An external target gets an optional
   undo node.
7. **Order:** pipelines first, then workflows.
8. **Shapes are models in the Model Builder,** pulled in from an external connection or a file,
   or designed. Gears helps build them where it can, and the Builder confirms and corrects them.
9. **The JSON mapping comes first,** with new attributes later only for what the current ones
   don't cover.
10. **States store only changes,** with a whole state where the shape changes and every tenth
    node.
11. **Authentication both ways:** credentials in the Vault for calling other systems, and
    checks on web hook triggers. **Node templates** describe REST connectors as JSON, as n8n's
    declarative nodes do.
12. **"Shape / Model"** is the glossary term for a model that only describes a structure.
13. **Credentials can be service or personal.** Service credentials are preferred and
    recommended; personal ones are allowed, because some systems need them.
14. **The first connector is generic:** CSV files, then the External Data Sources already built.
    Migrator connectors (OnBase) come later.
15. **Field results live inside the state,** patched with it. The engine keeps running counts
    per node and field, so Reviews and Analyze don't scan every state to count them.

Decided 2026-11-18 (A4):
16. **Shapes are a kind of model:** a model with the Shape switch, beside the others in the
    Model Builder. It has a class and rules, and no table or migrations.
17. **Map interprets its mapping with a shared engine.** The Converters engine and the file
    readers move to a library that both Gears and the Worker use. Map reads the JSON mapping as
    it runs, so a change needs no build. This replaces "generated as C#" in
    [Built-in nodes](#built-in-nodes); generating can come later if it's ever needed.
18. **Extract reads a CSV from the environment's File Storage,** with an External Data Source
    (file kind) giving its format and model. Each environment imports its own file.
19. **Gears creates the source model on request,** from the data source's model, in a Sources
    category. It's then an ordinary model that can be edited.
20. **Standard nodes per stage,** built into the Runtime (revised A4): Data Source, External
    Database and External API (a stub) for Extract; Conversion and Map; Validate and Rule;
    Import; and Code. Organize's Split and Combine come later.
21. **An output per picked model** on an Extract node. When an External Data Source is built,
    each of its models can also be **added to the Project Database**: a linked project model
    with its own class and table, which Extract writes the source records into. This is how
    decision 19's source model is made.
22. **Conversion's Converters live on the node,** starting from the property's Conversions tab.
23. **The Code node is generated into the Worker** as a `Node<>` class around your
    `RunAsync` body, and compiled with its build.

Decided 2026-11-19 (the user):
24. **The engine moves into `Ternary.Gears.Core`,** and the Worker references Core's package.
    This replaces D20's `Ternary.Gears.Runtime`.
25. **Custom nodes are built in a node project** (from a template) and pushed with the CLI. The
    Worker is something Gears generates in the background to run pipelines.
26. **Standard nodes are available without a Worker,** to Pipelines and Workflows alike.
27. **Stages aren't laid out by default.** Pipelines can call each other instead.
28. **Workflows come next,** with the canvas changes in A7 for both builders: the folding left
    nav, previews of the data on each side, the node list in an auto-folding right nav bar, a
    large round (+), groups, unbounded zoom, and an n8n-style modal for a node's configuration.

Decided 2026-11-20 (the user):
29. **Pushed node packages are kept in the project's git,** as `.nupkg` files under
    `.gears/nodes/`. Each environment runs the packages at its commit, so promoting the commit
    promotes them, as with pipelines.
30. **The Worker leaves the repo.** Gears generates it in a server-side folder for each
    environment's commit and builds it with that commit's packages. Node types in an existing
    `src/{Namespace}.Worker` move to a node project, which Gears offers to do.
31. **The move puts the node project in the repo,** at `nodes/{Namespace}.Nodes`. Gears packs it
    and commits the package to `.gears/nodes`. The source stays versioned with the project, and
    it can use the project's models by type. After a change, its developer runs
    `gears nodes push` there.
32. **Only the Environment page starts the Worker.** A run on a Worker that isn't running is
    refused, as now. Runs don't start it.

Decided 2026-11-20 (the user, step 4):
33. **"Add to pipeline", not "Run pipeline".**
    - The item is queued in the other pipeline, and that pipeline's workers pick it up with
      their next batch.
    - In a workflow, the node adds the item and the workflow goes on at once, with the run it
      joined in a value. A web hook can reply "added" straight away.

Decided 2026-11-20 for A5 (the user):
34. **The server reads and changes runs in the environment's database.** It opens the work
    tables directly, through Core's database store, so runs show while the Worker is stopped.
    A correction requeues items, and the Worker's next claim picks them up.
35. **Reviews cover every held item, plus a Gate node.**
    - **Held items:** whatever Validate, Rule or any node's Review result held.
    - **The Gate node:** holds items for approval, or only those matching a condition.
    - **What a person can do:** approve, reject, or correct values, for one item, a selection
      or all.
36. **The Gears server fires Schedule triggers.**
    - **A workflow:** the server runs it.
    - **A pipeline:** the server starts it in the environment's running Worker. A stopped Worker
      misses the time, and that's logged (decision 32).
37. **Rolling back an import deletes and restores.**
    - **Created records:** deleted.
    - **Updated records:** get their earlier values back. Import keeps a record's values from
      before it changed them, with its lineage.

Decided 2026-11-21 for A5 step 4 (the user):
38. **Analyze profiles in two places.**
    - **A node, per run:** an Analyze node in a pipeline profiles each item as it passes, and the
      workers add to the run's running counts, as with field results.
    - **The Studio, on a model:** a Profile button on a Project Database model has the server
      read its table and profile it on demand.
39. **Analyze compares with a target.** An optional target model or shape: per property, it
    counts the values that won't fit (too long, the wrong type, missing where required).
40. **A run's profile is kept in the environment's database,** in a work table of its own
    (`gears_work_profile`) beside the counts. The server reads it as it reads runs.

Decided 2026-11-21 for A5 step 5 (the user):
41. **Schedules fire in every environment they're in,** Development included. Each environment
    has a Schedules switch (on by default, not in git) to stop them there.
42. **A page action starts workflows and pipelines.** A "Run automation" page action names a
    workflow or a pipeline with a Page action trigger and passes the selected rows.
    - **A workflow** runs on the server and can give the page a result for Then.
    - **A pipeline** starts in the running Worker, an item per row.
43. **The Page action trigger says who may run it:** a role (Viewer by default). The server
    checks the caller's role in that environment.

## Open questions

- **A workflow's hand-off to the worker host:** does a "Run in worker" node end the workflow, or
  wait for the result (with a limit), so a web hook can reply with it?
- **A worker host for workflows only:** a project with workflows and no pipelines needs no worker
  host, unless a workflow uses a developer's node type.
- **Core nodes:** the user's list, to come.

- **Scale targets:** how many records the largest migration had, how many workers, and how long
  it ran. These set the state storage and retention defaults.
- **Who may do what:** the roles that may start, approve, roll back, and edit automations.
- **Licensing:** whether automations, workers or connectors are limited by tier.
