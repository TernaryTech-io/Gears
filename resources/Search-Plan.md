# Search: a plan (2026-12-23)

Search for records by their properties, and for files by their metadata, tags and linked
records. A basic search runs on the Project Database in every project. Search engines
(OpenSearch first, Elasticsearch second) are connected for advanced search, as connectors, and
kept up to date by a System pipeline in each project's Worker. Gears doesn't build a search
engine of its own.

The user's brief, 2026-12-23:
1. Basic search that makes records (by properties) and files (by metadata, linked records,
   tags) easier to find.
2. Basic searches are translated into safe queries in the background.
3. Native integrations with tools built for search: OpenSearch (free, self-hosted) and
   Elasticsearch (enterprise). Open to other tools.
4. The most value for the effort, with a rich user experience.

## Why not a search engine of our own

Compared on 2026-12-23:
- **An engine of our own** (Lucene.NET embedded, for example) means building tokenizing,
  ranking, fuzzy matching, facets, highlighting, index rebuilds and recovery. An index on local
  disk also isn't shared between the Server, the Worker and several app instances. It's the
  most work, and it keeps costing after it's built.
- **Each database's full-text search** (SQL Server full-text, Postgres `tsvector`, SQLite FTS5,
  MongoDB text indexes) works differently on each provider, and not at all on some (LiteDB,
  CSV, Snowflake). Gears supports all of them.
- **Search through the Project Database's queries, plus connected engines** reuses the query
  layer Gears already has, and leaves ranking and scale to tools built for them.

| Engine | What it brings | Fit for Gears |
|---|---|---|
| **OpenSearch** | Apache 2.0; self-hosted, or managed by AWS | The first engine (SR4) |
| **Elasticsearch** | Enterprise features and Elastic Cloud; also offered under AGPL | The second (SR6), through the same REST layer |
| **Meilisearch, Typesense** | Fast typo-tolerant search as you type; easy to run | An idea (SR8). Check each one's licence for the features used |
| **Azure AI Search** | Fits customers on Microsoft 365 and Azure | An idea (SR8) |
| **Postgres full-text** (`tsvector`, `pg_trgm`) | Full-text with no extra server | An idea (SR8), for the database search on Postgres only |

## Terms

- **Search engine:** a connected OpenSearch or Elasticsearch server.
- **Search index:** what Gears keeps in a search engine for one environment.
- **Search pipeline:** the System pipeline that keeps an environment's search index up to
  date, in the project's Worker.
- **Database search:** search that runs as Project Database queries, with no engine.

A storage's **Index pipeline** (scan, read properties, record files) keeps its name. In the
Studio and in code, search always says *search index* or *search engine*, never just *index*.
These terms go into [glossary.md](glossary.md) when SR1 is built.

## What there is today

| Part | Where | State |
|---|---|---|
| Table and Cards search box | `ComponentCatalog.cs` (`searchable`, the `search` event, the `setSearch` action) | done: `contains` over the text columns shown, on the server |
| Filters | `DataFilter`, `FilterOperator`, `ContainerFilter` (`PageDataService.cs`); the Query Builder; saved queries | done: field, comparison and value, translated by Gears.Data.Query. This is the "safe query" layer |
| Files as a query source | `QuerySchema.Files`: id, name, MIME type, size, file type, storage, path, hash, uploaded and deleted | done. **Tags and metadata aren't fields** |
| Records' files | `FileLink` joins: a model's `Files`, a file type's `File` (`QuerySchema.cs`) | done |
| Tags and metadata | `FileRecord.Tags` (a JSON array) and `FileRecord.Metadata` (a JSON object, with the `source.*` properties a scan reads) in Gears.Data | stored as text, so the database can only match them with `contains` |
| Model access | `ModelAccess.cs`: per User Group, per model, create, read, update and delete | done; per model, **not per record** |
| File access | File Category grants, applied to queries by `FileQueryLimits` (only the file types seen) | done; per category, **not per file** |
| Record changes | `AutomationEvents.RecordChangedAsync`, raised by the app proxy (`HostingEndpoints.cs`) and by pipelines (`NodeHost.cs`) | done. **Bulk and upsert writes give no ids**, and the app's own code writing to its database isn't seen |
| File changes | `ProjectFiles` (upload, tags, metadata, links, delete); the storages' Index pipelines | done |
| Pipelines | run by the project's Worker, one or more per environment (`AppHostManager`, `HostedPart.Worker`); System pipelines such as `index-{storage}` written by Gears (`IndexPipelines.cs`) | done. A project has a Worker only when it runs pipelines |
| Connectors | credentials in the environment's Vault, a client, capabilities (Storage), nodes, options (glossary: Connector) | done; shipped ones include S3, Box and Dropbox |
| Linking a file to a record | the Studio's `ExplorerInfo.vue`, Linked tab, Link to record…: choose a model, then **type the record's id** | done. The app's built-in Files page (`AppFilesPage.vue`) shows **no details panel** at all |
| Known limits | queries filtered in memory when a provider can't translate them (issue #4); no `[DbIndex]` on a column added to an existing table | open |
| File contents | full-text search of file contents | out of scope (decision 13.12); SR7 would reopen it |

**The access model matters here.** Access is decided per model and per file category, never
per record or per file. A search engine can enforce it at query time with a filter on the
models and file types the caller may see, as `FileQueryLimits` does for queries. No permission
lists are stored on the indexed documents, and changing a grant needs no reindexing.
Per-record access, if it ever comes, would change this (decision 6).

## Shape of the design

- **Two tiers, one experience.**
  - The database search runs in every project, on every provider, with no setup.
  - A connected engine adds ranking, typo tolerance, facet counts and highlighting.
  - Pages and the Studio use the same search UI either way.
- **One request, two providers.** A `SearchRequest` holds:
  - the text;
  - the scope (models, files, or both);
  - filters (`DataFilter`, as pages already use);
  - the facets asked for;
  - the sort;
  - the page.

  `ISearchProvider` runs it. The database provider turns it into Gears.Data queries through
  `QueryRunner`. An engine provider builds the engine's query from typed objects, never from
  joined strings.
- **Users' text is plain text.** It goes to the engine as a value (`multi_match` or
  `simple_query_string` with the operators limited), never as `query_string`. A user can't
  write regular expressions, leading wildcards or field syntax.
- **A search is a form, built and then run** (decision 7). Someone chooses a model (or Files),
  fills in criteria on its properties, each with the comparisons that suit its type, and
  presses Search. A table's filter changes the list as it's typed; a search runs once it's
  built. Each criterion becomes a typed filter (`FilterOperator`).
- **Capabilities.** A provider says what it can do: relevance, fuzzy matching, facet counts,
  highlighting, file contents. The UI shows only what the provider can do, as storages report
  `NativeHold`.
- **The database is the truth. The engine is a copy.**
  - The engine query filters on the models and file types the caller may see.
  - Then Gears reads each page of hits back by id, through the normal read path (model access
    and File Category grants), and drops any it can't read.
  - A stale or wrong document can make a result missing, but never a leak.
- **Indexing is a System pipeline in the project's Worker** (decision 2):
  `.gears/pipelines/search.json`, in the System group, like a storage's Index pipeline.
  - It runs in each environment's Workers. An environment with far more records gets more
    Workers, without changing the other environments or the server.
  - Its nodes hold the configuration: which models, fields and file types go to the engine,
    and the engine itself.
  - Its runs show what happened: each run's counts per node, its errors and its retries, on
    the Automation pages like any pipeline's.
  - The Builder can change it like any pipeline, for example by adding a node that works out a
    field before the engine node.
- **Changes wait in a queue in the Project Database.**
  - A record or file change writes a row to `GearsSearchChange`, beside the vault, as File
    Category grants are kept, so the server, the app and the Worker share one table.
  - The pipeline's Search changes trigger takes rows in leased batches, so several Workers
    share them without taking the same rows.
  - An engine that's down never blocks a save. The rows wait until it's back.
  - A scheduled reconcile covers what the queue can't see (decision 3).
- **Engines are connectors, swapped by changing a node.**
  - OpenSearch and Elasticsearch are connectors, like S3 or Box:
    - a credential in the environment's Vault;
    - a client;
    - a **Search** capability, which the server queries with;
    - an Index node for the search pipeline.
  - Moving to another engine means replacing the pipeline's engine node and rebuilding. The
    change is promoted like any pipeline change.
  - Each environment's Vault has its own credential, so Development and Production point at
    different servers, a small one for Development for example. An environment whose
    credential isn't set doesn't index, and uses the database search.
- **The server finds the engine through the pipeline.** The search endpoint reads the
  environment's search pipeline, at the environment's commit, for:
  - the engine node's connector, credential and index prefix;
  - the fields and facets the read nodes send.

  Queries stay in the server for now, because it does the access check and the re-check
  (decision 13).
- **Index names.** An environment's indexes are named `{prefix}-{project}-{environment}-records`
  and `-files`, behind aliases, so a full rebuild switches over without downtime.
- **On by default, like the API.** Every Project Database model and dataset is searchable, over
  its text fields, as every one is in the API (`ApiSettings.Default`). `.gears/search.json`
  keeps only the models that differ (decision 4):
  - left out of search;
  - their searchable fields;
  - their facets;
  - their title field (shown in results).

  It's promoted with the environment like `.gears/model-access.json`. The database search uses
  it, and the search pipeline's read nodes start from it (decision 11).
- **Who may search is part of the API's permissions** (decision 10). Search is a fifth
  operation beside create, read, update and delete:
  - `ApiOperation.Search`;
  - a `Search` flag on the API Builder's model settings (what keys may do);
  - a `Search` flag on `ModelGrant` (what User Groups and roles may do; model grants can name
    a role, Viewer or Editor, as File Category grants can).

  The app's API and Gears' search endpoint both check it. Search never shows more than Read
  allows: a hit is always a record the caller can read.
- **Files.** The Read files for search node takes every file type by default, and can be
  narrowed to some file types, categories or storages. It sends:
  - name, path, MIME type, storage, file type and category;
  - tags and metadata (Gears' own and `source.*`);
  - the linked records' titles and ids;
  - when and by whom the file was uploaded.

  Deleted files are left out.
- **Only the Project Database's models.** External data sources (databases, CSV) get the
  database search only, since they don't report changes (decision 5).

### New and changed records

| Record | Where | Holds |
|---|---|---|
| Search settings (new) | `.gears/search.json` in the repository, promoted | Only the models that differ from the defaults: left out, or their searchable fields, facets and title field |
| `ApiOperation` (changed) | `ApiCall.cs` | Gains `Search = 16` |
| API model settings (changed) | `.gears/api.json` | Gain `Search`: whether keys may search the model. Missing means the same as `Read` |
| `ModelGrant` (changed) | `.gears/model-access.json` | Gains `Search`. Missing means the same as `Read`, so grants made before search keep working |
| `ModelAccessFile` (changed) | `.gears/model-access.json` | Gains `Roles`: grants by model name, then role (Viewer or Editor), beside today's `Models` (by model, then group). Files written before keep their meaning |
| The search pipeline (new) | `.gears/pipelines/search.json`, in the System group | Its triggers, read nodes and engine node, with their settings |
| `GearsSearchChange` (new table) | the Project Database, beside the vault (decision 2) | Kind (record or file), model, id, change, when, attempts, next try, last error, leased by, leased until |
| `GearsSearchState` (new table) | beside it, written by the engine node | Per index: mapping version, live alias target, last full build, document counts, last error |
| Engine credentials | the environment's Vault, through each connector's credential shape | URL, basic authentication or an API key (AWS SigV4 later) |

The new tables can have indexes. The changes to `.gears/api.json` and `.gears/model-access.json`
are in files, not tables. No indexed column is added to an
existing table, which would stop the server starting on older databases.

## Phases

### SR1: The search request and the database search

The contract, and the database provider behind it.

- **`SearchRequest`, `SearchResult` and `ISearchProvider`** in `Gears.Core/Search/`.
  - A result is a list of hits. Each hit holds its kind, model, id, title, the fields matched,
    and a score (none for the database).
  - A result can also hold facets, with counts when the provider supports them.
- **Search as an API operation** (decision 10):
  - `ApiOperation.Search`, with `Search` on the API Builder's model settings and on
    `ModelGrant`; missing means the same as `Read`;
  - `ModelAccess.Allows` checks it like the other operations;
  - model grants can name a role (Viewer or Editor) as well as a group, for every operation,
    matched exactly as File Category grants match roles. `Validate` refuses other roles;
  - search needs Read too: a grant of Search without Read is refused when it's saved;
  - the app's API gains a search endpoint per model, checked through the proxy like the others.
- **`DatabaseSearchProvider`.**
  - Text becomes `contains` filters over the model's searchable fields, joined by OR. A model
    with no search settings uses its text fields.
  - A model left out of search, or that the caller may not search, isn't searched.
  - Filters become `DataFilter`s.
  - The search runs through `QueryRunner`, so model access and `FileQueryLimits` apply as they
    do today.
- **Tags and metadata become file fields** in `QuerySchema.Files`:
  - `Tags` takes *has tag*, matched as `"tag"` inside the JSON array, case aside. This finds an
    exact tag only, so `inv` doesn't match `invoice`.
  - `Metadata` takes *property equals* and *property contains*, given the property's name.
  - Both translate on every provider, or fall back to filtering in memory (issue #4).
  - If this can't be done in Gears, it's a Gears.Data change (pack, push, bump
    `GearsDataVersion`).
- **Files by linked record.** File search can filter on "linked to a record of model X", and on
  "linked to a record whose field Y …", through the `FileLink` join.
- **An endpoint** for the Studio and the page runtime, per environment: a search across models,
  files, or both.

**Exit:**
- A search for text finds records of two models and files by name, in one request.
- On Invoices, "vendor contains Acme, status is Paid, invoice date after 2026-01-01" finds
  exactly the matching invoices.
- A file search by tag finds exactly the tagged files on SQLite, Postgres, SQL Server and
  MongoDB.
- A search by metadata (`source.pdf.author = …`) works on the same providers.
- A user in a group without read on a model gets no hits from it. A user who can't see a
  category gets none of its files.
- A group with Read but not Search on a model can still list its records in a Table, but gets
  no hits from it. A model-access file from before search searches exactly as it reads.
- A Viewer role grant with Read and Search lets every Viewer search the model with no group,
  and doesn't reach Editors. A Viewer granted Update still can't write.

### SR2: The search experience

The UI. It works on the database search and does more with an engine (SR5).

- **The search form,** a Gears UI component, so the Studio and the apps share it (it needs a
  Gears UI release):
  - a model to search (or Files);
  - criteria on its properties: choose a property, a comparison that suits its type, and a
    value. Choices come from datasets, file types, file categories and tags;
  - an optional "any text field contains", across the model's searchable fields;
  - a Search button. Nothing runs until it's pressed;
  - results in a list, with each record's title field.
- **Comparisons by type** (the existing `FilterOperator`s):

  | Type | Comparisons |
  |---|---|
  | Text | is, is not, contains, does not contain, starts with, ends with, is empty, is not empty |
  | Number, date | is, is not, greater than, greater than or equal, less than, less than or equal, is empty, is not empty |
  | Choice, dataset | is, is not, is one of, is none of, is empty, is not empty |
  | Yes/no | is |
  | Tags | has tag, doesn't have tag |
  | Metadata | the property's name, then the text comparisons |
  | Linked record | linked to a record of a model, optionally with criteria on that record |

  Ranges (between) come later (SR9).
- **Link to record by search.** The File Explorer's Linked tab, in Link to record…, finds the
  record with the search form instead of asking for its id: choose the model, fill in
  criteria, run the search, pick the record, link it.
  - It's in the Studio's `ExplorerInfo.vue`.
  - It's also in **the app's Files page**, which gains the details panel it doesn't have today:
    Details, Metadata, Tags and Linked.
  - Linking needs Change on the file's category. Finding the record needs Read and Search on
    its model.
- **A Search component for pages:** the search form on a page. It can drive a Table or Cards
  (the existing `setSearch` action and filters), or show its own results.
- **The Studio's Files page:** the search form over Files: name, tag, metadata, file type,
  category and linked record, across every folder and storage, with results in the File
  Explorer's list.
- **Search settings in the Studio:** in the Model Builder, a model's Search tab (searchable or
  not, searchable fields, facets, title field), written to `.gears/search.json`.
- **Search in the permission screens:** a Search column in the API Builder, and in the model
  access grants beside Create, Read, Update and Delete. Model access grants can add a role
  (Viewer or Editor) as well as a group, as the File Categories' Access tab does.
- **States:** nothing searched yet, no results, too many to count, the engine unavailable (the
  database search used instead).
- **Not in SR2:** saved searches (decision 8).

**Exit:**
- In the app's Files page, a file's Linked tab finds an Invoice by vendor and status, and links
  the file to it, without anyone typing an id.
- The same works in the Studio's File Explorer.
- A page with a Search component finds records by its criteria, and the Table beside it
  follows.
- On the Files page, "tag is invoice, linked to a Customer whose name is Acme" finds the right
  files.
- Each comparison offered suits its property's type.
- Each of these is checked in every density, and with classic scrollbars measured, not just
  in screenshots.

### SR3: The search pipeline

The search pipeline and its built-in nodes, built and tested against a fake engine before any
real one.

- **`ISearchEngine`** (the Search capability): create a mapping, bulk index, delete, search,
  aliases. A fake connector keeps documents in memory for tests, as `FakeBox` does for Box.
- **The change queue** (`GearsSearchChange`), written by:
  - the app proxy's record changes (beside `RecordChangedAsync`);
  - pipelines' writes (`NodeHost`);
  - `ProjectFiles`: upload, tags, metadata, file type, links, rename, delete, restore, purge;
  - the storages' Index pipelines, once they record files.

  A link change also queues the linked record, since its title is sent with the file.
- **Built-in nodes,** under Search in the palette:
  - **Search changes** (a trigger):
    - checks the queue on an interval;
    - starts a run only when there are rows (decision 12);
    - takes a batch by lease (`LeasedBy`, `LeasedUntil`), so the environment's Workers share
      the queue;
    - puts rows that failed back with a backoff.
  - **Read records for search:**
    - settings: the models (every searchable one by default, from search settings), their
      fields, title field and facets;
    - reads each record fresh, and sends what's there now, or a delete when it's gone;
    - in a reconcile, sends ids and hashes to compare instead.
  - **Read files for search:** the file types, categories and storages (all by default). It
    sends what's listed under Files in the design.
- **Triggers besides Search changes:**
  - a Schedule trigger for the nightly reconcile (decision 3);
  - Manual triggers for Rebuild and Reconcile now, from the Search card.
- **The engine node** (SR4, SR6):
  - sends documents in bulk, and creates the mappings;
  - in a rebuild, builds new indexes, then switches the aliases at the end of the run;
  - reports each document that failed as one of the run's errors;
  - writes `GearsSearchState`.
- **Set up search,** a template like Index a storage:
  - it writes the search pipeline when an engine is first chosen for the project;
  - there's one pipeline per project, with the credential kept per environment;
  - a mapping change (search settings, a model's fields, the read nodes) asks for a rebuild.

**Exit:**
- Against the fake engine, the index matches the database after each of these: creating,
  changing and deleting records and files, linking, tagging, and bulk writes.
- The engine going down for a while loses nothing.
- A rebuild finishes with no window of empty results.
- A run's page shows how many records and files it sent, and which failed and why.
- Two Workers in one environment share the queue, and never take the same rows.

### SR4: The OpenSearch connector

The first real engine: `Gears.Connectors.OpenSearch`.

- **A shared package for the client,** `Gears.Connectors.Search`, used by both
  connectors (SR6):
  - a thin REST client of Gears' own, for the subset used: mappings, bulk, search,
    aggregations, delete by id, aliases;
  - the official .NET clients don't work across OpenSearch and Elasticsearch since they split,
    and this keeps Gears off two client libraries.
- **Authentication:** a credential shape (URL, basic authentication or an API key) with Test,
  which checks the version and the permissions. TLS is verified, and HTTPS is required outside
  Development.
- **The Search capability** (`ISearchEngine`), which the server queries with.
- **The Index to OpenSearch node:** its credential, its index prefix and its mapping options.
- **Mappings from the read nodes' fields:**
  - searchable text gets `text` with a `keyword` sub-field;
  - facets get `keyword`;
  - numbers and dates keep their types;
  - tags get `keyword`;
  - metadata gets `flat_object`, OpenSearch's type (`flattened` is Elasticsearch's).
- **Query-time access:** every search filters on the models and file types the caller may see,
  then hits are re-checked against the database (see the design).
- **An environment's Search card:**
  - the engine, read from the pipeline's engine node;
  - documents per index;
  - the queue's lag;
  - the last run, with a link to the pipeline's runs;
  - Rebuild and Reconcile now.
- **No edition gate:** search engines are in every edition (decision 1).

**Exit:**
- With OpenSearch in Docker, SR1's and SR2's exit checks pass through the engine.
- Results carry scores.
- Stopping OpenSearch falls back to the database search with a notice. Starting it again,
  the queue catches up.

### SR5: Engine features in the UI

What a connected engine adds to SR2's experience.

- Facet counts on the criteria's choices.
- Highlighting of the matched text in results.
- Typo tolerance (fuzzy matching) and relevance sort, with the option to sort by a field.
- A search still runs when Search is pressed, as with the database search (decision 7).

**Exit:**
- A misspelled name still finds the record.
- Choosing a facet updates the other facets' counts.

### SR6: The Elasticsearch connector

The second engine, `Gears.Connectors.Elasticsearch`, on SR4's shared package, with an
Index to Elasticsearch node.

- What differs from OpenSearch:
  - authentication (API keys; the Elastic Cloud id);
  - the version and product check;
  - `flattened` and its options;
  - any query option that has diverged.
- Tested against Elasticsearch in Docker (the version supported first is decision 9).

**Exit:**
- SR4's exit checks pass against Elasticsearch.
- Replacing Index to OpenSearch with Index to Elasticsearch, then rebuilding, moves the
  environment to Elasticsearch with no other change.

### SR7 (idea): File contents

Reopens decision 13.12.

- An **Extract text** node, placed in the search pipeline between Read files for search and
  the engine node. It reads PDFs through PdfPig (already used), and Office files from their
  zip.
- The text goes to the engine only, never the database.
- It's limited by size, and can be narrowed to some storages or file types.

### SR8 (idea): More engines

Meilisearch or Typesense for search as you type at small scale, Azure AI Search for Microsoft
customers, and Postgres full-text as a faster database search on Postgres. Each engine is a
connector with the Search capability and an Index node. Postgres full-text would be an
`ISearchProvider` instead.

### SR9 (idea): Ranges, and when records were made and changed

Asked for by the user, 2026-12-23, for later.

- **Ranges:** "between" for numbers and dates in the search form. `FilterOperator.Between`
  exists already, so this is mostly UI.
- **Created at and Updated at:** ranges on when a record was made and last changed.
  - Models don't all have these today, so they'd be system fields Gears adds to every model.
  - On existing tables these are new columns, so they must not carry `[DbIndex]`.
  - With them, the reconcile (decision 3) could look only at what changed since its last run,
    instead of comparing everything.

## Effort

Relative sizes, to compare the steps:

| Step | Size | What makes it that size |
|---|---|---|
| SR1 | small–medium | Reuses `QueryRunner` and the filters. Tags and metadata on every provider are the open part |
| SR2 | medium | New UI: the search form (in Gears UI), Link to record by search, the app's details panel, the Files page |
| SR3 | medium | The change queue, the built-in nodes, the reconcile and rebuilds. Most of the correctness work is here |
| SR4 | medium | The shared REST package, the connector, mappings, the access filter, the Search card |
| SR5 | small | Turning on what SR2's UI was designed for |
| SR6 | small | Differences from SR4 only |

SR1 and SR2 give every project search, with no engine. SR3 and SR4 together are the first
engine.

## Decisions to make

1. **Which editions get what?** *Decided by the user, 2026-12-23:* the database search and
   search engines are both in **every edition**, Community included.
2. **Where indexing runs.** *Decided by the user, 2026-12-23:* **in the project's Worker, as a
   built-in System pipeline.**
   - An environment with far more records scales with more Workers of its own.
   - Which models, fields and file types are sent, and which engine, is set in the pipeline's
     nodes.
   - Its runs give the process the same visibility as any pipeline.
   - The engine nodes (OpenSearch, Elasticsearch) are swapped like any node, with their
     settings in the node.

   Earlier the same day this was the Gears server, with the queue in the Gears database. The
   queue now lives in the Project Database. The server's worker mode
   ([Exploration: a worker mode for the server](#exploration-a-worker-mode-for-the-server)) is
   still worth exploring for the server's own work, but search doesn't depend on it.
3. **How the reconcile finds changes.** Models don't all have an `UpdatedAt`. *Decided by the
   user, 2026-12-23, as recommended:* a full compare per model (ids and a hash of the indexed
   fields), started by the search pipeline's Schedule trigger, nightly by default, and queued
   after any bulk or upsert write. Adding system timestamps to every model is left for SR9.
4. **Which models are searched.** *Decided by the user, 2026-12-23:* **on by default, like the
   API.** Every Project Database model and dataset is searchable, and `.gears/search.json`
   keeps only the models that differ. Who may search is decision 10. The search pipeline's
   read nodes start from these settings (decision 11).
5. **External data sources.** *Decided by the user, 2026-12-23, as recommended:* the database
   search only, for now.
6. **Access in the engine.** *Decided by the user, 2026-12-23, as recommended:* filter on the
   caller's models and file types at query time, then re-check hits against the database.
   Permission lists on documents would be needed only for per-record access, which Gears doesn't
   have.
7. **Users' text, and how a search is built.** *Decided by the user, 2026-12-23:*
   - plain text only, never engine query syntax;
   - a search is a form with the model's properties. Each criterion has the comparisons that
     suit its value: greater than, is, contains, does not contain, and so on;
   - it's built, then run, unlike a table's filter, which changes the list as it's typed;
   - later (SR9): ranges for dates and numbers, and Created at and Updated at ranges.
8. **Saved searches.** *Decided by the user, 2026-12-23:* **not now.** The search that matters
   is an everyday one: on Invoices, a vendor's name, status Paid, an invoice date after
   2026-01-01. One of the main places it's used is the File Explorer's Linked tab, to find a
   record and link a file to it. The app's details panel, hidden today, comes in with it
   (SR2). Saved searches can come back as an idea.
9. **Versions supported.** *Decided 2026-12-23, checked that day as the user asked:*
   - **OpenSearch 3.x,** tested on the newest (3.10.1, November 2026). Also **2.19** while it's
     maintained: 2.x is in maintenance mode, its latest patch is 2.19.9 (2026-12-16), and
     managed services often run it.
   - **Elasticsearch 9.x,** tested on the newest (9.6.0, 2026-12-07). **8.x is left out**: its
     maintenance ends 2027-01-15 and its support 2027-07-15, likely before SR6 ships.
   - Test connection refuses an older version, naming the versions supported.
   - The dates come from endoflife.date and release trackers. Check Elastic's and OpenSearch's
     own lifecycle pages when SR4 and SR6 start.
10. **Who may search, by group and role.** *Decided by the user, 2026-12-23:* **groups
    allowed to search, and roles too, on model grants.**
    - **Search is a fifth operation** in model access, beside Create, Read, Update and Delete.
      It reaches the API through `ModelAccess.Allows` with `ApiOperation.Search`, and reaches
      keys through the API Builder's `Search` flag.
    - **Model grants can name a role as well as a group,** as File Category grants already do
      (`GranteeKind`).
      - A grant can name only Viewer or Editor: Builders and up aren't limited.
      - A role grant matches that role exactly. A grant to Viewer doesn't cover Editors, as with
        File Category grants.
      - Role grants work for every operation, not just Search.
    - **The rules:**
      - A model with no grants (group or role) is searched by every role that reads it.
      - A model with grants is searched, below Builder, only by a caller whose groups or role
        are granted Search and Read.
      - The role must still allow the operation: a Viewer never writes.
      - Builders and up, and service keys, aren't limited.
      - Where Search isn't set, it follows Read, so grants made before search keep working.
    - **Allow rules only.** The other idea, a role with groups excluded, was set aside: it would
      need deny rules, which Gears has nowhere else.
    - **Withholding Search is about being found, not about secrecy.** Read already lets a caller
      list and query a model. Taking Search away keeps a model out of the search box and the
      search endpoint. Hiding the records themselves still means taking Read away.
    - **Files:** a File Category's See covers search to start with. A Search flag on category
      grants can follow, the same way, if it's wanted.
11. **Search settings and the read nodes.** Two places could say what's searched:
    `.gears/search.json` (the Model Builder's Search tab), which the database search uses, and
    the search pipeline's read nodes, which feed the engine. *Decided by the user, 2026-12-23,
    as recommended:*
    - search settings define a model's search for both tiers: on or off, fields, facets, title;
    - the read nodes start from them ("as search settings"), and can narrow them or add to them
      for the engine, for example only some file types, or a field worked out by a node;
    - the search UI takes facets from whichever tier answers.
    - *Set aside:* the nodes alone for the engine, and search settings for the database search
      only. It's simpler to build, but a model's search could then differ between the two
      tiers without anyone seeing why.
12. **How often Search changes runs, and its run history.** *Decided by the user, 2026-12-23,
    as recommended:*
    - it checks the queue every 30 seconds, and starts a run only when there are rows;
    - its runs are kept for a shorter time than other pipelines' (7 days; runs with errors are
      kept longer), so they don't bury the Automation pages.
13. **Where queries run.** *Decided by the user, 2026-12-23, as recommended:* in the Gears
    server for now. It does the access check
    and the re-check, and serves the Studio's Files page. The app's API could query the engine
    later, if search traffic needs to scale per environment the way indexing does.
14. **Projects without a Worker.** *Decided by the user, 2026-12-23, as recommended:* they get
    the database search only. The Search
    card says an engine needs a Worker, with a way to add one.

## Testing

- **Automated:** the fake engine connector (SR3) in the Core, Server and Pipelines tests. Run
  the affected test classes only, not the full Server suite.
- **Providers:** SR1's tag and metadata matching on SQLite, Postgres, SQL Server and MongoDB
  (`db-containers`).
- **Engines:** OpenSearch (3.10 and 2.19) and Elasticsearch (9.6) in Docker, through environment
  variables, as the connectors' real-account tests do (for example `GEARS_SEARCH_OPENSEARCH`,
  `GEARS_SEARCH_ELASTIC`).
- **Schema:** no `[DbIndex]` on a column added to an existing table. Only the new search tables
  get indexes.
- **By hand:** SR2's checks in the Studio, in every density.

## Tracker

| # | Phase | State |
|---|---|---|
| SR1 | The search request and the database search | built, 2026-12-23 (see the log). Postgres, SQL Server, MySQL and MongoDB checks are still to run |
| SR2 | The search experience | built, 2026-12-23 (see the log). Gears UI 1.0.5 is still to publish; trying it in the Studio by hand is still to do |
| SR3 | The search pipeline | built, 2026-12-23 (see the log), against an in-memory engine. A real engine is SR4's |
| SR4 | The OpenSearch connector | built, 2026-12-23 (see the log), tested against an in-memory engine and a fake cluster. The exit checks with OpenSearch in Docker (`docker/docker-compose.yaml`) are still to run by hand |
| SR5 | Engine features in the UI | built, 2026-12-24 (see the log). Gears UI 1.0.6 is published and the Studio is on it; trying it in the Studio by hand is still to do |
| SR6 | The Elasticsearch connector | built, 2026-12-24 (see the log); its cluster checks pass, and searching through it in the app was checked by the user |
| SR7 | File contents | idea, put off 2026-12-24: basic search is enough for now. On the [roadmap](Gears-Roadmap.md) to revisit |
| SR8 | More engines | idea |
| SR9 | Ranges, and when records were made and changed | idea |
| — | A worker mode for the server | to explore (below) |

## Exploration: a worker mode for the server

Asked for by the user, 2026-12-23. Today one server process does everything. The idea: run a
second node of the same server, started with a switch, that does only background work. n8n
works this way: the same program, started as `n8n worker` in its queue mode, takes jobs from a
shared queue. n8n's queue is Redis.

Search doesn't depend on this: its indexing runs in each project's Worker (decision 2). This
exploration is about the server's own background work.

**What a node does, by its mode** (a setting such as `Gears:Mode`, or a command-line switch):
- `all`: everything, as today. The default, so one-node instances don't change.
- `web`: the Studio, the API, the app proxy and sign-in. It queues background work but doesn't
  run it.
- `worker`: no Studio or API, only a health endpoint. It runs background work.

**What could move to workers.** The server's hosted services today (`GearsServer.cs`):
- likely to move:
  - `ScheduleService` (schedule triggers);
  - `FileEventService`;
  - `StorageCleanupService`;
  - pipeline and workflow runs, the storages' Index pipelines, and the build queue;
- likely to stay on `web` nodes:
  - `AppResumeService` and the project apps it hosts, which the proxy forwards to;
  - `SignInCleanupService`;
  - `OAuth2RefreshService`;
  - `CheckInService` (decided by licensing, below).

**What has to be shared between nodes:**
- **The work itself.** Two options:
  - Leases in the Gears database: a row is taken by an update that only succeeds when its
    lease has expired. It works on every provider and needs no new server.
  - A queue server (Redis or RabbitMQ), as n8n does. It's faster under load, but it's one more
    thing to run.

  Database leases come first. They're the pattern SR3's search change queue already uses.
- **One scheduler.** Only one node may fire schedule triggers. It holds a scheduler lease, and
  another node takes over when the lease expires.
- **Data Protection keys.** Today they're in `{DataPath}/keys`, so cookies and protected
  secrets need the keys shared, or kept in the database.
- **Project files on disk** (the repositories and workspaces under the data path). Workers
  that build or run pipelines need them: a shared volume, or each node keeping its own clone.
- **Sessions** are already kept on the server (AU2), so `web` nodes can share them.

**Questions:**
- **Licensing:** is a worker node part of the same instance, under its instance id, with
  check-in from one node only? Check the platform's contract.
- **Naming:** projects already have a Worker (`GearsApp.Worker`, the background Worker). A
  server node needs a different name, such as "background node", or the glossary needs to
  tell the two apart.
- **Seeing the nodes:** a nodes card in Settings, with each node's mode, its heartbeat and the
  work it holds.
- **Deploying:** a `docker-compose.yaml` example with one `web` and one `worker` node, and what
  Kubernetes would need.

## Log

### SR6: the Elasticsearch connector (built 2026-12-24)

- **The connector** (`Gears.Connectors.Elasticsearch`, shipped: in the server, the Worker
  template, the generated projects' package list and the local feed), on Core's shared REST
  client, as OpenSearch's is. Its dialect: an object of text values is `flattened`. The one
  query that differs (found by the cluster checks, 2026-12-24): `flattened` takes no `wildcard` or
  `regexp` on a key, and `query_string`'s wildcards there match case as typed. So
  `ISearchEngine.PatternsInFlattened` is false for Elasticsearch, and a files search with a
  metadata Contains, Doesn't contain, Starts with or Ends with is the database's there, as what
  isn't indexed is (`EngineTarget.Answers`). Every other check matched OpenSearch's.
- **The credential:** an address, or an **Elastic Cloud id** in its place (`name:base64`, read as
  `https://{elasticsearch id}.{host}` on the port it names, 443 otherwise); an **API key** (the
  encoded one Elasticsearch and Kibana give, or `id:key`, sent as `Authorization: ApiKey`), or a
  user and password; neither for a cluster on this machine without security. The plain HTTP rule
  is OpenSearch's, now shared in Core (`SearchEngineAddresses`).
- **The Test** reads the root (`RestSearchEngine.RootAsync`): Elasticsearch says so with its
  `X-Elastic-Product` header, which OpenSearch doesn't send. It refuses OpenSearch (pointing to an
  OpenSearch credential), anything that doesn't answer as Elasticsearch, **Serverless** (its
  indexes don't take shard settings), and versions before 9.0 (decision 9: 9.x; 9.6.0, from
  2026-12-07, is the newest, checked 2026-12-24), then lists the indexes, as OpenSearch's does.
- **Changed from the plan: no Index to Elasticsearch node.** SR3 made one Index for search node with
  an Engine setting, so moving is changing that setting and the credential:
  - **The Engine setting picks** from the engines the connectors connect (`SettingPicks.SearchEngine`;
    the connectors list now gives each connector's `searchEngines`), and its Credential lists only
    that engine's credentials. The Set up search template's Search engine is a choice
    (OpenSearch, Elasticsearch), and its Credential lists the chosen engine's.
  - **The index state says which engine it's on** (`Engine` on `gears_search_state`: the kind and
    the credential, as another credential may be another cluster). The server searches only
    indexes built on the pipeline's engine now; the Search card says when they're on another
    ("Built on OpenSearch (…): Rebuild to build it on Elasticsearch"). A change run on the new
    engine writes its changes there but doesn't make it the search's; Finish rebuild does. Until
    then the database answers. A state from before SR6 has no engine and is taken as the
    pipeline's.
- **`docker/docker-compose.yaml`:** Elasticsearch 9.6.0 in a profile of its own
  (`--profile elasticsearch up -d elasticsearch`), on port 9201, security off, for this machine.
  `ELASTICSEARCH_VERSION` runs another 9.x. No Kibana.
- **Gaps:**
  - Serverless isn't supported.
  - On Elasticsearch, a files search with part of a metadata value is the database's (above): its
    limits apply (narrowed in the database, then checked in memory on the first 1000 rows).
  - The old engine's indexes are left where they were after a move.
- **Tests:** `ElasticsearchRequestTests` (the mapping, API keys encoded or not, basic sign-in, Cloud
  ids, the root and what the Test refuses, the engine kind in the connectors list);
  `ElasticsearchClusterTests` and `OpenSearchClusterTests`, now one set of checks
  (`tests/Shared/SearchEngineClusterChecks.cs`): Elasticsearch's passed 2026-12-24 against 9.6.0
  from the compose file, and OpenSearch's against 3.10.0, with a check that its metadata patterns
  ignore case;
  `SearchNodeTests` (moving to another engine searches it only once a rebuild there is done);
  `EngineSearchTests` (indexes built on another engine aren't searched; a metadata pattern on such
  an engine is the database's); `AutomationTemplateTests` (the engine choice and its credentials,
  and `Answers` with metadata patterns); `WorkerProjectTests` and `WorkspacePackagesTests`
  (Elasticsearch is a shipped connector, with its engine kind); `SearchTests`, `SearchQueueTests`,
  `AutomationTemplateRouteTests`, `OpenSearchRequestTests`. The Studio typechecks.
- **Checked by the user, 2026-12-24:** searching in the app through Elasticsearch works.

### SR5: engine features in the UI (built 2026-12-24)

- **Typos:** an engine search's text is fuzzy (`MatchClause` with `Fuzzy`): what matches as typed
  (the last word a beginning, as in SR4) scores twice what matches only with a typo, so exact
  hits come first. OpenSearch's fuzziness is `AUTO` (one edit from 3 letters, two from 6). "acne"
  finds Acme Corp. The database search is unchanged: no typos.
- **Highlights:** the engine marks the matched words in `text` (one passage, up to 160
  characters). A hit's `highlight` is the passage as parts (`SearchHighlightPart`: text, and
  whether it matched), so no HTML comes from the engine. `SearchResults` shows it under the title,
  with the matches in `<mark>`.
- **Facets:**
  - A model's facets are its search settings' `facets` (SR2 kept them unused). They can be text,
    yes or no, or whole-number fields, or a key to a dataset (`SearchSettings.FacetableFields`);
    anything else is refused when the settings are saved. The Model Builder's Search dialog ticks
    them from that list. The files' facets are always File type, Tags and Storage.
  - The engine counts the top 20 values of each facet among the hits, with the criteria applied
    (terms aggregations). A dataset's keys come back as its values (`QueryService.DatasetValuesAsync`).
  - A group's `facets` are the counts. `SearchResults` shows them above the hits
    (`SearchFacets`: a button per value with its count, the chosen ones pressed, "N more" past
    the first few). Choosing one adds "is that value" to the criteria, or takes it away when it's
    already there (`searchChooseFacet`), and searches again, so the other facets count what's left.
  - The criteria's choices (a dataset's values, a yes or no) say "N found" from the last search's
    counts.
  - **Changed from the plan:** facets show only when the engine answers. The database search
    doesn't count, and the schema's `capabilities` say so per model, so a model the database
    answers (an External Data Source's, or one the pipeline doesn't send) has no counts.
- **Sort:** the form has Sort by: Best match (the engine's relevance; Default order when the
  database answers), or any criterion field, up or down. It's the target's `sort`, which both
  searches already took.
- **A search still runs on Search** (decision 7); choosing a facet is the only other thing that runs one.
- **Gears UI 1.0.6** (published 2026-12-24; the Studio is on it): `SearchFacets` (new),
  `SearchResults`' `facets` and `value` props and `facet` event, `SearchForm`'s `sortable` and
  `facets` props, `searchChooseFacet`, `searchFacetChosen`, `searchFacetLabel` and
  `searchSortItems`. The preview's search page has an engine example (an in-memory engine).
- **The Studio and the apps:** the pages' Search component (its own results), the Files search
  (File Explorer) and Link to record show facets and highlights, and have Sort by. The search
  settings dialog has Facets.
- **Gaps:**
  - Facets count values as saved: a text facet counts `Paid` and `paid` apart.
  - A Long or Int facet is counted exactly, not in ranges (ranges are SR9's).
  - A table driven by a Search component (Set criteria) shows no facets: the counts are the Search's own results'.
  - Choosing a facet adds an "is" criterion; picking two values of one facet means editing that
    row to "is one of".
- **Tests:** `EngineSearchTests` (Server: "acne" finds Acme Corp, the highlight's match, the
  Status counts before and after choosing Paid, the files' Tags counts, the schema's
  capabilities and facets), `SearchTests` (facetable fields; a number refused as a facet),
  `SearchQueueTests`; `OpenSearchRequestTests` (fuzziness, aggregations and highlights asked for
  and read back) and `OpenSearchClusterTests` against OpenSearch 3.10 from the compose file
  ("acne" and "invoce" found only with Fuzzy, File type and Tags counts, highlights);
  `SearchNodeTests`, `AutomationTemplateTests`, `ExportDependenciesTests`, `ExportRenamesTests`.
  The Studio and Gears UI typecheck. The preview's engine example was checked in every density:
  "acme" gives three hits with highlights; choosing Paid leaves two, with Status Paid 2 and Vendor
  Acme Corp 1, Bold Ltd 1; nothing overflows.
  - `EngineSearchTests` failed once, run with `SearchTests` and `SearchQueueTests` (the database
    answered), and passed alone and in two reruns of the three. A likely cause:
    `SearchChanges.PipelineAsync` keeps a failed read (no pipeline) for 30 seconds. Not changed.
- **To check by hand:** in the Studio with OpenSearch running, a misspelled name in a page's Search
  component, the Files search and Link to record; tick facets in a model's Search settings, rebuild, and
  choose one.

### SR4: the OpenSearch connector (built 2026-12-23)

- **Changed from the plan: the REST client is in Core, not its own package.**
  `Connectors/RestSearchEngine.cs` is Gears' own client for what both engines share: an index
  with its mapping (one shard, a replica once there's a second node), bulk NDJSON (a missing
  delete isn't a failure), aliases, listing, counting, deleting, searching, and the clauses as
  the query DSL. An engine overrides only its dialect: OpenSearch's object of text values is
  `flat_object`, Elasticsearch's will be `flattened` (SR6). Errors are `SearchEngineException`,
  with the engine's error type.
- **The query contract** (`SearchCapability.cs`): `ISearchEngine.SearchAsync` takes clauses
  (Match, Terms, Range, Exists, Pattern, Bool), a page and a sort, and gives back the total and
  the hits with their scores; `DescribeAsync` says what the engine is. Text is
  `match_bool_prefix` (every word, the last a beginning: "acm" finds Acme); several fields are
  `multi_match` with `bool_prefix`. The in-memory engine answers the same clauses, for the tests.
- **The connector** (`Gears.Connectors.OpenSearch`, shipped: in the server, the Worker
  template and the local feed): a credential shape (address, user, password) and its Test,
  which checks that the root is OpenSearch's (not Elasticsearch's), its version (2.19, or 3.x),
  and that the user can list indexes. **Changed from the plan:** basic sign-in only, no API key
  yet; and plain HTTP is taken only to this machine (localhost, a loopback address,
  `host.docker.internal`), not "in Development": HTTPS everywhere else.
- **The engine search** (`Search/EngineSearch.cs`):
  - `SearchEngines` finds an environment's engine through its search pipeline: the Index for
    search node's engine, credential and prefix, at the environment's commit, made with the
    server's connectors and the environment's Vault. Kept a minute.
  - `EngineSearchProvider`: a target's text (on `text`) and criteria as clauses, each property as
    its model's type says: text whole or in part on its `.keyword`, case aside; numbers and dates
    as ranges; a dataset's values as its keys (as the database search does); files by name, path,
    tags, metadata (`metadata.{key}`), file type, size, uploaded and linked record (the linked
    records' ids from the database, then the files by id). Narrowed to the model, and the files
    to the file types the File Category grants show the caller.
  - **The re-check:** the page of hits is read back through the database search by id, so model
    access, the grants and the values are the database's; a hit the database doesn't give is
    left out (and out of the total). Hits keep the engine's order and scores.
- **The search service:** the engine answers for the Project Database's models and the files,
  once the search pipeline has built that kind of index (its state has an index). An External
  Data Source's models stay the database's. When the engine can't answer (unreachable, or an
  error), that target and the rest are the database's, and the result has a **notice**, which
  the Studio's search form and Link to record show. `provider` is the engine's kind
  (`OpenSearch`), and the capabilities say Relevance.
- **The Search card,** on the Environment page under Workers (`SearchCard.vue`): what answers
  searches (Database, or the engine), the search pipeline and its last run, the engine (what it
  says it is, the credential, the prefix), what's waiting, each index's documents (as the engine
  counts them), when it was built and its last error, and **Rebuild** (Builders), which starts
  the pipeline at its Manual trigger linked to Take everything, in the running Worker. Polled
  every 10 seconds. `GET …/environments/{kind}/search/status` (anyone on the project) and
  `POST …/search/rebuild` (Builders; 409 with no Worker running, or a run going).
  **Changed from the plan:** no separate Reconcile now (decision 3: the nightly reconcile is a
  rebuild), and no link to the run, which the Studio has no route for yet: it names the pipeline.
- **`docker/docker-compose.yaml`:** OpenSearch 3.10.1 (one node, security off, for this machine)
  and OpenSearch Dashboards at `http://localhost:5601`. Both listen on 127.0.0.1 only;
  `BIND_ADDRESS=0.0.0.0` opens them. `OPENSEARCH_VERSION=2.19.x` runs the oldest version Gears
  takes.
- **Gaps:**
  - The Index for search node's Engine setting was text (`OpenSearch`); it picks from a list since SR6.
  - Pickers (added after the first browser checks): the Set up search template's Credential lists the
    environment's OpenSearch credentials (a new `Credential` template parameter type, with the shapes it
    takes), and the Index for search node's Credential lists only those. Read records for search's Models,
    and Read files for search's File types and Storages, are ticked from lists (they were the Names rows,
    which read as naming outputs), with descriptions of what each node passes on. An export takes a
    list of models, file types or storages as each a dependency.
  - Found in the browser checks: Read files for search's File types compared Unclassified with a
    file's empty type, so a pipeline ticking Unclassified indexed no files at all (the server then
    searched the empty index); Unclassified is now a file with no type, as in Move's File type. The
    Studio's Files search and Link to record now say what answered ("Searched by OpenSearch" or the
    database), and the Files search shows the engine-down notice.
  - What isn't indexed is the database's (decided 2026-12-24): the server reads what the search
    pipeline's read nodes send (`SearchCoverage`: Read records for search's Models, every
    searchable model when one ticks none; the files only when a Read files for search ticks no
    file types or storages). A model left out, or the files when only some are sent, is searched
    by the database. The Search card's "Answers for" says which. While the files are only partly
    indexed, a files search whose must-meet criteria keep it to one read node's file types (File
    type is, or is one of; Is empty is Unclassified) and storages is still the engine's
    (`SearchFileScope`); any other is the database's.
  - Unclassified is a file with no type in both searches: the File type criterion offers it first, and
    the server reads is (not) Unclassified as Is (not) empty, and in a list as Is empty beside the
    other types, before either search runs (`SearchService.Unclassified`).
  - When the re-check drops hits, that page is shorter than asked; the next page starts after it.
  - Fuzzy matching and facet counts were left to SR5 (built 2026-12-24).
- **Tests:** `EngineSearchTests` (Server: the database until the indexes are built, then the
  engine with scores; prefixes; External Data Sources still the database's; criteria on text,
  numbers and dates; files by tag and by linked record; a file category hidden; a hit the
  database doesn't have left out; the Search card's status and Rebuild; the engine down falls
  back with the notice); `OpenSearchRequestTests` (the mapping, the query DSL, bulk, errors,
  plain HTTP, the root); `OpenSearchClusterTests` against a real cluster, when
  `GEARS_SEARCH_OPENSEARCH` names one (skipped otherwise; passed 2026-12-23 against OpenSearch
  3.10.0 from the compose file, once its upload-date case had a file uploaded on another day). `SearchTests`, `SearchQueueTests`,
  `AutomationTemplateRouteTests`, `SearchNodeTests`, `AutomationTemplateTests`,
  `WorkspacePackagesTests`, `WorkerProjectTests` (OpenSearch is a shipped connector now),
  `ConnectorsExitTests`, `InstalledConnectorExitTests` and `CredentialTests` pass. A bug in the
  in-memory engine's reading of lists was fixed.
- **To check by hand:** with `docker compose -f docker/docker-compose.yaml up -d`, SR1's and
  SR2's checks through the engine; stop OpenSearch and search (the notice), start it again and
  the queue catches up. (The cluster test is done.)

### SR3: the search pipeline (built 2026-12-23)

- **Engines are a connector capability** (`Connectors/SearchCapability.cs`): `ISearchEngine`
  (make an index with its fields, bulk upserts and removals, aliases, list, delete, count) and
  `ISearchCapability`, which the connector registry finds like the Storage capability.
  `ConnectorRegistry.CreateSearchEngine(kind, settings, credential, services)` makes one from a
  Vault credential. `InMemorySearchEngine` (`Connectors/Testing`) is the tests' engine.
- **Changed from the plan: one engine node for every engine.** Index for search is a Core node
  with an **Engine** setting (the connector's kind, `OpenSearch`), a credential and an index
  prefix, rather than an Index node per connector. Swapping engines is changing that setting.
  Finish rebuild makes the same engine from what the index node wrote on each item. A picker for
  the Engine setting is SR4's; it's text for now.
- **The record queue** (`Search/SearchQueue.cs`): `gears_search_changes` and
  `gears_search_state` beside the vault. Core has the record bases; the server (`VaultRecords.cs`)
  and the Worker (`GearsVault.cs` in the template) each have their own classes, as Gears.Data
  needs. `ISearchQueue` has a provider version (the Worker's) and an in-memory one.
  - Written by: the app proxy's writes (beside Record changed); workflows' writes (`NodeHost`);
    and, in the Worker, its pipelines' writes (the template's `GearsModels.Written`). Only when the
    environment has a search pipeline. A write that names no records queues its whole model.
  - **Changed from the plan: files aren't queued.** The catalog already journals every change to
    a file (`FileEvent`: uploads, tags, metadata, file type, links, renames, moves, deletes,
    scans), including the app's own and the Worker's. Take search changes reads the events
    after a cursor kept in the files' state, up to 5 seconds ago. Only a file that failed is
    queued, to be tried again.
  - **Take search changes removes what it takes.** The Worker's work store keeps the items, so
    nothing's lost if it stops. What the engine refuses, or everything while it's down, is queued
    again with a wait: a minute, doubling, at most an hour. The queue still leases (tested), for
    two takers.
  - A changed record's linked files are sent again too, since they keep its title.
- **The nodes** (`Pipelines/Standard/SearchNodes.cs`), under Search in the palette, Worker only:
  - **Search changes** (a trigger): how often the server looks (30 seconds by default).
  - **Take search changes:** Changes (the queue, and the catalog's events) or Rebuild (every
    searchable record and every file that isn't deleted); out by Records and by Files.
  - **Read records for search:** the record fresh, as a document: its values under its model
    (`values.Invoice.Vendor`), its title and its searchable text (`text`), as the search settings
    say. Gone, deleted, left out of search or not among its Models: taken out.
  - **Read files for search:** name, path, type, size, storage, file type, tags, metadata, and
    the linked records with their titles. Purged, deleted, Missing, or not among its file types
    or storages: taken out.
  - **Index for search** (a batch at a time): to the aliases
    `{prefix}-{project}-{environment}-records` and `-files`, each made with its first index the
    first time; in a rebuild, to an index named after the run, and while one's being rebuilt,
    change runs write to both.
  - **Finish rebuild** (a barrier): switches each alias to the rebuilt index in one step, and
    removes the old ones.
  - The indexes' fields come from the Worker's models and the search settings (the Worker now
    gets `search.json` beside its build), with a version, kept in the index's state.
- **The server** (`SearchChanges`, `SearchTriggers`, and `SearchTriggerService` every 10 seconds):
  for an environment with a search pipeline (any with a Search changes trigger, at its commit,
  read from git), when its trigger is due, there's work (a queued change, or a catalog event
  after the cursor) and its last run is done, it starts a run in the running Worker. A stopped
  Worker misses nothing. `SearchChanges.StatusAsync` (the pipeline, the queue, the indexes'
  state) is for SR4's Search card.
- **The app and the Worker are told** their project and environment (`Gears:Project`,
  `Gears:Environment`), which the indexes are named after.
- **Set up search** (an automation template): Search changes into Take changes; Each night and
  Rebuild (a Manual trigger) into Take everything; both into the read nodes, Index for search and
  Finish rebuild. Its items' values are kept 7 days (decision 12).
- **Decision 3, as built:** the nightly reconcile is a full rebuild into new indexes, then the
  switch. Comparing ids and hashes can come later if rebuilds get too long.
- **Gaps:**
  - Deleting old runs isn't supported: their item values go after 7 days, the runs stay.
  - Records deleted by a pipeline aren't queued (`GearsModels` has no delete hook); the nightly
    rebuild takes them out.
  - The Index for search node needs a real engine to run in a project: that's SR4.
- **A dependency fix, the user's decision (2026-12-23):** the 2026-12-22 commit raised Roslyn to
  5.13.0 and EF Core Design to 10.0.16 in `Directory.Packages.props`. A Core packed with those
  conflicts with Gears.Data 10.0.6 (Roslyn 5.12.0, EF 10.0.15) in every generated project, so
  they're back at 5.12.0 and 10.0.15, matching Gears.Data as the file's comments say.
  `build/pack-local.ps1` was run again.
- **Tests:** `SearchNodeTests` (Pipelines: a rebuild then changes, a whole model, the engine
  down, the switch with no empty window, search settings, index names, the queue on SQLite);
  `AutomationTemplateTests`; `SearchQueueTests` (Server: writes are queued once there's a search
  pipeline, and wait with no Worker, on a real build of the updated template). The Pipelines
  suite and the Core suite (but the de-CH test that failed before) pass, and so do
  `AutomationTemplateRouteTests`, `ConnectorsExitTests`, `InstalledConnectorExitTests`,
  `EventTriggerTests`, `CoreNodeWorkflowTests` and `AppHostingTests`.

### SR2: the search experience (built 2026-12-23)

- **Asked of the user:** the form's layout. *Decided:* add criteria rows (pick a field, a
  comparison, a value), like the Query Builder's filter, rather than every property listed.
- **The backend:**
  - `GET …/environments/{kind}/search/schema` (`SearchService.SchemaAsync`): the models the caller
    may search there, each with the fields a criterion can name, their comparisons, and a
    dataset's values to choose from; then the files, with their tags and metadata (`special`) and
    the models they can be linked to (`linkable`). A model's `Id`, keys to other models' records,
    files and lists aren't criteria.
  - `GET` and `PUT /projects/{id}/search-settings` (`SearchSettingsService`): read by anyone on
    the project, saved by Builders, committed to Development without a build. Only what differs
    from the defaults is kept, and searchable fields must be text.
- **Gears UI** (1.0.5, not yet committed or published: the user does both; until then the
  Studio's `node_modules` copy has the files by hand, and its `package.json` stays on 1.0.4):
  - **`SearchForm`:** the model (or Files), any text, criteria rows with the comparisons that suit
    each field (dates say after and before; tags say has), and for the files "Linked record" blocks
    with criteria on the record. `searchable` narrows what can be searched, the other models
    still giving a linked record's fields. `searchRequest` turns it into the server's request.
  - **`SearchResults`:** each model's results with its total, a row each (title, a few values, a
    file's tags), selectable, with an `actions` slot and Show more.
  - **`FileExplorer`'s `results`:** found files listed instead of a folder's, with Close results
    (also when another folder is opened) and Show more.
  - **A fix in `SelectMenu`:** a searchable, single one opened with its search filled with the
    chosen value, which matched nothing when values and labels differ.
- **Link to record by search** (`LinkRecordDialog.vue`): the Linked tab's Link to record… opens the
  search form over the models files can be linked to; choosing a result links the file to it, as
  "Linked as" when filled in. The Linked tab shows linked records by their titles (a model the
  caller can't search keeps its ids).
- **The app's Files page** has the Studio's details panel (Details, Metadata, Tags, Linked,
  History). Editing follows the item's own rights (`can.rename`, the category's Change). Someone
  given only the app sees a file's type and fields, and can't set them: the file types come from
  the project's model, which they can't read.
- **The Studio's Files page:** a Search button in the explorer's toolbar opens the form over Files
  (and the models they're linked to); what it finds is listed in the explorer.
- **The Search component** (`search`, in Forms): a model (or Files, or empty to let people choose),
  a title, Any text on or off, its own results on or off, results at a time. Events: Search,
  Select, Clear. State: results, total, selectedResult, filter, text, model. Method: Clear.
  - **Driving a table:** tables gain **Set criteria** and **Clear criteria**: a Search's Search
    event runs `invoiceTable.setCriteria({{ search1.filter }})`, and the table reads with the
    criteria beside its own filter, search and heading filters.
- **The settings screens:**
  - The Model Builder's **Search** button (beside Access) opens the model's search settings:
    found by search, which text fields the text matches, what results are titled by. A dialog,
    like Access, rather than the tab planned. Facets aren't offered yet (SR5).
  - Model access: a **Search** column (follows Read until it's turned off; needs Read) and **Add a
    role** (Every Viewer, Every Editor) beside Add a group.
  - The API Builder: a **Search** column, the same way.
- **Not in SR2:** saved searches (decision 8), facets (SR5).
- **Tests:** `SearchTests` (Server: the schema and the settings too); e2e `explorer.spec.ts` (Link to
  record by search, the app's details panel, the Files page's search, the form fitting its rows
  in every density), `search-component.spec.ts` (its own results with Select going to the
  record's page; Set criteria on a table), `search-settings.spec.ts` (the Search and Access
  dialogs). The kitchen sink has the Search component, so the density and canvas pictures were
  taken again (checked: the page is the same but for it). The density, canvas, page-data, row
  click, set value, data items, page records, module inputs, form dataset value and related
  records specs pass.

### SR1: the search request and the database search (built 2026-12-23)

- **The contract** (`Gears.Core/Search/`): `SearchRequest` (text, targets, page),
  `SearchTarget` (a model or `Files`, its criteria as Gears.Data's `FilterGroup`, and for files
  the records they're linked to), `SearchResult` (a group per target: total, truncated, hits,
  title field), `SearchCapabilities`, and `ISearchProvider` with `SearchPlan` and `SearchScope`.
  Results are grouped by target rather than ranked across them.
- **`DatabaseSearchProvider`** runs each target through `PageDataService.QueryAsync`, so the
  Project Database's models, Files and External Data Sources' models, dataset values, model
  access and `FileQueryLimits` all work as they do for a page's table.
  - The text's words (at most 8) must each be in one of the target's text fields.
  - A request with no targets searches every searchable Project Database model the caller may
    search (those with text fields), then the files. A model they may not search is left out;
    one named and not allowed is refused (403).
  - Datasets aren't searchable as targets: the query layer reads them only as joins.
- **Tags and metadata** (`FileCriteria`): a criterion on `Tags` or `Metadata.{name}` becomes a
  `contains` on the JSON as Gears.Data writes it (a tag with its quotes, a property with its
  name), so it's exact and needs no change in Gears.Data. A property's value that contains,
  doesn't contain or ends with something is narrowed in the database, then checked in memory
  on the first 1000 rows (the group says when it was truncated); those criteria must be at the
  top level, not inside an "any of" group.
  - **Known limit:** tags and values with letters beyond ASCII are escaped in the JSON (`\u00E9`),
    so they match only in the case they were saved in.
- **Linked records:** each link is a query of the linked model with its criteria, joined to
  its `Files`, for the file ids (at most 1000), then the files' query is limited to them.
- **Search as an operation** (decision 10): `ApiOperation.Search`; `ModelGrant.Search` and
  `ApiModelSettings.Search` are kept only where they differ from Read; `ModelAccessFile.Roles`
  holds role grants (Viewer or Editor, matched exactly), for every operation. The Studio's
  model-access dialog and API Builder keep what they don't edit yet (role grants, Search).
- **The app's API:** `POST api/{category}/{model}/search` is read as `Read | Search` and
  answered by Gears before the app is reached; a key needs the API Builder's Search too. Keys
  can't search the files (the files' routes are the catalog's own).
- **Not in SR1:** facets (SR2), and the search UI (SR2).
- **Tests:** `FileCriteriaTests` (Core: SQLite and LiteDB ran; Postgres, SQL Server, MySQL and
  MongoDB skip without `GEARS_TEST_{PROVIDER}`), `ModelAccessTests`, `ApiSettingsTests`,
  `ApiCallTests`; `SearchTests` (Server, SQLite: the exit checks). The Server's `FileQueryTests`,
  `FileCategoryQueryTests`, `ApiAccessTests`, `ApiDocsTests`, `ApiKeysTests` and the integration
  `ModelAccessTests` still pass.
