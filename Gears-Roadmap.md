# Gears roadmap: what's left (2026-12-18)

Everything the earlier plans left unbuilt, gathered in one place. The plans themselves are in
[archive/](archive/), and what was built is in [CHANGELOG.md](CHANGELOG.md). Each item names
where it came from, so its detail can be found there. Terms follow [glossary.md](glossary.md).

This plan replaces:
- the plans' trackers and their "Later", "Not yet" and "Open" lists;
- [issue-log.md](archive/issue-log.md);
- [Gears-Features.md](archive/Gears-Features.md) (a feature-by-feature draft from 2026-11-02,
  never adopted).

**Marks:**
- **Waiting:** blocked on something outside the code (notes, an account, a decision).
- **Planned:** agreed and designed, not started.
- **Idea:** named in a plan as "later", with little design yet.
- **Bug:** something wrong today.
- Items that look outdated aren't in the sections below. They're listed in
  [For review: possibly outdated](#for-review-possibly-outdated), for you to keep or drop.

## 1. Connectors

From the [Connectors plan](archive/Connectors-Plan.md).

- **Waiting: C12, OnBase through its REST API.** Find, get and archive documents, and change
  keywords. It's planned from your notes, which should answer:
  - which API and versions;
  - how it signs in;
  - which licences each way needs.
- **Waiting: C13, OnBase bare metal.** Gears reads the OnBase database through a Database
  connection (C4, SQL Server or Oracle) and ingests documents by writing tagged index files into a
  folder OnBase's import sweeps, on any Gears storage such as an SMB share. Gears never writes the
  OnBase database. Your notes should cover:
  - the tag format, keyword types, multi-value and keyword-type-group keywords, and how import
    errors come back;
  - which tables hold document types, keywords and documents, and where the files are on disk.

  For both C12 and C13, also:
  - **Shape:** one package or two sharing a common one. The likely first shape is nodes
    (Archive, Find, Get, Update keywords) and option sources for document types and keyword
    types, then a record source (C7) for queries.
  - **Testing:** what stands in for OnBase in tests (a fake REST server, a database built from a
    script), and whether there's an OnBase system to run against.
- **Waiting: publish the installed connectors to nuget.org.** Google Drive, OneDrive and
  SharePoint, Box, Dropbox and Supabase (which needs a repository first) are packed locally only. You publish them.
- **Waiting: try them against real accounts.**
  - SharePoint and a work or school OneDrive (`GEARS_MICROSOFT_365`);
  - a Box enterprise (`GEARS_BOX`), including whether Delete for good by a service account
    empties an owner's trash;
  - Dropbox (`GEARS_DROPBOX`);
  - Google Sheets, an Excel workbook (work or school sign-in) and a Supabase project.

  A personal OneDrive and Google Drive have been tried for real.
- **Idea: C7, more connector capabilities.**
  - **More API Data Sources,** such as a CRM's contacts. Google Sheets, Excel and Supabase are
    built (2026-12-29), and a connector adds one with `ITableCapability`. A project's own connector
    works in its app and Worker; the server can't list or query its tables yet.
  - **A trigger source:** web hooks or change notifications that start scans or workflows. Google
    Sheets' "row added or updated" waits for it: a node has nowhere to keep what it saw last.
  - **Declarative connectors:** JSON node templates (Automation plan, decision 11), run by the
    same generic layers.
  - **Worker-proxied browsing** of a project's own storage.
- **Idea: more credentials, when someone asks.**
  - Microsoft: a certificate (signed client assertion) instead of a secret.
  - Box: the JWT app.
  - Dropbox: a member's folder through a team app (`Dropbox-API-Select-User`).
- **Known limit:** Dropbox's change feed doesn't report a deleted folder, because Dropbox gives no
  id for it. Its files stay in the catalog until the next scan.

## 2. File Storage

From the [File Storage plan](archive/File-Storage-Plan.md). S1 to S8 are built. S10 (OAuth and
the API storages) was done through the Connectors plan.

- **Planned: S9, Records Management.**
  - **Retention schedules:** a rule per file type, for example "keep 7 years after Signed on
    (or a linked record's Closed on), then review" or "then dispose".
  - **Holds:** a legal hold on files, a folder, a file type or a query. A held file can't be
    changed, moved or disposed of by anyone, or by any node.
  - **Declared records:** made immutable. Only versions or annotations can be added.
  - **Disposition review** through Reviews. Disposal writes a certificate (what, when, under
    which rule, approved by whom), which is kept after the file is gone.
  - **Audit:** `FileEvent`, viewable per file and exportable.
  - **In the File Explorer:** a Retention tab and Place hold.
  - **A retention template.**
  - **Moves:** copying versions and holds along with a file.
  - **Connected storage:** a change made outside Gears is found on the next scan and flagged
    (for example, "a held file changed outside Gears").
- **Idea: native protection.** Use a system's own protection where it has one, through the
  `NativeHold` capability: S3 Object Lock, or SharePoint retention labels.
- **Idea: Watch folder** (Worker only), beside the hourly scans and change feeds.
- **Idea: presigned S3 download links,** as an option per storage. Today every download goes
  through the app, so it's checked and audited.
- **Idea: project-made templates** (Save as template), beside Gears' own.
- **Idea: moving a folder with its contents to another storage.** Today, List files and Move
  file do it file by file.
- **Planned, not designed: a Recycle Bin.** One place to see deleted files (and perhaps deleted
  records), and restore or purge them. The Files page's Deleted tab stands in until it exists.
  To work out: its name, its place in the menu, and whether records are soft-deleted at all.
- **Out of scope for now** (decision 13.12): full-text search of file contents, versions in the
  explorer, and thumbnails. Search of file contents is now an idea under
  [Schema, data and queries](#5-schema-data-and-queries) (the Search plan's SR7).

## 3. Automation

From the [Automation plan](archive/Automation-Plan.md) and the
[Trigger models plan](archive/Trigger-Models-Plan.md).

- **Idea: the Organize nodes.** Split, Combine, Classify, Filter and Deduplicate, then Look up
  and Merge. None of them exists yet.
- **Idea: a workflow step that waits** for a person, or for a time measured in days.
- **Idea: pipelines and workflows starting each other:** a Run pipeline node (with the
  background Worker), and the other way round.
- **Idea: states kept in File Storage** instead of the database, for very large runs.
- **Idea: the canvas in Gears UI,** if pages ever need it.
- **Idea: web hook triggers:** allowed IP ranges, and replay protection by timestamp.
- **Gaps:**
  - a rollback's deletes and restores don't start Record changed workflows;
  - a rerun of Import set to Create makes the record again for items without a source record
    (Find by Key or Lineage avoids it);
  - a rerun through Analyze counts its items again;
  - Analyze's profile covers Project Database models, not Database Data Sources';
  - a page action can't start a pipeline while the Worker is stopped (it fails, saying why).
- **Open questions:**
  - Does a "Run in worker" hand-off end the workflow, or wait for the result so a web hook can
    reply with it?
  - Should a project with workflows and no pipelines need no worker host, unless a workflow uses
    a developer's node type?
  - What are the scale targets (the largest migration's records, its workers, how long it ran)?
    They set the state storage and retention defaults.
  - Which roles may start, approve, roll back and edit automations?
  - Are automations, workers or connectors limited by licence tier?

## 4. App Builder and pages

From the [Gears plan](archive/Gears-Plan.md) (The Page Builder, Tables, and Page data, events
and state) and the [App design](archive/App-Design-Plan.md),
[page data](archive/page-data-plan.md) and [PWA](archive/PWA-Plan.md) plans.

- **Planned: many-to-many in page data** (page data plan, Phase 7; on hold since 2026-12-05).
  - A Record item's many-to-many child, read through the join table (Gears already reads joins
    this way).
  - Adding through it, which links the records. The app's API has no route for that today, so
    it's the likely Gears.Data change. Your ideas for it come first.
- **Idea: from the page data plan's parking lot:**
  - a primary data source for a page (Q3's `setRecord` covers the case that raised it);
  - a form saving its record and its related rows together;
  - reading rows from a data item directly, if components' rows turn out not to be enough.
- **Idea: custom components:** HTML, CSS and a script in a sandboxed iframe, with inputs and
  events.
- **Idea: tables:** an avatar with two lines, custom cells, and row colours from an expression.
- **Idea: repeating sections:** lists inside lists.
- **Idea: modules:** values and events out of a module (today the page reads into it), and a
  module inside a module.
- **Gaps:**
  - On the canvas, a collapsible container that starts folded keeps its rows in place. In the app,
    the rows below move up.
  - The canvas has no record to preview, so a Record item and its children show empty there.
- **Idea: the result limit for automations and bulk uploads.** Today one limit, the Database
  tab's Result limit (2,000, raisable to 10,000), covers everything.
- **Planned: Applications run outside the Studio.** Today an app is the Studio's `AppView`; it
  would get its own address, deployed separately (decision D5 is still open).
- **Planned: PWA phase 2, the app installable.** This waits for the app to run outside the
  Studio. It needs a manifest per app and environment, icons from the app's logo, the app's own
  `index.html`, a service worker, and a check of external sign-ins on iOS.
- **PWA phase 1 leftovers:**
  - replace the Studio's icons with ones made from a large original logo (they're enlarged from
    the 128-pixel `gears-logo.png`);
  - try installing it on Chrome or Edge on the desktop, on Android, and on iOS Safari.

## 5. Schema, data and queries

From the [Gears plan](archive/Gears-Plan.md) (Model Builder tools, Converters, and Database Data
Sources), the [Query joins plan](archive/Query-Joins-Plan.md) and the
[issue log](archive/issue-log.md).

- **Search** ([Search plan](Search-Plan.md), 2026-12-23). A database search of records and files
  in every project (SR1, SR2), then search engines: OpenSearch (SR3, SR4) and Elasticsearch
  (SR6), in every edition, as connectors kept up to date by a System pipeline in the project's
  Worker. Who may search is set by groups and roles, on model grants. SR1–SR6 are built
  (2026-12-24), and the cluster checks against OpenSearch and Elasticsearch in Docker pass.
  Basic search is enough for now; the ideas below are for later.
- **Idea: search inside file contents** (Search plan's SR7, put off 2026-12-24; worth
  revisiting). Today a file is found by its name, type, metadata and record links, never by
  what it says. SR7 would add:
  - an **Extract text** node in the search pipeline, between Read files for search and the
    engine node, reading PDFs through PdfPig (already used) and Office files from their zip;
  - the extracted text sent to the engine only, never stored in the database;
  - a size limit, and a way to narrow it to some storages or file types.

  It needs a search engine connected, and it reopens decision 13.12.
- **Planned: Number Min and Max values.** The Model Builder shows them under a number's advanced
  settings as "Coming soon". Still to decide:
  - whether they become `[Range]` attributes, check constraints, or both;
  - which number types they apply to;
  - how forms enforce them.
- **Planned: owned types and enums in the designer** (issue #8). They're kept from code, but the
  designer can't show or edit them.
- **Bug: one-to-one relations** can't be shown or set in pages (issue #3). The designer doesn't
  record which side holds the key; it refuses one-to-one anyway.
- **Bug: queries fall back to filtering in memory** when a provider can't translate part of them
  (issue #4), such as SQLite comparing or sorting decimals. It's slow on large tables.
- **Known limit:** LiteDB sorts by one field.
- **Idea: query-backed datasets:** a dataset whose options are a saved query's rows.
- **Idea: copy a model to another data source,** such as a CSV model into the Project Database.
- **Converters:**
  - **Idea: converters in the generated app,** as generated C#. That's needed when writes through
    the app's API convert values. It must give the same answers as Core's engine (shared test
    cases), and `ConversionProviderAttribute.FormatProvider` would need a culture name.
  - **Idea:** external destinations, such as sending to an API through its own model.
  - **Idea:** string formats (`"{0}, {1}"`), name splitting, fuzzy matching and sentence case.
  - **Idea:** the Advanced (script) path.
- **Database Data Sources: open questions and gaps.**
  - The external record base's name.
  - Whether a read-write connection's writes go through the Project Database's audit.
  - Relation key pickers on a database's forms and tables (a foreign key is edited as its value).
  - A running app keeps the connection string it started with until it restarts.
  - Saving a query written by hand on a database.
  - Relations on composite foreign keys.
  - Document databases:
    - an embedded model's fields aren't queryable or shown in pages and forms;
    - converters don't apply to them;
    - on MongoDB a changed embedded document is written whole, losing fields its model doesn't
      have (Gears.Data could write by path);
    - a composite `_id` makes the model read-only.
- **External Data Sources: open questions.**
  - Should a CSV data source become writable, saving changes back to its file?
  - When is an idle load disposed of, and how much memory may loads hold in all?
- **Query joins: open questions.**
  - LiteDB reads at most 50,000 records per collection for a join. Raise it if real projects need
    it.
  - Should a joined column be keyed `Customer.Name` with "Customer Name" as its default heading?
  - Idea: joins across two data sources (in memory), and suggesting a relationship when the same
    manual join is saved more than once.

## 6. API Builder

From the [Gears plan](archive/Gears-Plan.md) (API Builder).

- **Planned: Web Hooks.** Call a URL when a model's records are created, updated or deleted,
  with signed requests, retries and a delivery log. The Studio shows it as a planned section.
- **Idea:** per-key scopes narrower than the API Builder's settings.
- **Idea:** rate limits.

## 7. Sign-in, security and the platform

From the [Authentication plan](Authentication-Plan.md) (2026-12-18), the
[Gears plan](archive/Gears-Plan.md) (Phase 9) and the
[Ternary platform plan](archive/Ternary-Platform-Plan.md).

**Changed 2026-12-18:** Gears signs people in itself, and the Ternary platform only licenses.
"Sign in with Ternary" goes, and so does the earlier "link a Ternary account by email".

- **To check by hand: authentication** ([Authentication plan](Authentication-Plan.md); AU1–AU12
  were built on 2026-12-18 and 2026-12-19):
  - AU3–AU5 with Pocket ID;
  - AU6 with FusionAuth;
  - AU7 with Google, GitHub and Entra;
  - AU8's `gears login` as a Pocket ID user;
  - AU12's groups in the Studio, with a Pocket ID group mapped to one;
  - AU9's SCIM provisioning from Pocket ID and from Entra;
  - AU10's second factor with an authenticator app, and the break-glass setting;
  - AU11's apps for people who aren't on the project: grants, pages open to everyone signed in,
    forms viewers can submit, and the Apps page.
- **Idea: passkeys** after AU10's authenticator codes.
- **Planned: pages anyone can open without signing in** (after AU11, decision 12): which
  components such a page may hold needs planning first.
- **Planned, from AU11:** Record files' "Add files" for people who only view, their uploads over
  16 MB, and app grants in project export and import.
- **Waiting: the Ternary platform.** It's a separate product: site, portal, the licensing API,
  and billing with row-level security tenancy. It no longer provides identity for Gears. Gears
  codes against its frozen contract and `DevLicensingClient` until it exists, then swaps the
  stub for it. Its open decisions:
  - identity for the portal itself: build (OpenIddict) or buy (Auth0, Entra External ID, Clerk,
    Keycloak, Supabase Auth);
  - billing: Stripe, or a merchant of record (Paddle, Lemon Squeezy);
  - hosting: Supabase, or Postgres on a VPS;
  - viewer caps and seat pricing.
- **Idea: Vault:**
  - showing an environment's key to Owners, for running the app outside Gears;
  - rotating keys;
  - an imported certificate instead of a generated key;
  - a record of who revealed what, and when.

## 8. Projects and environments

From the [Gears plan](archive/Gears-Plan.md) (Phase 6 and Studio enhancements) and the
[issue log](archive/issue-log.md).

- **Bug: deleting a project can leave it half deleted** (issue #12, seen 2026-11-28).
  - **Cause:** `ProjectService.Delete` works in steps with no transaction, and deletes the
    project row last. If a step throws, the project still lists but its requests fail.
  - **Also:** it doesn't name some newer records (AI notes, samples, perhaps runs and storages).
  - **Fix:** delete or mark the row first and clean up after, with retries. Add a test that lists
    every record type with a `ProjectId`, and let an Owner finish a partial delete.
- **Planned: rename, reorder and delete environments.** Today environments can only be added.
- **Planned: Vault and Repository steps** in the New environment wizard.
- **Planned: Repository.** Connect a project to a git repository on GitHub, GitLab or Gitea; the
  Studio shows it as a planned section. Remote mirroring (GitHub, Azure DevOps) may be the same
  thing.
- **Idea: the Database page:** backups, seed data, and the migration history.
- **Open question:** how environments other than Development get their database settings.
- **Idea: a Marketplace.** Workflows, pipelines and nodes, and exported pieces, from a shared
  feed (Project build plan, Project export plan). To decide: who publishes, how they're
  versioned, and what an import asks for.

## 9. Hardening for the Community alpha (Phase 10)

From the [Gears plan](archive/Gears-Plan.md). The Docker image is done (2026-12-03).

- **Planned: an install guide.**
- **Planned: backup and restore** of the Gears database and the repositories.
- **Planned: Gears database migrations.** Today the Gears database creates missing tables and
  adds missing columns (`UpdateTables`) on start, with no real migrations.
- **Planned: an upgrade path** for generated projects between Gears versions.
- **Idea: telemetry,** opt-in.

## 10. AI

From the [AI in the Studio](archive/AI-Studio-Plan.md) and
[Better AI builds](archive/AI-Build-Quality-Plan.md) plans.

- **Waiting: the real-provider check.** Run the expense-tracker prompt against Claude, OpenAI and
  Gemini, and read the turn log for whatever fails. Gemini failed every try before the turn log
  existed, and may need its own handling of the tools' schemas.
- **Idea: outside agents.** Serve the AI's tool layer over MCP, and give the Gears CLI skills for
  a CLI-based agent.
- **Idea:** OpenAI's Responses API as a third protocol.
- **Idea:** saved queries among the AI's tools (data items filter and sort without them today).

## 11. Smaller items

- **File viewer** ([plan](archive/File-Viewer-Plan.md)):
  - a "view only" option per share link;
  - renderers for PowerPoint and Outlook `.msg`, which get the download card today.
- **Gears UI:** an advanced select grows a few pixels taller while it has focus (issue #11).
- **Gears.Code:** `double` attribute arguments are written without a suffix, so `1.0` reads
  back as `int` (issue #10). Gears.Data.Code works around it for `[Range]`.
- **Tests not yet run on every database:** Files queries on SQL Server, MySQL, MongoDB and LiteDB
  (PostgreSQL ran in the S5 exit test).

## 12. Gears UI on shadcn-vue

Built (2026-12-20): Gears UI 1.0 on shadcn-vue, and the Studio and its apps on it. See
[CHANGELOG.md](CHANGELOG.md) and [Gears-UI-Plan.md](Gears-UI-Plan.md). What's left:
- **Idea: the density spec on Windows.** Its reference pictures are Linux's (Q16). They're taken
  again when the spec next runs on Windows.

## For review: possibly outdated

These come from the archived plans, but later work seems to have replaced them or made them moot.
None is in the sections above. Say which to keep, and I'll move them in.

1. **Gears plan, Phase 7's API connector framework** (a new `Gears.Data.Http` with
   `ApiDataSource<TRecord>`, pluggable auth, paging and a file connector base). The connector SDK
   (C1–C5) took its place, and API Data Sources (2026-12-29) did the rest.
2. **Gears plan, Phase 8's work engine** as `Gears.Runtime`, with `WorkerBase` and
   `WorkRunner`, runner registration on push, `gears runners list`, and workflow versions in the
   Gears database (D11, D11a, D20). The Automation plan replaced it: definitions in git, the
   engine in Core, and `Gears.Runtime` gone.
3. **`gears new <item>`** (runner, worker, service). The CLI still has the command, described as
   "Arrives with workers". `gears nodes new` and `gears connectors new` took its place, so the
   stub could go.
4. **Gears plan, v2:** a full view builder, a visual workflow builder, and pre-built connectors
   (Google Drive and others). All three are built: the Page Builder, the workflow canvas, and
   C6–C11.
5. **External Data Sources' migration process** (Gears-Features: a wizard checkbox, "Create a
   migration process for this data source"). Pipelines took its place, with the Data Source,
   Conversion, Map and Import nodes.
6. **Converters: migrating into the Project Database.** It was waiting for "the import and
   automation work". The pipelines' Conversion and Import nodes now run Converters into the
   Project Database.
7. **A settings form built from `[Display]` metadata** instead of a connection-string field
   (Phase 3, "not done"). The database connection forms of 2026-12-05 and 2026-12-15 replaced the
   single field.
8. **Settings › API keys, "Coming soon".** The Studio's project Settings still shows a disabled
   New API key with a Coming soon badge, but Api Keys are built in the API Builder (2026-11-11).
   It's a leftover stub to remove.
9. **Automation › Runs and Reviews,** shown in the Studio's menu as planned sections. Runs,
   reviews, Gate, rerun and rollback were built in the pipeline editor (A5, 2026-11-21). The
   sections should open those, or go.
10. **Issue log #1, #2, #5 and #9.** #1 (rows with an invalid `Version`), #2 (single-sided has-many)
    and #5 (apps outliving Gears) were fixed on 2026-11-11. #9 (moving a model between categories)
    is moot, since categories are gone. The issue log's "Relations can't be queried" is answered by
    the query joins.
11. **Issue log #7: testing more than one project needs a second instance.** The licensing
    options have a dev edition setting (`DevEdition`). If the Studio doesn't need to pick it, the
    documented workaround may be enough.
12. **Retention as Marketplace workflows** (Gears-Features, 2026-11-04). The File Storage plan
    (2026-11-23) decided Records Management is built into Gears (S9), which conflicts with it.
13. **Container support: "Aspire, Docker, or both".** Docker is done. Is Aspire still wanted?
14. **Renaming the Studio and code to the glossary's terms** (the app Gears runs becomes the API,
    the environment's database becomes the Project Database). It may be finished; worth a check
    before keeping it.
15. **Gears plan, "Proposed decisions to confirm" (D16–D25).** Most are settled by what's built;
    D20 (`Gears.Runtime`) was replaced. D25 (build, run and work logs as Gears records
    through an `ILogger` sink) is the one that may still be open.
16. **The platform plan's schedule** ("after Gears Phase 2"). Gears is far past Phase 2, so the
    timeline needs restating rather than keeping.
17. **The licence page's "refresh license" action and grace period** (Gears-Features). The
    licence already has a check-in grace period. Whether a manual Refresh exists wasn't checked.
18. **A JavaScript (transformer) data source.** Page transformers exist (`transforms.ts`), so
    this is probably built.
19. **Dialogs and toasts in the app's theme, not the Studio's** (Gears-Features, Gears UI). Not
    checked. The app runtime has drawn with Gears UI in the app's theme since 2026-11-01.
20. **Other documents in `resources/`:**
    - `glossary.md` still says Automation is "Planned 2026-11-17 … not built yet", and points to
      `resources/Automation-Plan.md`, now in the archive;
    - `ui-user-tests.md` is a manual test script for Phases 2 and 3, with old paths
      (`Gears/src/...`) and screens from before the redesign. It's left in place, not
      archived.
