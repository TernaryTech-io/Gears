# Ternary.Gears Plan

**Status (2026-10-28):** Phases 0–2 are done; [progress notes](#progress) record what landed and
where it differs from this plan. `Ternary.Gears/docs/ROADMAP.md` is archived
(`Ternary.Gears/archive/docs/`).

**Terms:** [glossary.md](glossary.md) defines the words this plan, the code and the Studio use
(Instance, Project, Application, API, Project Database, Data Source, Schema, Model, Category,
Module, and so on). Where this plan and the glossary differ, the glossary wins. Older sections still
use the earlier names; the Studio and code are to be renamed to match (added 2026-11-01):

| Earlier name | Glossary term |
|---|---|
| The app Gears runs per environment (`AppHostManager`, "App" on the Environments page) | The project's **API** |
| App database, environment database | **Project Database** |
| Gears database | **Gears Database** |
| View builder | **App Builder** (Page Builder, Navigation Builder, Theme Designer) |
| View (table, form, detail) | **Component** (table, form, detail component); a **Module** is now a reusable collection of components |
| Page view | **Page** |
| The model (all of a project's models) | **Schema** |

## Progress

- **Phase 0:** [Ternary-Platform-Plan.md](../../resources/Ternary-Platform-Plan.md) has the scope and the frozen
  contract. The contract gained `GET /me`, which signs a Ternary account in to an instance that's
  already activated. The dev licensing stub is `DevLicensingClient`.
- **Phase 1:**
  - **Ternary.Code:** constructor initializers and `HeaderNote` (its PLAN Phase 8). 250 tests.
  - **Ternary.Data:** `DbColumn.Precision`/`Scale`, `[DbDefaultValue]`, `[DbFormat]`, and
    `SupportsNavigations`/`SupportsReferences`/`SupportsColumnFacets`. The full suite is green
    against real servers.
  - **New `Ternary.Data.Code`:** 15 tests, including spec → compile → discover → create → CRUD.
  - **Gears cleanup:** done.
  - **Dropped:** the "git init every repo" step. Ternary.Code and Ternary.Data already have
    repositories, one per project.
- **Phase 2:**
  - Gears.Core, Gears.Server and the Studio, with 34 tests. The core flow was checked on SQLite,
    LiteDb, PgSql and MongoDB.
  - **Setup code (deviation):** setup is guarded by a one-time code that the server logs (D6
    hardening). This replaces "first to reach the page wins".
  - **Ternary-account sign-in (deviation):** it works only for users already linked to that
    account. Linking by email waits for the platform to guarantee verified emails.
- **Phase 3 (done 2026-10-28):**
  - **What landed:** the model designer, generation into a git repository per project, builds,
    migrations, commits and the Development database. 42 Gears tests, including an end-to-end
    pipeline test. Checked live on SQLite.
  - **Renames (deviation):** a rename pins the stored name (`[DbTable]`/`[DbColumn]`) instead of
    emitting a rename migration. Data is kept on every provider, including MongoDB and LiteDB,
    which have no migrations. `gears build --rename` hints are no longer needed for D3.
  - **Generated packages:** projects reference Ternary.Data as packages from a local feed
    (`Ternary.Gears/build/pack-local.ps1`) until Ternary.Data is on nuget.org.
  - **Database commands:** they run inside the generated app (`dotnet run -- gears-db …`), so
    they use exactly its models and providers.
  - **Templates:** applied by Gears' own small engine (`sourceName` plus parameter `replaces`); the
    folders stay `dotnet new`-compatible.
  - **Not done:** the settings form rendered from `[Display]` metadata. The Studio has a
    connection-string field instead.
  - **Ternary.Data changes:** `CreateMigration(name)`, an explicit migrations folder, a fix for
    full-table migrations caused by `HasPendingModelChanges`, and text database defaults.
- **Phase 4 (done 2026-10-28):**
  - **The CLI:** `gears login | logout | projects | clone | pull | build | push | status | db migrate | db update`,
    on Ternary.Command. It's a thin client: the server parses, validates, builds and migrates.
  - **The round trip:** pushes travel as git bundles and must fast-forward. The server reads back
    only `Models/Generated/*.g.cs`, and refuses code the model can't express. Items are matched
    by stored name, so `[DbColumn("Old")]` or `--rename` makes a rename. Accepted pushes run the
    save pipeline, which rolls the push back on failure.
  - **Tests:** 52 Gears tests, including `RoundTripTests` for the exit criteria: code →
    Studio with a migration, Studio → `gears pull`, and stale and invalid pushes refused.
  - **Deferred:** `gears new <item>` waits for the runner, worker and service templates (Phase 8).
    The migration preview in `gears build` (D3) shows the risk-rated changes, not the migration's
    SQL.
  - **Ternary.Command change:** the console uses UTF-8 instead of UTF-16, so output survives pipes.
  - **Bug fixed:** user updates failed for users with linked sign-ins (owned collection). Links are
    now their own record, `UserLogin`.
- **Phase 5 (done 2026-10-28):**
  - **Studio redesign (done 2026-10-28):** the Studio runs on Nuxt UI 4.12 and Tailwind 4, in the
    Apex look:
    - a dark sidebar headed "Gears Studio", with a collapsible icon rail;
    - a top bar with ⌘K search over pages and projects;
    - card pages, stat cards on Projects, and progress meters on License;
    - wizards for setup and for new projects (`/projects/new` replaces the dialog).

    The palette is `brand` (#3673d1) and `ink` (darkest #1c1d1d) in `src/assets/main.css`. Icons
    (Lucide) are bundled at build time, so a server without internet shows them. Needs Node 20.19+
    or 22.
  - **Bug fixed:** a signed-out visit looped on 401s: the 401 hook redirected while the router
    guard was already redirecting.
  - **Query page (the project's Data tab):**
    - A filter builder: pick a model and columns, nest all/any groups up to three levels, sort on
      several fields, and page through results with a total.
    - Builder queries are a neutral `QueryModel`. The new **Ternary.Data.Query** library, in the
      Ternary.Data repository with no dependencies, translates it for each provider:
      - PostgreSQL, SQL Server, MySQL and SQLite: parameterized SQL, plus a readable copy with the
        values written in;
      - MongoDB: a `find` command;
      - LiteDB: its own SQL-like query.
    - The translation follows the builder live, and "Edit as SQL/JSON" opens it in the editor.
  - **Running queries:** the Gears server opens the Development database with the provider's
    driver (`QueryRunner`).
    - Reads are enforced by the database where it can: SQLite opens the file read-only,
      PostgreSQL and MySQL use read-only transactions, and SQL Server always rolls back.
    - Raw SQL must also be a single statement without data-changing keywords. Raw MongoDB
      commands are limited to `find`, `aggregate` (without `$out`/`$merge`), `count` and
      `distinct`. Raw LiteDB queries must be a `SELECT`.
    - Only Owners can turn on "Allow changes", and only on Development.
    - At most 1,000 rows come back.
  - **`CodeEditor`:** a generic Monaco component with these inputs: the language, the text,
    read-only, completions, and the Studio's light/dark theme. Ctrl+Enter runs. Monaco is bundled
    (no CDN) and loads only when an editor first shows. It's used by the Data tab and by a new
    **Code** tab, which shows `Models/Generated` read-only.
  - **Tests:**
    - Translator tests (16) for every dialect, nested groups, values and validation.
    - Runner tests on real SQLite and LiteDB files laid out the way EF Core and Ternary.Data store
      records.
    - The exit criteria as an integration test (`QueryEndpointTests`): an Owner inserts rows, then
      a Viewer runs a nested, two-key-sorted builder query, sees the SQL, runs hand-written SQL,
      and is refused writes.
  - **Not yet:**
    - Relations can't be queried: only a model's own fields and `Id`.
    - LiteDB sorts by one field (a warning says so).
    - Testing and Production can't be queried until Phase 6.
- **Phase 6 (in progress), in four milestones with a review after each:**
  1. **Environments and promote (done 2026-10-28):**
     - Testing and Production each have a database (SQLite and LiteDB default to their own file)
       and a pinned commit. Each runs from its own checkout: a git worktree under
       `data/deployments/{slug}/{environment}`.
     - Promote moves the source's applied commit: Development → Testing → Production.
       - A preview run checks the commit out, builds it, and asks the app for the pending
         migrations and their SQL (`gears-db script`, EF's migrator in-process).
       - Promoting needs that preview. When the database changes, it also needs confirmation.
       - It migrates the target database, then pins the commit. A source that moved on since the
         review is refused.
     - Builders promote; Owners set connections.
     - The Studio's **Environments** tab shows the three environments, and the promote dialog
       shows the commits and the migration SQL. The Data tab can query any environment, read-only
       outside Development, against the model at that environment's commit.
     - `GearsDb.cs` is Gears-owned. Saves and "Update database" bring it up to the current
       template, so older projects get new commands.
     - Tests: `PromotionTests`: promote through both environments; Testing's data stays out of
       Development; a later model change reaches Testing as a migration that keeps its rows.
  2. **Hosting, the proxy and the log viewers (done 2026-10-29):**
     - `AppHostManager` runs each environment's app (the API host) as a child process on a local
       port. A start is a build run: check out the environment's commit (Development runs the
       working copy), build, copy the output to `data/hosts/{slug}/{environment}/{timestamp}`,
       and run the copy, so later builds aren't blocked.
     - `/apps/{project}/{environment}/…` forwards through YARP's `IHttpForwarder` as the
       signed-in user. Reads need Viewer, writes Editor. The app's builder routes are refused.
       Credentials are swapped for a per-start host key plus the user and role.
     - `GearsHost.cs` (Gears-owned, a hosting startup) refuses requests without the key and
       signs in the user the proxy names, so `[Authorize]` endpoints work. Starting checks that
       the app refuses keyless requests.
     - Started apps stay wanted: they restart on each new commit to their environment, and when
       Gears restarts. Stop ends that.
     - Studio: the environment's App card (start, restart, stop, address) with its live output.
       History is a run log viewer (runs in the side panel, the full log in the work area) plus
       the commits. The Environments page lists the environments in the side panel.
     - Also: the TimeStamp mapping warning and the "must be built" warning are fixed in
       Ternary.Data, and projects get the template's `.gitattributes`.
     - Tests: `AppHostingTests` (Editor writes, Viewer reads, refused builder routes, strangers
       and anonymous callers, a separate Testing app, a restart on save).
  3. **The view builder and the app runtime (done 2026-10-29):**
     - Ternary.Data: `POST api/{interface}/{record}/query` in Ternary.Data.Api (a
       `Ternary.Data.Query` filter, sort and page; `{ items, total }`), run through the provider's
       LINQ by `LinqTranslator`, in memory when the provider can't translate it. Foreign key and
       unique index failures are 409s.
     - Relations are written through foreign keys rather than navigations: each has-one (other
       than one-to-one) gets a generated `Key? {Name}Id` beside it, which EF pairs with the
       navigation. They're queryable in the Query builder too.
     - Views and pages in `.gears/views/{name}.json`: tables, forms, detail views (with related
       lists) and pages with master-detail (by a foreign key, or `Id`). Checked against the model
       on save; model saves and pushes log the views they break. Saving commits to Development
       without a build or an app restart. New models get a table, form, detail view and page.
     - Studio: the View builder section (pages, and views by model, with a live preview against
       the Development app), and the app runtime at `/projects/{id}/app/{environment}/{page}`,
       which reads each environment's views at its commit.
     - "Update database" also updates the project's Ternary.Data packages (older projects need it
       for the query route).
     - Tests: `ViewRuntimeTests` (the exit criteria except renames), and a SQLite test of the
       foreign key property and `LinqTranslator`.
  4. App appearance settings and rename handling.
- **Known gaps:**
  - Single-sided has-many relations (no has-one back) can't be listed in views: their foreign
    key is a shadow property.
  - One-to-one relations get no foreign key property, so views can't show or set them.
  - A Studio user who isn't a project member can't open its app; there's no separate app sign-in.
  - App processes aren't in a Windows job object, so if Gears is killed they outlive it, until
    the next start replaces them.
  - Rows written with a raw query need a valid `Version` (JSON). Otherwise the app's list route
    fails for the whole table.
  - The Gears database has no migrations yet (Phase 10).
  - The CLI signs in only with a pasted token. Device sign-in for `gears login` would reuse the
    platform flow.
  - The designer can't edit owned types (`DbOwnsOne`/`DbOwnsMany`) or enums yet. Properties of
    types it can't show are kept, and stay editable in code.
  - Moving a model to another category leaves its data in the old category's tables (reported as
    risky).
  - Ternary.Code writes `double` attribute arguments without a suffix, so they read back as
    `int`. `Ternary.Data.Code` works around it for `Range`.
- **Ternary.Data builder results (2026-10-29):** builder operations return a `BuildResult` (an
  HTTP-coded status, a message and any exception) instead of `bool`; see
  `Ternary.Data/Exception-Handling-Plan.md`. SQLite's `UpdateDatabase()`/`UpdateTables()` now
  work. `gears-db` reports each category's message, and saves that refresh `GearsDb.cs` also
  update the project's Ternary.Data packages.

## What Gears is

Gears is a self-hosted low-code builder for data-driven apps, built on the other Ternary projects.
Users build apps from four kinds of pieces:

| Piece | v1 | Later |
|---|---|---|
| **Data models** | Designed in the Studio, imported from CSV/spreadsheets or existing databases, generated as C#. | |
| **API** | A REST API over every model (Ternary.Data.Api). | |
| **Bulk processing** | Runners written in code and registered when they're pushed. Linear workflows (steps) are defined in the Studio and stored in the database, and workers read them from there. Observability in the Studio. | A visual workflow builder (n8n/Make-style) for single-record and bulk operations. |
| **Views** | A minimal view builder: tables, forms and detail views, composed into simple pages. | A full view builder (Retool-like): free layout, charts, custom components and actions. |

The model and code stay in sync in both directions:

- Studio users design in a web UI, and Gears writes the design as a real .NET solution in a git
  repository.
- Developers extend the solution in code and push their changes back through the Gears server
  with the `gears` CLI.
- The server parses the pushed code back into the spec, so the Studio always shows what the code
  says.

Gears is licensed through the **Ternary platform**, a multi-tenant customer portal for accounts,
subscriptions and licenses. [Phase 0](#phase-0-scope-the-ternary-platform) scopes it. A strong,
free Community edition is central to the alpha and beta, so self-hosters get a generous
experience.

## Foundation (as of 2026-10-28)

| Project | State | What Gears uses |
|---|---|---|
| Ternary.Data | Mature. Eight providers, plus `Ternary.Data.Api` (`DynamicController` and `BuilderController`). `DatabaseSettings.Mode = ExistingDatabase` already refuses every drop. Supabase is a scaffold only. No API-backed source and no schema inference yet. | `IRecord`/`RecordBase`, `Db*` attributes, `DatabaseSettings`, `IDataSourceBuilder` (including EF migrations), REST CRUD and builder routes. The Csv and Spreadsheet providers and the Conversion converters feed the importers. `IFileStore` serves file connectors. |
| Ternary.Code | v0.1.0. Phases 0–7 done, 241 tests. | JSON spec (`CodeAssembly`) ⇄ C#. Also used: `CodeWriter` (marker rule), partial-class scaffolds, in-memory compile, `CSharpParser`, `IdentifierRules`, diagnostics with spec paths. By design it knows nothing about Ternary.Data. |
| Ternary.Command | Cocona-based CLI host (`CmdApp`). | The `gears` CLI. |
| Ternary.Logging | Color console and file loggers. No database sink. | Server, CLI and worker logging. |
| Ternary.Gears | A partial port of the Migrator work engine (about 950 lines across workers, runners and services). It has known bugs, listed in ROADMAP Phases 3–4. Core references all providers plus Ternary.Command. The CLI is "Hello World". | The work engine concepts, rebuilt for v1. |
| `for_reference_only/` (FirstCitizens.Migrator) | Reference only, not a port. | Three ideas: one project holds the whole implementation; `content/` ships `dotnet new` item templates; and the work model (work items, steps, workers, runners, processors). |

None of these folders is a git repository yet.

## Constraints the foundation imposes

1. **Discovery is per assembly.** `ITernaryData.GetDataSourceType` and `GetDataServiceType` look
   only in the record interface's own assembly for the data source and provider classes.
   - The generated **model library** therefore holds everything for its categories: interfaces,
     models, and a data source class and provider class per category for the project's provider.
   - The same applies to any library that owns records for all providers: the Gears database's
     records in Gears.Core, and the work queue's records in the Gears runtime. Each needs a data
     source/provider pair per provider in its own assembly.
2. **Ternary.Code can't express constructor calls to `base(...)`.** A constructor in a spec may
   only assign properties, and the parser reports `: base(...)` as unsupported. Data source
   classes need `base(settings, options, logger)`. Phase 1 fixes this.
3. **Relations depend on the provider.**
   - MongoDb has no navigations between records.
   - LiteDb `DbRef`s give partial support: no `Include`, no inverse maintenance and no cascade
     delete.
   - Owned types work everywhere.
4. **The record preset over Ternary.Code isn't built:** nothing yet generates `RecordBase` classes,
   `IXxx : IRecord` interfaces or `Db*` attributes.
5. **Ternary.Data lacks the attributes a model designer needs:** required, max length,
   precision/scale, default value, display name, range/regex validation and display format
   (the ROADMAP Phase 1 table).
6. **Generated files are overwritten on regeneration.** Anything the parser can't express is
   reported (`TC4xxx`), not kept.
7. **Category names have to go through one identifier rule.** Use Ternary.Code's `IdentifierRules`,
   not Ternary.Data's `ToPascalCase`, which turns `IPerson` into `Iperson`. Ternary.Data.Api routes
   `IOnlineShop` as `api/online-shop/{record}`.
8. **Ternary.Data has no tenant filtering.** The platform uses Postgres row-level security
   instead: a connection interceptor sets the tenant for each connection. EF interceptors can be
   added through the existing `UsePgSqlDataSource(..., Action<DbContextOptionsBuilder>)` overload,
   so Ternary.Data doesn't have to change.

## Decisions

### From the original draft

- **Back end:** .NET. Hosts target `net10.0`; libraries target `net9.0;net10.0`.
- **Self-hosted Gears**, licensed through the Ternary platform. The Gears database is separate
  from project databases.
- **Gears database providers:** PgSql (the default), MsSql, MySql, MongoDb, LiteDb and SqlLite.
- **Categories:** a category is a record interface. "Online Shop" becomes `IOnlineShop`, and every
  model in the category implements it.
- **Project data:** a project has one database, the database holds several data sources, and each
  data source serves one category.
- **Auth:** basic login first, with SSO (OpenID Connect, SAML) later.
- **Studio:** primary color `#3673d1`, darkest black `#1c1d1d`, dark and light modes, and a
  collapsible left-side vertical menu.

### Confirmed in review (2026-10-28)

- **D1. The git repository is the source of truth; the Gears database is a cache.**
  - The spec is committed at `.gears/model.json`, and views at `.gears/views/`.
  - **Exception:** workflow step definitions live in the database (D11), not in git.
  - **Workspaces:** with the Studio, the server's working copy is the workspace; with the CLI,
    the local project directory is.
  - **Every git interaction goes through the Gears server,** so changes are always parsed. The CLI
    exchanges commits with the server as `git bundle`s over the Gears API, and the server drives
    the git CLI through CliWrap.
  - Git handles conflicts. Studio edits are refused if the head has moved, and a non-fast-forward
    push is refused until the developer runs `gears pull`.
- **D2. Developers edit models in code.**
  - Model declarations can be edited directly in `Models/Generated/*.g.cs`. Behavior goes in the
    developer's partial `.cs` files.
  - `gears push` is refused if the parser reports anything the spec can't express.
  - After a push, the server regenerates to normalize the files and commits any difference.
- **D3. `gears build` covers the gap between local changes and a push.** It runs locally and:
  - parses `Models/` and validates the spec;
  - runs `dotnet build`;
  - shows the spec diff against the server's head, with a risk classification and a migration
    preview (see [Migrations](#migrations)).

  `gears push` runs the same checks first.
- **D4. Projects have environments.**
  - Every project has Development, Testing and Production environments.
  - Each environment has its own database and a pinned commit.
  - Promote moves an already-built commit to the next environment.
  - Studio edits and pushes always land on Development (`main`).
- **D5. Gears runs the apps.** For every environment, the server builds the generated solution and
  runs its hosts (API, workers) as child processes. Users reach the apps through the Gears server,
  which handles auth and seats. Views are rendered by the Studio against those APIs, the way a
  Retool-style tool works.
  - Developers can still `dotnet publish` and host an app themselves. Auth and seats are then
    their responsibility.
  - *Changed:* earlier drafts left Production to the customer. With views, users and seats all
    inside Gears, Gears hosting every environment is the simpler model.
- **D6. First run uses a setup page, linked to the Ternary platform.** The admin signs in with their
  Ternary account. That activates the instance against their organization's license, and makes
  them the first Gears admin. There is no default password. Offline activation uses a license file.
- **D7. The default project provider is PgSql.** The designer offers relations according to the
  provider's capabilities (constraint 3). This needs `SupportsNavigations()` and
  `SupportsReferences()` next to `SupportsSchemas()` and `SupportsMigrations()`.
- **D8. The Studio is Vue 3 with Vite and TypeScript, served by the Gears server.**
- **D9. Roles are per project.** Instance-wide, there is only the instance Admin, who manages
  users, the license and settings. Each project assigns its own roles:

  | Project role | Can | Seat |
  |---|---|---|
  | Owner | everything in the project, including members and environments | yes |
  | Builder | edit models, views and workflows in the Studio; promote | yes |
  | Developer | Builder, plus clone and push with the CLI | yes |
  | Editor | create, update and delete data in the project's apps | yes |
  | Viewer | read data and views | **no** |

- **D10. Seats are users who can change something.** Anyone with Owner, Builder, Developer or Editor
  on any project takes a seat. Viewers are free.
  - Seats are reported by type (builder/developer vs. editor), so pricing can treat developer seats
    and user seats differently later.
  - Viewers may get a generous cap per tier to prevent abuse. That's a pricing call.
- **D11. Worker templates are in v1, with runners in code and steps in the database.** v1 ships the
  work engine as a runtime library, plus worker and runner templates. It's meant for bulk
  operations and large data conversions. The visual workflow builder comes later.
  - **Runners** are C# classes in the project, written by developers and registered through the
    CLI. On `gears push`, the server inspects the built assembly for `WorkRunner` types and
    records each one with its name, description and input settings. Registration is automatic on
    push; `gears runners list` shows the registry.
  - **Steps** are defined in the Studio and saved in the database. A step picks a registered
    runner, its settings, its worker, and its success and failure branches. Workflows are linear
    chains of steps.
  - **Workers read their steps from the database**, not from `appsettings.json`. They pick up
    changes without a redeploy.
- **D11a. Workflow versions follow promotion** (recommended).
  - Workflows are authored in the Gears database as numbered versions, and Development runs the
    latest saved version.
  - Promote copies a published version into the target environment's project database, next to
    the work queue. That environment's workers read it from there.
  - Promote refuses a workflow that uses a runner missing from the commit being promoted.
  - An optional JSON snapshot is committed on promote, for history and diffs.
- **D11b. External databases support both import and live connections.** Import copies the schema
  (optionally with data) into the project's database. A live connection uses
  `Mode = ExistingDatabase` and is **read-only**.
- **D11c. v1 has a minimal view builder.**
  - **View types:** table (columns, labels, order, default sort and filters, page size), form
    (fields, labels, sections, one or two columns, read-only fields; validation comes from the
    model) and detail (a read-only form plus related lists).
  - **Pages** stack one or more views and support master-detail: selecting a row drives a related
    view.
  - **Actions:** create, edit, delete, open a related view, and run a workflow on the selected rows.
  - **Navigation:** pages appear in the app's left menu.
  - **Storage:** views are saved in `.gears/views/` and validated against the spec. A property
    rename updates the views that use it, and a dropped property is flagged in them.
  - **Role checks:** every action is checked against the user's project role.
- **D12. Importers live in Ternary.Data.** CSV and spreadsheet → model, and existing database →
  model. See [Phase 7](#phase-7-importers-and-connectors).
- **D13. An API connector framework is in v1, for developers.** It provides a base for API-backed
  data sources and file stores. Pre-built connectors (Supabase, Airtable, Google Sheets, Google
  Drive) come in v2.
- **D14. Community needs a Ternary account.** It's free, and it gives every install a license and
  usage reporting.
- **D15. Platform tenancy uses a tenant id with Postgres row-level security** (constraint 8). This
  works the same on Supabase's Postgres or on a plain Postgres on a VPS.

### Proposed (recommendations to confirm)

- **D16. Gears records have no navigations.** Records refer to each other by `Key`, so the Gears
  database works on all six providers.
- **D17. One provider per project in v1.** External databases are connections, not a second
  project provider.
- **D18. The record preset and the importers are a new `Ternary.Data.Code` package** in the
  Ternary.Data repo, referencing Data.Core and Code.Core.
- **D19. Project skeletons are `dotnet new` templates; everything the spec drives is Ternary.Code.**
  - Templates, as in the prototype's `content/`, create the solution, the model library project,
    the API host, the worker host, and runner and service items.
  - Ternary.Code generates the models and the data source and provider classes.
  - The same templates back `gears new <item>`.
- **D20. One runtime library for generated apps:** `Ternary.Gears.Runtime`. It holds the work
  engine (`WorkerBase`, `WorkRunner`, the work records, and their data source/provider pair per
  provider), host wiring for Gears auth, and the client for reporting to the Gears server.
  Generated projects reference it. Gears.Core stays server-side.
- **D21. Migrations are generated per model change.** See [Migrations](#migrations).
- **D22. Gears.Core has no CLI or ASP.NET dependencies.**
- **D23. Secrets are encrypted at rest** with ASP.NET Core Data Protection. This covers connection
  strings, API keys and OAuth tokens.
- **D24. Studio and CLI authenticate differently.** The Studio uses cookies; the CLI uses personal
  access tokens. Users carry an `ExternalLogins` list (the Ternary platform first, other SSO
  later).
- **D25. Build, run and work logs are Gears records,** written by an `ILogger` sink and shown in the
  Studio.

## Open questions

To finish:

1. Confirm or change the **proposed decisions** (D11a and D16–D25).
2. Answer the **platform questions** in Phase 0: identity, billing, hosting, and viewer caps and
   seat pricing.
3. **Number Min and Max values** (added 2026-10-31). The model builder shows Min Value and Max
   Value under a Number's advanced settings, but they are disabled ("Coming soon"). Implement them
   later. Still to decide: whether they become `[Range]` attributes, database check constraints,
   or both; whether they apply to every number type or only Double and Decimal; and how forms and
   views enforce them.

## Ternary platform (scope)

The platform is a separate, Ternary-hosted product. Gears only needs a small contract from it:
identity, activation, and license check-ins. Phase 0 turns this section into its own plan
(`Ternary-Platform-Plan.md`) and freezes that contract.

### Components

| Component | Purpose |
|---|---|
| Site | Public marketing pages, docs, downloads. |
| Portal | Customer UI: account, organizations, members, subscription, licenses, instances, seat usage. Vue 3, sharing design tokens with the Studio. |
| Identity | Ternary accounts and sign-in. Gears setup and the CLI sign in through it. |
| Licensing API | Activation, check-in, refresh and revocation. Issues signed license tokens. |
| Billing | Subscriptions through a payment provider, with webhooks updating subscription state. |

### Tenancy and data

- The **organization is the tenant.** Every tenant-owned record carries an `OrganizationId`.
- Postgres row-level security policies filter on a per-connection setting (`app.org_id`), set by
  an EF connection interceptor. Service-layer checks add a second line of defense.
- One account can belong to several organizations.
- The platform runs on Postgres, either Supabase's or self-managed on a VPS. Ternary.Data's PgSql
  provider works against both. The unfinished `Ternary.Data.Supabase` provider isn't needed.

| Record | Key fields |
|---|---|
| `Account` | email, name, password hash, MFA, `ExternalLogins` |
| `Organization` | name, slug, billing contact |
| `Membership` | organization, account, role (Owner, Billing, Member) |
| `Invitation` | organization, email, role, token, expiry |
| `Plan` | edition, project limit, seat limits (builder/developer, editor), viewer cap, price ids |
| `Subscription` | organization, plan, status, current period, billing customer id |
| `License` | organization, edition, limits, issued, expires, status |
| `Instance` | organization, license, instance id, name, Gears version, last check-in, reported usage (projects, seats by type, viewers) |
| `AuditEvent` | organization, actor, action, target, time |

### Tiers (limits move from users to seats)

| Edition | Projects | Seats | Viewers |
|---|---|---|---|
| Community | 1 | 5 | generous cap (TBD) |
| Small Business | 3 | 10 | TBD |
| Department | 5 | 25 | TBD |
| Enterprise | Unlimited | Unlimited | Unlimited |

The same limits and seat types are used in the platform's `Plan` and in the license token.

### Flows

1. **Sign-up:** create an account, which creates an organization on a Community subscription with
   a license.
2. **Gears setup (D6):**
   - The setup page signs in to Identity with the **device authorization flow**. Self-hosted
     instances have no known redirect URL, and the CLI can reuse the same flow.
   - The admin picks an organization. The platform registers the `Instance` and returns a signed
     license token, and the Gears server creates the first admin.
3. **Check-in:**
   - Daily, the instance reports usage and receives a refreshed token.
   - Tier changes arrive on the next check-in, or immediately with "Refresh license".
   - A missed check-in gets a long grace period, kind to self-hosters (for example 30 days), before
     Gears goes read-only. Community never locks out existing data.
4. **Offline activation:** the portal issues a license file for an air-gapped instance.

### License token

- A signed JWT (ES256 or Ed25519). Gears verifies it offline with a public key embedded in the
  server.
- Claims: organization, instance id, edition, project limit, seat limits by type, viewer cap,
  issued, expires.

### Identity: build or buy

The platform needs something that stores Ternary accounts and lets people sign in. It also has to
act as an **OpenID Connect provider that supports the device authorization flow**, because that's
how Gears setup and the CLI sign in. There are two routes:

- **Build:** run sign-in inside the platform's own ASP.NET Core app, on its Postgres. OpenIddict
  (free, .NET) provides the OpenID Connect and device-flow endpoints, and ASP.NET Core Identity
  handles accounts, passwords, MFA and email confirmation.
  - *For:* no per-user fees, full control, and it runs anywhere.
  - *Against:* Ternary owns the security work: patching, breach response, abuse protection.
- **Buy (or adopt):** a hosted or off-the-shelf identity service, for example Auth0, Microsoft
  Entra External ID, Clerk, Keycloak (self-hosted, free) or Supabase Auth. Accounts live there,
  and the platform trusts its tokens.
  - *For:* less security work, with social logins, MFA and account recovery included.
  - *Against:* cost per active user (except Keycloak), less control, and **each option must be
    checked for device-flow support**. Some don't offer it. If the team picks Supabase, that check
    decides whether Supabase Auth is enough.

**Recommendation:** decide alongside hosting. On a plain Postgres VPS, build with OpenIddict. On
Supabase, use Supabase Auth if it meets the device-flow requirement, or else put a small OpenIddict
service in front of it.

### Platform questions (to answer in Phase 0)

- **Identity:** build or buy (above).
- **Billing:** compare Stripe with merchant-of-record providers (Paddle, Lemon Squeezy). A merchant
  of record also handles sales tax and VAT, which matters when selling internationally. The
  platform keeps billing behind webhooks that update `Subscription`, so the provider can change
  later.
- **Hosting:** Supabase or a VPS. This can wait, because the design runs on Postgres either way.
- **Viewer caps and seat pricing** by type.

## Solution layout (Gears)

```
Ternary.Gears/
  src/
    Ternary.Gears.Core        Gears records, data source/provider pairs for all six providers, domain services
                              (projects, members, specs, environments, licensing client). No ASP.NET, no CLI.
    Ternary.Gears.Server      ASP.NET Core host: Studio API, auth, setup, git, build and process orchestration,
                              reverse proxy to app hosts, serves the Studio
    Ternary.Gears.Runtime     referenced by generated apps: work engine, work records (+ data sources per provider),
                              host wiring for Gears auth, telemetry and log client
    Ternary.Gears.Cli         dotnet tool "gears"
    Ternary.Gears.Templates   dotnet new templates: solution, model library, API host, worker host, runner, service
  web/studio/                 Gears Studio (Vue 3 + Vite + TypeScript, on Gears UI)
  web/gears.ui/               Gears UI (its own repository, published to npm)
  tests/
```

The connector framework and the importers live in Ternary.Data (D12, D13).

## Gears database

All records implement the Gears record interface (`IGearsRecord`) and refer to each other by `Key`
(D16).

| Record | Key fields |
|---|---|
| `GearsInstance` (single row) | instance id, organization id, license token, edition, last check-in, setup state |
| `GearsUser` | name, email, password hash (optional), instance admin flag, `ExternalLogins` (owned), disabled |
| `ProjectMember` | project id, user id, role (D9) |
| `AccessToken` | user id, name, token hash, expiry |
| `GearsProject` | name, slug, root namespace, provider, repository path |
| `ProjectEnvironment` | project id, kind (Dev/Test/Prod), `DatabaseSettings` (connection string encrypted), pinned commit, process state |
| `ProjectSpec` | project id, commit SHA, `SpecVersion`, spec JSON, origin (Studio/CLI), author |
| `ExternalConnection` | project id, kind (Database/File/Api), name, settings, read-only flag (always set for live databases), encrypted secrets, OAuth token state |
| `RunnerRegistration` | project id, commit SHA, runner type name, display name, description, settings schema |
| `Workflow` / `WorkflowVersion` | project id, name; version number, steps (runner, settings, worker, success/failure branches), published flag, promoted environments |
| `BuildRun` / `LogEntry` | project id, environment, commit, status, timing; log lines |

Seat usage is computed from `ProjectMember` (D10).

Each **project's** database, through `Ternary.Gears.Runtime`, holds:
- the work-queue records (`WorkBatch`, `WorkItem`, `ExecutionLog`, `ReviewItem`);
- the workflow version promoted to that environment (D11a), which its workers read.

The Studio reads these through the app's API.

## Generated solution

```
OnlineShopApp/
  .gears/
    model.json                        models (source of truth)
    views/*.json                      view builder output: views and pages
    workflows/*.json                  optional snapshots committed on promote (D11a); not read by workers
  OnlineShopApp.slnx                  template
  src/OnlineShopApp.Models/           model library (constraint 1)
    Models/Generated/                 Ternary.Code (editable, D2)
    Models/Product.cs                 developer partial (behavior)
    Data/Generated/                   Ternary.Code: data source + provider per category
    Migrations/                       EF migrations, one per model change
  src/OnlineShopApp.Api/              template: data sources, AddTernaryDataApi(), Gears auth
  src/OnlineShopApp.Worker/           template (optional): Ternary.Gears.Runtime work engine host
    Runners/ImportProductsRunner.cs   runner template item; developer code
```

What a Studio user's model generates:

```csharp
// Models/Generated/IOnlineShop.g.cs
public partial interface IOnlineShop : IRecord { }

// Models/Generated/Product.g.cs
public partial class Product : RecordBase, IOnlineShop
{
    [Required, MaxLength(200)]
    public string Name { get; set; } = "";

    [DbColumn(Precision = 18, Scale = 2)]
    public decimal Price { get; set; }

    [DbHasMany(InverseRelation = DbRelationType.ToOne, InverseProperty = nameof(OrderLine.Product))]
    public List<OrderLine> OrderLines { get; set; } = [];
}

// Data/Generated/OnlineShopDb.g.cs: needs base-constructor support in Ternary.Code (constraint 2)
public partial class OnlineShopDb : PgSqlDataSource<OnlineShopDb, IOnlineShop>
{
    public OnlineShopDb(DatabaseSettings settings, DbContextOptions options, ILogger logger)
        : base(settings, options, logger) { }
}
```

## Migrations

Relational providers need schema migrations. This is the riskiest part of the round trip, so it is
designed up front and built in Phase 3.

- **One migration per model change.** When a Studio edit or a push changes the model, the server
  runs `IDataSourceBuilder.CreateMigration` and commits the migration with the code.
- **Environments apply migrations; they don't diff.** Development applies them after each change.
  Promote shows the script (`GenerateMigrationScript`), then applies it.
- **Destructive changes need confirmation.** Each change is classified as safe, risky or
  destructive. Risky and destructive changes need explicit confirmation in the Studio, or a flag
  on `gears build`/`push`.
- **Renames are explicit.** The designer records renames. In code, a rename needs a
  `gears build --rename Product.Title=Name` hint, or the push is refused as destructive.
- **MongoDb and LiteDb** skip migrations.
- **Ternary.Data dependency:** `CreateMigration` must work headless on the server (Phase 1 checks
  this).

## Phases

Each phase ends with something runnable or reviewable. API and Studio screens grow together inside
each phase. v1 is Phases 0–10.

### Phase 0: Scope the Ternary platform

A design phase, with no Gears code.

- Write `Ternary-Platform-Plan.md` from the [scope above](#ternary-platform-scope), answering the
  platform questions.
- Freeze the contract Gears codes against:
  - the device-flow sign-in;
  - the `activate`, `check-in` and `refresh` endpoints;
  - the license token claims (including seat types);
  - the offline license file format.
- Write a **dev licensing stub**, so Gears work doesn't wait for the platform.
- Decide when the platform is built relative to Gears.

**Exit:** the platform plan and the contract are reviewed.

### Phase 1: Groundwork (mostly outside Gears)

1. Run `git init` on every Ternary repository.
2. **Ternary.Code:** constructor initializers (`base(...)`/`this(...)`) in the spec, the generator
   and the parser; a configurable generated-file header.
3. **Ternary.Data:**
   - close the attribute gaps (constraint 5);
   - add the capability API (D7);
   - check that `CreateMigration` runs headless;
   - extend the shared test models and suites.
4. **Ternary.Data.Code** (new, D18): the record preset, data source and provider classes per
   provider, and an end-to-end test (spec → generate → build → CRUD on SqlLite).
5. **Ternary.Gears cleanup:**
   - Move the work-engine port out of the build. Phase 8 rebuilds it in the runtime.
   - Strip Core's references to Ternary.Command and to the test projects.
   - Lay out the solution as above.
   - Replace `docs/ROADMAP.md`.

**Exit:** all suites are green, the end-to-end test passes, and `dotnet build Ternary.Gears.slnx`
succeeds.

### Phase 2: Gears server, setup, members and Studio shell

- Gears.Core records and data sources. The database is created on first start.
- Setup (D6) against the licensing stub, including the offline file.
- `ILicenseService`: verify the token, enforce project and seat limits by type, check in.
- Auth: cookie login, Ternary-account login, access tokens. Project members and roles (D9).
- Project CRUD API.
- Studio: setup, login, projects, members, license and seat usage page, theme switch, collapsible
  nav.

**Exit:**
- A fresh install works on SqlLite and PgSql.
- On Community, a second project and a sixth seat are refused, while Viewers can still be added.
- A tampered or expired token is rejected.

### Phase 3: Model designer, generation and migrations

- Spec API for categories, models, properties, relations, indexes and renames. Validation errors
  map to UI fields by spec path.
- Development database settings form, rendered from `DatabaseSettings` metadata.
- Generate: create the repository from the templates, write the generated folders, create the
  migration, and commit.
- Builder operations on the Development database.
- Studio: the model designer, and a diff view with the risk classification.

**Exit:**
- An "Online Shop" produces a commit with a migration, and the repository builds.
- A rename keeps its data, and a drop asks for confirmation.

### Phase 4: CLI and round trip

- Commands: `gears login | clone | pull | build | push | status | new <item> | db <builder op>`.
- The server ingests pushes: parse, refuse unexpressible or unconfirmed changes, create the
  migration, normalize, commit.

**Exit:**
- A property added in `Product.g.cs` shows up in the Studio with a migration.
- A later Studio edit comes back with `gears pull`.
- A stale push is refused.

### Phase 5: Studio redesign and the query page

**Studio look and feel**
- Rename the left menu's header from "Gears" to **Gears Studio**.
- Bring the Studio closer to the [Apex Vue dashboard](https://demo.dashboardpack.com/apex-vue/)
  (screenshots in `ui-samples/`), built on **Nuxt UI v4 + Tailwind v4** in plain Vue and Vite,
  the way [nuxt-ui-templates/dashboard-vue](https://github.com/nuxt-ui-templates/dashboard-vue) is.
  What's adopted:
  - A dark left sidebar (in both modes): logo and "Gears Studio" at the top, nav groups with small
    uppercase headings, the active item tinted with the primary, and the user with sign-out at the
    bottom. Collapsing leaves an icon rail with tooltips; a round toggle sits on its edge.
  - A top bar: a search box (⌘K command palette), the page's main action, then the theme toggle
    and the user's avatar.
  - Page headers with a large title and a one-line subtitle; content in rounded, bordered cards.
  - Stat cards and progress bars on overview pages; a stepper for multi-step flows (setup, new
    project).
- Keep what's settled: primary `#3673d1`, darkest black `#1c1d1d`, dark and light modes, and the
  collapsible left menu with the Account section. The Studio doesn't offer the Apex customizer
  (accent colors, density, layout, direction, language); those are options for the front ends
  users build (Phase 6).

**Query page**

A page where a project member queries the project's database. For now that's an environment's
database (Development first); other databases and APIs come later, so the query layer is built
around a source, not hard-wired to it.
- **Filter builder (the default):**
  - Pick a model, then filter, sort and order on any of its fields or any combination of them.
  - Filters cover nested and/or groups and the operators each type supports (equals, contains,
    ranges, empty or not, in a list, …).
  - Choose the columns, page through the results and see the total.
- **Query model and translation:** the filter builder produces a provider-neutral query (JSON).
  A translator turns it into the provider's query language:
  - SQL dialects for PgSql, MsSql, MySql and SQLite;
  - MongoDB's query documents;
  - LiteDB's query API.

  The translation is shown alongside the results, so users learn the native form. The
  translator lives server-side, next to Ternary.Data, so the view builder and workflows can reuse
  it later.
- **Write it directly:** a toggle switches to writing the query in the provider's language, in a
  Monaco editor. Raw queries are read-only unless the user's role allows writes, and the server
  enforces that.
- **The Monaco editor is a general Studio component**, not part of the query page. It takes the
  language, value, read-only state, theme (following the Studio's light and dark) and
  completions as inputs. Later uses include code in Models/Generated, workflow step settings,
  conversions and JSON specs.

**Decided**
- **Where queries run:** the Gears server runs them with the environment's connection. The
  generated app's API isn't hosted until Phase 6. The neutral query model can move to the app's
  API then.
- **Raw writes:** only project Owners, only on Development. Everyone else, and every other
  environment, is read-only.
- **The library:** `Ternary.Data.Query`, in the Ternary.Data repository, with no dependencies.

**Exit:**
- The Studio has the new look in light and dark, and every existing page still works.
- A Viewer builds a filter with nested groups and multi-field sorting on Product, sees the
  results and the generated SQL (PgSql or SQLite) or MongoDB query, and switches to the editor to
  run a hand-written query.
- The same Monaco component is used on a second page or panel, proving it isn't tied to queries.

### Phase 6: Environments, app hosting and the view builder

- Testing and Production settings, and promote with migration scripts (D4).
- Process orchestration for every environment's hosts (D5). The Gears server proxies requests and
  enforces project roles: Viewers get read-only access, and Editors and above can write.
- **Minimal view builder (D11c):**
  - Each new model gets a default table, form and detail view, which users then edit.
  - The runtime renders pages against the environment's API.
  - Views are stored in `.gears/views/`, validated on save and on push, and updated on renames.
  - **App appearance settings** (like the Apex customizer in `ui-samples/`): theme
    (light/dark/system), accent color, density (compact/comfortable/spacious), layout (sidebar or
    top nav), container (fluid or boxed), direction (LTR/RTL) and language. Stored with the views,
    and applied by the runtime.
- A build and run log viewer.

**Exit:**
- A Builder makes an "Orders" page: an order table drives an order-lines table, with a two-column
  edit form.
- An Editor creates an order through it in Testing. A Viewer sees the order but can't edit it.
- Renaming a property updates the page.
- Testing data doesn't appear in Development.

### Studio enhancements (added 2026-11-01, branch `feature/studio-enhancements`)

Revisions from the user's review of the Studio. The work goes in two passes:

1. **The Studio UI first.** Build every screen below. Where the back end can't do something yet,
   the Studio stubs it (a "Coming soon" state or placeholder data, never a silent no-op).
2. **The back end second.** Plan each stubbed feature for the server, Ternary.Data and the
   templates, then build it.

The branch `feature/studio-enhancements` is created in every repository the work touches, starting
from `feature/gears`.

**General revisions**

- **Applications are launched from the Studio, not run inside it.** An Application is deployed
  separately. This replaces the Studio-rendered runtime (`/projects/{id}/app/…`) and part of D5,
  which has Gears rendering views in the Studio against the API.
- **Project structure.** A generated project has:
  - **Domain:** the base project holding the models (today's `{Name}.Models`). Always present.
  - **API:** the web host (`{Name}.Api`). Always present.
  - **Worker:** downstream processing. Optional; details to come.
  - **Application:** the front end. Optional; details to come.
- **Containers.** Plan for container support (Aspire, Docker, or both) later. For now, only
  prioritize choices that keep it possible: each project's parts run as separate processes,
  settings come from configuration or the environment rather than files Gears writes beside the
  build, and ports and addresses aren't hard-coded.

**Studio revisions**

1. **Header:** the project selector stays as it is. An **environment selector** sits to its right
   and defaults to the project's first environment. Its menu ends with "New environment", which
   opens a wizard (name and description for now; the Vault and Repository add steps later).
2. **Environments:** every project starts with a Development environment. More can be created, up
   to five in all. This replaces D4's fixed Development, Testing and Production.
3. **Groups:** members can be put in groups for finer security. Groups are created in the Studio.
4. **Navigation.** Opening a project loads the selected environment, and the left menu shows:
   - **Schema**
     - **Model Builder** (exists). Adds group access per model: Create, Read, Update and Delete.
     - **Event Triggers** (new; the menu entry and a stub now, the logic later):
       - models: On Create (before the new record is saved), On Before Save (custom validation
         before the commit), On After Save (more logic, such as updating another record) and On
         Delete;
       - queries: On Before Execute and On After Execute.
     - **Code** (exists).
   - **Query Builder** (exists):
     - Saved queries are available to the whole system. Builders reach them in the Studio; in an
       Application, a group must be given access.
     - Queries can be assigned to modules that show data (tables, data grids and so on).
     - A **Data Source** select, defaulting to the Project Database, ready for external data
       sources.
   - **App Builder**, shown only when the project's **Has Application** setting is on:
     - **Theme Designer:** accent color, logo, corner radius,
       [theme base colors](https://docs.tabler.io/ui/plugins/theme-base-colors), and layout:
       - nav orientation: left (the default) or [top](https://docs.tabler.io/ui/layout/navs-tabs);
       - nav behavior: foldable (left), or sticky and floating (top);
       - density (padding and gaps): compact, comfortable (the default) or spacious;
       - container: boxed or fluid.

       This replaces Phase 6 milestone 4's "app appearance settings".
     - **Navigation Builder:** order pages in a tree of parents and children, create a page (opens
       the Page Builder), and hide pages or limit them to groups.
     - **Page Builder** (exists as the page editor in today's View builder).
     - **Module Builder:** reusable modules placed on pages. Types: tables, data grids,
       [charts](https://docs.tabler.io/ui/plugins/chart), stat cards, and more later. A table
       module, for example:
       - assigns a saved query, or builds one (opens the Query Builder);
       - picks a simple, state or advanced table, with selectable rows,
         [inline editing](https://docs.tabler.io/ui/components/table) and truncated values;
       - allows creating new records or not; when it does, the form opens in a modal or slides in
         from the right.
   - **External Data Sources:** a top-level menu entry beside Schema and the Query Builder (it's a
     data feature, not part of the App Builder). A stub for now.
   - **Project**
     - **Settings** (exists), with new options:
       - **API Keys:** generate a key for service access to the API. Each key lists the models,
         each with Read, Write and Delete checkboxes.
       - **Has Application:** whether the project has a front-end Application. On by default;
         when off, the App Builder entries are hidden.
   - **Environment** (the selected one):
     - **History** (exists).
     - **Members** (exists).
     - **Vault:** credentials and secrets as key/value pairs, encrypted. How to encrypt is still to
       decide: a unique key per environment (configurable, like `openssl rand -hex 32`), an
       imported certificate, or both. (D23 uses ASP.NET Core Data Protection today.)
     - **Repository:** configure a git repository for the project: GitHub, GitLab and Gitea. The
       menu entry and a stub now; whether it needs one integration per provider is decided later.

**Categories are removed (added 2026-11-01).** A project's schema is one flat list of models.
- **The base interface comes from the project:** `I` plus the project's root namespace, which the
  new-project wizard derives from its name ("Online Shop" → `OnlineShop` → `IOnlineShop`;
  "Helpdesk" → `IHelpdesk`). Every model implements it. Renaming the project later doesn't rename
  the interface, so its data source and tables stay put.
- **One data source per project:** `{Name}Db` and `{Name}Provider` (`HelpdeskDb`), and the API's
  routes are `api/{project}/{model}` (`api/helpdesk/ticket`).
- **Older projects:** reading a spec with several record interfaces still lists all their models.
  The next save moves them onto the project's interface and drops the others. Moving a model's
  data source is already reported as risky (its rows stay in the old tables), so the save asks
  for confirmation.
- **Where it shows:** the Model Builder loses its category tree (models are listed directly, with
  a search); the Query Builder, Page Builder and promote dialog stop grouping by category; and
  Ternary.Data.Code's category helpers are used with the project's name only. `Ternary.Data`
  itself doesn't change: an interface deriving from `IRecord` is still what a data source serves.
- *Built 2026-11-01:* `ModelDocument` holds `Interface` and a flat `Models` list (each model keeps
  the interface it was read with); the server sets the interface from the root namespace
  (`ModelMapper.BaseInterfaceName`). Issue paths are `models[n]…`. Pushes that add a record
  interface are refused. The Studio's Model Builder lists models directly, and the query schema
  and app runtime no longer carry a category. Templates (`ModelLibrary`, `GearsDb`) are unchanged:
  they discover record interfaces, so they work with one.

**Decided (2026-11-01):**
- **Members are per environment.** A member's role and groups can differ between environments
  (Editor in Development, Viewer in Production). This replaces D9's roles per project.
- **Promote stays an ordered pipeline.** Environments keep their order, Development first, and
  promote moves a commit to the next one. This keeps D4's promote and drops its fixed three.
- **The in-Studio runtime stays as the App Builder's preview** until a separately deployed
  Application exists. "Launch" opens it in a new tab.
- **The App Builder** holds the Theme Designer, the Navigation Builder, the Page Builder and the
  Module Builder. External Data Sources sit outside it.

**Still to settle before the back-end pass:** D5 (Gears hosting the Application), D11c (views
become modules on pages), D23 (vault encryption), and how environments other than Development get
their database settings.

**Milestones for the UI pass** (a review after each):
1. **Header and navigation:** the environment selector and its wizard; the new menu groups; stubs
   for Event Triggers, Module Builder, External Data Sources, Vault and Repository; the Has
   Application setting hiding the App Builder.
   *Built 2026-11-01, waiting for review.* The selected environment is shared by every section
   (the Query Builder lost its own select) and remembered per project in the browser. Stubs: the
   wizard's Create says environments can't be created yet; Has Application is kept in the browser;
   Theme Designer and Navigation Builder are "Coming soon" pages until milestone 3; Settings shows
   API keys as coming soon. Section ids: the View builder is `pages` (old `views` links redirect),
   and the Environments page is the Environment group's Overview.
2. **Security screens:** groups; group access in the Model Builder; API keys in Settings.
3. **App Builder:** the Theme Designer, the Navigation Builder, a new Page Builder and the Module
   Builder, replacing today's View builder (see *Components, modules and pages* below).
   *Theme Designer built 2026-11-01 (before milestone 2, at the user's request):* accent color
   (Tabler's named colors or a custom one), logo (square, 128×128 to 768×768), font family
   (sans-serif, serif, monospace; Comic left out), corner radius (0–2) and theme base (Slate, Gray,
   Zinc, Neutral, Stone, Mist), beside a live preview of an application in light or dark. These map
   to Tabler's `data-bs-theme-*` settings. New Gears UI pieces: `TRadioGroup variant="tiles"`,
   `TAccentPicker`, `TFontPicker`, `TRadiusPicker`, `TThemeBasePicker`, `TThemeScope`,
   `TImageUpload`. Stub: the theme is kept per project in the browser (`appTheme.ts`). Back end
   still to plan: where the theme is stored (with the App Builder's files in git, like
   `.gears/views/`) and the logo in the Project Database's File store.
   *Layout added 2026-11-01:* navigation left (foldable) or top (sticky, floating), density
   (compact, comfortable, spacious) and container (boxed, fluid), on a Look/Layout tab pair. The
   preview is a real `TAppLayout` (new in Gears UI: the Application's frame, laid out by the theme)
   at 1440px wide in a `TScaledFrame`, with a full-size window. Density is Gears' own (padding and
   gaps under `data-t-density`); boxed is Tabler's `layout-boxed`. Also new: `TNavPositionPicker`,
   `TDensityPicker`, `TContainerPicker`.
   *Navigation Builder built 2026-11-01:* the pages as a menu tree (pages and one level of
   sub-pages), reordered and nested by dragging (new Gears UI `TSortableTree`, on SortableJS) or
   from each row's menu (move up/down, make a sub-page, move to the top level, hide); the selected
   page's place in the menu, whether it's shown, and who can open it (everyone; groups disabled
   until the security screens). "New page" opens the Page Builder (`?new=page`). Stub: the menu
   (order, parents, hidden pages, access) is kept per project in the browser (`appNavigation.ts`);
   the back end is to store it as one navigation file beside the pages (`.gears/navigation.json`),
   rather than each page's `order`, so a reorder is one commit.

**Back-end pass, step 1 (done 2026-11-01): Has Application, the theme, the logo and the menu.**
Decided: all four live in git beside the pages, committed to Development and promoted like them
(not in the Gears Database, which has no migrations yet, and not in a Project Database, which is
per environment):
- `.gears/application.json` (Has Application, set by Owners), `.gears/theme.json` (look and
  layout), `.gears/assets/logo.png|jpg|webp` (checked on the server: square, 128–768 px, at most
  2 MB, read from the image header), `.gears/navigation.json` (the menu, checked against the
  pages; a page rename or delete updates it in the same commit).
- `AppBuilderService` (Core) and `/api/projects/{id}/app-builder` (GET; PUT `application`,
  `theme`, `navigation`, `logo` (the image as the body); DELETE `logo`; GET `logo?environment=`).
  The runtime (`…/environments/{kind}/runtime`) returns them as `builder`, at the environment's
  commit.
- Studio: the Theme Designer and Navigation Builder edit a draft with Save and Discard (each save
  is a commit), and Settings' Has Application switch saves to the server.
- Tests: `AppBuilderRulesTests` (validation, menu renames, image headers) and `AppBuilderTests`
  (the whole flow, through promotion to Testing).
- Not yet: the app runtime (AppView, still Nuxt UI) doesn't apply the theme or menu; it's
  rebuilt on Gears UI's `TAppLayout` in milestone 3.
  *Done 2026-11-01:* the app runtime is on Gears UI (`TThemeScope` + `TAppLayout`) with the
  environment's saved theme, logo and menu (order, sub-pages as groups, hidden pages left out; a
  hidden page still opens by its address). The environment switch, color mode and "Back to the
  Studio" sit in the frame's actions. With that, Nuxt UI and Tailwind are gone from the Studio.
  Gears UI 0.2.1 gives `TAppLayout` a menu button on small screens. Still to come: dialogs and
  toasts open over the page in the Studio's theme, not the app's.

**Step 2 (done 2026-11-01): named environments.** New projects start with Development; Owners add
more (up to five, `POST /api/projects/{id}/environments` with a name and description), each
last in the promote order and promoted from the one before it.
- Environments are identified by a slug (`EnvironmentSlug`: `development`, `staging`), from the
  name, in addresses, folders and file database names. The enum is gone, except on old records.
- They're stored in a new table, `gears_project_environments` (`GearsEnvironment`: slug, name,
  description, order, connection, applied commit), since the Gears database can add tables but
  not columns. A project from before gets its Development, Testing and Production there the first
  time it's read, with their connections and applied commits (`gears_environments` is read once,
  not written).
- Saved queries no longer remember an environment: they open in the one selected in the Studio
  (the old column stays, unused).
- A started app's `ASPNETCORE_ENVIRONMENT` is the environment's name (Development, Testing,
  Staging), so `appsettings.{Name}.json` still applies.
- Studio: the switcher lists the project's environments by name; the wizard creates them (Owners)
  and selects the new one; the Overview, promote dialog, Query Builder and app runtime use names.
  The app runtime also follows the saved menu's order and hidden pages.
- Tests: `EnvironmentTests` (Development first, five at most, order and sources, the copy for
  older projects, slugs); the integration tests add Testing and Production before promoting.
- Not yet: renaming, reordering or deleting environments; members per environment (milestone 2).

**Database section (done 2026-11-01).** Environment > Database, for the environment selected in
the top bar: its connection (moved here from the Overview, which links to it) and **Recreate
database** (Owners; typed confirmation).
- `POST /api/projects/{id}/environments/{slug}/database/recreate` with `{ confirmed: true }` starts
  a run (`DatabaseService`): build the environment's commit (Development: the head, with the Gears
  files refreshed and committed as an update does; others: their promoted commit, with the current
  `GearsDb.cs` in their checkout only), stop its app, run `gears-db recreate` (`delete` for every
  category, then `migrate`), mark the commit applied, which starts the app again if it was running.
- `gears-db delete` drops the database when it exists (`IDataSourceBuilder.DeleteDatabase`).
- The new-project wizard asks for the Development connection string; it's required (by the API
  too) for server databases, optional for SQLite and LiteDB (their default file).
- `gears-db` runs hide EF's "error using the connection" lines, logged when it checks for a
  database that doesn't exist yet before creating it.
- Later: more database controls here (backups, seed data, the migration history).
4. **Query Builder:** the Data Source select, saved queries, and group access to them.

**Datasets (added 2026-11-02).** A new entry under Schema, after the Model Builder: lists of
values that properties choose from, such as a ticket's Priority (Low, Medium, High) or a product's
Tags.
- **A dataset's options:**
  - **Backing kind:** Text, or Number with its type (Int, Long, Double or Decimal), picked from the
    same grouped type list the Model Builder uses for an array's items.
  - **Select one or multi-select:** whether a property using it holds one value or several.
  - **Allow creating new values:** whether app users can add a value from a form, beside picking one.
  - **Promote values:** whether promoting copies its values to the next environment (below).
- **Code:** each dataset is a class implementing the project's base interface, with two properties,
  `Order` (int) and `Value` (string, or the chosen number type), in its own table, created and
  migrated with the model like any other (`Priority : IHelpdesk`). Its name is unique among the
  models. The options are kept with the schema (`.gears/datasets.json` beside the spec), so they're
  committed and promoted with it.
- **Properties:** the Model Builder gets a **Dataset** kind; its choice is which dataset. It's
  stored as a relation (decided 2026-11-02: joins, not copies of the value), so renaming a value
  changes it on every record:
  - select one: a has one to the dataset (a foreign key);
  - multi-select: a many-to-many with a join table, one-sided (the dataset doesn't list the
    records that use it). Ternary.Data builds this already (`[DbHasMany(InverseRelation = ToMany)]`
    without an inverse property, EF's one-directional many-to-many); Gears' validation, which
    allows it only for datasets, and a Ternary.Data relationship test come with it.
  - MongoDB can't store many-to-many, so multi-select datasets aren't offered there (yet).
- **Values** (reworked 2026-11-02): part of the model's draft, like properties. Schema > Datasets
  shows a dataset's settings beside its values in order (add, edit, reorder by dragging, remove);
  they're committed with the schema and written to the Development database when the model is
  saved and built. A removed value that records still use is kept in the database. In the app, a
  dataset property is a select (or a multi-select) of its values in order; with Allow creating
  new values, typing a new one adds it (in that environment's database only).
- **Promotion:** the classes and options always travel with the schema. With Promote values on,
  promoting also writes the dataset's values into the target's database after migrating: added,
  and reordered by `Value`; values the promoted commit dropped are removed when nothing uses
  them; values added in the target's app stay. With it off, each environment keeps its own. The
  values are written in the target's checkout by `gears-db datasets`, so its API doesn't need to
  be running.
- **Data and display values, and sorting (added 2026-11-02).** A dataset's values have three
  fields, not two:
  - **Data Value:** what's stored and compared, of the type "Values are" names (text or the
    chosen number type). It's what a dataset's value was until now (`Value`).
  - **Display Value:** what people see in the app (pickers, tables, detail views): always text,
    even when the data value is a number (1 → "Low"). When it's left empty it's the data value
    as text.
  - **Order:** read-only, its position in the list. Dragging a value to a new place, adding,
    removing or sorting renumbers every value's order.

  The class becomes `Order` (int), `Value` (the data value, typed) and `DisplayValue` (text), and
  the runtime names a dataset's records by `DisplayValue`.
  - **Studio:** the right column is a sortable list of the values, each with its order (read
    only), its data value (an input of the dataset's type) and its display value (text, its
    placeholder the data value); add and remove as now.
  - **Sort** (an option group in the left column, five choices): sort by data value ascending, by
    data value descending, by display value ascending, by display value descending, or **None
    (use the order I set)**, the default. With a sort chosen, the list is kept sorted: added values
    go into their place, and choosing a sort (or another one) re-sorts the values there are; while
    a sort is chosen, values aren't dragged. With None, the order is the list's, by dragging.
  - **Index:** the sort chosen is an index on its field and direction (`[DbIndex]`, with
    `IsDecendng` for descending), so the database returns the values in that order cheaply.
    Choosing another sort replaces the index (a migration, as any index change). The data value
    stays unique either way.
  - **Writing to the database** (on save, as now): any change to the values or the sort deletes
    the removed rows, adds the new ones, updates every row's `Order` (and display value), and
    replaces the index when the sort changed. Promotion writes the same for datasets with Promote
    values.
  - **In the app:** values are listed by `Order`, showing their display values. With a sort
    chosen, a value app users add (Allow creating new values) is put into its sorted place, and
    the orders after it move down.
  - **A removed value records still use** (decided 2026-11-02): it's kept until those records
    are changed. The row stays, marked retired (a `Retired` column on the dataset's class, set when
    a save or promotion removes a value that can't be deleted), so:
    - pickers no longer offer it, and a new record can't choose it;
    - tables and detail views still show it on the records that have it, marked as retired;
    - opening such a record shows the field in error ("Low was removed from Priority; choose
      another value") and the form can't be saved until the field is changed;
    - each later save or promotion deletes retired values nothing uses any more.

    A value removed and added back in a later save is un-retired, not added twice.
  - **Display values are unique** (decided 2026-11-02), like data values, ignoring case, so
    pickers never show two the same: the Studio flags a duplicate as it's typed, the save checks
    it, and `DisplayValue` gets a unique index (beside the sort's index when the sort is on it).
- **Query-backed datasets** (the downstream plan): a dataset can instead be given a saved query,
  its options being the query's rows (a value column, and an order). A property using it links to
  the query's model, filtered to those rows. Allow creating new values doesn't apply.

Steps (a review after each):
1. **Datasets in the schema:** the options file and the classes (mapping, diff, validation of the
   one-sided many-to-many), the Datasets section's list and options, and the Model Builder's
   Dataset kind. Saving creates the tables and the relations, with migrations.
   *Done 2026-11-02:* `ModelDocument.Datasets` (`DatasetModel`: value type, multiple, allow new,
   promote values). `Datasets.Split` takes the records `.gears/datasets.json` names out of the
   models when the Model Builder reads; `Datasets.Expand` puts them back as records (`Order`,
   then `Value`: required, unique, 255 characters for text) and shapes every relation to a
   dataset (`Shape`: a has one, or a has many with `InverseRelation = ToMany` and no inverse
   property) before the diff and the merge, so migrations come as for any model. Option changes
   show in the review (`CompareOptions`; switching select one and multi-select is risky). Views,
   the Query Builder and the app runtime see datasets as ordinary records. Validation: names
   unique among models and datasets, value types text/int/long/double/decimal, multi-select only
   where the database has navigations (not MongoDB or LiteDB yet), no datasets without references.
   Studio: Schema > Datasets is the Model Builder in a datasets mode (same draft, save and build):
   the list, name, value type, select one or multi-select, the two switches, and Used by; the
   Model Builder's Dataset kind picks a dataset, its line and settings say what it holds. Tests:
   `DatasetTests` (core: round trip, the code compiles, checks, option changes) and
   `DatasetTests` (server: a select-one and a multi-select saved on SQLite, with their tables and
   the join table created by the migration).
2. **Values:** the values editor, written through the environment's API (as the app runtime
   writes records), and dataset properties in the app's forms and tables (select, multi-select,
   adding a new value).
   *Done 2026-11-02:* Ternary.Data.Api gains related records for has-many relations on Entity
   Framework data sources: `GET` and `PUT api/{interface}/{record}/{key}/{relation}` (read, and
   replace with the records the body's keys name, so a many-to-many's join rows follow) and
   `POST …/{record}/related/{relation}` (several records' at once, for tables); packed locally
   (projects move to it on their next save or Update database). The runtime's models carry
   `dataset` (multiple, allow new) from the commit's `.gears/datasets.json`, and a dataset is
   named by its `Value`. A one-sided many-to-many is a view field (`ViewRules`, and default views
   include dataset fields). Studio: the Datasets section lists the dataset's values in the
   selected environment (deployed there, through its running API, with Start it otherwise):
   drag to reorder (renumbering `Order`), change in place, add, remove (refused while records
   use it). In the app, dataset fields are a picker of the values in order (`DatasetPicker`):
   one, or several for multi-select, and typing a new one adds it when allowed; multi-selects
   are written through the relation's route after the record is saved, and tables and detail
   views show their values. Tests: the server `DatasetTests` also starts the app, adds values,
   sets a product's priority and replaces and reads its tags (one record and several).
3. **Promotion:** `gears-db import` and the copy after migrating, for datasets with Promote values.
   *Reworked and done 2026-11-02, after review:* entering values only once the dataset was saved
   and built, and through a running API, was clumsy (and failed when the database was down: the
   app's API hid the cause as "Internal server error"). Values are now part of the model's draft,
   like properties: `DatasetModel.Values` (each with `OriginalValue`, so an edit is a rename),
   kept in `.gears/datasets.json` and committed with the model. Saving writes them to the
   Development database after migrating: the save's `DatasetSync`s (the values in order, its
   renames, its removals) run as `gears-db datasets <file>` in the app's own process, through its
   data source provider, so no API needs to run and every provider works. Values app users added
   stay; a removed value records still use is kept, and the run says so. Update database and
   Recreate database write every dataset's values; promoting writes, after migrating, the
   promoted commit's values for datasets with Promote values (removing values the promoted commit
   dropped, without renames). The Datasets section is two columns: the settings, and the values
   (drag to reorder, edit in place, add, remove; new ones marked, renames and duplicates shown).
   The values editor that wrote through the API is gone. Tests: core `DatasetTests` (values kept
   and synced, renames, removals, checks, promotion) and server `DatasetTests` (values written
   with the save, a second save's renames, removals, order, a value in use kept, one added in
   the app kept, promotion copying only datasets with Promote values).
4. **Query-backed datasets.**
5. **Data and display values, and sorting** (above): the third field and the sort option in the
   document, the options file and the class (`DisplayValue`, the sort's index); the two-value
   sortable list and the sort group in the Studio; `gears-db datasets` writing display values,
   the orders and removals; the runtime and app pickers showing display values; existing
   datasets migrated (a `DisplayValue` column filled from the data value); retired values (the
   `Retired` column, set instead of deleting a value in use, cleaned up once unused) and the
   app's handling of them (not offered; shown as retired; a record using one can't be saved
   until it's changed).
   *Done 2026-11-02:* `DatasetValue.Display` and `DatasetModel.Sort` (`DatasetSort`); the options
   file keeps `{ value, display }` entries and the sort (older files' plain values still read).
   The class is `Order`, `Value`, `DisplayValue` (both unique and indexed; the sort's field in its
   direction, through a new `PropertyModel.IndexDescending` → `[DbIndex(IsDecendng = true)]`) and
   `Retired` (default false). The server sorts the entries when the sort is on (numbers by number,
   text ignoring case), checks display values are unique, and shows sort changes in the review.
   `gears-db datasets` writes display values (moving changed ones aside first, so two can swap),
   retires a removed value records use (and un-retires one added back), and deletes retired
   values nothing uses. The runtime names dataset records by `DisplayValue` and carries the sort;
   app pickers leave retired values out, list a record's retired value as "(removed)" with an
   error the form won't save with, and put a value app users add at its sorted place (moving the
   ones after it down). Studio: the sort group, and the values as order, data value and display
   value (dragging only with None; sorted on add, edit and sort change). Tests: core
   `DatasetTests` (entries, sorting, the index, older files, checks) and the server test (display
   values, retiring, the sort's descending index, a retired value deleted once unused, promotion).

**Components, modules and pages (added 2026-11-01).** Today's View builder goes away. Its
replacement is shaped like Retool:
- **Components** are the building blocks: a table, data grid, chart, stat card, form, detail and
  more later. Each has its own settings (an inspector), and the ones that show data are given a
  saved query. A component can be placed on a page directly ("loose") or inside a module.
- **Modules** are reusable collections of components, usually several, built in the **Module
  Builder** so the same thing isn't built over and over (a customer summary: a stat card row, a
  chart and a table). A module can be placed on any number of pages; changing the module changes
  it everywhere. Later, modules take inputs (such as a customer's key) from the page.
- **Pages** are laid out in a new **Page Builder** from modules and loose components, on a grid.
  The Navigation Builder still orders them in the menu.
- **Today's views become components.** Tables, forms and details (and their master-detail links)
  are the first components; existing pages are converted when the new Page Builder replaces the
  View builder, and the `.gears/views/` files with them.
- **Queries stay in the Gears database** and are referenced by components. They're meant to be
  promoted: the next phase adds configuration **export and import** (a project's configuration as
  JSON, imported into another system), and saved queries become part of the configuration that's
  promoted to the next environment. Until then a component runs the saved query as it is now, in
  every environment, and an app's components can use shared queries only.
- **Queries summarize** (decided 2026-11-01): charts and stat cards need totals, so
  `Ternary.Data.Query`'s `QueryModel` gains grouping and aggregates (count, sum, average, minimum,
  maximum), translated for every provider (SQL dialects, MongoDB, LiteDB), and the Query Builder
  gets a Summarize step. Totals are worked out by the database, not from the first 1,000 rows.

Steps (a review after each):
1. **Summarizing queries:** group by and aggregates in `QueryModel`, the translators and
   `QueryRunner`; the Query Builder's Summarize step. Tests on every provider.
   *Done 2026-11-01:* `QueryModel.GroupBy` (`QueryGroup`: a field, and for dates a `DateBucket` of
   year, month or day, as text such as `2026-11`) and `Aggregates` (`QueryAggregate`: count of
   rows or of a field's values, sum, average, minimum, maximum; named `Count` or `Sum of Total`
   unless named). A summarizing query returns the groups then the totals, sorts by those columns,
   and its total is the number of groups. SQL: `GROUP BY` (dates via `to_char`, `CONVERT(…, 126)`,
   `DATE_FORMAT`, `substr`; SQL Server averages whole numbers as floats; the count wraps the
   grouped select). MongoDB: an `aggregate` (`$match`, `$group`, `$project`; `MongoAggregateSpec`).
   LiteDB groups by one expression only, so it selects the matching documents and Gears totals
   them in memory (`QuerySummary`, `QuerySummarizer`), every document, not just the first 1,000.
   `LinqTranslator` refuses summarizing queries. Studio: a Summarize section (group by, totals,
   column names) beside the filter; the columns select gives way to the groups and totals, and
   sort offers the result's columns. Tests: `SummaryTests` (Ternary.Data.Query, every dialect and
   the summarizer) and `SummaryQueryTests` (Gears: SQLite and LiteDB files; PostgreSQL, SQL Server,
   MySQL and MongoDB with `GEARS_TEST_*`, not run yet: the local servers need credentials).
2. **Gears UI components:** `TChart` (ApexCharts, as Tabler ships it: line, area, bar, column,
   pie, donut; colors and dark mode from the theme), the stat card (`TStatCard`, with a trend) and
   the data grid (`TAdvancedTable`), with preview pages.
   *Done 2026-11-01 (Gears UI 0.3.0):* `TChart` in the plugins entry, on ApexCharts 7 (an optional
   peer, as Tabler 1.7.1 uses), loaded on first use: series along categories, `stacked`, `format`,
   `point-click`, `options` for anything else. Colors are the theme's (the accent, then Tabler's
   chart colors, or named/CSS `colors`), resolved where the chart sits so a `TThemeScope` and
   light/dark apply, and redrawn when they change. `TStatCard` gains `trend` (green when good;
   `trend-good="down"` for costs and errors) and `sparkline`; `TSparkline` wraps Tabler's own
   sparkline (no library). `TDataGrid` (with `TDataGridItem`) is Tabler's datagrid: labels and
   values for detail panels and summaries, in a grid that reflows (`horizontal`, `cols`,
   `item-width`, `gap`; values from `items` with a slot per key, or children; `copy` buttons; a
   description list for screen readers). The table that edits in place is `TEditableTable`: a
   title and search, pages, column kinds (text, number, date, yes/no), `truncate`, `selectable`
   rows with a bulk-actions bar, `editable` columns with an `edit` event to save; `manual` hands
   search, sort and pages to the caller, which is how a component will page a saved query on the
   server.
3. **Module Builder:** modules as files in git (`.gears/modules/`), each a grid of components;
   chart, data grid and stat card components with their inspectors and a saved query, previewed
   against the selected environment's database; queries run for the app through the server.
4. **Page Builder:** pages from modules and loose components; the app runtime renders them; the
   View builder retires and today's views are converted (table, form and detail components).
   *Planned 2026-11-07, now before step 3:* see **The Page Builder** below.
5. **Configuration export and import** (next phase): queries promoted with the configuration.

#### The Page Builder (planned 2026-11-07)

Laid out like Retool's app editor, in three parts:
- **Left: a tabbed panel.** It has Components, Modules and Outline tabs (Outline is described
  below).
  - **Components:** the component library, grouped (Frames, Containers and forms, Data, …), with
    a search. Components are dragged onto the canvas or into a frame.
  - **Modules:** the project's modules, placed the same way. It's a stub until the Module
    Builder (step 3) exists.
- **Centre: the canvas.** It holds the page's main area, a 12-column grid. Components sit on the
  grid by column and row (x, y, width, height). They're moved and resized by dragging, snap to the
  grid, and push the components below them down rather than overlapping. Zoom control (as Retool's
  100 % box), and a preview toggle that runs the page as the app would.
- **Right: the inspector.** It shows the properties of whatever is selected, down to the page
  itself when nothing is. Properties are grouped in sections, as Retool's are: Content,
  Interaction, Appearance, Spacing. Each component has a name (`sidePanel1`), unique on the page,
  which can be changed. Event handlers (phase 2) will refer to components by this name.

**Phase 1: the canvas, the components, and their look and behaviour.** **Phase 2: event
handlers**, which run actions (show a panel, run a query, …) when a component's events happen.
Phase 1 lays the ground for them: every component type declares its events and its methods (the
actions other components can call on it), and a component's saved definition has a place for
its handlers, empty until phase 2.

**A component type** is defined once and used by the builder, the inspector and the runtime:
- `type` (`sidePanel`), label, icon, group in the Components tab, and a description;
- `properties`: each with a key, label, section, kind (text, number, yes/no, choice, size,
  padding, …), default and help;
- `events`: name and description (a side panel: `show`, `hide`);
- `methods`: name, description and parameters (a side panel: `show`, `hide`, `toggle`);
- whether it's a container, and if so its slots (a side panel: `header`, `body`, `footer`).

**A page** is saved as one file in git, `.gears/pages/<name>.json`, committed to Development and
promoted like the rest of the App Builder (Save and Discard, like the Theme Designer). Each
component is stored as `{ id, type, name, layout: { x, y, w, h }, props, children by slot,
events: [] }`. Page properties: title, browser title, address (slug), max width, padding. The
page itself has events too (`load`, phase 2). `.gears/views/` is converted when the table, form
and detail components exist.

**The first components: frames.** A frame isn't placed on the grid. It belongs to the page and
is listed with it.
- **Side panel** (Retool's drawer frame): slides in from the right or left to show information
  or a form. Its body is a single-column container.
  - Content: header and footer, each on or off. The header has a title and a close button; the
    footer holds buttons (a label, style and colour for each). Neither takes other components.
  - Interaction: close when clicking outside (on by default).
  - Appearance: position (right or left), show overlay, expand content to fit, hidden.
  - Spacing: width (a quarter, a third or half of the window, as the split panel's; or a custom width in px or %; a quarter unless set) and padding
    (Normal or None).
  - Events: `show`, `hide`. Methods: `show`, `hide`, `toggle`.
- **Modal panel** (Retool's modal frame): opens in the middle of the page over an overlay, to
  show information or a form. Its body is a single-column container.
  - Content: header and footer, as the side panel's.
  - Interaction: close when clicking outside (on by default).
  - Appearance: size (Small, Medium, Large, Full screen, or a custom width), show overlay,
    expand content to fit, hidden.
  - Spacing: padding (Normal or None).
  - Events: `show`, `hide`. Methods: `show`, `hide`, `toggle`.
- **Split panel** (Retool's split pane frame): a fixed panel beside the main canvas, on the
  right or left, with its own canvas.
  - Appearance: position (right or left), resize handle (on or off), expand content to fit,
    hidden.
  - Spacing: width (percentage or pixels) and padding (Normal or None).
  - Events: `show`, `hide`. Methods: `show`, `hide`, `toggle`.
  - At most one on each side.
- In the builder, selecting a side or modal panel opens it on the canvas so components can be
  dropped into it. A split panel is always on the canvas unless it's hidden.
- In the app, the frames are rendered with Gears UI's `TSlideover`, `TModal` and `TSplitter`.
  On a phone, a side panel takes the full width and a split panel goes below the main area.

**Decided 2026-11-07:**
- **Frame bodies:** the side and modal panels stack their components top to bottom, full width.
  The split panel has its own 12-column grid, since it can be wide.
- **Phase 1 also has Text, Button and Container.** They're there so frames can be filled and
  tried out, and Button gives phase 2 something to open a panel from. Tables, forms and the other
  data components come after.
  - **Text:** Markdown or plain text, with alignment and colour.
  - **Button:** label, icon, style (solid, outline, ghost), colour, full width, disabled.
    Event: `click`.
  - **Container:** a card around components, with an optional title as its header and its own
    12-column grid inside.
- **A third tab on the left: Outline.** It shows the page, its frames and every component as a
  tree. Selecting a hidden side or modal panel opens it on the canvas. Components can also be
  renamed and deleted from there.
- **Fixed values first.** In phase 1 a property holds a plain value. Each property's definition
  says whether it can be bound, so expressions (`{{ }}`, reading other components and page state)
  can come with event handlers in phase 2.

- **Full screen in the Studio.** The Studio's left nav folds away on its own while a page is
  open. The top bar stays, for switching project and environment.
- **Fixed headers and footers** on the side and modal panels: a title and a close button above,
  buttons below. Components can't be dropped into them.
- **The Module Builder (step 3) comes after the Page Builder.** It reuses the canvas, the
  inspector and the component types once they work.

Phase 1 steps (a review after each):
1. **Component definitions and storage.** *Built 2026-11-07, waiting for review.*
   - **The component types** (`Pages/ComponentCatalog.cs`, served at
     `/api/page-builder/components`): for each one, its properties (key, label, section, kind,
     default, options, units, limits, whether it will be bindable, help), its events and methods,
     and its slots (Grid or Stack). It covers the page, the three panels, Container, Text and
     Button.
     - The grid is 12 columns of 8 px rows.
     - Property kinds: text, Markdown, number, yes/no, choice, size (a preset, or px or %),
       color (the theme's colors, or #rrggbb), icon, and footer buttons.
   - **The page file** (`Pages/PageDocument.cs`): `.gears/pages/<name>.json`, holding the page's
     props, `components` (the canvas), `frames` and `events`. Each component has an id, type,
     name, layout, props, slots and events, and empty values are left out of the file.
   - **Event handlers** have an id, event, source, action, target, method and params. Phase 1's
     one action is `controlComponent`, which calls a method on another component (show a panel).
     A footer button's click is the panel's `footerButtonClick` event, and the handler's `source`
     names the button's id.
   - **The checks on save** (`PageRules`):
     - a component's type fits where it sits;
     - grid places are inside the 12 columns, and siblings don't overlap;
     - in a stack, only a height can be set;
     - names and ids are unique on the page;
     - component names are identifiers, and some are reserved for phase 2's expressions (`page`,
       `app`, `user`, …);
     - every property is one the type has, with a value that fits it;
     - at most one split panel on each side, and at most 6 footer buttons;
     - containers nest at most 8 deep, and a page holds at most 1,000 components;
     - event handlers name real events, components, methods and footer buttons.
   - **Storage** (`PageService`, `/api/projects/{id}/pages`): Viewers read, Builders save and
     delete.
     - Each save is a commit to Development.
     - A rename keeps the page's place in the menu, and a delete takes it out of the menu.
     - Reading takes `?environment=` for another environment's commit, and the app runtime's
       data now includes the pages.
     - Page names share one namespace with the View builder's views until those are converted,
       so the menu can hold both kinds of page.
   - **Choices to review:**
     - The Container has a title only, with no footer.
     - Text has a Markdown or plain-text format, alignment, color and size.
     - A Button fills its grid cell unless Full width is off.
     - Panels start hidden. A split panel's width is 50 % unless set.
   - **Tests:** core `PageRulesTests`, and the server's `PageBuilderTests`, which covers saving,
     checks, roles, name clashes, menu renames and deletes, the runtime and promotion.
2. **The builder.** *Built 2026-11-07, waiting for review.*
   - **Where it is:** App Builder › Page Builder (`PageBuilder.vue`, with its parts in
     `components/pages/`). The old View builder moves to its own entry, App Builder › View
     Builder, until its views are converted. The Navigation Builder lists both kinds of page and
     opens each in its own builder.
   - **Full screen:** the Studio's nav folds while the Page Builder is open. This uses `TShell`'s
     new `fold` option, so it needs Gears UI 0.3.1. The fold isn't remembered, and the toggle
     still opens the nav.
   - **Toolbar:** the page picker, New page, undo and redo, and zoom (50 % to 125 %). Save and
     Discard sit in the top bar.
   - **Left panel:** Components, Modules (a stub until the Module Builder) and Outline.
     - Components can be dragged onto any grid or panel. A click adds one into the selected
       container or panel, or at the bottom of the canvas. Frames always go to the page.
     - The Outline shows the page, its canvas and its frames as a tree. Selecting a panel there
       opens it. Double-click a row to rename; each row's menu duplicates or deletes.
   - **Canvas:** the page's grid at its max width, with split panels beside it. The side or
     modal panel that's selected (or holds the selection) opens over the canvas.
     - Dragging shows where the component will land, and the components it pushes down move
       out of the way as you drag.
     - A selected component on a grid shows its name and resize edges.
     - Hidden components are dimmed and hatched.
   - **Inspector:** the name (checked as you type) and one editor per property kind, in the type's
     sections. Components on a grid also get their column, width, row and height. The events
     and methods are listed for phase 2.
   - **Keyboard:**
     - Ctrl+Z and Ctrl+Y (or Ctrl+Shift+Z) undo and redo; changes to one value within a second
       are one step.
     - Ctrl+S saves and Ctrl+D duplicates.
     - Delete deletes; Escape selects the container of the selection.
     - Leaving with unsaved changes asks first.
   - **Text** renders Markdown through a small, safe renderer (`markdown.ts`).
   - **Checked** in Chrome against a separate server: adding, moving, push-down, resizing,
     containers, side and modal panels with footer buttons, split panels, the Outline,
     renaming, undo, the Delete key, zoom, saving and reopening. There were no console errors.
3. **The components in the builder and the app.**

### Phase 7: Importers and connectors

All three live in Ternary.Data (D12, D13). The Studio and CLI call them.

- **CSV and spreadsheet → model** (`Ternary.Data.Code`):
  - Infer property types from sampled rows using the Conversion converters (int, decimal, date,
    bool, string), with nullability and max length.
  - Header names go through `IdentifierRules`, and the original names are kept as `DbColumn`
    source names.
  - The user reviews the result in the designer, then optionally imports the rows through the
    Csv and Spreadsheet providers.
  - This is the end-to-end test Ternary.Code's PLAN already describes.
- **Existing database → model:**
  - Read the schema with EF Core's design-time database model (tables, columns, keys, foreign
    keys, indexes) and turn it into a spec with `Db*` attributes.
  - The project can **import** the schema (optionally with data) into its own database, or
    **connect** live as an `ExternalConnection` (D11b).
  - A live connection uses `Mode = ExistingDatabase` and is always read-only:
    `[ReadOnlyAccess]` on the generated data source, no migrations, no drops.
  - Its models are a separate category, and views can show it like any other.
- **API connector framework** (new `Ternary.Data.Http`, name TBD):
  - An `ApiDataSource<TRecord>` base that maps the CRUD subset onto REST calls.
  - Pluggable auth: API key, bearer, OAuth 2 client credentials and authorization code, with
    refresh.
  - Paging strategies, rate limiting and retries, and record mapping by attributes.
  - A file connector base that implements `IFileStore`, because files are data too.
  - In v1 it's for developers. One reference connector proves the design: a generic REST/JSON
    connector or one popular API.

**Exit:**
- A spreadsheet becomes a working model with its rows imported.
- A sample SQL Server database is imported into a project and also connected read-only.
- A developer-written connector reads a public REST API through the same CRUD calls as a database.

### Phase 8: Work engine and linear workflows

- `Ternary.Gears.Runtime`, rebuilt from the prototype's concepts and the existing port:
  - work records and queue;
  - `WorkerBase`/`WorkRunner`;
  - step chains with success and failure branches;
  - the refinements from ROADMAP Phase 4: concurrency-safe batch claims with leases, retries with
    backoff, resuming after a crash, cancellation, per-step metrics, and runners activated
    through DI.
- Templates: worker host, runner, service.
- **Runner registration (D11):**
  - On push, the server finds `WorkRunner` types in the built assembly and stores
    `RunnerRegistration`s.
  - A runner's settings are declared as a typed options class, so the Studio can render a form
    for them.
  - `gears runners list` shows the registry.
- **Steps in the database (D11, D11a):**
  - A Studio step-list editor (runner, settings, worker, success and failure branches) saves
    workflow versions.
  - Promote copies a published version to the environment's project database.
  - Workers load their steps from that database and pick up changes on their next poll.
  - Configuring steps in `appsettings.json` isn't supported.
- **Observability in the Studio:** queue depth per step, throughput, execution logs, review items,
  and retry or requeue actions. "Run workflow" view actions (D11c) queue work items.

**Exit:**
- A developer pushes two runners, and the Studio lists them.
- A Builder chains them into a workflow (CSV intake → transform into a model) and promotes it.
  It processes 100k rows in Testing.
- Changing a step in Development doesn't affect Testing until it's promoted.
- Two worker instances never claim the same batch, and a killed worker resumes.
- A failure follows the failure branch and shows up in the Studio.

### Phase 9: SSO and platform integration

- OpenID Connect, then SAML, for Gears users.
- Swap the licensing stub for the real platform, if it's ready.

### Phase 10: Hardening for the Community alpha

- Install guide and Docker image.
- Backup and restore of the Gears database and repositories.
- Upgrade path between Gears versions: Gears database migrations, and a runtime package version
  bump in generated projects.
- Telemetry opt-in.

### v2 and later

- **Full view builder** (Retool-like): free layout, charts, custom components, scripted actions,
  building on the v1 view format.
- **Visual workflow builder** (n8n/Make-style) on the work engine, for single-record and bulk
  operations.
- **Pre-built connectors:** Supabase, Airtable, Google Sheets, Google Drive and more.
- Remote git mirroring (GitHub, Azure DevOps).
- Metalama aspects.

## What happens to ROADMAP.md

`Ternary.Gears/docs/ROADMAP.md` plans a work engine. Here is where each of its phases goes:

- **Phase 1 (Ternary.Data attribute gaps):** still valid. Folded into Phase 1 here.
- **Phase 2 (Ternary.Code redesign):** obsolete. Ternary.Code is done as a standalone library.
- **Phase 3 (provider-agnostic Core):** the per-provider data split conflicts with constraint 1.
  The `WorkerBase` and `WithOnSuccessStep`/`WithOnFailureStep` bug fixes carry over into Phase 8.
- **Phase 4 (work engine):** its design and refinements carry over into Phase 8, now in
  `Ternary.Gears.Runtime`.
- **Phases 5–6 (WebApi, CLI):** replaced by Phases 2, 4 and 6 here.
