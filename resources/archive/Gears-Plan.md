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
  - ~~Single-sided has-many relations (no has-one back) can't be listed in views: their foreign
    key is a shadow property.~~ **Fixed 2026-11-11** (below, "Single-sided has-many keys").
  - One-to-one relations get no foreign key property. The designer refuses one-to-one anyway.
  - A Studio user who isn't a project member can't open its app; there's no separate app sign-in.
  - ~~App processes aren't in a Windows job object, so if Gears is killed they outlive it, until
    the next start replaces them.~~ **Fixed 2026-11-11** (below, "Apps end with Gears"). The
    next start never replaced them: a stray kept its own port until the machine restarted.
  - ~~Rows written with a raw query need a valid `Version` (JSON). Otherwise the app's list route
    fails for the whole table.~~ **Fixed 2026-11-11** in Ternary.Data.Core (below, "Versions
    written outside Ternary.Data"). Apps get it when Ternary.Data is next packed.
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
- **Gears database providers:** PgSql (the default), MsSql, MySql, MongoDb, LiteDb and Sqlite.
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
  `Mode = ExistingDatabase`: Gears never changes its schema. It's read-only when the Builder marks
  it so (revised 2026-11-13, see [Database Data Sources](#database-data-sources-planned-2026-11-13)).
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
   provider, and an end-to-end test (spec → generate → build → CRUD on Sqlite).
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
- A fresh install works on Sqlite and PgSql.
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
3. **The components in the builder and the app.** *Built 2026-11-07, waiting for review.*
   - **In the menu:** the app (`AppView`) lists the Page Builder's pages with the View builder's,
     in the Navigation Builder's order. It draws them with `runtime/page/BuiltPage.vue`.
   - **No app needed yet:** these pages show whether or not the environment's app is running,
     since none of their components use data so far.
   - **Titles:** the page's title is shown above it, or no heading when it has none. The browser
     tab uses the browser title.
   - **The grid:** 12 columns of 8 px rows (CSS grid). A row grows when what's in it needs more
     room, such as long text. On a phone, components stack in their layout order. Hidden
     components aren't shown.
   - **The same look in builder and app:** Text and Button share their look through
     `pages/look.ts` and `look.css`. A container scrolls inside its height unless it expands to
     fit.
   - **Side and modal panels** are drawn by the app itself (`PagePanel.vue`) rather than with Gears
     UI's slideover and modal. Those teleport outside the app's theme scope, and can't go without
     an overlay or take a custom width.
     - They slide in or pop open. Percentages are of the window.
     - The close button and Esc close them, and so does a click outside when that's on, with or
       without an overlay.
     - A modal without an overlay leaves the page behind it usable.
     - On a phone, side panels take the full width.
   - **Split panels** sit beside the canvas at their width. With the resize handle on, their edge
     can be dragged, from 160 px up to 75 % of the row. On a phone they go below the canvas.
   - **The runtime** (`pageRuntime.ts`) holds what's changed since the page opened (a panel shown,
     a text's value). It runs the components' methods (show, hide, toggle, setValue, click) and
     the event handlers saved with the page.
     - Phase 1's one action is `controlComponent`.
     - Showing and hiding report `show` and `hide`. Footer buttons report `footerButtonClick`
       with their id, and the page reports `load` when it opens.
     - Handlers that call each other stop 20 deep.
   - **Until phase 2:** the editor for event handlers comes in phase 2, so nothing in the builder
     can open a panel yet. A panel with Hidden turned off shows when the page opens.
   - **Open in app:** a button in the builder's toolbar opens the saved page in the Development
     app.
   - **Containers, refined 2026-11-07 (waiting for review):**
     - **Container:**
       - a header (Header on or off, and a title);
       - a footer of buttons (`footerButtonClick`, as on the panels);
       - a border (shown or not, its color and thickness);
       - Margin (Normal or None) beside Padding;
       - **Layout:** Display is Grid (the default) or Stack. A stack has a direction (column or
         row), Distribute (start, center, end, space between, along the direction), Align (start,
         center, end, across it), a gap (px or %) and Allow wrap.
       - In a stack, components take their width in columns of 12 and their height in rows. A
         row stack becomes a column on a phone.
       - Switching to a stack keeps the components' order (top to bottom, then left to right).
         Switching back to a grid puts them one under another.
     - **Collapsible container:** the same, with its title in a header that folds the body.
       Collapsed sets how it starts. Events: `expand`, `collapse`. Methods: `expand`,
       `collapse`, `toggleCollapse`. In the builder, the header's toggle sets Collapsed.
     - **Stepped container:**
       - its steps (each with its own slot, named by the step's id) above, and Previous and Next
         below;
       - step numbers, and completed steps checked if wanted;
       - its body laid out as a container's;
       - in the builder, choosing a step on the canvas edits it;
       - in the app, Previous, Next and clicking a step call its methods (`next`, `previous`,
         `setStep`), which report `stepChange`. Event handlers will hook in there.
     - **Tabbed container (added 2026-11-07):** tabs, each with its own slot named by the tab's
       value.
       - The tabs are an Options property with icons (`ListProperty` slots now take an item's
         `id` or `value`).
       - The tabs run across the top or down the left side, showing an icon and a label, the
         label only, or the icon only (the label then becomes its tooltip).
       - It has the container's layout, border, padding, margin and footer buttons.
       - In the builder, choosing a tab on the canvas edits it. In the app, choosing one calls
         `setTab`, which reports `tabChange`.
     - **In the app,** a hidden component or a folded collapsible container gives back the rows
       it doesn't use. What was below it moves up, keeping its gap to what's above, and stays
       put if something else above still holds it there. The builder shows the layout as
       designed.
     - **The catalog:**
       - a Layout section;
       - properties shown only while another has a value (`showWhen`), and units for numbers;
       - slots whose layout comes from a property (`layoutProperty`), and slots per item of a
         list (`listProperty`, the steps);
       - a Steps property kind.
       Checks on save cover them: a stack's components are 1 to 12 columns wide, slots must be
       steps that exist, and step ids must be unique.
   - **Text input, added 2026-11-07 (waiting for review):** the Inputs group's first component.
     It's the base for the extensions to come: Email, Password, URL, Text area and Rich text,
     which Gears UI has already.
     - **Properties:** a label (shown or not, above the input or to its left), a placeholder, a
       default value, help text, Disabled and Read only.
     - **A mask:** Gears UI's TInputMask (IMask), where `0` is a digit, `a` a letter and `*`
       either, as in `(000) 000-0000`.
     - **Validation rules** (a Validation section; a Rules property kind; `ValidationRule`):
       - Required, Min length and Max length, at most once each.
       - Patterns: built-in Email and URL, or a custom regular expression the whole value must
         match. A custom one is checked on save.
       - Each rule can have its own message.
       - The patterns are in `pages/validation.ts`, so the model builder can share them later.
     - **In the app:** the value lives in the runtime. Leaving the field checks the rules, and so
       does any change after that. The first rule that fails shows under the input, and Required
       marks the label. Events: `change`, `submit` (Enter), `focus`, `blur`. Methods:
       `setValue`, `clearValue`, `resetValue`, `focus`, `validate`, `clearValidation`, `show`,
       `hide`.
     - **Switch buttons** in the inspector have smaller text (10 px), so it fits inside them.
   - **More inputs, added 2026-11-07 (waiting for review):**
     - **A Text input's icon:** chosen in the inspector with Gears UI's new `TIconPicker`
       (0.3.2), which searches every Tabler icon. The list is generated from
       `@tabler/icons-webfont` by `npm run icons`, and loads when a picker first opens. Until the
       Studio is on 0.3.2, the inspector takes the icon's name typed.
     - **Ready-made versions** (`ComponentPreset`, the catalog's `presets`): Email and URL tiles in
       the Components tab. Each is a Text input with its label, icon, placeholder and built-in
       pattern set, and is saved as a Text input.
     - **Text area:** several lines, filling its place's height, with the same label and rules
       as a Text input.
     - **Code editor:** Gears UI's Monaco editor, read only or editable, with line numbers on or
       off. Its language is JSON, SQL, C#, or Auto detect, which looks at the code
       (`pages/code.ts`). The builder shows the code as text; Monaco loads only in the app.
     - **Select:** Gears UI's searchable select menu. Its options (value and label) are an
       Options property kind; it has a placeholder, a default value, and Required.
     - **Tags:** Gears UI's tag input, with default tags (a Tags property kind), Allow duplicates
       and Required.
     - **Rich text editor:** Gears UI's `TRichEditor` (HugeRTE, bundled, nothing fetched),
       kept as HTML.
       - Settings: default content, a placeholder, a toolbar (Full, Basic or Minimal), the menu
         and status bars, Disabled and Required.
       - Its height is its place's, less the label and help text.
       - The builder shows its content as text; HugeRTE loads only in the app.
       - It edits in an iframe, so the page doesn't see it gain or lose focus. Gears UI 0.3.3
         makes `TRichEditor` report `focus` and `blur`, so leaving it checks it like any input.
       - Required counts HTML without text (`<p></p>`) as empty.
     - **Multi select:** a separate component: Gears UI's select menu with several choices, the
       chosen ones listed in the field. It has Select's options, default values (options'
       values, as tags), Searchable and Required.
     - **Text block (added 2026-11-07):** Text's settings (shared, so they can't drift), for
       longer Markdown. A new one is 6 columns by 24 rows, and its text starts at the top.
     - **Groups, 2026-11-07:** the Components tab's Inputs became Text Inputs (Text input, Text
       area, Code editor, Rich text editor, Tags, Email, URL), Select Inputs (Select, Multi
       select) and Number Inputs.
     - **Number input:** a Format setting chooses between:
       - **Stepper:** Gears UI's number input, with − and + buttons and a step.
       - **Number, Currency or Percent:** typed, through `TInputMask`'s IMask options (Gears UI
         0.3.3), with thousands separators, decimals, a currency symbol or a % sign, and an icon.
         A percentage is held as 12.5 for 12.5%.
       It has a minimum and maximum (checked, "At least …" or "At most …") and Required.
     - **Slider:** Gears UI's range slider (noUiSlider). It has one handle, or two for a range
       (its value is then [from, to]), with a minimum, maximum and step, and the values shown
       over the handles.
     - **Rating:** Gears UI's new `TRating` (0.3.3; SVG, no library). It's out of 1 to 10, as
       stars, hearts or circles, with a color and size, Clearable, Read only and Required.
       Tabler has a star-rating plugin, but a native component needs no library, and works with
       the keyboard as a radio group.
     - **Ready-made tiles:** Currency (2 decimals, a $ sign), Percent (0 to 100, 1 decimal), Phone
       number (a Text input masked as (000) 000-0000) and Range slider.
     - **Before 0.3.3:** a formatted number input is a stepper, and a rating is a number input.
     - **Select Inputs, added 2026-11-07:**
       - **Checkbox** and **Switch:** on or off, with the label beside them. Required means
         they must be checked or on.
       - **Checkbox group** and **Switch group:** several options, vertical or horizontal; the
         value is the checked options' values.
       - **Checkbox tree:** Gears UI's new `TCheckboxTree` (0.3.4). Its options are a Tree
         Options kind: each option names its parent, checked on save for loops and a depth of at
         most 5. A parent checks everything under it and shows partly checked. It can start
         folded, and its value is the checked leaves.
       - **List box:** Gears UI's new `TListBox` (0.3.4). Always shown, one choice or several,
         searchable, filling its place, with keyboard use as a listbox.
       - **Radio group:** Gears UI's `TRadioGroup`, as radios or cards, vertical or horizontal.
       - **Segment control:** joined buttons, as the inspector's own. Its options can have icons
         (`optionIcons`; `SelectOption.Icon`), and it can show icons only, with labels as
         tooltips, full width, small or medium.
       - **Before 0.3.4:** a list box is a select menu, and a checkbox tree a group of its
         leaves.
     - **Date Inputs, added 2026-11-07:** all three use Gears UI's `TDatePicker` (Tabler's date
       picker on Vanilla Calendar Pro, now installed in the Studio).
       - **Single date:** one date.
       - **Date range:** from and to, with two months shown by default. Its value is kept as the
         two ends, whatever the calendar reports.
       - **Date picker:** several dates.
       - **Shared settings:** a display format (the browser's, MM/DD/YYYY, DD/MM/YYYY,
         DD.MM.YYYY or YYYY-MM-DD; values are always YYYY-MM-DD), the calendar shown in place,
         months shown, the week's first day, week numbers, the earliest and latest dates
         (later ones can't be chosen), and Required.
       - **New property kinds:** Date and Dates, checked on save to be real dates. The inspector
         edits them with the date picker itself.
     - **The canvas is drawn in the Application's theme** (`TThemeScope`: its accent, font,
       corner radius and density), as the app shows it, rather than in the Studio's compact one.
       Gears UI 0.3.2 also centres an input's icon at compact and spacious density. Tabler had
       sized the icon for a comfortable input, so it sat low in a compact one.
     - **Shared by the inputs:** the label (shown or not; above or to the left, except the code
       editor), help text, Disabled, Hidden and Margin. Events: `change`, `focus`, `blur` (and
       `submit` on a Text input). Methods: set, clear and reset the value, `focus`, `validate`,
       `clearValidation`, show and hide.
     - **In the app:** each input's value lives in the runtime (text, a chosen value, or a list
       of tags). A required select or tags field that's left empty says so once it's been left.
   - **The View builder is removed (2026-11-07).**
     - **Why:** its views and pages weren't converted. Tables, forms and details come back as
       Page Builder components with data.
     - **What went:** the views API (`/api/projects/{id}/views`) and its code (`ViewService`,
       `ViewRules`, `ViewDefinition`); the Studio's View Builder section; the app runtime's
       table, form and detail views; and the default views a model save used to add.
     - **The app runtime endpoint** is `RuntimeEndpoints`, without views.
     - **Existing data:** `ViewCleanup` runs when Gears starts. It removes `.gears/views/` from
       each project that has it, with those pages' places in the menu, as one commit to
       Development (which stays applied if it was).
     - **App restarts:** a running app now keeps going past a change to the App Builder's files
       only (pages, menu, theme, logo; `AppBuilderRules.IsRuntimeOnly`).
     - **Tests:** `ViewCleanupTests`; the App Builder test makes its pages in the Page Builder.
   - **Checked** in Chrome, on a page saved with hand-written handlers:
     - Markdown;
     - a button that sets a text, and one that shows a side panel (a third of the window);
     - Done, Esc and a click outside closing it;
     - the same with a modal panel;
     - dragging the split panel's edge;
     - a phone-width layout.

     There were no console errors.

#### Tables (planned 2026-11-08)

A **Tables** group in the Components tab with three components: **Table**, **Advanced table**
and **Editable table**. Each shows rows from data, laid out like Retool's table (a header row,
cells drawn by their format, a footer with the result count and actions). They're drawn with
Gears UI's `TTable`, `TAdvancedTable` and `TEditableTable` (0.3.0), in `manual` mode so the
database does the searching, sorting and paging.

**Where the rows come from (Content > Data).**
- **Data source:** the Project Database, or one of the project's External Data Sources (CSV or
  XLSX, each with its own models and interface).
- **Then a model or a saved query:**
  - **Model:** one of that source's models. Its fields become the columns, and the table's own
    guard rails (below) shape the query.
  - **Saved query:** a shared Query Builder query on that source, in builder mode. Its filter,
    sort and columns are the table's. As decided above, queries stay in the Gears database, are
    referenced by id, run through the Gears server, and an app uses shared queries only. Queries
    written in the editor (raw SQL or MongoDB) can't be bound, since a page would then run
    hand-written text in every environment.
- **Later:** a JavaScript (transformer) source, as Retool has.
- **Not bound yet:** the canvas shows a few placeholder rows, and the inspector says to choose
  data.

**How the app gets rows** (changed in step 1, 2026-11-08).
- **Every read goes through the Gears server:** `POST /api/projects/{id}/environments/{kind}/page-data`
  (`PageDataService`), for anyone on the project (Viewer, as reading the app is).
  - **A Project Database model:** `QueryService`, on the environment's database, at its commit.
  - **An External Data Source's model:** one shared load per environment and data source
    (`DataSourceLoads.QueryForPagesAsync`): every row of the environment's file, typed by the
    models at its commit, read again when the file or the data source changes.
  - **A saved query:** its own filter and sort, ANDed with the table's filter.
- **Why not the app's API, as first planned:**
  - External Data Sources aren't served by the generated app yet (their code isn't generated).
  - Pages already show whether or not the environment's app is running.
  - One path gives one shape of result for all three kinds of binding.
- **Writes still go through the app's API:** the Editable table (step 4) saves through it.
- **Each request is at most 1,000 rows** (`QueryRunner.MaxRows`). A table without pages
  gathers up to the result limit in requests of 1,000.
- **In the builder:** the canvas shows the first page of Development's rows. A filter on another
  component's value uses that component's starting value there. Unbound, it shows placeholder
  rows and says to choose its data; a failed read shows the reason.

**Guard rails for a model (Content > Data, under the model).** They're meant to stop a table
from reading a whole large model unasked. They aren't the Query Builder: no groups, totals or
summaries.
- **Fields:** each of the model's fields, shown or hidden, in order (drag to reorder). New tables
  show every field but `Id` and foreign keys. A hidden field isn't fetched where the provider
  can leave it out (`QueryModel` columns), and isn't a column.
- **Rows per page:** 10, 25 (default), 50, 100 or 250, or no paging (up to the result limit).
  Paging is always on the server.
- **Result limit (decided 2026-11-08):** paging reaches every row, since each page is its own
  small query. The limit applies only to what pulls many rows at once: a CSV download, and a
  table with paging turned off (it shows the first rows up to the limit, and says so).
  - **One setting, not per table:** the environment's **Database** tab has a Result limit,
    2,000 by default, which an Owner can raise to 10,000 for now.
  - **Later:** automations and bulk uploads may need more room, and get their own settings
    then.
  - **External Data Sources** keep their own setting: how many of a file's rows are read into
    memory (the first N, or every row).
- **One optional filter:** a field, an operator (those `QueryValues.OperatorsFor` gives its
  type: equals, contains, greater than, is empty, in a list, …) and a value. *Decided
  2026-11-08:* the value is fixed, or another component's value (a page input or select). The
  table reloads when that input changes, and skips the filter while the input is empty.
- **One optional sort:** a field and a direction. Without it, the database's natural order.
- **Grouping and totals are left out on purpose:** tables can't show child rows yet, and a total
  is one value, better shown by a stat card.

**The three tables** (the split confirmed 2026-11-08).
- **Table:** shows rows. Sort by clicking a heading (on the server; it replaces the default
  sort), pages, row selection (none, one or several), a row click, and a footer with the result
  count and Refresh.
- **Advanced table:** the Table, plus tools for the app's user:
  - a search box (across text fields, `contains`, on the server);
  - a filter on each heading (`TAdvancedTable`'s), ANDed with the table's own filter;
  - a column chooser to show and hide columns;
  - Download as CSV (the current filter, search and sort, up to the result limit).
- **Editable table:** the Advanced table, plus editing in place (`TEditableTable`).
  - **Which columns:** each column can be marked editable. The editor follows the field's type:
    text, number, date, yes/no, a dataset's values. The model's rules check it (required, max
    length, min and max).
  - **Rows:** add a row, and delete the selected rows (with a confirmation).
  - **Saving (decided 2026-11-08):** batched, as Retool does. Changed cells are highlighted
    until Save or Discard in the footer, and handlers can call `save` and `discard`.
  - **Only on a model of the Project Database.** A saved query, and External Data Sources, are
    read-only.

**Columns (Content > Columns).** One entry per shown field:
- **Label** (the field's name, spaced, by default), **width** (auto or px) and **alignment**
  (left, centre, right; numbers right by default).
- **Format,** from the field's type by default:
  - text, number, currency, percent, date, date and time, time;
  - yes/no as a tick;
  - a tag (a dataset's values, or a fixed list, with a colour each), as Retool's Role and Teams;
  - a link, an email address;
  - a relation, shown by the related record's display property (`RuntimeModel.Display`).
- **Later:** an avatar with two lines (as Retool's User column), custom cells, and row colours
  from an expression.

**Appearance, Spacing** (as Retool's, in the screenshots):
- **Appearance:** empty state text ("No rows found"), row height (Small 32 px, Medium 40 px,
  Large 48 px), show table border, striped rows, always show scrollbars, hidden.
- **Spacing:** height **Auto** (grows with its rows, at least its grid place's height; the page
  moves down to make room) or **Fixed** (the grid place; the rows scroll under a sticky header),
  and margin (Normal or None). The builder's canvas always shows the place.
- **New tables are 12 columns by 40 rows.**

**Events and methods** (for phase 2 handlers):
- **Events:**
  - every table: `rowClick`, `selectionChange`, `pageChange`, `sortChange`, `load`, `error`;
  - the Advanced table also `search` and `filterChange`;
  - the Editable table also `change`, `save` and `saveError`.
- **Methods:**
  - every table: `refresh`, `setPage`, `selectRow`, `clearSelection`, `setSort`, `setFilter`,
    `clearFilter`, `show` and `hide`;
  - the Editable table also `save`, `discard` and `addRow`.
- **Values others can read:** `selectedRow`, `selectedRows`, `page`, `total` and `rows`. A
  side panel can show the selected row once expressions come.

**Storage and checks.**
- **On the page:** a table's props hold a `data` object:
  - the source and model, or the query's id;
  - its fields (shown, in order);
  - rows per page;
  - the filter and the sort;
  - its columns' settings.
- **New property kinds:** **Data** (the source, model or query editor, with the guard rails) and
  **Columns** (the column list).
- **`PageRules` checks on save:** the model and fields exist in the schema being saved against,
  and the filter's operator fits the field's type.
- **When the model changes later:** a column whose field was removed or renamed isn't an error
  on load. The inspector marks it ("no longer in Ticket"), and the app leaves it out.

**Steps** (a review after each):
1. **Data plumbing.** *Built 2026-11-08, waiting for review.*
   - **Server:**
     - `PageDataService`: what tables can be bound to (`GET /api/projects/{id}/page-builder/data`:
       the data sources with their models and fields, and the shared builder queries), pages of
       rows (above), and the checks on a page's bindings when it's saved.
     - `DataBinding`, `DataFilter`, `DataSort`: a table's `data` property.
     - **On save:** the source, model and query exist (the query shared and made in the builder),
       the filter's and sort's fields are the model's, the filter's comparison fits the field's
       type, and the columns name its fields.
     - **`PageRules`:** the Data and Columns property kinds' shapes, and a filter's component
       naming another component on the page.
   - **The result limit:** `gears_environment_settings` (a new table: the Gears database can't add
     columns yet), 2,000 by default, 100 to 10,000. It's set by Owners on the Database tab and
     sent with the runtime.
   - **Studio:**
     - **The inspector's Data editor:** the data source; Model or Saved query; rows per page; one
       filter (a field, a comparison, and a fixed value or a page input's value); one sort.
       Choosing other data starts the columns over.
     - **The Columns editor:** every field, shown or hidden, its heading, and moved up or down. A
       field gone from the model is marked, to remove.
     - **`TableView`:** shared by the canvas and the app.
   - **A first Table:** the component is there so the plumbing can be tried. It has columns, sort
     by heading (on the server), pages, a result count and Refresh. Events: `rowClick`,
     `pageChange`, `load`, `error`. Methods: `refresh`, `setPage`, `show`, `hide`. Formats and
     Retool's appearance settings come in step 2.
   - **Tests:**
     - `PageRulesTests`: a table's data and columns.
     - `PageDataTests`: the schema; saves refused for a missing model, field or column, a
       comparison the type can't use, or a private query; rows from a model (filtered, sorted,
       paged), a CSV file's shared load and a shared query, for a Viewer; the result limit.
   - **Checked in Chrome:**
     - **In the builder:** a table bound to Product; filtered to Tea (15 rows); columns hidden,
       renamed and sorted by price; switched to a saved query.
     - **In the app:** pages; sorting by a heading; a search box filtering by Name contains; a
       query's table; a table without pages (all 60 rows).
     - **The Database tab's** Result limit card.

     There were no console errors.
2. **Table.** *Built 2026-11-08, waiting for review.*
   - **Column settings** (the Columns editor; a column opens to show them):
     - **Format:** Auto goes by the field's type. The others are text, number, currency, percent,
       date, date and time, time, yes/no (a tick), tag, link, email and related record.
     - **Format options:** decimals; a currency code; the date inputs' date formats; a tag's
       colors by value (Tabler's colors; other values get a color of their own, the same each
       time).
     - **Alignment** and **width in px.** Auto aligns numbers right and ticks in the middle.
     - **`PageRules`** checks each setting.
   - **Related records:**
     - **The schema:** a relation's key (`SupplierId`) says what it points to (`PageDataRelation`:
       a model with its name-like property, `PageDataService.DisplayOf`, now shared with the
       runtime; or a dataset by its display value).
     - **The page of rows:** a request names the key columns shown, and the server returns those
       records' names (`PageDataResult.Related`; `QueryService.RunOnAsync` reads a dataset's
       table).
     - **The heading:** the relation's name ("Supplier").
   - **Interaction:**
     - **Row selection:** none; one (clicking a row shades it); or several (checkboxes, with the
       count in the footer).
     - **Sort by heading:** on or off.
   - **Appearance:** row height (Small 32 px, Medium 40 px, Large 48 px), table border, striped
     rows, always show scrollbars.
   - **Spacing:** height Auto or Fixed (above).
   - **Events:** `selectionChange` and `sortChange` join `rowClick`, `pageChange`, `load` and
     `error`.
   - **Methods:** `selectRow` (by Id, or its place on the page), `clearSelection`,
     `setSort(field, descending)`, `setFilter(value)` (instead of its own value; comma-separated
     for a list), `clearFilter`, with `refresh`, `setPage`, `show` and `hide`.
   - **For phase 2's expressions:** the runtime keeps each table's selected row and rows, page,
     total and rows (`tableState`).
   - **Not yet:** an avatar with two lines, custom cells, row colors.
   - **Tests:**
     - `PageRulesTests`: column settings.
     - `PageDataTests`: relation keys in the schema; a related model's and a dataset's names.
   - **Checked in Chrome:**
     - **In the builder:** a supplier column showing names; Category as tags, with Tea green;
       Price as currency; small, striped rows.
     - **In the app:**
       - One-row selection by click, `clearSelection` and `selectRow`.
       - `setSort` from a button.
       - Two rows checked.
       - `setFilter` and `clearFilter`.
       - An Auto table growing from its 160 px place to its rows (558 px).

     There were no console errors.
3. **Advanced table.** *Built 2026-11-08, waiting for review.*
   - **The type:** `advancedTable`, 12 by 48, in the Tables group. It shares every Table setting
     (`ComponentCatalog.TableProperties`, `TableEvents`, `TableMethods`) and the Studio's
     `TableView`, which switches its tools on.
   - **Its users' tools**, each one a setting (Interaction), all on by default:
     - **Search box:** with a placeholder. It finds rows where any text column shown contains
       the text (an Or group), on the server, as it's typed.
     - **Filter by heading:** a filter icon on each heading opens a small panel under it, so the
       column doesn't widen. The comparisons fit the column's type:
       - text: contains, is, is not, starts with, ends with;
       - numbers and dates: is, is not, greater or less than, at least, at most;
       - yes/no: yes or no.

       A relation's key has no filter (it's shown as a name, but would be filtered by key). An
       active filter's icon turns blue. "Clear filters (n)" clears the search and the headings.
     - **Choose columns:** a menu of checkboxes for the columns shown. The browser remembers
       them for that table (localStorage, `gears.table.{project}.{component}.hidden`); "Show
       every column" brings them back.
     - **Download as CSV:** every row matching the filters, search and sort, up to the result
       limit, in the columns shown. Values are as stored, a relation's key as its record's name,
       and the file has a byte order mark for spreadsheets.
   - **The filters apply together:** the table's own filter, the search and the headings', ANDed
     (`tableTools.combine`). The server needed nothing new.
   - **Events:** `search` and `filterChange`. **Methods:** `setSearch(text)`, `clearFilters`,
     `download`.
   - **Checked in Chrome:**
     - **In the builder:** the tile and the tools.
     - **In the app:**
       - Searches: "Product 1" (10 rows) and "tea" (15).
       - Tea with Price at least 40 (6), then cleared.
       - Category hidden, and still hidden after a reload.
       - The CSV: 60 rows, supplier names, the hidden column left out.
       - `setSearch` and `clearFilters` from buttons.
     - **The Table's step 2 check** still passes.

     There were no console errors.

   *Revised 2026-11-08:* a heading filter's value counts only once it's whole for its column's
   type (`tableTools.headingValueReady`: a number, `YYYY-MM-DD`, `YYYY-MM-DD HH:MM`, `HH:MM`).
   Until then its box has an amber border and a "Keep typing" hint, and nothing is sent. Before
   this, a date's first digit was sent, refused, and the error replaced the table (and the box
   being typed in). A failed load now keeps the rows it had, with the error above them. Typing
   waits 500 ms before filtering; Enter filters at once.
4. **Editable table.** *Built 2026-11-08, waiting for review.*
   - **The type:** `editableTable`, 12 by 48, in the Tables group: the Advanced table (every
     setting and tool), plus Add rows and Delete rows (Interaction, on by default). Row selection
     starts at Several, for deleting. Events `change`, `save`, `saveError`; methods `save`,
     `discard`, `addRow`.
   - **Only a Project Database model.** The inspector's Data offers its models only; a saved
     query or an External Data Source is refused when the page is saved
     (`PageDataService.CheckAsync`), as is an editable column on `Id` or on a key that isn't a
     relation's.
   - **Which columns:** each column has an edit toggle (a pencil) in Columns, on unless switched
     off (`editable: false`). `Id`, plain keys, lists and long text (Markdown, code, JSON) aren't
     editable.
   - **Editing in place** (`CellEditor.vue`): clicking an editable cell opens an input by type:
     text (its maximum length), a whole number or a decimal, a date, a date and time, a time.
     Yes/no cells toggle on click. A relation's key gets a select of the related records by name
     (`POST …/page-data/choices`, Editor and up, at most 1,000; a dataset's values too). Enter or
     leaving keeps the value, Escape puts it back. A value set back to what was loaded is no
     longer a change.
   - **Checks** (`tableEdits.ts`), from the model: required, maximum length, and numbers, dates
     and times that read. A cell that breaks one has a red outline and says why; the footer counts
     the cells to fix, and Save waits for them.
   - **Rows:** Add row puts a row on top, its fields at their defaults, and opens its first
     editable cell; it waits when a required field isn't an editable column. Delete marks the
     selected rows (struck through); a new row is just dropped.
   - **Batched:** changed and new cells are shaded until saved. The footer says how many rows
     changed, with Discard and Save. Leaving the page with changes asks first.
   - **Saving goes through the environment's app** (the Gears proxy, `appData`):
     - **Updates:** each changed record is read again, and a field changed since it was loaded is
       a conflict: nothing is saved, the cell gets an orange outline, and the message says to
       Discard. Otherwise each record is sent whole (the app's update replaces a record), in one
       batch (`PUT {route}`), with its `Version` for the database's own check.
     - **New rows:** one batch insert. **Deletes:** after a confirmation, one batch delete.
     - What saved is cleared; what didn't stays, with the app's reason. The rows reload.
   - **Read-only, and why** (in the footer): for a Viewer, while the app isn't running, or when
     the model isn't in the environment's app yet. The builder's canvas shows it read-only.
   - **Tests:** `PageDataTests` (the bindings and columns an Editable table can have; a relation
     key's choices, by name, for Editors only); `PageRulesTests` (`editable`); the type list.
   - **Checked in Chrome,** with the app running:
     - edits by type: a price, a name (emptied, flagged Required with Save disabled, then fixed),
       a yes/no, a supplier from its choices, a date;
     - a read-only column (Category) opens no editor;
     - a row added (from the toolbar, and by `addRow` from a button), a row deleted after the
       confirmation;
     - Save, then the database checked: every change, the new row, the deleted row gone;
     - a conflict: a price changed elsewhere after loading is caught and marked, and Discard
       loads the new value;
     - the builder's edit toggles; the step 3 check still passes. No console errors.
   - **Found on the way:** records inserted by hand-written SQL with `"Version" = '1'` (as the
     check data was) make the app's reads fail ("could not be converted to Ternary.Data.Version"):
     the app stores a version as JSON. Records added through the app, or the Editable table, are
     fine.

#### Charts (planned 2026-11-08)

- **The library is Apache ECharts** (Apache 2.0, free for commercial and embedded use), decided
  2026-11-08. ApexCharts, which Gears UI's `TChart` uses today (as Tabler does), is no longer
  MIT: its free license excludes "embedding in a product or platform used by other people", which
  Gears is, so it goes. Chart.js (MIT) was the other choice; it covers the basic charts but needs
  community plugins for heat maps, sankey, treemaps and funnels, and has no sunburst. MUI X is
  React, with heat maps, funnels and sankey in its paid tier. ECharts has every chart Retool lists
  built in, takes one JSON options object (which suits page JSON and a custom chart), switches
  between canvas and SVG, and can render on the server (for reports later). It's loaded on first
  use, so pages without a chart don't download it.
- **Charts summarize on the server**, with the grouping saved queries already have (`QueryModel`
  `GroupBy` and `Aggregates`, every provider; see "Queries summarize" above). A summarized result
  is a row per group: the group columns first (named by their field; a date bucket as text such
  as `2026-11`), then the totals (`Count`, `Sum of Total`, or their own names). With groups and no
  totals, only the groups come back (each distinct value once). A chart never totals rows in the
  browser, so its numbers cover every row, not the first 1,000.
- **A chart's data** is a table's binding (a source, then a model or a saved query; with a model,
  one filter, from a value or a component) plus how it's mapped:
  - **With a model:** the chart builds the summarizing query from its settings:
    - **X axis:** a field; a date is grouped by year, month or day (week and quarter would need
      new `DateBucket`s in every translator, later).
    - **Split by** (optional): a field whose values each become a series (sales by region).
    - **Series:** each a field and a total (sum, average, count, minimum, maximum), its type (bar,
      line, area), its color (the theme's chart colors in order, or chosen), its label and number
      format.
    - **Category limit:** the top N groups by the first series; Other (the rest, totaled) later.
    - **Order:** by the X axis (dates in time order) or by the first series.
  - **With a summarizing saved query:** its columns are mapped as they are: one for the X axis,
    the rest as series. Its filter and grouping are its own.
  - **Scatter and bubble:** rows as they are, not grouped (X, Y and size fields), up to the
    result limit.
- **One Y axis.** Two scales on one chart are easy to misread, so a second Y axis is left out;
  mixing bars and lines on one axis, or two charts, does instead. It can be added later if asked.
- **Its inspector** follows the Table's: Data (as the Table's), then **Series** (a list to add to,
  each opening to its field, total, type, color and label) and **Axes** (X: field, date bucket,
  title, label angle; Y: title, minimum, maximum, number format), Legend (position or hidden),
  Interaction (tooltips; event handlers) and Appearance (stacked or grouped bars, bar gap,
  orientation, smooth lines, height, hidden, margin).
- **Events and methods:** `pointClick` (the clicked point becomes `selectedPoint`: its category,
  series and value, for a table's filter to use), `load`, `error`; `refresh`. Other components
  can read `selectedPoint` and `data`.

Steps (a review after each):
1. **Gears UI on ECharts (0.4.0):** `TChart` rebuilt on ECharts (series along categories,
   stacked, horizontal, formats, `point-click`, `options` for anything else), colors from the
   theme for light and dark (redrawn when they change), loaded on first use; ApexCharts removed.
   The Studio's File Storage chart moves across. The user publishes 0.4.0.
   *Built 2026-11-08, waiting for review (Gears UI 0.4.0, not published yet):*
   - **`TChart` on ECharts 6.1.0** (an optional peer, as the other plugins are; ApexCharts is
     gone from the package). Its props are unchanged (`type`, `series`, `categories`, `height`,
     `stacked`, `legend`, `colors`, `format`, `sparkline`, `label`, `point-click`), so uses
     carry over; `options` now takes ECharts options (merged over everything, arrays replaced),
     and `renderer` is `svg` (default) or `canvas`.
   - **Loaded on first use** (`plugins/charts.ts`): ECharts' core with only the line, bar and pie
     charts, grid, tooltip, legend and both renderers registered (later steps add theirs): about
     86 KB gzipped, against about 300 KB for ApexCharts.
   - **The theme:** colors resolved where the chart sits (the accent, then Tabler's chart colors;
     oklch turned into rgb for ECharts), text, grid lines, tooltip and a pie's slice borders from
     the theme, redrawn when light/dark or a `TThemeScope` changes; it follows its box's size.
   - **The look:** smooth lines that don't overshoot their points (`smoothMonotone`), areas at
     16%, bars with 2px rounded ends, bars across with their first category on top, a dashed
     grid, a round-marker legend at the bottom, an axis shadow for bars.
   - **The Studio** lists `echarts` 6.1.0 and keeps `^0.3.4` until 0.4.0 is published; File
     Storage's two charts need no change.
   - **Checked in Chrome:** the preview's seven charts (SVG), a tooltip ("Aug, Revenue $120k"), a
     donut slice's click, the themed example in purple and dark; the Studio built against the
     local Gears UI, with File Storage's charts on ECharts and no ApexCharts requested. No
     console errors.
2. **Summaries for page data:** `PageDataRequest` gains a summary (X axis with a date bucket,
   split by, totals, category limit, order), built into a summarizing `QueryModel` for the
   Project Database and External Data Sources; checks in `PageRules` and on save; tests.
3. **Basic charts:** bar, line, area, mixed, stacked bar, pie and donut, scatter, bubble and
   sparkline, in a Charts group, with the Series and Axes editors; checked in Chrome.
4. **More charts:** funnel, heat map, treemap, sunburst, sankey and waterfall.
5. **Custom chart:** an ECharts options JSON (as Retool's Plotly JSON chart), with the bound
   data passed in, for what the settings can't do.

*Steps 2 to 5 built 2026-11-08 (asked for together), waiting for review:*
- **A change from the plan: pages draw with ECharts directly** (the Studio lists `echarts`
  6.1.0), not through Gears UI's `TChart`. `start-gears.ps1` type-checks and builds the Studio
  against its installed Gears UI, so depending on an unpublished release would break it; and the
  page charts need far more than `TChart`'s series along categories (flows, trees, cells, points).
  `TChart` stays Gears UI's simple chart (File Storage). The theme handling is the same idea in
  both (`EChartView.vue` here); they could meet in Gears UI later.
- **Step 2, summaries for page data:**
  - `PageDataRequest` gains `GroupBy` and `Aggregates` (`QueryGroup`, `QueryAggregate`): the
    rows come back one per group, its columns the groups then the totals, `Sort` naming them.
    The database totals them for the Project Database; External Data Sources' shared loads
    total in memory (`MemoryQuery`, every row). Related names work on group columns.
  - A saved query that doesn't summarize can be grouped by the chart (its filter kept); one that
    does is mapped as it is, and grouping it again is refused.
  - A summarizing query's `columns` (in the page builder's schema) are now its groups then its
    totals, named as the query layer names them (`Count`, `Sum of Total`); they were empty, so
    neither a chart nor the checks could name them.
  - **`ChartMapping`** (a chart's `chart` property, the new `Chart` property kind): `x` (a field,
    and a date's `bucket`), `y` (a second field), `size`, `splitBy`, `series` (each a field, its
    total: Count, Sum, Average, Minimum, Maximum, or None for a summarizing query's own column;
    a label; bar, line or area; a color), `limit` (0 to 1,000) and `order` (`x` or `value`,
    descending or not). `PageRules.CheckChart` checks its shape; `PageDataService.CheckAsync`
    checks its fields are the model's (or the query's columns) and that a sum or average is of
    a number. The `Json` property kind holds a custom chart's options (an object, at most 100 KB).
- **Steps 3 and 4, the charts** (a Charts group, after Tables): Bar, Stacked bar, Line, Mixed,
  Pie, Scatter, Bubble, Sparkline, Funnel, Heat map, Treemap, Sunburst, Sankey, Waterfall.
  - **Each has:** Data (as a table's, without rows per page or a sort: the Series set the order),
    Series, its own settings, Legend (auto, top, bottom, right, hidden), Value format (auto,
    number, compact, currency with its code, percent), Empty state, Hidden and Margin. Events
    `pointClick` (the point becomes `selectedPoint`: category, series, value), `load`, `error`;
    methods `refresh`, `show`, `hide`; `data` and `selectedPoint` for others to read.
  - **Their own settings:** bars' orientation, group or stack, values shown; stacked bars at
    100%; lines as areas, stacked, smooth, points; a mixed chart's series each a bar, line or
    area; pie as a donut, its labels (percent, value, name); scatter point size; bubbles' largest
    size; a funnel's order; a waterfall's total.
  - **How each reads its data** (`charts/chartData.ts`): categories with series (a split field
    makes a series per value, keeping the top N categories); a pie, funnel or waterfall's one
    total per category; a heat map's cells and a sankey's flows (two fields and a total; a name on
    both sides of a sankey gets a mark, as a loop can't be drawn); a treemap's or sunburst's two
    levels; scatter and bubble rows as they are (dates on a time axis).
  - **The look** (`charts/chartOptions.ts`, `EChartView.vue`): the accent, then Tabler's chart
    colors in a fixed order, resolved where the chart sits (light or dark, the app's accent) and
    redrawn when they change; thin bars with rounded ends, smooth lines that don't overshoot, a
    dashed grid, one Y axis, a legend once there's more than one series, a heat map in one hue
    (the accent, light to dark), a waterfall in green, red and the accent for the total; a
    tooltip on every mark, values in the chart's format.
  - **The inspector's Series** (`ChartField.vue`): fields by what the type reads (X axis, Slices,
    Stages, Steps, From and To, Groups, Inner and Outer ring), dates by year, month or day, split
    by, the series (a total and a field: rows to count, numbers to sum), each with a label, a
    color and (mixed) how it's drawn; most groups and their order. A summarizing query's columns
    are offered as they are.
  - **On the canvas** a chart draws Development's data; unbound, placeholder data, faded, says
    to choose its data.
- **Step 5, the Custom chart:** Data and Series (optional), and ECharts options as JSON
  (`JsonField.vue`, a code editor; saved once it reads as an object). Its rows are the options'
  `dataset` (a header row, then a row each; with series, the totals by the X axis); the theme's
  colors, text, tooltip and axes are applied first, then its own options. Every ECharts chart
  and component is registered, so any of them can be used.
- **Tests:** `PageRulesTests.A_charts_fields_are_checked`; `PageDataTests` (groups and totals of
  a model with related names, a saved query's rows grouped, a summarizing query refused and its
  columns, a CSV file's total in memory, a chart's fields checked when its page is saved); the
  type list. Core 122 passed; the page data and builder tests pass.
- **Checked in Chrome** on the check project (Product): all 15 types drawn from server totals,
  a bar's click running its handler, a bar chart's filter following an input, dark mode, the
  Charts tiles, the Series editor and the canvas. No console errors. Fixed on the way: a
  custom chart's axes ignored the theme, and a sankey's nodes came out gray.

Superseded: the Module Builder's charts (Phase 6, "Gears UI components" above) were to use
`TChart` on ApexCharts; they move to ECharts with step 1.

#### Presentation (planned 2026-11-08)

A **Presentation** group in the Components tab, after Charts: **Stat card**, **Trend card**,
**Image**, **Circular image**, **Image grid**, **Icon**, **Divider** and **PDF viewer**. Gears UI
0.4.0 is published and the Studio is on it (ApexCharts gone from the Studio's build).

**Decisions (2026-11-08):**
- **Where a page's images and PDFs come from: chosen per image** (and per PDF):
  - **With the page:** uploaded in the builder and kept with the project's pages, in
    `.gears/assets/pages/` (as the app logo is in `.gears/assets/`). Committed to Development,
    deployed and promoted with the pages, and read at each environment's commit. For pictures
    and documents that are part of the app (a logo, an illustration, a handbook). At most 10 MB
    a file, since they live in git; images PNG, JPG, WebP, GIF or SVG (SVG cleaned of scripts),
    PDFs as PDF.
  - **File Storage:** a file in the environment's File Storage, picked by name (a picker lists
    them) or uploaded there from the builder. Resolved by name in each environment, so each
    environment has its own copy (a different logo per customer, say); one that's missing
    shows a placeholder that says so.
  - **A URL:** any https address (or a path on the app).
- **Stat and Trend cards' data: a total, and the trend from a second total.** The value is a
  fixed text or a total (count, sum, average, minimum, maximum) of a model or saved query, with
  the table's filter. The Trend card adds a second total, set up the same way (its own data and
  filter: last month's orders, say), and shows the change between them in percent.
- **The PDF viewer uses PDF.js** (Mozilla, Apache-2.0), loaded only when a PDF is shown: the same
  pages, zoom and download in every browser, phones included.
- **The Image grid shows a list, or a model:** a list of images set in the builder, or a model's
  rows (a field holding an image's URL or File Storage name, and a caption field), with the
  table's filter and limits.

**The components:**
- **Stat card** (`TStatCard`): label, value (fixed, or a total), the value's format (number,
  compact, currency, percent; a prefix or suffix), a line under it (detail), an icon and its
  color. Events `click`, `load`, `error`; method `refresh`; `value` for others to read.
- **Trend card:** the Stat card plus the compared total, `trendGood` (up or down: costs and
  errors are good going down), a trend label ("vs last month"), and an optional sparkline: the
  first total by a date field (by day, week or month, the last N), as a line or bars. All
  totals on the server (`PageDataRequest` groups and aggregates, as charts use).
- **Image:** its source (with the page, File Storage, URL), alt text (asked for; empty only when
  marked decorative), fit (cover, contain, fill), position, corner radius, a caption, and
  clicking: nothing, open it larger (a lightbox), or the `click` event.
- **Circular image:** an Image cropped to a circle at a size (as an avatar), with initials or an
  icon when there's no image.
- **Image grid:** a list or a model (above); columns (1 to 6, fewer on phones), gap, the images'
  shape (square, 4:3, 16:9, as they are), captions under or over; clicking opens a lightbox with
  next and previous, or fires `imageClick` (the image becomes `selectedImage`).
- **Icon:** any Tabler icon, picked with a search (`TIconPicker`), its size, color (the theme's)
  and an accessible label (or decorative).
- **Divider:** a line, optionally with a label placed at the start, center or end; its color
  (the border color by default, or a theme color), style (solid, dashed, dotted) and thickness;
  horizontal, or vertical inside a row.
- **PDF viewer:** its source (as an Image's), the starting page, zoom (fit width, fit page, or a
  percent), and a toolbar (pages, zoom, download, open in a new tab). Events `load`, `error`,
  `pageChange`; methods `setPage`, `download`.

**Steps** (a review after each):
1. **Gears UI 0.5.0:** `TPdfViewer` (PDF.js, an optional peer, loaded on first use), a lightbox
   (`TLightbox`), and `TStatCard` gaining a loading state and a click; `TSeparator` gaining a
   label's position, color and style. The user publishes it; the Studio then moves to it.
   *Built 2026-11-08, waiting for review (Gears UI 0.5.0, not published yet):*
   - **`TPdfViewer`** (plugins entry; PDF.js 6.4.299, an optional peer `^6.4.0`, loaded on first
     use with its worker via Vite's `?url`): pages one under another, each drawn on a canvas
     when it scrolls into view (sharp on high-density screens), `zoom` fit width (default), fit
     page or a percent, re-fitted as its box resizes; a toolbar with previous and next, the page
     (typed to go there; `v-model:page` follows the scrolling), zoom in, out and a choice,
     download and open in a new tab. A PDF that can't be read (or needs a password) says so,
     with a link to download it. `setPage` and `download`; `load` and `error` events. No text
     layer yet (the pages' text isn't selectable).
   - **`TLightbox`** (main entry, no library): `images` (src, alt, caption) and v-model the one
     shown (null closed); previous and next by buttons, arrow keys or a swipe, wrapping (`loop`);
     a counter and caption; Escape, the close button or a click beside it closes; focus moves in
     and back. Teleported to the body.
   - **`TStatCard`:** `loading` (a placeholder for the value and trend, the sparkline hidden,
     `aria-busy`) and `clickable` (a button: `click` on a click, Enter or Space; a hover border
     and focus ring).
   - **`TSeparator`:** `position` of the label (start, center, end), `color` (the border color by
     default; a named color, one of Tabler's, or any CSS color), `variant` (solid, dashed,
     dotted), `thickness` (1 to 12 px), `spacing` none; all three orientations take them.
   - **Preview:** PDF viewer (a three-page sample PDF in `public/`, and a missing one), Lightbox,
     Stat card's loading and click, Separator's labels and lines; README.
   - **Checked in Chrome:** the PDF's three pages drawn with content, the page number following
     next and the scrolling, zoom, the missing PDF's message; the lightbox's next, arrow keys
     (wrapping), Escape and focus back; the stat card's loading and its click and Enter; the
     separators' positions, colors and styles. No console errors.
2. **Page files on the server:** upload, list and delete files kept with the pages
   (`.gears/assets/pages/`, Builders), served at an environment's commit (Viewers); File
   Storage files found by name in an environment. Checks and tests.
   *Built 2026-11-08, waiting for review:*
   - **`PageFileService`** (Core/Pages): files in `.gears/assets/pages/`, each save or delete
     committed to Development without a build (Development stays applied, as for pages and the
     logo; `.gears/assets/` is already runtime-only, so a running app doesn't restart).
     - **What a file is comes from its content:** PNG, JPEG, WebP (by their headers), GIF, PDF
       (`%PDF-`) or SVG; its extension is made to match (a JPEG named `.png` is kept as `.jpg`).
     - **An SVG with scripts, event handlers, `javascript:`, embedded pages or objects is
       refused** (with a message to export a plain SVG or PNG), rather than cleaned: refusing is
       the safer of the two.
     - **Limits:** 10 MB a file (they live in git; larger ones belong in File Storage), 500 files.
       Names keep letters, digits, spaces, dots, dashes and underscores (100 characters).
   - **Endpoints:** `GET /api/projects/{id}/page-files` (Viewer: name, size, type, updated);
     `PUT …/page-files/{name}` (Builder; the body is the file; replaces one of that name);
     `DELETE …/page-files/{name}` (Builder); `GET …/environments/{kind}/page-files/{name}`
     (Viewer: Development's at its head, another environment's at the commit it runs).
   - **File Storage by name:** `GET …/environments/{kind}/files/named/{name}` (Viewer): the
     newest file by that name (case aside), not a deleted one or an External Data Source's.
     Images and PDFs are shown in place; anything else downloads.
   - **Served safely** (both): the type given, `X-Content-Type-Options: nosniff`,
     `Cache-Control: private, no-cache`; an SVG with a sandboxing `Content-Security-Policy`, so
     it can't run or load anything even when opened on its own.
   - **The Studio's API** has `pageFiles`, `savePageFile`, `deletePageFile`, `pageFileUrl` and
     `namedFileUrl`, for step 3.
   - **Tests:** `PageFileTests` (saving by content, renaming to match, cleaned names; empty,
     unknown, scripted SVG, event-handler SVG and oversized files refused; Viewers read but
     can't change them; types and headers; replace and delete; Testing has none until promoted,
     then the promoted ones, and a later change stays in Development; File Storage's newest by
     name, case aside, an image in place and a text file downloaded). The App Builder, File
     Storage, page builder and page data tests still pass.
3. **Image, Circular image, Icon and Divider,** with the inspector's image source field (upload,
   pick from File Storage, or a URL).
   *Built 2026-11-08, waiting for review:* (the Studio is on Gears UI 0.5.0, and lists
   `pdfjs-dist` 6.4.299 for step 5)
   - **The `Image` and `Pdf` property kinds:** `{ from, name, url }`, from `page` (a file kept
     with the pages), `storage` (File Storage, by name) or `url`. `PageRules.CheckSource`: a
     name without folders (200 characters), a URL that starts `https://`, `http://` or `/` (not
     `//`, not `javascript:`), 2,000 characters.
   - **The types** (the Presentation group):
     - **Image** (4×24): its source, alt text (or decorative), On click (nothing, enlarge in a
       lightbox, or its click handlers), fit (cover, contain, stretch), position, corners
       (square, the theme's, large), caption. Events `click`, `load`, `error`.
     - **Circular image** (2×12): the same source and clicks, a size (fit its place, or 32, 48,
       64, 96 px), initials (or a person icon) in a color when there's no image or it can't load,
       a border.
     - **Icon** (1×5): any Tabler icon (the inspector's searchable picker), a label (its
       accessible name and tooltip; empty, it's decorative), size (12 to 128 px), the theme's
       colors, alignment. Event `click`.
     - **Divider** (12×4): a label at the start, center or end, across or upright, a color (the
       border color by default), solid, dashed or dotted, 1 to 12 px (`TSeparator`).
   - **The image source field** (`media/MediaSourceField.vue`): With the page (thumbnails of the
     page files to pick, upload, or delete with a confirmation), File Storage (pick one of
     Development's images, type a name, or upload to Development's), URL.
   - **Drawing them** (`media/PresentationView.vue`, canvas and app): images from the source's
     address in the environment (`media.ts`); one that's missing shows a placeholder that says
     why (not kept with the pages here; not in this environment's File Storage; couldn't load).
   - **Tests:** `PageRulesTests.An_images_source_is_checked`; the type list. Core 123 passed.
   - **Checked in Chrome:** a page file, a File Storage file by name (case aside) and a circular
     photo loaded; a missing page file's placeholder; initials when there's no image or it
     fails; the lightbox with its caption; a click handler; the icon's size, color and label;
     both dividers; the Presentation tiles; the source field's tiles, and an upload through it
     chosen at once. Fixed: On click's labels overlapped (now Nothing, Enlarge, Event, with
     hints). The console's only errors are the browser's for the two images missing on purpose.
4. **Stat card and Trend card** with their totals, the trend and the sparkline.
   *Built 2026-11-08, waiting for review:*
   - **The `Total` property kind:** `{ aggregate, field, trend }` (Count, Sum, Average, Minimum,
     Maximum; a field unless it's a count of rows; `trend` a date field, by day, month or year,
     the last 2 to 60), of the data property it names (`total` the `data`, `compareTotal` the
     `compareData`: `PageDataService.DataKeyOf`). `PageRules.CheckTotal` checks its shape;
     `CheckAsync` that its fields are the model's, a sum or average of a number, the periods by a
     date, and that a saved query it totals doesn't group its rows already.
   - **Stat card** (3×14): label, Value (a total, or fixed), data and total, format (auto,
     number, compact, currency with its code, percent), prefix, suffix, detail, icon, color.
     **Trend card** (3×20) adds Compared with (a second data and total, "Start from the value's
     data" to change only its filter), a fixed trend (when the value is fixed), the trend label,
     Good when it goes up or down, and the sparkline (none, line, bars: the value's total over
     its periods). Events `click` (with a handler the card is a button), `load`, `error`;
     `refresh`; `value`, `compareValue` and `trend` for others to read.
   - **On the server:** one total is a page-data request with an aggregate and no groups (one
     row); the periods group by the date's bucket, newest first, the last N. A bug found and
     fixed: totaling (or charting) a saved query that has its own sort failed ("Sort by a group
     or a total"), as its sort named its fields; it's now replaced by the chart's or card's.
   - **In the Studio:** `cards/cards.ts` (the requests and the change in percent: none when the
     compared total is zero or missing), `cards/CardView.vue` (`TStatCard`: loading, clickable,
     the error in the detail line; the value scales down on a narrow card, whose icon then gives
     way), `cards/TotalField.vue`. Data on cards (as on charts) has no rows per page or sort.
   - **Tests:** `PageRulesTests.A_cards_totals_are_checked`; `PageDataTests` (a card's total
     checked on save: a field not in the model, a sum of text, periods by text, a grouping query;
     one total over every row, and a saved query's with its filter); the type list. Core 124.
   - **Checked in Chrome** against the database: 60 products, $1,599.23, in stock against out of
     stock 1K and 83.4% (green), six monthly bars, 14 teas when the input filters; a fixed card
     with its suffix and click handler; costs rising 8.5% shown red (good when down); the
     tiles, the Total fields and Over time. No console errors.
5. **Image grid and PDF viewer.**
   *Built 2026-11-08, waiting for review:*
   - **Two property kinds:** `Images` (an image grid's own pictures: up to 100 of
     `{ src, alt, caption }`, each `src` checked as an Image's) and `Gallery` (its fields when its
     pictures are a model's rows: `{ image, from, caption, alt }`, `from` saying the image field
     holds URLs, File Storage names or page files' names). `PageDataService.CheckAsync` checks
     the fields are the data's.
   - **Image grid** (6×36): Images a list or a model's rows (with the data's filter, order and
     rows per page, paged); columns 1 to 6 (two at most on a phone), shape (square, 4:3, 16:9,
     as they are), gap, captions below, over or hidden, corners, On click (enlarge in a lightbox
     with next and previous over the grid's pictures, the `imageClick` event, or nothing), empty
     state. `selectedImage` (its index, address, caption, alt and row), `page`, `total`;
     `refresh`, `setPage`. A picture that can't load is a placeholder, and isn't in the lightbox.
   - **PDF viewer** (6×60): its PDF (with the page, File Storage, a URL), a label, the starting
     page, zoom (fit width, fit page, 50 to 200%), toolbar and download. Events `load`, `error`,
     `pageChange`; `setPage`, `download`; `page` and `pages` for others to read. It's Gears UI's
     `TPdfViewer`. On a narrow viewer the toolbar drops its zoom choice, then its zoom buttons
     (done in the Studio, and in `TPdfViewer` for Gears UI 0.5.1, not published yet).
   - **The runtime** calls `setPage` and `download` on grids and PDF viewers as on tables
     (`ComponentControl`).
   - **The inspector:** `ImagesField.vue` (a list: each picture's source, as an Image's, its alt
     text and caption; moved and removed), `GalleryField.vue`.
   - **Tests:** `PageRulesTests.An_image_grids_pictures_and_fields_are_checked`; `PageDataTests`
     (a grid's field not in its model); the type list. Core 125.
   - **Checked in Chrome** (the check project's Supplier model gained a Photo field): a list of
     pictures from a page file, File Storage and a missing URL (placeholder; the lightbox shows
     the two that load, "1 / 2"); suppliers' photos by name with their captions; 60 products a
     page of 10 at a time; an imageClick handler; a page file's PDF starting on page 2, all
     three pages drawn, `setPage(3)` from a button; a File Storage PDF fitting the page without
     a toolbar; the tiles and both inspector fields. The console's errors are the browser's for
     the pictures missing on purpose.

#### Page data, events and state, and more components (planned 2026-11-08)

Planned together because each part leans on the one before it. The choices were settled on
2026-11-08 (**Decided**, at the end).

**The order** (each part has its steps, with a review after each):
1. **Page data:** data shared from the page and from containers and panels. Every later part reads
   from it, and it changes how tables, charts, cards and image grids are bound.
2. **Events and state** (the Page Builder's phase 2): the handler editor, more actions, page
   variables and `{{ }}` expressions. The new components need handlers to be of use, and repeating
   sections need expressions to show each row.
3. **More components:** button group, split button, link, time inputs, toast, HTML, iframe. Each
   is small, and only declares its events and methods.
4. **Repeating sections:** List view and Grid view.
5. **Forms and modules:** the Form, the Module Builder, and the forms made from each model.
6. **Scripts (JavaScript):** last, in a sandbox, once expressions show what they can't do.

##### 1. Page data

**What it is.** A named list of data on the page, or on a container or panel, which the
components under it choose from. Each entry is a **data item**, named as a
component is (`openTickets`), and is either:
- **a model** of the Project Database or an External Data Source, with its filters and default
  sort; or
- **a saved query** (shared and made in the builder, as today).

**Who sees it (scopes).**
- **On the page:** everything on the page, its frames included.
- **On a container or panel** (Container, Collapsible, Stepped and Tabbed containers; Side, Modal
  and Split panels): only the components inside it, at any depth. A module is made this way
  (part 5).
- **Names are unique along a chain of scopes.** An inner item can't take an outer item's name, so
  `openTickets` means one thing wherever it's read. Two containers side by side can each have their
  own `orders`. Checked on save.
- **Moving a component** out of the container whose data it uses: the builder warns, and offers
  to move the data item up to the nearest container they share, or to the page. Saving a
  component bound to data it can't see is an error ("orders isn't available here").

**How components use it.** Tables, charts, cards and image grids (and later list views, forms and
a select's options) choose a data item in Content > Data, listed nearest first ("This container",
"Page"). What belongs to the data stays with the item; what belongs to how it's shown stays with
the component:
- **The data item:** source, model or query, its filters, its default sort.
- **The component:** its fields (columns), rows per page, sort by heading, an extra filter of its
  own (ANDed), a chart's grouping and series, a card's total.
- **So each component still asks the server for its own page, sort or totals.** Two
  tables on one item share its definition, not one result. The other way, Retool's, fetches once
  and every component reuses the rows; it can't page 100,000 rows or total them on the server.
- **A shortcut:** choosing data on a component offers "New data item…", which adds one to the
  nearest container's data (or the page's) and chooses it.
- **Refreshing an item** (its `refresh` method, or after a save to its model) reloads every
  component that uses it.

**Filters with values from the page.** An item's filters are a list of conditions, all of which
must hold (groups later). Each value is fixed, or comes from:
- a component it can see: an input's value, a select's choice, a field of a table's selected row
  (master-detail);
- a page variable, or a value in the page's address (`?customer=12`) (part 2);
- a module's input (part 5);
- an expression, once part 2 has them.

An empty value skips its condition, as a table's one filter does today.

**What others can read:** `openTickets.total`, `.loading` and `.error`. Events `load` and `error`;
method `refresh` (`setFilter` dropped in step 3: an item's filters stay as saved, so the browser
can't widen them).

**The server reads by name.** Today the browser sends the whole binding (source,
model, filter) to `page-data`, so anyone who can read the app can ask for any model. With data
items, a request names the page, the data item and the component. The server reads the binding
from the page at the environment's commit, and takes from the browser only the filter values,
the page, the sort and the grouping, within the item's fields. This is also what lets a page that's
limited to groups (Navigation Builder) limit its data. The builder's canvas keeps today's way of
reading for unsaved pages, for Builders only.

**Storage.** A `data` list in the page's props and in a container's or panel's:
`{ id, name, source, model | query, filters: [{ field, operator, value }], sort }`, where a value is
fixed, a component's value (a name and a path), a variable, an address value or an input. A
component's `data` property becomes `{ item, fields, pageSize, filter, sort }`.

**Today's pages aren't converted.** The only one (Helpdesk's Dashboard) was for trying out
components, and is deleted. A component bound the old way shows as not bound, and saving it says
to choose a data item.

**In the builder:**
- The page's inspector (nothing selected), and each container's and panel's, gets a **Data**
  section listing its items: add, rename, edit (source, model or query, filters, sort) and delete.
  Deleting is refused while a component uses the item, and names them.
- The **Outline** lists data items under their scope, each with the components that use it.

**Steps:**
1. **Data items on the page:** storage, checks, and the components' Data field choosing from the
   page's items. The server reads by name.
   *Built 2026-11-08, waiting for review:*
   - **The page file:** `data`, a list of `DataItem` (`PageDocument.cs`): id, name, source, model
     or query, `filters` (a list of `DataFilter`, fixed or a component's value) and `sort`. A
     component's `data` property is now `{ item, pageSize, filter, sort }`: its own filter is ANDed
     with the item's, and its own sort replaces the item's.
   - **Checks on save** (`PageRules`): item names are identifiers, not kept for Gears, and unique
     with the components' names (ids too); a model or a query, not both; a saved query takes no
     filters or sort; at most 50 items and 10 filters each; a filter's component is on the page; a
     component's data names an item the page has. A binding still holding a source, model or
     query says to choose a data item. `PageDataService.CheckAsync` checks each item against the
     schema (model, query, filters' fields and comparisons, sort), then each component against its
     item (columns, chart fields, card totals, grid fields; Editable tables read a Project Database
     model only).
   - **Reading** (`POST …/environments/{kind}/page-data`): `{ page, item, values, filter, sort, … }`.
     The server reads the item from the page as the environment has it (`PageService.DataItemAsync`:
     Development's head, or another environment's commit), applies its filters with the components'
     `values` (an empty value skips its condition), then the request's own conditions. Only a
     Builder can send an item itself (`definition`, the canvas's unsaved page), and only in
     Development. A Viewer can no longer ask for any model.
   - **The Studio:**
     - the data scope (`useDataScope`): the builder gives its unsaved items, the app the saved
       page's name; `bindingOf` resolves a component's binding with its item (what it reads, its
       sort, how the server finds it, its filters' values); the views wait on the values as they
       wait on filters;
     - **the page's Data section** (`DataItemsSection.vue`, the page selected): each item with what
       it reads and how many components read it, opened to edit (`DataItemEditor.vue`: name,
       source, model or saved query, filters, sort); deleting is refused while a component reads
       it, naming them;
     - **the component's Data field:** choose an item, make a new one (New data item…), or edit
       the chosen one in place (the pencil), then rows per page, a filter and a sort of its own;
       an Editable table lists only items on a Project Database model;
     - `FilterEditor.vue`, shared by items and components;
     - the builder renames an item's readers with it, follows a component's rename in item filters,
       and keeps names unique across components and items;
     - **the Outline** lists the data items first, each with how many components read it.
   - **Tests:** `PageRulesTests.A_pages_data_items_are_checked` and the table, chart and card tests
     on items (core 126); `PageDataTests` rewritten on items: checks on save, reads by name, an
     item's filter from a component's value (and skipped while empty), a Viewer's definition
     refused, a definition outside Development refused, a missing page or item.
   - **Checked in Chrome** on a page with two items (`products`, sorted by name; `searchedProducts`,
     filtered by a search box): a card and two tables in the app, every read naming the page and
     the item; typing in the search box filters only the second table; the canvas sends the
     unsaved items; the page's Data section, the Outline, editing an item from a table's Data field,
     New data item and undo, and deleting a read item refused. No console errors.
2. **Containers and panels as scopes:** what each component can see, warnings when it moves out of
   reach, and "New data item…".
   *Built 2026-11-08, waiting for review:*
   - **The page file:** a component's `data` list. Only containers and panels (the types with
     slots) hold data items; another type with some is an error.
   - **What a component can read** (`PageRules.Scopes`, and `visibleItems` in the Studio): its
     containers' and panels' items (its own too), nearest first, then the page's.
   - **Checks on save:**
     - an item inside can't take the name of one it can read outside it, and two side by side may
       share a name;
     - names stay apart from the components' names, and ids are unique on the page;
     - at most 50 items on a page, its containers' included;
     - a component reading an item it can't reach is told where the item is ("cheapLocal isn't
       available here: it's in cheapBox's data, which only the components inside cheapBox can
       read").
   - **Reading by name:** the request also names the component (`component`). The server finds the
     item where that component can read it, so two containers' `local` items are told apart. It
     also checks that the component reads that item. Without a component, it reads only the
     page's items.
   - **In the builder:**
     - a selected container or panel has its own Data section;
     - the Outline lists a container's items inside it;
     - a component's Data field lists the items it can read, each saying where it is;
     - "New data item…" offers each place the item can go (In cheapBox, On the page);
     - renaming, deleting and "used by" work out readers by where they can read from.
   - **Moving out of reach:** dropping a component (or a container holding some) where it can't
     read its item asks to move the item up to the nearest container or panel (or the page) that
     holds both. It says so when a name there is already taken. Duplicating a container gives its
     items new ids.
   - **Tests:** `PageRulesTests` (reading inside and not outside, inner names, siblings sharing a
     name, a text holding none, what each component reads); `PageDataTests` (two containers' own
     `local` items read through their tables, a component that doesn't read the item, a missing
     component). Core 126.
   - **Checked in Chrome:**
     - a page item read by a table, and a container's item (`cheapLocal`, under 10) read by the
       table inside it, in the app, each read naming its component;
     - the container's Data section, the Outline, the inner table's choices and its two places for
       a new item;
     - dragging the inner table out onto the canvas, which offered to move `cheapLocal` to the
       page and did.

     There were no console errors.
3. **Filters from the page:** values from components; refresh, events and what others can read.
   (Variables and address values join in part 2.)
   *Built 2026-11-08, waiting for review* (filters taking a component's value came with step 1):
   - **A data item's events and methods** (`ComponentCatalog.DataItemType`, in the catalog as
     `dataItem`):
     - `load` reports that every component reading it has its rows (and its total, when asked
       for); `error` reports that one couldn't load them.
     - `refresh` makes every component reading it load again, keeping its page.
     - Handlers on an item (`DataItem.Events`) are checked as a component's are.
     - A handler can call a component, or a data item its component can read (an item's own
       handlers, what its owner can read).
   - **No `setFilter` on data items** (a change from the plan). Changing an item's filters from
     the browser would let anyone widen what the server gives out. A component's own filter
     keeps its `setFilter`.
   - **What others can read** (`itemState`, for part 2's expressions): `loading` (a component
     reading it is loading), `error` (the last load's) and `total` (how many rows its filters give).
     - Readers tell the runtime when they start and finish (`reading`).
     - The total is worked out only when something listens: an item with handlers now, expressions
       in part 2. It's one Count read through the page (a container's item through its container),
       when the page opens, on refresh, and when its filters' values change. A total it can't
       have (a query that groups its rows) is left null rather than an error.
   - **After a save:** an Editable table's save refreshes every item on the same Project Database
     model, so the page's other tables, charts and cards show the change. The table that saved
     loads twice (once itself, once for its item), which is harmless and can be trimmed later.
   - **The builder:** renaming an item updates the handlers that call it. Its editor lists its
     events and methods.
   - **Tests:**
     - `PageRulesTests`: a handler calling `orderData.refresh`; an item inside a panel called from
       the panel, and not from outside; an item's own `load` handler; `dataItem`'s events and
       methods. Core 126.
     - `PageDataTests`: a container's item counted through its container.
   - **Checked in Chrome** (in the app):
     - an item's `load` handler showing a note;
     - a Refresh button calling `products.refresh`: its table reloaded and stayed on page 2, and
       the total was counted again;
     - an Editable table on another item of Product saving a price through the running app: the
       products table reloaded and showed the new price.

     There were no console errors.

##### 2. Events and state (the Page Builder's phase 2)

Phase 1 saves handlers, but has no editor for them and one action.

**The handler editor** (Interaction > Event handlers, as Retool's): add a handler, choose its event,
its action and the action's settings; reorder; turn one off. A handler can also have:
- **Only when:** a condition (an expression).
- **Debounce** (ms), for an input's `change`.
- **Then, and if it fails:** handlers to run after an action that can fail (a save, a refresh),
  so "save, then show a notification and close the panel" is three handlers.

**Actions:**
- **Control component:** call one of its methods, as today: show a panel, set a value, refresh a
  table, submit a form.
- **Refresh data:** a data item.
- **Set variable:** a page variable, to a value or an expression.
- **Go to:** a page of the app (with values for its address), or a URL, here or in a new tab.
- **Show notification** (the toast, part 3).
- **Confirm:** asks first (a title, a message, and OK and Cancel labels). The handlers after it run
  only on OK.
- **Copy to clipboard**, and **Download** (a table's CSV, a file).
- **Run script** (part 6).

**State:**
- **Page variables:** a name and a starting value (text, number, yes/no, list or object), set by
  actions and read by expressions. A container can have its own, seen as its data is (a module's
  state).
- **The page's address:** a page declares its address values (name, type, default:
  `?ticket=42`), read as `page.params.ticket` and set by Go to. A link to the page is checked
  against them.
- **Each component's values,** declared by its type (`ticketsTable.selectedRow`, `nameInput.value`,
  `wizard.step`) as its events and methods are: a `state` list (name, type, description) in the
  catalog, so the editor can offer them.
- **`user`** (name, email, groups) and **`app`** (environment, light or dark).

**Expressions (`{{ }}`).** A property marked bindable in the catalog can hold text with `{{ }}`:
`Hello {{ user.name }}`, `{{ ticketsTable.selectedRow.Status }}`, `{{ orders.total > 0 }}`.
- **Not JavaScript:** a small language Gears reads and works out itself: names and properties,
  `[ ]`, arithmetic, comparisons, `&&`, `||`, `!`, `? :`, text and numbers, and a few functions
  (`format`, `date`, `count`, `sum`, `join`, `lower`, `upper`). Since it knows only the page's state,
  nothing in it can reach the browser (`window`, `fetch`, cookies).
- **Live:** an expression is worked out again when what it reads changes.
- **Checked on save:** it reads, and every name exists where it's used. The editor completes names
  and shows the current value under the field, as Retool's does.
- **Safe:** an expression's value is text, escaped where it's shown. In the HTML component it's
  escaped, then the HTML is cleaned (part 3).
- **One reader** (`pages/expressions.ts`) for the builder and the app, and a checker in C# for
  saves.

**Events each component gets.** Most are declared already (inputs, tables, charts, cards, image
grids, PDF viewers, panels and containers). Phase 2 fills the gaps, so that:
- everything that can be hidden has `show` and `hide` methods, and Hidden is bindable;
- inputs report `change`, `focus` and `blur`; a Text input also `submit`;
- buttons and links report `click` (a group or split button names which);
- what reads data reports `load` and `error`;
- containers report `expand`, `collapse`, `stepChange` or `tabChange`;
- forms report `submit`, `success`, `error`, `reset` and `change` (part 5);
- the page reports `load`, and `paramsChange` when its address values change.

A list of every type's events, methods and values is generated from the catalog, as a page in the
Studio's docs, rather than kept by hand here.

**Steps:**
1. **State and actions:** the catalog's `state`; page variables and address values; the actions in
   the runtime.
   *Built 2026-11-08, waiting for review:*
   - **What others can read** (`ComponentType.State`, from `ComponentCatalog.StateOf`):
     - an input's `value`;
     - a table's `selectedRow`, `selectedRows`, `page`, `total` and `rows`;
     - a chart's `selectedPoint` and `data`;
     - a card's `value` (and a trend card's `compareValue` and `trend`);
     - an image grid's `selectedImage`, `page` and `total`, and a PDF viewer's `page` and `pages`;
     - a collapsible container's `collapsed`, a stepped container's `step`, a tabbed container's
       `tab`;
     - a data item's `loading`, `error` and `total`;
     - the page's `params`;
     - and `hidden`, for whatever can be hidden.

     Each has a type (text, number, boolean, date, list or object) and a description. The runtime
     reads them by name (`stateOf`, for step 3's expressions).
   - **Page variables** (`PageDocument.Variables`): a name (shared with components and data
     items), a type (text, number, yes/no, list, object) and a starting value that fits it. There
     are at most 50, and values are at most 10,000 characters as JSON. The page's inspector has a
     Variables section; a variable that handlers set can't be deleted, and renaming one updates
     them. **Containers' own variables wait for modules** (part 5), where they're a module's state.
   - **Address values** (`PageDocument.Params`): a name, a type (text, number, yes/no, date) and a
     default; at most 20. They're read typed as `page.params`, and the page reports `paramsChange`
     when they change while it's open. The inspector has an Address values section.
   - **The actions** (`ComponentCatalog.ActionTypes`, in the catalog with their values):
     - **Control component;**
     - **Refresh data** (a data item the handler can read);
     - **Set variable** (its value checked against the variable's type);
     - **Go to:** a page, with values for its address, or a URL that's https or a path on the
       app, here or in a new tab. On save it's checked against the other pages: the page exists,
       and takes those values (`PageRules.CheckLinks`);
     - **Show notification:** a title and message, neutral, success, warning or error, for 3, 5 or
       10 seconds or until closed (the custom look comes with the Toast in part 3);
     - **Confirm:** a title, a message, and OK and Cancel labels. The handlers after it wait for
       the answer, and stop on Cancel;
     - **Copy to clipboard;**
     - **Download:** a file kept with the page, in File Storage, or at a URL, with a file name.

     An action's values are checked as a method's are: what it needs and doesn't take, its target
     or none, and no method.
   - **The runtime:** an event's handlers run in order, each waiting for the one before (Confirm's
     answer). The Confirm dialog is Gears UI's modal, in the Studio's theme for now, as the
     notifications are.
   - **Tests:** `PageRulesTests.Variables_address_values_and_actions_are_checked` (variables'
     names, types and values; address values; each action, a `javascript:` and a `//` URL refused;
     Go to's links) and `Components_declare_what_others_can_read`. Core 128. `PageDataTests`: a
     save refused for an address value Catalog doesn't take.
   - **Checked in Chrome** (in the app):
     - a success notification;
     - Confirm's Cancel (the next handler didn't run), then OK (it did);
     - TK-42 copied to the clipboard;
     - Refresh data reloading the table;
     - Handbook.pdf downloaded under its name;
     - Go to the same page with `?ticket=7`, which reported `paramsChange`;
     - the builder's Variables and Address values sections.

     There were no console errors (one fixed on the way: `structuredClone` can't copy Vue's
     reactive values, so variables are copied as JSON).
2. **The handler editor,** with Only when, Debounce, and Then and if it fails.
   *Built 2026-11-09, waiting for review:*
   - **The editor** (`HandlerList.vue`, `HandlerEditor.vue`): the inspector's Event handlers
     section, for a component or the page, and a data item's editor for its own. Each handler is a
     line (its event and what it does, with marks for Only when, Debounce and the handlers after
     it). A switch turns it off, and a menu moves it up or down, copies or deletes it. Opened, it
     has:
     - its event, and a footer button for a panel's;
     - its action, and what the action needs: a component or data item (grouped) and its method
       (a step or tab chosen from the container's), a data item, or a variable;
     - Set variable's value, by the variable's type (lists and objects as JSON);
     - Go to: a page, chosen from the project's, with a field for each address value it takes, or a
       URL; and a new tab;
     - the notification's look and how long it stays, Confirm's labels, Download's file (any
       file, not only a PDF).
   - **Off** (`disabled`): kept, but it doesn't run.
   - **Only when** (`when`): **until expressions, it reads one value**, `{{ name.path }}` or
     `{{ !name.path }}`, and holds when that's set (not empty, 0, false or null). The name is
     checked: a component, a data item the handler can read, a variable, or `page`. Step 3's
     expressions take over the same field.
   - **Debounce** (`debounce`, 0 to 10,000 ms), on an event's handler: it waits for quiet and runs
     once, apart from the handlers around it.
   - **Then and If it fails** (`onSuccess`, `onFailure`): handlers after an action, with no event
     of their own, at most 2 deep, and at most 100 handlers in all on a component. Only actions that
     can fail have If it fails (`ActionDefinition.CanFail`): Control component (a save, a refresh, a
     check), Refresh data (when a reader fails), Copy to clipboard, and Confirm (Then on OK, If it
     fails on Cancel; Cancel still stops the handlers after it).
   - **The runtime:** a refresh waits for the item's readers to finish; `validate` fails when the
     value has a problem, and an Editable table's `save` when the save does. Renaming a component,
     data item or variable, and deleting a component, follow handlers at every depth (data items'
     handlers too, now).
   - **Tests:** `PageRulesTests.Handlers_can_be_off_wait_ask_first_and_follow_an_action`. Core 129;
     server page tests 3.
   - **Checked in Chrome** (in the app):
     - Refresh data's Then;
     - `validate`'s If it fails, then its Then once a name was typed;
     - a handler that's off didn't run, and the one after it did;
     - Only when and its opposite;
     - typing three letters gave one debounced notification, after the quiet;
     - Confirm's No ran If it fails and stopped the next handler, and Yes ran Then and the next.

     In the builder, a new handler made in the editor (Go to Ticket with `?ticket=42`, only when
     the name has a value) saved with no issues. There were no console errors.
3. **Expressions:** the reader and checker, the editor with completion and the current value, and
   bindable properties taking them.
   *Built 2026-11-09, waiting for review:*
   - **The language:** names and their values (`.name`, `[ ]`), text in `'` or `"`, numbers, `true`,
     `false`, `null`, lists (`[1, 2]`), `+ - * / %`, comparisons (`==` and `===` alike; a number and
     its text are equal), `&&`, `||`, `??`, `!`, `? :`, and the functions `format`, `date`, `count`,
     `sum`, `join`, `lower`, `upper` and `round`.
     - **Safe by construction:** only own values of plain objects and lists are read (no
       prototypes, `constructor` or functions), and only Gears' functions can be called, by name.
       `=`, `{ }`, `;` and backticks don't read ("it isn't JavaScript").
     - Dividing by 0 gives null; a name that isn't there gives null in the app (the save catches
       it).
   - **What it reads:** components' values (their `state`), the data items the place can read,
     variables, `page.params`, `user` (`name`, `email`) and `app` (`environment`, `theme`).
     `user.groups` waits for app users' groups.
   - **Where it goes:**
     - Bindable properties. Text and Markdown mix them with text (`Save {{ nameInput.value }}`);
       the other kinds (yes/no, numbers, dates, tags) take one expression, converted to the kind
       (a yes/no is whether the value is set).
     - A handler's Only when (one expression, replacing step 2's single value).
     - A handler's values: text, Set variable's value (one expression for a variable that isn't
       text), Go to's URL and address values, method values. A page, a look, a duration, a new tab
       and a file are as they are.
   - **The reader** (`pages/expressions.ts`), one for the builder and the app; it keeps what it has
     read. **The checker** (`PageExpressions.cs`) runs on save: every expression reads, every name
     is there (a container's data item outside the container is "not available here"), the first
     value read of a component or data item is one it has (`ordersTable has no value selected. It
     has …`), page.params' names are the page's address values, functions take their number of
     values. A property that isn't bindable takes none.
   - **Live in the app:** a bound property is worked out when it's read, so it follows what it reads.
     One that reads itself, or fails, has its default (reported once in the console).
   - **The editor** (`ExpressionInput.vue`):
     - typing `{{` closes it;
     - inside, names are completed: components (with their type), data items, variables, page,
       user, app and the functions, then a name's values (a table's `selectedRow` gives its data
       item's fields);
     - the current value shows under it with its type, or what's wrong.

     Bindable text fields are expression fields. The other kinds have an fx switch. A field holding
     an expression takes the inspector's full width.
   - **The canvas** shows expressions worked out with the page as it opens (inputs' and variables'
     starting values, address values' defaults, data items not loaded).
   - **Renaming** a component, data item or variable renames it in expressions, where it's read as
     a name.
   - **Tests:**
     - `PageRulesTests.Expressions_read_and_name_what_is_there` (what reads, what doesn't, names and
       their values, one expression, bindable properties, handlers' values);
     - the handler test's Only when cases updated;
     - Core 130, server page tests 3;
     - the Studio's reader checked in Node (30 cases, renaming).
   - **Checked in Chrome** (in the app):
     - live text as a name was typed;
     - a bound Disabled and Hidden;
     - a notification's title and message;
     - Set variable to `lower(…)`;
     - Only when on `count(…) > 3`;
     - Go to with `?ticket=5` from `count(…)`.

     In the builder:
     - the canvas's values;
     - completion of a variable, a component and its values;
     - the current value under fields;
     - renaming nameInput to fullName, which renamed it in four expressions and saved with no issues.

     A save with a bad expression was refused with the three problems. There were no console
     errors.

##### 3. More components

**Buttons** (the Buttons group, beside Button):
- **Button group:** joined buttons (Tabler's `btn-group`), each with a label, icon, tooltip and
  Disabled; the style, color and size, across or down, and full width. `click` names the button,
  as a footer button does. (Segment control already covers choosing one of several.)
- **Split button:** a main action and a menu of others (Tabler's split dropdown): the main label
  and icon, and the menu's items (a label, icon, Disabled, a danger color, dividers). Events
  `click` and `itemClick` (naming the item).
- **Link:** text that goes somewhere: a page of the app (with values for its address), a URL (in a
  new tab or not), or nowhere, running its `click` handlers. Shown as text or as a button, with an
  icon before or after, and underlined on hover or always.
- **Menu button** (*suggested*): a button that only opens a menu, for a row of actions.
- **Gears UI** gains `TButtonGroup` and `TSplitButton` (`TDropdown` exists).

**Time inputs** (Date Inputs):
- **Time:** a time of day, typed (masked, with AM or PM in 12 hours) or picked from a list at its
  step (1, 5, 15, 30 or 60 minutes); 12 or 24 hours, seconds or not, the earliest and latest, and
  Required. Kept as `HH:mm` (or `HH:mm:ss`), however it's shown.
- **Date and time:** the Single date's calendar with the Time input, **always kept in UTC** (ISO
  8601 with `Z`), and shown and typed in the user's time zone. Some databases keep only UTC
  anyway (MongoDB's dates). A form saving it to a model's date-and-time field sends UTC.
- **Gears UI** gains `TTimeInput` (on IMask, already installed; no other library). A Time property
  kind holds defaults and limits.

**Toast notification:**
- **Shown by an action:** Show notification, from any handler: a title and a message (both can be
  expressions), its look, and how long it stays.
- **Looks:** four presets with their own icon and color: **Neutral, Success, Warning and Error**
  (Gears UI has neutral, success and failed; Warning is added). Or **Custom:** an icon (the icon
  picker), a color (the theme's, or any), the title and the message.
- **How long:** 3, 5 or 10 seconds, or until it's closed. It always has a close button.
- **Where:** a corner, or the middle at the top or bottom, set once for the page.
- **A Toast component too,** in Frames: the same settings kept under a name, so
  several handlers show the same one (`savedToast.show()`, or `show({ message })` with other
  text). Events `show`, `hide` and `click`.
- **Gears UI's** `TToaster` and `useToast` show the app's toasts already (and `duration: 0` keeps
  one open). They gain a position, a custom color and the Warning preset.

**HTML:**
- HTML and CSS, in two code editors, with `{{ }}` values in the HTML.
- **Cleaned before it's drawn,** with DOMPurify (Apache-2.0 or MPL): no scripts, no `on…`
  attributes, no `javascript:` links, no forms, iframes, objects or embeds; images and links only
  https or the app's own. It's checked on save too, so a page doesn't keep what would be dropped.
- **Its CSS stays inside it:** it's drawn in a shadow root, so its styles can't change the rest of
  the page. The theme reaches it through its CSS variables (`--tblr-*`).
- Links in it to the app's pages open in the app.
- **`click`,** with the clicked element's `data-action` (`<button data-action="approve">`), so a
  button in it can run the page's handlers.
- Scripts come with part 6, as a custom component in its own sandbox, not here.

**Iframe:**
- An https address (or a path in the app) and a title (for screen readers), filling its place.
- **Sandboxed:** scripts allowed; forms, popups, downloads and same origin each a switch, off.
  Scripts with same origin let a page from the app's own address leave the sandbox, so the
  inspector warns about that.
- Full screen, camera, microphone and clipboard, each a switch (the `allow` attribute).
- No referrer by default.
- **Many sites refuse to be framed** (`X-Frame-Options`, `frame-ancestors`), and the browser then
  shows nothing; the builder says so when the address never loads.
- Event `load`; methods `reload` and `setUrl`. Messages to and from the framed page (`postMessage`)
  come with part 6.
- **Allowed domains** (an option in the project's Settings, off by default): when it's on, an
  iframe's address must be on the list, checked on save, for teams that want to stop pages
  framing any site.

**Steps:**
1. **Gears UI 0.6.0:** `TButtonGroup`, `TSplitButton`, `TTimeInput`, and the toaster's position and
   color, with their preview pages (published by you before step 2).
   *Built 2026-11-09, waiting for review and publishing:*
   - **`TButtonGroup`** (Elements): `items` (a label and/or icon, a tooltip, Disabled, its own color,
     a `value`); the group's color, style and size; `vertical`; `block`. `click` reports the item and
     its index. Tooltips are Tabler's, on the buttons themselves, so the joined edges stay.
   - **`TSplitButton`** (Overlays): the main label and icon, and TDropdown's items (groups split by
     dividers, icons, Disabled, a color such as error, `onSelect`, `to`, `href`); `disabled`,
     `menuDisabled`, `loading`, `block`. Events `click` (the main action) and `select` (the item).
     TDropdown and it share their menu's items (`internal/DropdownItems.vue`).
   - **`TTimeInput`** (Plugins, on IMask's ranges and AM/PM): typed or picked from a list at `step`
     minutes (none for typing only); `hour12`, `seconds`, `min`, `max` (the list keeps within them;
     a typed time outside shows invalid). The model is always 24-hour `HH:mm` (`HH:mm:ss`); a
     half-typed time goes back to the one it holds when the field is left.
   - **Toasts:**
     - `accent`: any CSS color for the icon and the edge (the custom look);
     - `position`: a corner, or the middle of the top or bottom, per toast or as TToaster's
       `position` for all;
     - `onClick` makes one clickable, and `onClose` runs however it closes;
     - `clear()` closes them all.

     Warning was there already (`color: 'warning'`); the preview shows the four presets.
   - **Preview pages:** Button group, Split button, Time input, and Toast's presets, custom look
     and positions. Version 0.6.0; the README's tables list them.
   - **Checked in Chrome** (the preview site):
     - the button group's clicks and a tooltip;
     - the split button's main action, its menu (off and danger items) and an item chosen;
     - times typed in 24 and 12 hours (`1745` → 17:45, `0230p` → 02:30 PM → 14:30), picked from
       the list, limited to 08:00–18:00, and 07:00 AM shown invalid;
     - toasts' warning and custom looks, `onClose`, `onClick`, and three positions at once;
     - TDropdown unchanged.

     There were no console errors.
2. **Buttons:** Button group, Split button, Link.
   *Built 2026-11-09, waiting for review* (the Studio is on Gears UI 0.6.0):
   - **Button group** (`buttonGroup`): its buttons (the ButtonItems kind: an id, a label and/or an
     icon, a tooltip, off), Disabled (bindable: all of them), style, color, size, across or down,
     and full width. `click` names the button.
   - **Split button** (`splitButton`): the label (bindable) and icon, and the menu (the MenuItems
     kind: an id, a label, an icon, off, the danger color, and lines between items); Disabled,
     style, color, full width. Events `click` and `itemClick` (naming the item); methods `click`,
     `show`, `hide`.
   - **Link** (`link`):
     - its text (bindable);
     - where it goes (the Link kind): nowhere, a page of the app with a field for each address
       value it takes, or a URL (https or a path on the app); here or in a new tab. The URL and
       address values take expressions;
     - an icon before or after;
     - shown as text (underlined on hover or always) or a button, its color, style and alignment;
     - Disabled.

     It's an `<a>` with its address, so a new tab, or a click with Ctrl, ⌘ or Shift, is the
     browser's (its click handlers run beside it). Otherwise its click handlers run and finish,
     then it goes. A URL that isn't https or a path on the app (after its expressions) goes
     nowhere. On save its page is checked against the other pages, as Go to's is.
   - **An event from part of a component:** the event's `source` is now the list property its
     parts are in (`footerButtons`, `buttons`, `items`, was `button`). The handler editor names the
     part: a footer button, a button, a menu item. A menu's lines can't be named.
   - The runtime's `fire` is done when its handlers are, and an Editable table's `save` method now
     reports a failed save to If it fails (it was dropped on the way).
   - **Tests:** `PageRulesTests.Button_groups_split_buttons_and_links_are_checked`; Core 131; server
     page tests 3 (the type list).
   - **Checked in Chrome** (in the app):
     - the group's Approve and Reject handlers (Hold, with none, did nothing);
     - the split button's main click, its menu (a line, Discard in the danger color) and Discard's
       item click;
     - Help's https address in a new tab (`noopener noreferrer`);
     - a link going nowhere ran its handler and stayed;
     - `Ticket {{ count(nameInput.value) }}` read "Ticket 3", went to `Ticket?ticket=3` after its
       handler's notification;
     - a `javascript:` URL from an expression had no address.

     In the builder:
     - the canvas;
     - the buttons and menu editors (adding a button);
     - the handler editor's Button choice;
     - the Link editor with Ticket's `?ticket=` field.

     A save naming a button that isn't there was refused. There were no console errors.
3. **Time** and **Date and time** inputs.
   *Built 2026-11-09, waiting for review:*
   - **Time** (`timeInput`, Date Inputs, 3 × 9):
     - the default time (the new Time kind: `HH:mm` or `HH:mm:ss`, 24-hour, bindable);
     - Hours: Auto (the browser's way), 24-hour or 12-hour; Seconds;
     - the list of times (none, or every 1, 5, 15, 30 or 60 minutes);
     - Earliest and Latest, Required, and the usual label, placeholder, help, Disabled, hidden and margin.

     Typed (masked, AM or PM in 12 hours) or picked from the clock button's list, which runs from
     the earliest to the latest. It's kept as `HH:mm` (or with seconds) however it shows. A time
     outside them reads "17:00 or earlier." once it's checked. Set value takes `9:30` and keeps
     `09:30`.
   - **Date and time** (`dateTimeInput`, 6 × 9): the Single date's calendar beside the Time input.
     - **Kept in UTC:** `YYYY-MM-DDTHH:mm:ssZ` (the new DateTime kind), and shown and typed in the
       user's time zone (named in its tooltip).
     - **Settings:** the date's format, week start and week numbers; the Time's hours, seconds and
       list; and Earliest and Latest (moments in UTC). The calendar stops at their days, and the
       time list at their times on those days. There's no inline calendar.
     - **Without a time, or a date:** a date with no time is its midnight, and a time waits for its
       date.
     - **Set value** (and a bound default) takes anything a date reads, such as `2026-12-25 10:00`
       (the user's time), and keeps it in UTC.
   - In the inspector, a Time property is the Time input; a DateTime property is the date and time
     (in the builder's time zone, full width), with its UTC value under it.
   - `date(value, style)` now also reads a time alone (`date(start.value, "time")`: 9:30 AM).
   - **Tests:** `PageRulesTests.Times_and_dates_and_times_are_checked`; Core 132; the server's type
     list.
   - **Checked in Chrome** (the app in New York's time zone):
     - **The time:** the default 09:30; the list (19 times from 08:00 to 17:00, 09:30 marked);
       picking 10:00; typing 18:45 read "17:00 or earlier." once left.
     - **12 hours with seconds:** `07:30:15 PM` kept `19:30:15`.
     - **The date and time:** `2026-11-09T14:30:00Z` showed 2026-11-09 09:30.
       - Typing 08:15 kept `13:15:00Z`.
       - Choosing Nov 1 (the day the clocks change, and the earliest's day) kept
         `2026-11-01T13:15:00Z`, and its list started at 08:00.
       - Set value with `2026-12-25 10:00` kept `2026-12-25T15:00:00Z`.
     - **In the builder:** the canvas, and the inspector's Default and Earliest with their UTC
       values.
     - A save with `9:30` or a date and time without `Z` was refused. There were no console errors.
4. **Toast:** the action and the component.
   *Built 2026-11-10, waiting for review:*
   - **Show notification's Custom look:** its own icon (the icon picker) and color (the theme's, or
     #rrggbb), as Gears UI's `accent` (the icon and the edge). Only a custom notification has an
     icon and color; they're checked on save.
   - **Where (the page's Notifications):** a corner, or the middle of the top or bottom; bottom
     right by default. Show notification's and the toasts' notifications show there.
   - **Toast** (`toast`, Frames): a title and a message (both bindable), the look (a preset or
     Custom's icon and color), and how long it stays (3, 5 or 10 seconds, or until closed).
     - **Methods:** `show` (with an optional title or message instead of its own; showing it again
       replaces it) and `hide`.
     - **Events:** `show`; `hide`, however it closes; and `click` (a click handler makes it
       clickable).
     - **State:** `open`, for expressions.
     - **In the builder:** among the frames. While it's selected, the canvas shows it where the
       page's notifications go.
   - **Tests:** `PageRulesTests.Toasts_and_notifications_are_checked`; Core 133; the server's type
     list.
   - **Checked in Chrome** (the page's notifications at the top middle):
     - `savedToast.show()` showed "Saved Ada" (its title's expression) with its rocket icon and
       #ae3ec9 edge, and `open` was true;
     - `show({ message })` replaced it with "3 letters", without a hide;
     - clicking it ran its click handler;
     - `hide()`, and its close button, each ran its hide handler, and `open` went back to false;
     - Show notification's Custom look (a star, Success's color);
     - the builder's preview at the top middle, the Toast's inspector, and the handler editor's Icon
       and Color for Custom;
     - a save with an icon on a Success notification, or a toast staying 7 seconds, was refused.

     There were no console errors.
5. **HTML** and **Iframe**.
   *Built 2026-11-10, waiting for review* (Gears UI 0.6.1 to publish, below):
   - **HTML** (`html`, Presentation, 6 × 12): its HTML (the new Html kind, with `{{ }}` values) and
     CSS (the Css kind), each in a code editor in the inspector; Scroll; hidden and margin.
     - **Values go in escaped:** `{{ nameInput.value }}` holding `<img onerror=…>` shows as text.
     - **Cleaned before it's drawn** (DOMPurify 3.4.15, now a direct dependency):
       - no `<script>`, `<style>`, forms and their fields, frames, objects or embeds;
       - no `on…` attributes;
       - addresses are https, a path on the app, `#…` or `mailto:` (no `javascript:` or `data:`,
         even from an expression);
       - its CSS loses `@import`, scripts and other `url()`s.
     - **Checked on save** (`PageRules.HtmlProblem`, `CssProblem`), so a page doesn't keep what
       would be dropped. An address from an expression is checked when it's drawn.
     - **A shadow root keeps its CSS inside it.** The page's own style sheets are copied in once (so
       Tabler's classes work), with Tabler's `:host` defaults turned off so the app's theme (its
       colors, light or dark) carries through.
     - **Links:** a link to a path on the app opens in the app (Go to's URLs too now); others are the
       browser's.
     - **`click`:** a handler can name the `data-action` it listens to (any name), or none for every
       click (`source` is `data-action`).
   - **Iframe** (`iframe`, Presentation, 6 × 30):
     - its address (https or a path on the app, bindable) and title (for screen readers);
     - sandboxed with scripts: forms, popups, downloads and same origin each a switch, off;
     - full screen, camera, microphone and clipboard (the `allow` attribute);
     - the referrer: none (the default), the app's site, or the browser's default;
     - a border.

     Event `load`; methods `reload` and `setUrl`, with show and hide. The inspector warns when same
     origin is on with an address on the app's own site (or one from an expression). In the builder,
     an address that hasn't loaded in 10 seconds says many sites refuse to be framed.
   - **Allowed sites for iframes** (Settings › Options, Owners; `FrameDomains` in
     `.gears/application.json`, promoted with the project's files; off by default):
     - when it's on, a page's iframes show only those domains or the sites under them, or paths on
       the app;
     - a page breaking it is refused on save, and so is turning it on while a page breaks it;
     - an iframe's site can't come from an expression then.
   - **Gears UI 0.6.1** (to publish): Monaco's CSS, HTML and TypeScript language services get their
     own workers. The editor's worker can't answer them, so an HTML or CSS editor threw "Missing
     requestHandler" errors. With 0.6.0 the editors work, but those errors show in the console until
     the Studio is on 0.6.1.
   - **Tests:** `PageRulesTests.Html_and_iframes_are_checked`; Core 134; the server's type list.
   - **Checked in Chrome** (the HTML and editors with the local Gears UI 0.6.1):
     - **The HTML:**
       - its CSS colored its heading but not the page's;
       - Tabler's `btn-primary` worked inside, in the dark theme;
       - a name holding `<img src=x onerror=…>` showed as text, with no image;
       - `javascript:alert(1)` from an expression left the link without an address;
       - Approve ran its handler and the any-click handler, and Other only the any-click one;
       - its link to the Toasts page opened in the app.
     - **The iframe:**
       - the attributes `sandbox="allow-scripts allow-forms"`, `allow="fullscreen; clipboard-write"`
         and `referrerpolicy=no-referrer`;
       - `load` fired, and again after `reload()` and `setUrl()`.
     - **Allowed sites:** saving a page with an evil.io iframe was refused, and www.example.com was
       saved. The settings page showed the switch and the sites.
     - **In the builder:** the canvas, the two code editors, and the same-origin warning.

     The only console errors came from the framed app page, which can't load its scripts in the
     sandbox without same origin (as expected).

##### 4. Repeating sections: List view and Grid view

Two components in the Containers group, sharing their workings:
- **Their data:** a data item they can see.
- **Their template:** the first section is built freely, as a container's body (a grid or a
  stack), from any components. The builder shows it with the first row's values, and a few more
  repetitions faded below so the spacing shows.
- **Each repetition has its row:** `item` (the row) and `index`, read by its components'
  expressions (`{{ item.Subject }}`). Bindable properties also get a "From the row" choice, so a
  field can be picked without typing.
- **List view:** one under another, with dividers or gaps, and the selected one shaded.
- **Grid view:** cards in 1 to 6 columns, or as many as fit at a width; fewer on a phone.
- **Narrowing the list:**
  - its own filter, ANDed with the data item's, its values from the page;
  - a search box (the data's text fields, on the server);
  - filters for the app's user: fields chosen in the inspector, shown as a bar of choices above;
  - sort choices.
- **Paging:** pages, Load more, or loading as it scrolls; rows per page; an empty state.
- **Handlers inside a repetition know its row:** a button's `click` in the third card has the third
  row as `item`, so "Open" can show a side panel with it.
- **Events:** `itemClick`, `load`, `error`, `pageChange`, `search`. **Methods:** `refresh`,
  `setPage`, `selectItem`, `setSearch`, `clearFilters`. **Values:** `selectedItem`, `items`, `page`,
  `total`.
- **For showing, not editing:** a repetition holds components that show data, and buttons and
  links. Inputs aren't allowed in the template (checked on save). A row is changed through a form:
  a button in the repetition opens a panel with a Form (part 5) loaded with `item.Id`. Lists
  inside lists come later.

**Steps:**
1. **List view:** the template, the repetitions and their row, paging and search.
   *Built 2026-11-10, waiting for review:*
   - **List view** (`listView`, Containers, 6 × 48):
     - its data (a data item; rows per page is a page);
     - a header and title, a border, Expand to fit, hidden;
     - between rows (a line, a gap or nothing) and row padding;
     - Select on click; Search (with its placeholder); the empty state.

     Its template is its body (a grid or a stack, as a container's).
   - **Each repetition has its row.** It draws copies of the template's components (and what's
     inside them) carrying the row (`pages/rows.ts`). To the runtime they're those components (their
     ids, properties and handlers), and expressions read `item` and `index` from them. So a button's
     click in the third row has the third row as `item`. The list's own handlers have the clicked row
     too (`itemClick`).
   - **Search** is a filter over the rows' text fields (Contains, any of them), with the data's own,
     run on the server. Pages use the pager. The selected row is shaded. A click on a button or
     link in a row is the button's (it selects the row, without itemClick).
   - **Events:** `itemClick`, `load`, `error`, `pageChange`, `search`. **Methods:** `refresh`,
     `setPage`, `selectItem`, `clearSelection`, `setSearch`, `clearFilters` (Clear search), show
     and hide. **Values:** `selectedItem`, `items`, `page`, `total`.
   - **Checked on save:**
     - `item` and `index` only in a list's template and its own handlers (`ExpressionScope.Row`), and
       they're kept names;
     - no inputs in a template (a row is changed through a form);
     - no lists inside lists yet.
   - **In the builder:**
     - the template is marked "Template · row 1" and shows the data's first row (from
       Development);
     - the next two rows are faded below it;
     - completion offers `item` and `index`, and `item.` the data item's fields.
   - **Tests:** `PageRulesTests.List_views_show_their_rows_through_a_template`; Core 135; the
     server's type list.
   - **Checked in Chrome** (60 products, 10 a page):
     - each row's text read its `item` and `index`;
     - clicking the third row selected it, and its itemClick set a variable to "Product 03 at 2";
     - the first row's button notified "Open Product 01";
     - `setPage(2)` showed products 12–21, and `selectItem(1)` selected Product 13;
     - the pager went back to page 1;
     - searching "edited" left one row (total 1);
     - `page`, `total`, `items` and `selectedItem` were read by an expression.

     In the builder: the template with row 1, rows 2 and 3 faded, and `item.`'s fields in
     completion. A save with an input in the template, or `item` outside one, was refused. There
     were no console errors.
2. **Grid view,** filters for the app's user, Load more and loading as it scrolls.
   *Built 2026-11-10, waiting for review* (the Studio is on Gears UI 0.6.1, which brings the HTML and
   CSS editors' workers):
   - **Grid view** (`gridView`, Containers, 12 × 48): the List view's workings (one definition,
     `ComponentCatalog.Repeating`, and one runtime component), as cards:
     - 1 to 6 columns, or as many as fit at a card width (one on a phone);
     - the gap, a card border and card padding;
     - the selected card shaded and outlined.
   - **Both views gain:**
     - **Filters** (the new Fields kind): fields the app's user filters by, in a bar above.
       - Each is a choice of that field's values: the server groups the rows (with the data's own
         filter), the most common first, at most 100.
       - A relation's key shows its record's name, yes/no as Yes and No, and "(none)" for rows
         without one.
       - The choice is ANDed with the search and the data's filter.
     - **Sort choices:** fields the user sorts by, either way. Until they choose, it's the data's own
       order.
     - **Paging:**
       - Pages (the pager);
       - Load more (a button with how many are shown of how many);
       - As it scrolls (more as the end comes into view, in its own scroll or the page's when it
         expands to fit).

       `setPage(n)` in the last two loads the first n pages.
     - `clearFilters` (Clear filters) clears the search and the user's filters. `search` also
       reports a filter's change; `pageChange` reports more loaded.
     - **On save:** the fields chosen are checked against the data's model (`PageDataService`): "Colour
       isn't in Product. Remove it from Filters."
   - **In the builder:**
     - the Filters and Sort choices pick from the data item's fields (`FieldsField`);
     - the canvas shows the bar (search, a chip per filter, Sort) and the paging below;
     - a Grid view's template is its first card, with the next two faded beside it.
   - **Tests:** `PageRulesTests.List_views_show_their_rows_through_a_template` (Grid view, fields,
     paging); Core 135; the server's type list.
   - **Checked in Chrome** (60 products, 10 a page):
     - the grid in 3 columns, 1 on a phone;
     - Load more gave 20 cards (`page` 2), reporting pageChange;
     - the Category filter offered Coffee, Mugs, Snacks, Tea and (none); Coffee left 15 rows and
       reported search;
     - In stock offered Yes and No;
     - Price ↓ put the dearest coffee first;
     - `clearFilters()` went back to 60;
     - a list loading as it scrolls went from 10 to 20 to 30 rows.

     In the builder: the cards, the bar and paging notes, and the Filters picker. A save with a field
     that isn't in the model was refused. There were no console errors.

##### 5. Forms and modules

**The Form** (a container, in a new Forms group): its inputs edit one record of a model.
- **Its data:** a data item on a model of the Project Database. A saved query and External Data
  Sources can't be saved to, as with the Editable table.
- **Mode:** Create, Edit, or View (read only). Edit and View load the record whose Id comes from a
  value: a table's selected row, an address value, a variable.
- **Fields:** each input in the form gets a **Field** setting, one of the model's properties.
  Choosing it sets the input from the property: its kind (text, number, date, yes/no, a dataset's
  select, a relation's select of the related model's records), label, Required, and the model's
  rules (max length, min, max).
- **Generate fields** fills the form's body from the model, one input per property.
- **Saving:** through the app's API, as the Editable table, with its conflict check (`Version`). A
  footer with Submit and Reset (or Cancel), labels changeable; or buttons call `submit`.
- **Validation:** each input's rules and the model's. The server's errors show on their fields.
- **Events:** `submit`, `success` (with the saved record), `error`, `reset`, `change`, `load`.
  **Methods:** `submit`, `reset`, `clear`, `load(id)`, `setMode`, `validate`. **Values:** `values`,
  `record`, `dirty`, `valid`, `mode`.
- **After a save,** the data items on the model refresh (a setting, on by default).

**Modules (the Module Builder):**
- **A module** is a container's contents with its data and variables, kept as
  `.gears/modules/<name>.json` (committed and promoted as pages are).
- **Made from a container or panel:** its menu has Save as module. The container is replaced by a
  **Module** component that shows it.
- **Inputs:** a module declares its inputs (name, type, default, Required: `customerId`). Its data
  items' filters and its components' expressions read them. On a page, the Module component's
  inspector sets each one: fixed, a component's value or an expression.
- **Values and events out** (*suggested*): a module can offer values (`customerSummary1.selectedOrder`)
  and report events for the page's handlers (`orderOpened`), so it acts as one component.
- **Names inside are its own,** read from the page as `customerSummary1.ordersTable`, so two copies
  on a page don't clash.
- **Changing a module changes every page it's on.** Detach copies it onto the page, no longer
  following.
- **The Module Builder** (App Builder › Module Builder): the Page Builder's canvas, inspector and
  outline on a module, with its inputs, and a preview with values for them.
- **The Modules tab** in the Page Builder (a stub today) lists the modules, to place as components
  are.

**Forms made from each model:**
- **When a model is created,** Gears makes two modules in a Generated group of the Modules tab:
  **`<Model> form`** (Create and Edit, every field but Id and keys, relations as selects) and
  **`<Model> details`** (the same form in View mode). Each has a `recordId` input.
- **While untouched, they follow the model:** a field added, removed or renamed changes them when
  the model is saved. Once someone edits one, it's theirs: it stops following, and the Module
  Builder lists the model's fields it lacks, with Add them.
- **Deleting a model** deletes its untouched forms. Edited ones stay, marked ("Ticket is gone").
- **An option** in the project's Settings, Make forms for models, on by default in projects that
  have an Application. Turning it on makes the forms for the existing models once.

**Steps:**
1. **The Form,** with its Field settings, modes, saving and validation.
   *Built 2026-11-10, waiting for review:*
   - **Form** (`form`, the new Forms group, 6 × 48), a container (its body a grid or a stack):
     - its data (a data item on a model of the Project Database, checked on save as the Editable
       table's; the data editor hides rows per page, filter and sort for it);
     - Mode (Create, Edit, View);
     - Record (bindable: `{{ productsTable.selectedRow.Id ?? "" }}`, loaded again when it changes);
     - a header and title;
     - a footer with Submit and Reset (labels changeable; an empty Reset label hides it);
     - Refresh after saving and Clear after creating (both on).
   - **Field** (the FormField kind) on every input (`ComponentCatalog.WithFormFields`), first in
     Content. In a form it names the model's property the input edits:
     - **Required and the model's rules** (a maximum length, a number or date that reads) apply to it.
     - **A relation (or dataset) as a select** offers the related records by name (the choices
       endpoint, once per field).
     - **Its label** follows the field until it's given one.
     - **In View mode,** and while loading or saving, it can't be changed.

     The inspector offers the form's model's fields (those other inputs edit marked), labels the
     input after the field chosen, and notes a field its kind doesn't fit ("Released is date: a
     single date fits it").
   - **Generate fields** (the form's inspector): an input for each field no input edits yet:
     - text a Text input, numbers a Number input, yes/no a Checkbox, dates theirs, and a relation a
       Select;
     - named after their fields (`inStockInput`, `supplierInput`) and labelled after them, one under
       another.
   - **Saving** through the app, as the Editable table:
     - creating inserts;
     - editing reads the record again, refuses it if its Version changed since it loaded ("Someone
       else changed this record…"), and updates it whole.
     - The app's own errors show on their fields.
     - After a save the data items on its model load again.
   - **Events:** `submit` (before saving), `success`, `error`, `reset`, `change`, `load`.
     **Methods:** `submit` (fails when it doesn't save), `reset`, `clear`, `load(id)`, `setMode`,
     `validate`, show and hide. **Values:** `values` and `record` (by the model's field names),
     `dirty`, `valid`, `mode`.
   - **Checked on save:**
     - a Field only on an input in a form, each field once per form, none that isn't in the model,
       and not Id;
     - no form inside another.
   - **Tests:** `PageRulesTests.Forms_edit_a_record_with_their_inputs_fields`; Core 136; the server's
     type list.
   - **Checked in Chrome** (Products, on the app):
     - choosing a table row loaded it into an Edit form;
     - changing the price made it dirty, and Reset put it back;
     - an empty Name (required by the model) showed "Required." and "Some fields need attention.";
     - a new name saved, its success handler read `editForm.record.Name`, and the table showed it;
     - a change made elsewhere meanwhile was refused as a conflict;
     - a Create form inserted a product and cleared;
     - `setMode('view')` locked the inputs and hid the footer;
     - a relation's select offered the suppliers by name, with the record's chosen.

     In the builder: Generate fields made six inputs, and the Field setting listed the model's
     fields. A save with a field that isn't in the model, or a Field outside a form, was refused.
     There were no console errors.
2. **Modules:** Save as module, the Module component, inputs, the Module Builder and the Modules
   tab.
   *Built 2026-11-10, waiting for review:*
   - **A module** (`ModuleDocument`, `.gears/modules/<name>.json`, committed and promoted as pages are)
     holds:
     - its components on its own grid;
     - its data items and variables;
     - a description;
     - the width and height it's placed at.

     **Its inputs are variables marked `input`** (and `required`). Its expressions and its data items'
     filters read them by name, and its handlers can't set them.
   - **Checking:** `ModuleRules.Validate` checks it as a page (the page rules on its components, data,
     variables and expressions), and its name, size and inputs. No module inside a module yet.
     `ModuleService` lists, saves, renames and deletes:
     - renaming renames it on the pages that place it, in the same commit;
     - one a page places can't be deleted ("Product card is on Modules. Take it off (or detach it)
       there first.").
   - **The Module component** (`module`, Containers): the module, and each input's value (the
     ModuleInputs kind: fixed, or an expression where the component is). On save the page is checked
     against the modules (`PageRules.CheckModules`): the module is there, it gives only its inputs,
     and it gives the required ones.
   - **In the app**, a Module component runs its module with a runtime of its own (`PageModule`):
     - its names are its own, so two copies on a page don't clash;
     - its inputs follow the component's values (defaults when empty);
     - its data items are read by the module's name (`PageDataRequest.Module`);
     - the page reads into it (`card1.detailTable.total`).
   - **The Module Builder** (App Builder › Module Builder) is the Page Builder on a module:
     - the inspector has Data, Variables, Inputs (with Required) and Module (description, width,
       height), and no address values or page events;
     - the Components tab has no frames or modules;
     - expressions preview the inputs' defaults.
   - **The Page Builder:**
     - the Modules tab lists the modules (description, size, inputs) to Add, or to open in the Module
       Builder;
     - a placed module shows its components (its tables reading its data);
     - the inspector chooses the module (taking its size) and gives each input a value.
     - A container's menu has **Save as module…**: its contents, its data items and those outside it
       that they read, and the page's variables they use become a module, saved straight away, and a
       Module component takes its place.
     - A Module component's menu has **Detach**: a container with a copy of the module (new ids), its
       variables and inputs becoming the page's (an input with its fixed value). It's refused while
       one of its names is taken on the page.
   - **Not yet:** values and events out of a module (the page reads into it instead); a module inside
     a module.
   - **Tests:** `PageRulesTests.Modules_are_checked_as_pages_and_placed_with_their_inputs`; Core 137;
     the server's type list.
   - **Checked in Chrome:**
     - a module with two inputs saved, and one whose handler set an input was refused;
     - a page placing it twice: choosing a product filtered both copies' tables to it (an input in
       their data item's filter), and the page read `card1.detailTable.total` = 1;
     - counting twice in card1 left card2 at 0;
     - renaming the module renamed it on the page;
     - deleting it while placed was refused;
     - a page with an unknown module, a missing required input or an unknown input was refused.

     In the builders: the Modules tab, the canvas preview, the inputs in the inspector, Detach (a
     container with the module's components), Save as module (a box with its data item and variable
     became "Saved box", 6 × 30, and a Module component), and the Module Builder (Inputs and Module
     sections, no address values or frames). There were no console errors.
3. **Forms made from each model.**
   *Built 2026-11-11, waiting for review:*
   - **`<Model> form` and `<Model> details`** (`ModelForms`), modules with a `recordId` input:
     - a Form on the model, with an input for each field but Id (and lists), in the model's order;
     - each input labelled after its field (or its property's label), and fitting it:
       - long text in a text area;
       - decimals as formatted numbers with their scale's decimals;
       - dates and times in theirs;
       - a relation (or dataset) as a select of its key.
     - **The form is in Edit mode, with Record `{{ recordId }}`.** An empty `recordId` creates: a form
       editing with no record loaded now creates one, then edits it. The details are in View mode.
     - They're marked `generated` (the model, the kind), and listed in the Modules tab under Made from
       models.
   - **On every model save** (`ModelService.RunSaveAsync`, in the same commit, and reset with it on
     failure), untouched forms follow their model:
     - fields added, removed and renamed;
     - the model renamed: they're renamed, and so are the pages placing them;
     - the model deleted: they go, unless a page places them (then they're marked as gone).

     Models added in the save get theirs, so a form someone deleted isn't brought back.
   - **Once someone saves a change in the Module Builder, it's theirs** (`edited`): it no longer
     follows the model.
     - The Module Builder says so, and lists the model's fields it lacks, with **Add them** (on its
       form).
     - An untouched one says it follows the model until it's changed.
     - One whose model is gone says "Ticket is gone".
   - **Settings › Options › Make forms for models** (`MakeForms` in `.gears/application.json`; unset,
     on when the project has an Application). Turning it on makes the forms for the models there
     are, in one commit.
   - **A save in a module refreshes the page's data on its model too:** a module's runtime passes it
     on.
   - **Tests:** `ModelFormsTests` (2: what's made, and following, editing, renaming and deleting);
     Core 139.
   - **Checked** (the check project, through the API and in Chrome):
     - **The setting:** turning it on made forms for Note, Product and Supplier, with no issues.
     - **A real model save:** adding a field to Product built in 25 s; the untouched Product form
       gained the field, and the edited Product details didn't.
     - **The Module Builder** listed the new field for Product details with Add them, and said Product
       form follows its model.
     - **On a page:** Product form with `recordId` from a table's selected row. With no row it created
       a product (Price typed as 4.5), and the page's table went from 66 to 67. Choosing a row loaded
       it.
     - **The Modules tab** grouped them under Made from models, the edited one marked.
     - **Settings** showed the switch on.

     There were no console errors.

##### 6. Scripts (JavaScript)

The last part of phase 2, for what expressions can't do: reshaping rows for a chart, a calculation
over rows, several steps in one handler.

**Where scripts run.** Never in the page itself, and not on the server for now:
- **A sandbox for each page:** a hidden iframe with `sandbox="allow-scripts"` and no
  `allow-same-origin`, so it has no origin: no cookies, no storage, nothing of the app or its
  session. Its Content Security Policy blocks every request (`default-src 'none'`).
- **The script runs in a Worker inside it,** so a loop can't freeze the page, and is stopped after
  a time limit (5 seconds by default, an option in the project's Settings, up to 30).
- **It talks to the page only by messages,** through a small API: read values
  (`ordersTable.selectedRow`), call a component's methods, set variables, refresh or read a data
  item, show a notification, go to a page. The page checks each call: the component exists, and
  the method is one of its type's.
- **Data still comes through the server,** with the user's rights. A script can refresh or read a
  data item, never send its own query or reach a database, so it can do nothing the user couldn't
  do with handlers.
- **Values are copied** in and out, never shared.

**What uses it:**
- **Run script,** an action in handlers. It can wait (`await`), and its result is there for Then.
- **Transformers:** a script on a data item that reshapes the rows a component gets.
- **Custom components** (later): HTML, CSS and a script in their own sandboxed iframe, with inputs
  and events, as Retool's custom component.

**Writing them:** the Code editor (Monaco) with hints for the API and the page's names.
`console.log` goes to a panel in the builder's preview. Scripts are saved with the page, in git,
by Builders. An Owner can turn scripts off for a project (Settings, on by default).

**Steps:**
1. **The sandbox and its API,** and Run script.
   *Built 2026-11-11, waiting for review:*
   - **Run script** (`runScript`, an action that can fail): its script (the body of an async
     function, at most 20,000 characters; `{{ }}` in it is the script's own) and **Result in**, a
     variable its return value goes in before Then runs. It fails when it throws, when a call it
     makes is refused, or at the time limit, so If it fails runs.
   - **The sandbox** (`runtime/page/sandbox.ts`), one per page (and per module on it), made the first
     time a script runs and gone when the page closes:
     - a hidden iframe with `sandbox="allow-scripts"` and no same origin;
     - its CSP is `default-src 'none'; script-src 'unsafe-inline'; worker-src blob:`, so no requests
       and no eval;
     - each run is a Worker it makes, stopped at the time limit;
     - messages only, with values copied as plain data both ways.
   - **`gears`, each call checked by the page:**
     - `get(path)`: as an expression reads it;
     - `call(component, method, params)`: the component exists and the method is its type's; a data
       item's is refresh;
     - `set(variable, value)`: not an input;
     - `refresh(item)` and `read(item, { skip, take })`: the data items it can read, through the
       server as its components read them, at most 1,000 rows;
     - `notify(title, message, look)` and `goTo(page, values)`.

     `console` goes to the browser's console, named by the script's component. In a List or Grid
     view, `item` and `index` are the row.
   - **Settings › Options › Scripts:** on by default; Owners turn it off, and set a time limit of 1 to
     30 seconds (5). Off, Run script doesn't run, and pages or modules with one can't be saved.
   - **The handler editor:** Monaco (JavaScript), with hints for `gears` and the page's names, and the
     variable for the result.
   - **Tests:** `PageRulesTests.Run_script_handlers_are_checked`; Core 140.
   - **Checked in Chrome** (a 2-second limit):
     - a sum over the 67 products went into `total`, and its Then read it;
     - inside, fetch, `document`, eval and importScripts were blocked, and a WebSocket never opened;
     - `while (true) {}` was stopped at 2 seconds (If it fails ran) while the page kept answering;
     - calling a component that isn't there was refused ("There's no component or data item
       nobody.");
     - `call('productsTable', 'setPage', { page: 2 })` and `get('productsTable.page')` gave 2;
     - a script on a list row's button read its `item` and `index`;
     - with scripts off, the page couldn't be saved and its script didn't run.

     There were no console errors.
2. **Transformers,** and the preview's panel.
   *Built 2026-11-11, waiting for review:*
   - **A data item's transformer** (`DataItem.Transform`, at most 20,000 characters; a script for
     the Scripts setting):
     - JavaScript in the page's sandbox, given `rows` (what a component read, each an object by
       field: a page of rows, a chart's groups, a card's totals), returning the rows it gets;
     - it may read values (`gears.get`) and log; anything else is refused while data loads;
     - columns come from the returned rows (their types as read, or by their values), and the total
       stays the data's;
     - it runs per read (`pageData.readRows`): tables, List and Grid views, image grids, charts and
       cards;
     - filter choices and a script's `gears.read` get the rows as they are.
   - **When it goes wrong,** the component shows why:
     - not rows ("dear's transformer must return rows: a list of objects…");
     - it threw, or ran past the limit ("…'s transformer failed: …");
     - scripts are off.
   - **In the builder:**
     - the data item editor has a Transformer (Monaco, JavaScript);
     - the canvas runs transformers in a sandbox of the builder's, with the project's time limit;
     - a **Console** panel under the canvas shows their `console` output, rows in and out, and
       failures (opening on one); it can be cleared.
   - **Tests:** `PageRulesTests.Run_script_handlers_are_checked` (transformers too); Core 140.
   - **Checked in Chrome:**
     - a transformer reading `least` (20) kept 8 of a page's 10 products, uppercased with a Doubled
       column, in the app and on the canvas;
     - a card's count went through one (6,700);
     - one returning 5, and one setting a variable, showed their reasons;
     - the Console listed "rows in 10", "10 rows in, 8 out." and the two failures;
     - with scripts off, the table said so.

     There were no console errors.
3. **Custom components** (later).

##### Revisions (2026-11-11)

- **Names:** Schema is **Schema Builder**; Model Builder is shown as **Models**.
- **The canvas:** the page's grid (and the drop highlight) fills the page sheet, as do split
  panels'.
- **Modals and side panels:**
  - an Extra large size (1140 px);
  - on the canvas, drag the panel's edge to set a custom width (200 to 2,000 px; a modal grows on
    both sides). Releasing outside the panel no longer closes it.
- **The app's modal** no longer has a horizontal scrollbar: panel bodies, modules and List views
  hide the grid's 4 px overhang.
- **Width at 12, pressing +, gave 11:** the + button is disabled at its maximum, so the click fell
  to the wrapping `<label>`, which passes it to its first control: the − button. The inspector's
  Column, Width, Row and Height labels now name their input (`for`).
- **Date pickers in a modal:** the calendar opened under the modal (z-index 1000). It's now above
  modals (1090, in the Studio's main.css).
- **`item` and `index`** are known names in the expression fields of components in a List or Grid
  view's template (the false "no component… named item").
- **Choices** with more than three options, or long labels (Paging), are a dropdown rather than a
  segmented control.
- **Checked in Chrome:** each of the above; there were no console errors. Core 140 and Server 29
  tests pass.

##### Decided (2026-11-08)

- **The name:** data item.
- **One definition, each component reading its own page, sort or totals,** not one shared fetch.
- **The server reads data by page and name** (it closes reading any model).
- **No conversion:** Helpdesk's one page (Dashboard) was for testing components, and is deleted.
- **Toasts:** Neutral, Success, Warning and Error presets, or Custom; the action and a Toast
  component.
- **Date and time are always kept in UTC.**
- **List and Grid views show data;** a row is edited through a custom form.
- **Options for the rest:** forms made for models (on with an Application, existing models
  included), the scripts' time limit and an Owner's switch for them, and allowed iframe domains,
  each in the project's Settings.

#### Model Builder tools (planned 2026-11-11)

The Model Builder (shown as Models, under Schema Builder) gets a File kind, a Form tab for each
property, and models parsed from CSV, XLSX, JSON, YAML and DBML. Each step pauses for review.

##### Decided (2026-11-11)

- **A File property's file lives in the environment's File Storage.** The record keeps a small
  JSON value: the stored file's id, name, size and type. In the spec it's a string marked
  `[DataType(DataType.Upload)]`, so the generated code needs no new types.
- **The Form tab's settings are defaults, and its validations are checked by the server too:**
  - **Validations** are DataAnnotations in the spec: `[Required]`, `[MinLength]`/`[MaxLength]`,
    `[Range]`, `[RegularExpression]` (with its message), `[EmailAddress]`, `[Phone]` and `[Url]`.
    Forms check them as they're filled in. The generated API checking them is a step in
    Ternary.Data.Api (below).
  - **Display options** (input kind, placeholder, help text, mask, number format and decimals,
    hidden on forms) aren't C# attributes, so they're kept beside the spec in
    `.gears/model-forms.json`, by model and property, following renames.
  - Generated forms (`<Model> form`, `<Model> details`) follow both. An input bound to the field
    in a hand-built form starts with them; anything set on the input itself wins.
- **Parsing can make several models, with relations.** A review dialog lists each model found,
  with its properties and inferred types. You can untick, rename and change types before they're
  added to the draft. Nothing is saved until the draft is.
- **Parsers live in Gears Core** (`Modeling/Import`), next to CsvPreview and XlsxPreview. Phase 7's
  "CSV and spreadsheet → model" is done here. The rows aren't imported (that stays Phase 7).

##### Steps

1. **The File kind, and the fix.**
   - **Fix:** the Text kind's length field has "chars" against its right edge; give it room.
   - **The File kind** in the kind list (Values). Its choice is the file types it takes: Any,
     Images, Documents (PDF, Office), or a custom list of extensions. Its inspector adds a largest
     size (MB).
   - **The spec:** `[DataType(DataType.Upload)]` on a string. Accepted types and the size limit
     go in the Form settings (step 2); until then they're kept with the property in
     `.gears/model-forms.json`.
   - **A File input component** (Forms): upload by picking or dropping a file. It shows the
     current file's name, size and type, with replace, remove and download. Files are uploaded to
     File Storage (Editor, as File Storage's upload is), tagged with the model and property. The
     value is the JSON above.
   - **Generated forms** use the File input for File properties. Tables, List views and details
     show the file's name as a download link.
   - **Tests:** ModelMapper round trip (File ↔ `DataType.Upload`), ModelForms (File → fileInput),
     the catalog and PageRules for fileInput. Checked in Chrome: upload, replace and remove in a
     generated form, and the link in a table.

   *Built 2026-11-11, waiting for review:*
   - **The model:**
     - `PropertyModel.File` maps to `[DataType(DataType.Upload)]`;
     - `PropertyModel.Form` (`PropertyForm`: `Accept`, `MaxSize`) is read from and written to
       `.gears/model-forms.json` (`ModelFormSettings`, following the `datasets.json` pattern), with
       a change listed when it changes;
     - Validate: a file is one String that isn't long text, at most 100 MB.
   - **Models:**
     - a File kind (Values, not for External Data Sources' models);
     - its choice is Accepts (Any file, Images, Documents, Extensions…);
     - the inspector has Extensions (custom) and Largest file (MB). There's no default, display
       format or index.
   - **The File input** (Forms):
     - drop or choose a file, uploaded to File Storage tagged with its field;
     - it shows the name, size and type with Replace, Remove and a download link;
     - accepted types and size are checked before uploading;
     - Required says "Choose a file.";
     - generated forms use it with the property's settings, and Generate fields does too.
   - **Tables** show a File value as its name, linked to the download.
     (`PageDataField.File` tells the Studio which fields are files.)
   - **Fixes:**
     - the Text kind's "chars" has 12 px inside its box, and each line has 20 px at its right;
     - with Advanced beside them (a decimal), the kind and choice shrink rather than overflow;
     - the list's Property/Relation bar stays above the lines that scroll under it.
   - **Tests:**
     - `ModelMapperTests.File_properties_round_trip_as_upload_and_are_checked`;
     - `ModelFormsTests.A_file_property_gets_a_file_input_with_its_settings` and
       `Form_settings_are_kept_beside_the_spec_by_model_and_property`;
     - the catalog list. Core 143 and Server 29 pass.
   - **Checked in Chrome** (Product.Manual, Documents, 5 MB):
     - the model saved and built, and read back with its settings;
     - the generated input had `accept: documents` and `maxSize: 5`;
     - a PNG was refused ("isn't a document");
     - a PDF uploaded (manual.pdf · 45 B · PDF), and the record saved;
     - the table linked manual.pdf, and it downloaded (200, application/pdf);
     - margins were even at 1400 and 1900 px.

     There were no console errors.
   - **Not yet:** uploading takes File Storage's Editor role, so a Viewer using the app can't
     attach files. Replacing or removing a file leaves the old one in File Storage.
2. **The Form tab** (beside Properties and Conversions).
   - **Validations,** by kind:
     - text: required, min and max length, pattern (a preset of email, phone or URL, or a
       regular expression), and its message;
     - number: min and max;
     - date: earliest and latest;
     - file: types and largest size.
   - **Display:**
     - the input kind where there's a choice (text: input, text area, select from a list; number:
       plain, stepper, currency, percent);
     - placeholder, help text, mask (text), decimals (number), hidden on forms.
   - **ModelMapper** reads and writes the DataAnnotations. ModelService reads and writes
     `.gears/model-forms.json` with the spec, moving entries when a model or property is renamed
     and dropping them when it's deleted.
   - **ModelForms** applies both to generated forms. A form input bound to a field in the builder
     starts with them. PageForm checks the validations as the form is filled in, with the model's
     messages.
   - **Tests:** mapper round trip for each annotation, renames in model-forms.json, ModelForms
     output. Checked in Chrome: settings on Case's fields shown in its generated form, and each
     validation's message.
   - **2b. The generated API checks them** (Ternary.Data.Api, `DynamicController`: validate the
     record against its type's DataAnnotations on insert and update, and answer 400 with each
     field's message). This is in Ternary.Data, which has work in progress, so it waits for a
     go-ahead.

   *Built 2026-11-11, waiting for review:*
   - **The checks** are on `PropertyModel`: `MinLength`, `Check` (Email, Phone, Url, Pattern),
     `Pattern`, `PatternMessage`, `Minimum` and `Maximum` (invariant text). ModelMapper writes
     and reads them as:
     - `[MinLength]`, `[EmailAddress]`, `[Phone]` and `[Url]`;
     - `[RegularExpression(pattern, ErrorMessage = …)]`;
     - `[Range(typeof(T), "min", "max")]`, where an open end is written as the type's extreme and
       reads back as none.
   - **Validate:**
     - checks apply to short text, and a pattern must be a regular expression;
     - a least and most apply to numbers, dates and times, as values of the type, with the least
       not above the most;
     - the input must fit the kind (a stepper only for whole numbers);
     - a mask only for short text, decimals 0 to 10 for numbers, and the lengths of the texts.
   - **ModelDiff** lists them as settings changes.
   - **Display options** are on `PropertyForm` in `.gears/model-forms.json`: Input (text area;
     stepper, number, currency or percent), Placeholder, Help, Mask, Decimals and Hidden.
     Environments other than Development read the file at their commit.
   - **The Form tab** (`PropertyFormTab.vue`), between Properties and Conversions, for properties:
     - Checks, by kind: least length and Must be (an email address, a phone number, a URL, or a
       pattern with its message); least and most; earliest and latest (date and time in UTC);
     - On forms: input, placeholder, help text, mask, decimals, and "Leave it off Gears' forms".
   - **Generated forms** (`ModelForms.Apply`):
     - take the input and look;
     - pass the least and most to number, date and time inputs (their pickers keep to them);
     - leave hidden properties out.
   - **Builders' own forms:** `PageDataField.Form` carries the settings. Generate fields and
     choosing an input's Field give it the ones it hasn't set (`startingProps`).
   - **While a form is filled in** (and in Editable tables), `problemOf` checks:
     - the least length;
     - an email address, phone number or URL;
     - the pattern (the whole value, with its message);
     - the least and most.
   - **Also:** the File input's default height is 11 rows (from 14).
   - **Tests:**
     - `ModelMapperTests`: `Form_checks_round_trip_as_data_annotations`, `Form_checks_compile` (the
       generated code builds with them) and `Form_checks_and_settings_are_validated`;
     - `ModelFormsTests.Generated_forms_follow_the_form_tab`.
     - Core 147 and Server 29 pass.
   - **Checked in Chrome** (the check project's Product; Helpdesk is left alone):
     - a least above the most, with a stepper on a decimal, was refused with both reasons;
     - Category (least 3, placeholder, help), Code (a pattern, mask aaa-0000), Price (0 to 1000,
       currency) and Released (2020 on) saved, built and read back;
     - the generated form had them;
     - in the app, the placeholder and help showed, "ab" said "At least 3 characters.", and the
       mask made ABC1234 into ABC-1234;
     - abc-1234 gave the pattern's message, and the currency input stopped at the most;
     - the Form tab showed each setting;
     - Generate fields in a form of one's own gave the inputs the same settings.

     There were no console errors.
   - **2b, built 2026-11-11** (on the go-ahead):
     - **Ternary.Data.Api** (`DynamicController`): every record read from a body (insert, update,
       upsert, one or a list) is checked with `Validator.TryValidateObject` against its type's
       DataAnnotations;
     - a record that fails is refused with **400** `{ detail, errors }`. `RecordValidationException`
       carries `errors` by field, under the JSON's names (`[1].price` in a list). Both the
       controller base and `ApiExceptionMiddleware` write it;
     - **ModelMapper** writes `[Range]` with `ParseLimitsInInvariantCulture` and
       `ConvertValueInInvariantCulture`, so its limits read the same in any server culture;
     - **forms** already put an `errors` map on their inputs; the form now says "Some fields need
       attention." rather than repeating every message;
     - **checked** with Ternary.Data packed into a scratchpad feed (`artifacts/packages` left
       alone) and the check app updated to it:
       - Category "ab", Code abc-12 and Price 5000 got 400, with the three messages by field;
       - a list with a bad second record got `[1].price`;
       - updating Price to 1001 got 400;
       - a valid record saved (201);
     - **tests:** the mapper test checks the Range settings, and `Form_checks_compile` builds
       them. Core 157 and Server 29 pass.
   - **Not yet:**
     - a form's server-side messages weren't seen in Chrome, as the form's own checks stop a bad
       record first;
     - a project's nuget.config keeps the feed it was made with, so a server whose
       `Gears:Workspaces:PackageFeed` moves doesn't take the new one there.
3. **Parsing: the dialog, CSV and XLSX.**
   - **"New from file…"** in Models (beside New model): drop or pick a file, or paste text. Its
     kind comes from the extension or what's pasted.
   - **Inference** (`ModelImport`, Gears Core) from up to 1,000 sampled rows:
     - each column's type: Bool, Int/Long, Decimal (precision and scale from the widest value),
       DateTime/Date/Time, Guid, otherwise String;
     - String: max length rounded up (50, 100, 255, or Long Text past 4,000);
     - nullable when a value is blank;
     - names through IdentifierRules, with the header kept as the label.
   - **CSV** reads with CsvPreview's options (separator, header row) shown in the dialog. **XLSX**
     makes a model for each sheet (or its Table), with the header row as the data sources'
     wizard has it.
   - **The review:** each model with a checkbox, its name, and its properties (name, kind and
     choice, as on the Models list), editable before Add. A name taken by a model gets a 2.
   - **Endpoint:** `POST /projects/{id}/models/parse` (Builder), the file or text plus options,
     returning models in the ModelDocument shape. It's read-only.
   - **Tests:** inference for each type, blanks, mixed columns; CSV and XLSX fixtures. Checked in
     Chrome: a CSV and a two-sheet workbook added and saved.

   *Built 2026-11-11, waiting for review:*
   - **`ModelImport`** (Gears Core, `Modeling/Import`) has three parts.
     - **CSV:** read with CsvPreview (External Data Sources' reader), with the separator worked
       out from the first line unless given. Without a header row, the columns are named Column 1…
     - **XLSX:** a model per sheet (or its Excel Table), from the cells' own types: numbers,
       dates, yes/no. A sheet without columns is left out, with a warning.
     - **Inference** from up to 1,000 rows. Each column gets the narrowest type all its values fit:
       - Bool (true, false, yes, no);
       - Int, then Long. Leading zeros keep a value text (a zip code);
       - Decimal (18 digits and the widest scale, at least 2);
       - Guid;
       - Date (ISO, M/d/yyyy and others), then DateTime, then Time;
       - otherwise String, rounded up to 50, 100, 255, 500, 1,000, 2,000 or 4,000 characters, or
         long text past that. A column of email addresses or URLs gets that check (step 2).

       A column with a blank value is optional.
   - **Names:**
     - property names come from the headers through IdentifierRules, with the header kept as the
       label;
     - Id, Version and TimeStamp become SourceId and so on, with a warning;
     - duplicates get 2, 3…;
     - a model is named after its file or sheet, singular (`order lines.csv` → OrderLine).
   - **Endpoint:** `POST /projects/{id}/models/parse?format=csv|xlsx` (Builder): the file as the
     body, with fileName, separator ("tab" for a tab), header and headerRow. It's read-only.
   - **Models › New from file…** (Project Database only):
     - drop or choose a CSV or XLSX file, or paste CSV; a CSV's separator and header row, or a
       workbook's header row, can be set;
     - the review lists each model with a checkbox and its name, and a table of its columns:
       keep or not, the property's name, its kind (changing it sets that kind's defaults), its
       type and whether it's optional;
     - names taken by the project, or used twice, are flagged;
     - Add puts the models into the draft (named uniquely), to be saved as usual.
   - **Tests:** `ModelImportTests`: each type, text lengths and blanks, a CSV named after its file
     (a renamed Id, labels, valid for ModelMapper), CSV options and odd headers, and a workbook's
     sheets from its cells' types. Core 152 and Server 29 pass.
   - **Checked in Chrome:**
     - orders.csv read as Order with:
       - Id as SourceId, with its warning;
       - Placed as DateTime, Total as Decimal(18,2) and Rush as Bool;
     - in the review, Notes was left out, Order No was made Text, and the model was renamed
       WebOrder;
     - a two-sheet workbook made Store (Opened a Date, optional where blank; Monthly Rent a
       Decimal) and Staff;
     - all three were added, saved and built, and read back with those types.

     There were no console errors.
   - **Note:** a blank CSV header is named Empty, as the Csv library (and so External Data
     Sources) names it.
4. **JSON and YAML.**
   - A top-level array of objects (or an object holding one) is a model's rows. A single object
     is one record.
   - **Nested objects** become their own model with Has one. **Arrays of objects** become one
     with Has many. **Arrays of values** become an Array property. Types are inferred from every
     object found, with nulls as optional.
   - Model names come from property names, singular (`lineItems` → LineItem), with the root named
     after the file.
   - **YAML** reads into the same shape with YamlDotNet (a new package; MIT), so both share the
     inference.
   - **Tests:** nested and array fixtures for each. Checked in Chrome: an order with customer
     and line items making three related models.

   *Built 2026-11-11, waiting for review:*
   - **`ModelImport.FromJson` / `FromYaml`** (`ModelImport.Tree.cs`): JSON (System.Text.Json,
     trailing commas and comments allowed) and YAML (YamlDotNet 16.3.0, central package version)
     are read into one shape: objects, lists, and values as invariant text.
     - **What's records:**
       - a list of objects is the rows of a model named after the file;
       - an object whose members are all lists of objects is a model per member (named after it,
         singular);
       - any other object is one record.
     - **Nested data:**
       - nested objects make a model with Has one, and lists of objects a model with Has many
         (single-sided, so valid without an inverse);
       - lists of values make an Array property, its item type inferred;
       - a field that's an object in one record and text in another is kept as JSON, with a
         warning.
     - Records met again under the same name (an address in two places) make one model. The
       fields keep the file's order, with relations among the properties. The depth limit is 8.
     - A has-one's key (CustomerId) is kept for it, so a field of that name takes another.
     - Values are typed as in step 3: up to 1,000 records per model, with email and URL checks.
   - **The endpoint** takes `format=json|yaml`.
   - **The dialog:**
     - takes .json, .yaml and .yml, or pasted text read as CSV, JSON or YAML (worked out from how
       it starts, or chosen);
     - the review lists each model's properties and relations in the file's order. A relation
       shows Has one or Has many and its model's current name;
     - renaming a model renames the relations to it; leaving a model out leaves its relations out;
       a relation can be left out on its own.
   - **Tests:** `ModelImportTests`:
     - `Json_records_make_related_models`: Order, Customer and LineItem, with positions, an email
       check, and valid for ModelMapper;
     - `Yaml_reads_as_json_does`: the same models from the same data;
     - `Tree_shapes_and_problems`: an object of lists, one object, mixed shapes, a has-one's key
       field, and errors for non-records, bad JSON and bad YAML.
     - Core 155 and Server 29 pass.
   - **Checked in Chrome:**
     - orders.json read as Order (Tags a String[] Array; Customer, Has one; LineItems, Has many),
       Customer and LineItem;
     - LineItem was renamed OrderLine (the relation followed), and Customer was left out (its
       relation went with it);
     - pasted YAML (an object of lists) was worked out as YAML and made Category and Supplier;
     - Supplier was flagged as taken, and Add stayed off until it was renamed Vendor (Site got
       the URL check);
     - all four were saved and built (Succeeded), and read back with LineItems → OrderLine.

     There were no console errors.
5. **DBML.**
   - A parser for `Table` (columns, types, `pk`, `not null`, `unique`, `default`, `note`, an
     alias, indexes), `Ref` (inline and standalone: `>`, `<`, `-`), and `Enum` (as a dataset).
     `Project` and `TableGroup` are read and skipped.
   - **Types** map by name: int/integer/bigint/serial, decimal/numeric(p,s), float/double/real,
     bool/boolean, date, time, timestamp/datetime, uuid, varchar(n)/char(n), text. Anything else
     becomes String, listed as a warning.
   - **Refs** become relations: many-to-one is Has one on the many side, one-to-one is Has one.
     A table's own `id` primary key is the model's Id. Other primary keys become unique
     properties, with a warning.
   - **Tests:** a DBML fixture covering each construct, and parse errors with their line.
     Checked in Chrome: a small schema with Refs and an Enum added and saved.

   *Built 2026-11-11, waiting for review:*
   - **`DbmlParser`** (Gears Core, `Modeling/Import`) reads DBML.
     - **Syntax:** comments, '…', "…", '''…''' and `…`.
     - **Table:** a schema in the name, an alias, settings, columns with types such as
       varchar(255), decimal(10, 2), int[] and "timestamp with time zone", and column settings:
       pk, primary key, not null, unique, increment, default, note and an inline ref. A table can
       also have a Note and indexes.
     - **Ref:** named or not, short or long form, with >, <, - and <>, and composite sides.
     - **Enum:** values with notes.
     - **Skipped:** Project, TableGroup, Note, TablePartial and Records are read and left out.
     - **Errors** give their line ("Line 2: A [ isn't closed.").
   - **`ModelImport.FromDbml`:**
     - each Table is a model (singular PascalCase), its note the description;
     - an `id` primary key is the model's own Id. Another primary key is kept unique, with a
       warning, and so are composite keys and indexes;
     - types map by name (`DbmlType`): whole numbers, decimals with precision and scale, floating
       point, yes/no, date, time, timestamps, UUIDs, varchar(n) or long text for text, max and
       citext, JSON, and arrays of values. Anything else becomes String(255), with a warning;
     - not null, unique, a literal default (checked against the type; expressions such as `now()`
       are left out, with a warning) and notes as descriptions are kept;
     - a Ref is a relation on the table holding the key, replacing its column (customer_id becomes
       Customer, in the column's place). Many-to-one and one-to-one are Has one; many-to-many is
       Has many, with a warning. A Ref to a table that isn't there, or on several columns, is left
       out;
     - an Enum is a dataset (display values as words: on_hold → On hold), and a column of its type
       is a field of that dataset.
   - **`ModelParseResult.Datasets`** carries them, and the endpoint takes `format=dbml`.
   - **The dialog:**
     - takes .dbml files, or pasted DBML (worked out when a line starts Table, Ref, Enum or
       Project);
     - the review shows dataset fields as Dataset, and each dataset (its name and values) with its
       own checkbox. Leaving one out leaves its fields out;
     - Add adds the models and datasets.
   - **Tests:**
     - `Dbml_tables_refs_and_enums_make_models_and_datasets`: a fixture with each construct, valid
       for ModelMapper with its dataset;
     - `Dbml_types_and_problems`: the type table, errors with their line, and a Ref to a missing
       table.
     - Core 157 and Server 29 pass.
   - **Checked in Chrome:**
     - pasted DBML was worked out as DBML;
     - billing.dbml made:
       - Customer (Name String(120) not null, Email unique);
       - Invoice (Customer, Has one; Status, the InvoiceStatus dataset; Total Decimal(12,2) = 0;
         Notes long text);
       - InvoiceLine (Invoice, Has one; Qty = 1; UnitPrice Decimal(10,2));
       - the InvoiceStatus dataset (Draft, Sent, Paid, On hold);
     - Project and `now()` were warned about;
     - leaving the dataset out showed "Its dataset is left out" on Status;
     - all of it was saved and built (Succeeded), with the dataset's four values written.

     There were no console errors.

##### Status (2026-11-11)

Steps 1 to 5, and 2b, are built. **2b changes Ternary.Data.Api** (its own repository): generated apps
get it when `build/pack-local.ps1` packs Ternary.Data again and a project takes the new version
(Update database).

#### Known gaps, reviewed 2026-11-11

Fixing in this order, with a review pause after each:

1. **Single-sided has-many keys.** Built, below.
2. **App processes in a Windows job object**, so they stop when Gears does. Built, below.
3. Built, below. **A `Version` that isn't Ternary.Data's JSON reads as a fresh version.** This is
   `VersionJsonConverter` in Ternary.Data.Core, and only its read side changes. That file is
   committed on its own, as Core has work in progress.
4. **nuget.config follows `Gears:Workspaces:PackageFeed`**, rewritten on Update database.
   Built, below.
5. **Uploads from the app**: any user who can edit the record, not just Editors. A file that's
   replaced or removed is deleted from File Storage. Built, below. Only Editors can save records
   through the app anyway, so the upload rule already matched; the cleanup was what was missing.

Left for later:

- separate app sign-in, which waits for real auth and SSO (Phase 9);
- editing owned types and enums in the designer;
- device sign-in for the CLI;
- Gears database migrations (Phase 10);
- the `double` suffix in Ternary.Code;
- the import review's relation label.

Dropped: moving a model to another category (categories are gone), and the view-specific
wording (views are gone).

##### Single-sided has-many keys (built 2026-11-11)

- **The problem:** a has many with no other side (`Order.Lines`, no `OrderLine.Order`) kept its
  key on the target as an EF shadow property. Pages couldn't filter, show or set it, so "this
  order's lines" couldn't be built. The JSON/YAML importer makes this shape for every nested
  list.
- **The target gets a real `OrderId`** (`Key?`). `ModelMapper.KeptKeyOf` gives the name EF's
  conventions already gave the shadow key, `{Owner}Id`. EF takes the real property as the
  relation's key, so the column and the migration snapshot are unchanged and existing databases
  need no migration. `Merge` removes the keys the spec's single-sided has-manys kept, then
  writes them again after the target's members. They aren't read back as properties.
- **`ModelMapper.ForeignKeysOf`** lists every key a model holds: its has-ones' and those kept on
  it (`RecordKey`). The query schema, the page data fields, related names, a key's choices,
  generated forms (an Order picker on OrderLine's form) and the runtime (`RuntimeModel.Keys`,
  and the has many's `InverseKey`) use it. Studio's Editable table and forms read
  `keys`.
- **Validation:** the target can't use the name for a property or relation. A second
  single-sided has many from the same model to the same target, or an unpaired has-one back,
  is refused: "Make it the other side of Order.Lines".
- **The importer** gives a nested field named for the kept key another name (`OrderId2`).
- **Tests:**
  - mapper: the key, read-back, re-merge, pairing, dropping, compiling, name conflicts;
  - forms: OrderLine's form gets the picker;
  - import: the renamed field;
  - a SQLite pipeline test: `OrderId` with no `OrderId1`, and
    `HasForeignKey("OrderId")` in the snapshot.

  Core 162 and Server 29 pass. Not yet checked in Chrome.

##### Apps end with Gears (built 2026-11-11)

- **The problem:** an app was ended only when Gears stopped cleanly (`Dispose`). If Gears was
  killed, by a crash, Task Manager or a debugger, the app kept running on its own port, and
  nothing ended it. Two check apps from Nov 8 were still running on Nov 11.
- **A job object** (`ChildProcessJob`, Windows): Gears keeps one open for its life, with
  `KILL_ON_JOB_CLOSE`, and puts each app in it as soon as it starts. When Gears' process
  ends, however it ends, Windows ends the apps and anything they started. A process the job
  can't take is logged as a warning.
- **A record of each app's process** (`AppProcessRecord`, any system): `process.json` next to
  `app.json`, holding the process id and when it started, while the app runs. It's cleared when
  the app is stopped or exits. When Gears starts (`AppResumeService`), `EndLeftovers` ends any
  process the records still name, before the wanted apps start again. The start time must match,
  so a reused process id ends nothing else. This covers Linux and macOS, where there's no job
  object.
- **Checked** on the check server: the Development app was started and its process recorded,
  then the server was killed with `Stop-Process -Force`. The app ended with it. On restart the
  stale record was cleared, the app started again on a new process, and a clean stop removed the
  record.
- **Tests:** `AppProcessTests` checks three things: closing the job ends its process; leftovers
  are ended, but not a process whose id was reused; and a record is cleared only by its own
  process. Core 165 and Server 29 pass.
- **Still:** strays from before this change have no record, so they're not found. End them by
  hand, or restart the machine.

##### Versions written outside Ternary.Data (built 2026-11-11)

- **The problem:** a record's `Version` is stored as Ternary.Data's JSON, and
  `VersionJsonConverter` read it strictly. One row written another way failed every query of
  its table with "could not be converted to Ternary.Data.Version", the app's list route
  included. That covers a hand-written `INSERT … 'Version' = '1'`, an import or another tool.
- **The fix** (Ternary.Data.Core, `VersionJsonConverter.Read`): only the read side changed.
  - The JSON object reads as before.
  - A number is that version number, and a date is version 1 updated then.
  - Empty or unreadable text is version 1.
  - Those carry no time or user, so two reads of a row are equal. The Editable table's conflict
    check compares them, so it isn't set off.
  - The next save writes the JSON, one up.
  - `Version` isn't the concurrency token (`TimeStamp` is), so saving isn't affected.
- **Tests** (Ternary.Data, SQLite):
  - rows with `7`, a date, empty and junk read;
  - they read the same twice;
  - a saved one is JSON at version 8;
  - `Read`'s cases.

  SQLite 111, Code 15 and Query 37 pass on net9.0 and net10.0.
  `Delete_ByIdAndByRecord_RemovesRows` and `UniqueIndex_Violation_Throws` failed once each in
  a full run, then passed on their own and in two more full runs. They're flaky, not from this
  change.
- **Committed on its own:** Core `6fb03a1` (only `KeyValueConverters.cs`) and the parent
  `16d50de` (the test and Core's pointer), both on their branches and not pushed. Core's
  `EFCoreDataSource-IDataSource.cs`, Conversion and the Csv test are work in progress and were
  left out.
- **Reaching apps:** Gears' server builds Ternary.Data from source, so it has the fix now.
  Generated apps get it from the package feed. `build/pack-local.ps1` packs Core from the
  working copy, work in progress included, so it should be packed after that work is committed.

##### nuget.config follows the package feed (built 2026-11-11)

- **The problem:** a project's `nuget.config` gets its `gears` source (where every `Ternary.*`
  package comes from) once, when the project is made. Update database picks the Ternary.Data
  version from the server's current `Gears:Workspaces:PackageFeed`. When the feed moved, restore
  looked for that version in the old place and failed. The feed moves when the folder is renamed,
  when a real feed takes over at release, or when the repository is cloned elsewhere, since the
  path is committed. The 2b check hit this, and the check project's file was edited by hand.
- **The fix:** `ProjectWorkspace.UpdatePackages` also points the `gears` source at the current
  feed. That's the same absolute path, or URL, a new project gets, XML-escaped. nuget.org and
  the rest of the file stay as they are. It returns what changed, for the run's log ("Pointed
  nuget.config at the package feed …", "Updated Ternary.Data to …"), and either change is
  committed. It runs where the packages already moved:
  - Update database on Development;
  - an older project's first save;
  - each environment's checkout before a build or promotion. That copy isn't committed.
- **Not on every save:** a save leaves the feed alone unless the Gears files changed too. Update
  database is the step that brings a project up to the server.
- **Tests:** `WorkspacePackagesTests` checks that an old feed and version are both moved and
  nuget.org is kept, and that a second run changes nothing. Core 166 and Server 29 pass.

##### Files a record lets go of (built 2026-11-11)

- **Who uploads:** the app proxy lets only Editors (and above) write records. Viewers read. File
  inputs upload with the same role, so "anyone who can save the record can attach a file" was
  already the rule and stays as it is.
- **What was missing:** a file replaced or removed in a form, uploaded into a form that was never
  saved, or held by a deleted record stayed in File Storage.
- **The fix**, in the app runtime (`pageRuntime.ts`), using File Storage's own delete. That's a
  soft delete: the file is hidden and kept until a Builder purges it, so it can be restored.
  - Each form keeps the files uploaded into it until it saves.
  - **On a save:** the files the record's File fields held before and not after are deleted
    (`filesIn`, `letGo` in `files.ts`), and so are the form's uploads the saved record didn't
    keep (a file replaced twice before saving).
  - **When a form drops its changes:** Reset, loading a record, opening it to create, or the page
    closing (`dispose`) deletes its unsaved uploads.
  - **The Editable table:** rows deleted by a save have their files deleted, from the values the
    rows had when they were loaded.
  - Only files named in the record's own File fields, or uploaded by that form, are ever deleted.
- **Fixed on the way:** the Editable table offered a File property as a text cell (its value is the
  file's JSON). File properties are now read-only in tables, shown as their download link; the
  file is chosen in a form.
- **Checked in Chrome** on the check server (an Editable table and two Product forms):
  1. A uploaded, replaced by B, saved: the record has B, and A is deleted.
  2. Editing, B replaced by C and saved: B is deleted.
  3. D chosen, then Reset: D is deleted, and the record and form keep C.
  4. The row deleted in the Editable table and saved: the record and C are gone.

  No console errors.
- **Still:**
  - this runs in the browser, so a tab closed mid-edit (without the page's `dispose`) leaves its
    unsaved uploads;
  - so does a record changed or deleted outside the app's forms and tables (the API, a script);
  - Ternary.Data's File Storage has file links (`FileStatus.Attached` and `Orphaned`) that Gears
    doesn't set yet. Linking files to records on save would let the server find orphans itself.
    That belongs with the next Ternary.Data change.

#### API Builder (planned 2026-11-11)

A new top-level menu group, Api Builder, right after App Builder and at the same level: what the
environment's app API exposes, who can call it, and (later) web hooks. Unlike App Builder, it's
shown whether or not the project has an Application.

##### Decided

- **Sections:**
  - **Api Endpoints:** every model, from the Project Database and from External Data
    Sources, with **Include in API**. Included models get Create, Read, Update and Delete toggles.
  - **API Keys:** service keys, and the signed-in user's own keys.
  - **Web Hooks:** a stub for now (`planned`, "Coming soon").
- **Defaults:**
  - Project Database models are included, with all four operations.
  - External Data Source models are left out, and only offer Read (below).
- **Settings:** `.gears/api.json` in git beside the pages, by model, so they're promoted with the
  project and each environment follows its own commit. A model with no entry takes the default,
  so new models are covered. A renamed model keeps its settings.
- **Three tiers of access**, all enforced by Gears' app proxy (`/apps/{project}/{environment}/…`).
  The app itself is only reachable through the proxy (its host key):
  - **App:** the app's own pages, signed in with the Gears session cookie.
    - Every model and operation, whatever the API Builder exposes.
    - Still within the user's project role: Viewer reads, Editor writes.
    - Not a key the browser holds: anything sent to the page can be copied from it. Behind the
      proxy, the app's host key is the app-tier key, and nobody outside sees it.
  - **Service key:** made by a Builder, for a service such as an automation or another system.
    - Per environment.
    - Limited to what the API Builder exposes.
    - Acts as the named service: the app sees the key's name in `X-Gears-User`.
  - **User key:** made by a user for their own scripts.
    - Per environment.
    - Limited to what's exposed and to the user's role, so a Viewer's key reads exposed models
      only.
    - Separate from the CLI's personal access tokens (`gears_…`). Those sign in to all of Gears,
      the Studio's API included. An app key only reaches `/apps/…`, so a leaked key can't change
      models or members. App keys get their own prefix, and CLI tokens stop reaching app APIs.
- **Keys:** shown once when made, stored hashed, with a name, who made it, when it was last used,
  and revoking.
- **API calls by operation:**
  - **Read:** fetching a record or a list, `POST …/query`, and related records.
  - **Create:** `POST {record}`.
  - **Update:** `PUT {record}` and `PUT {record}/{key}`.
  - **Create and Update:** `POST {record}/upsert` needs both.
  - **Delete:** `DELETE`.
  - A model that isn't included answers 404 to keys, so they can't tell whether it exists.
  - The app's builder routes stay refused, and its file routes keep File Storage's own rules.
- **External Data Sources:**
  - Read only. Writes to an uploaded file don't fit, since the next upload replaces them.
  - When included, Gears serves list, fetch and query from the in-memory load pages already use
    (`DataSourceLoads.QueryForPagesAsync`). It's fast, and doesn't touch the app.
  - Whether they move into the generated app is the spike's question (step 5).

##### Steps (each ends with a review pause)

1. **The API Builder section:**
   - the menu group with Api Endpoints, API Keys (a stub until step 2) and the Web Hooks stub;
   - Api Endpoints lists the models of the Development working copy, Project Database then
     External Data Sources, with Include in API and the operation toggles;
   - saved to `.gears/api.json` and committed like the App Builder's files;
   - `ApiSettings` with its defaults, and tests.

   **Built 2026-11-11:**
   - **Server:**
     - `ApiBuilder/ApiSettings.cs`: the file, defaults, `Endpoints`, `Apply`, `Rename` and
       `Describe`;
     - `ApiBuilderService`: lists the Model Builder's document at Development's head, and commits
       without a build ("API: Category: Delete off"), keeping Development applied;
     - `GET /api/projects/{id}/api-builder` (Viewer) and `PUT …/api-builder/endpoints` (Builder);
     - a model save carries renamed models' settings over;
     - `.gears/api.json` is runtime-only, so saving it doesn't restart the app.
   - **The file** keeps only models that differ from the defaults, and is removed when none do.
     Datasets are listed too, as Project Database models. An external model given writes is
     refused, and reads as read only even when the file was edited by hand.
   - **Studio:**
     - the Api Builder group after App Builder, always shown: Api Endpoints, Api Keys and Web
       Hooks, the last two as "Coming soon";
     - `ApiEndpointsPanel`: a row per model with its kind, Include in API, and Create, Read,
       Update and Delete when included (external models: Read only). It has search, Save and
       Discard, Default per row, and a note that the settings limit keys, not the app's pages.
   - **Checked in Chrome** on the check server:
     - the menu order, and the 14 models listed;
     - Category's Delete turned off and saved, giving `.gears/api.json` and the commit "API:
       Category: Delete off";
     - Default, which removed the file again;
     - a model left out hides its operations;
     - both stubs. No console errors.
   - **Not seen in Chrome:** an External Data Source's row (the check project has none). The
     tests cover it.
   - **Tests:** `ApiSettingsTests`, six of them. Core 172 and Server 29 pass.
2. **Keys:**
   - service keys (Builder) and user keys, per environment, in the Gears database, hashed, with
     their own prefix;
   - the API Keys page: make (shown once), list, last used, revoke;
   - the proxy authenticates them, and CLI tokens no longer reach `/apps/…`.

   **Built 2026-11-11:**
   - **Storage:** `ApiKey` (`gears_api_keys`): project, environment, kind (Service or User), name,
     maker, the key's SHA-256 hash, its first characters, and last used (to within 5 minutes).
     The table is made on start, like the rest of the Gears database. A project's keys go with it.
   - **`ApiKeyService`:**
     - **Keys** start `gak_` (32 random bytes), apart from the CLI's `gears_`.
     - **Making:** any member makes their own user key; Builders also make service keys.
     - **Seeing:** each member sees their own, Builders also see service keys, and Owners see
       everyone's.
     - **Revoking:** a user revokes their own, Builders revoke service keys, and Owners revoke any.
       Revoking deletes the key.
   - **Endpoints:** `GET`, `POST` and `DELETE /api/projects/{id}/environments/{kind}/api-keys`.
     The key itself is returned only by `POST`.
   - **The proxy** (`AppProxy.Caller`) authenticates `/apps/…` itself, so an app key isn't one of
     Gears' sign-in schemes and can't call the rest of Gears' API (401 there):
     - `Bearer gak_…` must be for this project (otherwise 404) and environment (otherwise 403).
       Revoked or unknown keys get 401.
     - A **service key** is sent to the app as `X-Gears-User: service:{keyId}` and
       `X-Gears-Role: Service`.
     - A **user key** acts as its maker. Their current role applies each time: a Viewer's key reads
       only, and a removed member's key stops working.
     - `Bearer gears_…` (CLI tokens) gets 403: "Make an Api Key for this environment".
     - Otherwise it's the Studio's sign-in, as before.
   - **Studio:** `ApiKeysPanel` for the environment in the top bar:
     - Your keys, Service keys (Builders), and Members' keys (Owners);
     - make a key: it's shown once, with Copy and a `curl` example;
     - name, first characters, maker, made, last used, Revoke.
   - **Checked** on the check server with the app running:
     - a user key and a service key made on the page read products (200);
     - a CLI token got 403, and a key on `/api/projects` got 401;
     - the keys were listed, then revoked, after which they got 401;
     - no console errors. A watch that ran before its variable existed, so the list didn't load,
       was found and fixed.
   - **Not yet:** keys get the full app, within the user's role for user keys. The Api Endpoints
     settings apply from step 3.
   - **Tests:** `ApiKeysTests`, two of them. They cover making, seeing and revoking by role, and
     the proxy by tier: the app isn't started, so a key let through gets 503. Core 172 and Server
     31 pass.
3. **The proxy enforces the settings by tier:**
   - each request's route mapped to its model and operation;
   - app (cookie) requests pass as before; service and user keys are checked against the
     environment's `.gears/api.json` at its commit, and user keys against the role too;
   - tests for each tier, operation and default, and a check with a service key on the check
     server.

   **Built 2026-11-11:**
   - **`ApiCall.Of`** reads a call by Ternary.Data.Api's routes:
     - **Read:** `GET`, `HEAD` and `OPTIONS`, and `POST {model}/query`.
     - **Create:** `POST {model}`. **Update:** `PUT`. **Delete:** `DELETE`.
     - **Create and Update:** `POST {model}/upsert`.
     - **Relations:** `GET {model}/{key}/{relation}` and `POST {model}/related/{relation}` read;
       `PUT {model}/{key}/{relation}` updates the model. Either way the relation's model must be
       in the API and readable.
     - `api/{category}/files…` keeps File Storage's rules. Anything else, outside `api/` or a
       shape the API doesn't have, is refused to keys (404).
   - **`ApiAccess`** checks key calls against `.gears/api.json` and the models at the
     environment's applied commit, which is the one its app runs. It reads them once per commit.
     Route names match as Ternary.Data.Api matches them (case, `-` and `_` aside).
     - A model that's left out, or doesn't exist, is 404, so keys can't tell which models there
       are.
     - An operation that's off is 403 ("The API doesn't allow Delete on Product").
   - **The proxy** checks service and user keys after their tier (a user key's role first). The
     app's own pages aren't limited.
   - **Checked** on the check server with the app running, using a service key:
     - at the defaults, it queried Product and listed Category (200);
     - with Product's Delete off and Category left out: the query still worked, delete got 403,
       Category got 404, and a path outside the API got 404;
     - the app's pages still listed Category;
     - the app kept running: the settings are runtime-only. Back at the defaults, Category
       answered again.
   - **Tests:**
     - `ApiCallTests` (Core): 20 route shapes;
     - `ApiAccessTests` (Server, integration): defaults, an operation off, a model left out (also
       through a relation), files, user keys, and the app's pages unaffected.
     - Core 192 and Server 32 pass.
4. **External models, read only:** included External Data Source models answer list, fetch and
   query through Gears from the environment's load, under the same tiers.

   **Built 2026-11-11:**
   - **Routes:** an external model is reached under its data source's category, as its
     interface names it: `api/customer-list/customer` for `ICustomerList`. Under another
     category it isn't found.
   - **Gears answers it** without forwarding to the app, so the app needn't run. It uses the
     environment's shared page load (`DataSourceLoads.QueryForPagesAsync`), as of the commit:
     - `GET {model}?skip=&take=` lists rows, as the app's API does;
     - `POST {model}/query` takes the app's query (filter, sort, skip, take) and answers
       `{ items, total }`;
     - rows come back by property name in camelCase, at most 1000 per page.
   - **No fetch by key:** a file's rows have no keys. `GET {model}/{key}` and `?id=` point to
     `…/query` instead. This differs from the plan's "fetch".
   - **Tiers:**
     - **Keys:** reach an external model only when it's included; writes get 403.
     - **The app's own pages:** always read it; writes get 403.
   - **`ApiAccess`** now also lists the external models at the commit (`.gears/datasources.json`),
     with the same settings defaults: left out, read only.
   - **Tests:** `ApiAccessTests` now also covers a CSV source:
     - left out by default, while the pages still read it;
     - included: list and query, with a filter and sort, by a service key and a user key;
     - refused: writes, fetch by key, an oversized page, and the wrong category.
   - **Not checked** on the check server: its project has no External Data Source. The
     integration test runs the real proxy against a real uploaded file.
   - Core 192 and Server 32 pass. One full Server run had `DatasetTests` fail; it passed alone and
     in the next full run. The failure's message wasn't captured.
5. **A spike on file-based data sources:** load the same CSV and XLSX files (10k, 100k and 1M
   rows) three ways:
   - the current in-memory load (`DataSourceLoads`);
   - Ternary.Data.Csv, whose `CsvDatabaseWrapper` keeps the rows in a StereoDB table, and
     Ternary.Data.Spreadsheet as data sources;
   - StereoDB's SQL over the loaded rows.

   Compare load time, memory and query time. The numbers decide two things: whether external
   sources move into the generated app's API (their classes generated, the file read from File
   Storage), and whether the Query Builder gets SQL over files. File sources are mostly
   temporary, kept for later automations to read, so the current load stays unless the numbers
   say otherwise.

   **Done 2026-11-11:**
   - **StereoDB 0.7.0 has no SQL.** Its public API is transactions, get and set by key, and value
     and range-scan indexes. SQL was measured with an in-memory **SQLite** table instead, copied
     from Gears' load. SQLite is the flavor asked for, and Ternary.Data.Sqlite already ships it.
   - **Setup:**
     - The spike is a console app run on one machine, Release build. Each run is its own process.
     - The file: 7 columns (3 text, a decimal, an int, a date, a bool), written as CSV and as XLSX
       by `WorkbookDatabase` itself. At 1M rows that's 80 MB of CSV or 45 MB of XLSX.
     - **The three ways:**
       - **Gears' load:** `DataSourceLoads`' own reader and query, reached by reflection.
       - **The providers' stores:** `CsvDatabaseWrapper` and `WorkbookDatabase`, which are what
         the generated app's data sources would hold. They're queried with `LinqTranslator`.
       - **SQLite:** Gears' load, then copied into SQLite.
     - **Queries:** filter and sort, then text contains, then first page; median of 5.
     - All three found the same rows every time.
   - **Results, CSV:**

     | Rows | Way | Load | Held (.NET) | Process | Filter+sort | Contains | Page |
     |---|---|---|---|---|---|---|---|
     | 100k | Gears' load | 0.6 s | 35 MB | 44 MB | 59 ms | 20 ms | 14 ms |
     | 100k | Csv provider | 1.1 s | 51 MB | 119 MB | 32 ms | 43 ms | 3 ms |
     | 100k | SQLite | 1.2 s | 0 | 50 MB | 18 ms | 21 ms | 0.4 ms |
     | 1M | Gears' load | 3.3 s | 353 MB | 380 MB | 373 ms | 167 ms | 229 ms |
     | 1M | Csv provider | 8.8 s | 505 MB | 1,057 MB | 244 ms | 190 ms | 8 ms |
     | 1M | SQLite | 5.8 s | 0 | 457 MB | 144 ms | 127 ms | 4 ms |

     At 10k rows every way loads in 0.1 to 0.2 s and queries in 0.2 to 6 ms.
   - **Results, XLSX:**

     | Rows | Way | Load | Held (.NET) | Process | Filter+sort | Contains | Page |
     |---|---|---|---|---|---|---|---|
     | 100k | Gears' load | 4.9 s | 41 MB | 129 MB | 43 ms | 23 ms | 15 ms |
     | 100k | Spreadsheet provider | 5.3 s | 137 MB | 190 MB | 22 ms | 43 ms | 15 ms |
     | 100k | SQLite | 5.3 s | 15 MB | 139 MB | 17 ms | 22 ms | 0.5 ms |
     | 1M | Gears' load | 33 s | 280 MB | 943 MB | 233 ms | 123 ms | 171 ms |
     | 1M | Spreadsheet provider | 36 s | 1,211 MB | 1,561 MB | 164 ms | 96 ms | 35 ms |
     | 1M | SQLite | 41 s | 14 MB | 1,303 MB | 174 ms | 128 ms | 3 ms |

     Opening the workbook with ClosedXML is most of an XLSX load, for every way: about 2 s at 10k
     rows and 30 s at 1M. At 1M the process peaks at 1.3 to 1.6 GB.
   - **What the numbers say:**
     - **External sources stay out of the generated app.** The providers' stores take 2.6× as
       long to load a CSV and hold up to 2.8× the memory. Their queries are only a little faster
       (they work on typed objects). They'd also load inside every environment's app process,
       adding to its start and memory. Gears' load stays, and step 4's API is the way to reach
       file data.
     - **SQL over files is feasible with SQLite, not StereoDB.** For a CSV it adds about 75% to
       the load, holds about the same memory (natively), and gives the fastest queries. Paging is
       about 50× faster at 1M rows, with no indexes yet.
       - It should be loaded on demand: only when someone runs SQL on a file source, kept like
         today's loads and dropped when the file changes.
       - Its SQL would be SQLite's, with decimals as REAL.
     - **XLSX is bounded by ClosedXML,** whatever is done after. A streaming reader (OpenXML SAX)
       would help large workbooks. Excel tops out at 1,048,576 rows anyway.
     - **Gears' load pages slowly without a filter** at 1M rows (229 ms for the first 100). The
       in-memory query counts and copies every row before taking a page. A short cut for "no
       filter, no sort" would fix it.
   - **Not measured:** SQLite with indexes; a streaming XLSX reader; concurrent queries.
   - The spike's source is in the session's scratchpad (`spike/Program.cs`), not the repo.

##### Not yet

- Web hooks themselves.
- Per-key scopes narrower than the API Builder's settings.
- Rate limits.
- Separate app sign-in, which waits for SSO (Phase 9).

#### Converters (planned 2026-11-12)

A Converter turns an incoming value into a property's type: `"1.234,50 €"` into the decimal
1234.50, `"12/31/2026 23:59:59.9999999"` into a DateTime, `"  ADA lovelace "` into
`"Ada Lovelace"`. A Builder builds one under **Schema › Converters**, saves it, and then uses it
on a property's **Conversions** tab, on any property whose type matches the Converter's output.

The two paths:
- **Simple:** built in the Studio from a series of options. This plan.
- **Advanced:** a script that builds the conversion in code. A stub (`planned`) until it's built
  downstream.

##### Decided

- **The name is Converters.** "Transformer" is already a page data item's script
  (`DataItem.Transform`), which keeps its name. The Schema menu's stub is renamed.
- **What they're for.** Mainly moving data from one place to another:
  - migrating data into the Project Database, by hand now and by automation later;
  - later, sending data to an external destination, such as an API.

  The destination's model owns the conversion. Each destination model (the Project Database's,
  or an external connection's) has its own properties, types and Converters, converting from
  the source to it. So a property takes **several Converters**:
  - Each one can be tied to a **data source**: "from Customer List, use EU Money".
  - Data from several sources often needs different work for each.
- **A chain, tried in turn (try/catch).**
  - First the property's Converters tied to the value's source, in their order, then the untied
    ones.
  - The first that succeeds wins.
  - If none does, the value is left empty and the row's problem is reported, as a failed
    conversion is today ("Can't be read as …").
- **Where they run in this plan:**
  - Reading an External Data Source's file in Gears' load (`DataSourceLoads`), which converts
    each column with a plain `DataTypeConversionProvider` today. Queries, pages, and the
    API's external routes (API Builder step 4) all read that load, so they all get converted
    values. A consumer calling through Gears expects the converted values; otherwise it would
    read the source directly.
  - The Converters section's Test panel.
- **The engine is Gears Core's.**
  - It builds on Ternary.Data.Conversion's pieces: `DataTypeConversionProvider` (culture,
    `NumberStyles`, `DateTimeStyles`, exact formats), `DateTimeExpressionBuilder` with
    `DateTimeRegExParser`, and `CasingExtensions`.
  - Nothing in Ternary.Data changes now.
  - When converters reach the generated app (migration through the app's API, below), Gears
    generates C# for each. That generated C# has to give the same answers as Gears Core's
    engine: one set of shared test cases checks both.
  - Note for later: `ConversionProviderAttribute.FormatProvider` is an `IFormatProvider`, which
    an attribute can't take as an argument. Generated code would need a culture name instead.
- **Saved** in `.gears/converters.json` in git, beside the pages, so it's promoted with the
  project. It holds:
  - each Converter's definition;
  - each property's uses, by model and property, in order, each with an optional data source.

  A renamed model, property or Converter keeps its uses.

##### A Converter

- **Output:** Text, Number (Int, Long, Double or Decimal), Date (DateTime, Date Only or Time
  Only), Boolean or Identifier. It can be used on properties of that type.
- **Interpreting the input, in order:**
  1. **Prepare the value:** characters typed in, each either removed or replaced with other
     text, in order. Then trim, on by default.
  2. **Culture:** the incoming value's culture (`de-DE`, `en-US`, …), or Invariant. It's used
     for numbers, dates and Booleans.
  3. **By output:**
     - **Numbers:** the `NumberStyles` flags, as a multi-select (Allow thousands, Allow
       currency symbol, Allow parentheses, …), with the named sets (Any, Currency, Float) as
       starting points.
     - **Dates:** the `DateTimeStyles` flags, as a multi-select. Then either:
       - **exact formats** (`dd.MM.yyyy`) for `TryParseExact`;
       - **a date pattern** for values .NET doesn't read well (too many fractional digits,
         words around the date, and so on).

         The pattern is a format, such as `yyyy-MM-dd HH:mm:ss.fffffffff`.
         `DateTimeExpressionBuilder` turns it into a regex and `DateTimeRegExParser` matches it.
         Gears Core then builds the value from the match's named groups (year, month, day, hour,
         minute, second, fractional, designator). Nothing does that last part yet, so it's new.
     - **Text:** an optional **extract** regex. The `value` group, the first group, or the whole
       match is kept. Fuzzy matching comes later.
- **Formatting the output:**
  - **Numbers, dates, Booleans and Identifiers:** none. The value is stored as the property's
    type.
  - **Text:** casing, with Ternary.Data's `CasingOption`s: UPPER, lower and Title, and the code
    casings (PascalCase, camelCase, snake_case and so on). Sentence case isn't one yet.
  - **Later:** string formats (`"{0}, {1}"`), splitting words to rearrange them ("FirstName
    LastName" into "LastName, FirstName"), and the name tools you plan to bring into the
    Conversion library.
- **Test panel:** sample values in, with each step's result and the final value or the reason
  it failed. It runs on the server with the same engine as the loads.

##### Steps (each ends with a review pause)

1. **Converters section and storage:**
   - `ConverterDocument` and its checks, `GET`/`PUT /api/projects/{id}/converters`, and
     `.gears/converters.json`, committed like the API Builder's settings;
   - Schema › Converters: the list, and the editor for output, input preparation, culture,
     styles and formats, the date pattern, extract and casing;
   - the Advanced stub.

   **Built 2026-11-12.**
   - **Core:** `Converters/ConverterSettings.cs` (`ConverterDefinition`, `ConvertersFile`) and
     `ConverterService`. The server's routes are in `ConverterEndpoints.cs`:
     - `GET` and `PUT /api/projects/{id}/converters`. A save replaces the whole list, in order.
     - Problems answer 400 `invalid_converters` with `issues` by path
       (`converters[1].culture`), and nothing is saved.
     - `GET /api/converters/options` lists the cultures .NET knows (868 here) and the single
       `NumberStyles` and `DateTimeStyles` flags.
   - **Saving:** a save first drops the settings the output doesn't use (a decimal's casing,
     say), then checks:
     - names: unique, ignoring case;
     - culture: one .NET knows;
     - flags: each one real, and for the right output;
     - date formats and the date pattern: the pattern must build through
       `DateTimeExpressionBuilder`;
     - the extract regex: it must compile.

     Then it commits `.gears/converters.json` to Development with no build ("Converters: Added
     EU Money"). With no Converters left, the file is removed.
   - **Studio:** `ConvertersPanel.vue`.
     - The list (name, output, a summary) and Advanced "Coming later" on the left, the editor on
       the right.
     - The editor has these parts:
       - name and description;
       - **Gives** (the output);
       - **1. Prepare the value:** remove or replace characters, and trim;
       - **2. Read it:** culture, number styles (with Integer, Number, Float, Currency and Any as
         starting points), date styles, exact formats, the date pattern, and extract;
       - **3. Format it:** casing.
     - The server's issues show on their fields, and the Converter that has them is selected.
     - Converters can be moved up and down, and deleted. Save and Discard work as on Api
       Endpoints.
   - **Checked on the check server:**
     - the menu's order;
     - a bad save, which answered 400 with the culture's issue;
     - a good save, its commit message and the file;
     - a duplicate name, shown on its field.

     At phone width the panel stacks. The page is still 624px wide, but that's the frame's top
     bar, as on every section.
2. **The engine and the Test panel:**
   - `ConverterRunner` in Gears Core, with the steps above and the date pattern built from the
     match;
   - unit tests for each step, cultures included;
   - `POST …/converters/test`, used by the Test panel.

   **Built 2026-11-12.**
   - **`ConverterRunner`** (Gears Core): built once per Converter and safe to use from several
     threads.
     - `Run(value)` gives a `ConverterResult`: success, the typed value, the problem, and each
       step with the value after it.
     - **Typed values:** values that already have the output's type are taken as they are
       (a workbook's numbers and dates; a whole number for Int and Long).
     - **Text:** characters are removed or replaced (ordinal), then the value is trimmed. An empty
       value succeeds as nothing; the property's own nullability decides later.
     - **Numbers:** read with the culture and styles. With no styles chosen, .NET's own defaults
       for the type are used: Integer for Int and Long, Number for Decimal, Float with thousands
       for Double.
     - **Dates:** exact formats first, then the date pattern. Only when neither is given are
       values read the way the culture writes dates.
     - **Zones:** a value with a zone (Assume universal or local, or written with an offset) is
       kept in **UTC**. .NET would otherwise return it in the server's zone, e.g. Assume
       universal alone gave `18:59-05:00` here. Without a zone, a value is kept as written.
     - **Booleans:** true, yes, y, 1 and on, and false, no, n, 0 and off, in any case. GUIDs
       with or without dashes and braces.
     - **Text output:** extract keeps the `value` group, else the first group, else the whole
       match. Then casing is applied with `CasingExtensions.ToCase`.
     - Regexes time out after 1 second, reported as a problem. Values are shown the same in every
       culture (`1234.5`, ISO dates).
   - **The date pattern.** `DateTimeExpressionBuilder` builds the regex. Gears turns the match
     into a date:
     - the year (`yy` through the culture's calendar);
     - the month, as a number or an English name;
     - the day;
     - the hour, with am or pm;
     - minutes, seconds, and the fraction's first 7 digits as ticks.

     Impossible dates fail with "isn't a real date". Matching is anywhere in the text ("Delivered
     12/31/2026 11:59 pm sharp").

     **Gaps found in the builder** (Ternary.Data, left as they are). Gears works around them:
     - **`H` and `HH` are dropped**, so a pattern with them never matches. Gears turns them into
       `h` and `hh`, which already read 0–29.
     - **Runs of `f` (`ff`, `fffffff`) are dropped**, and a single `f` needs 8 or more digits
       (`[0-9]{7}\w+`). Gears turns any run into `f` and widens the group to `[0-9]+`.
     - **Unknown letters are dropped silently.** A save refuses any letter but y, M, d, h, H, m,
       s, f and t, and a pattern with no year, month, day or hour.
     - Also seen: `ddd` uses the group name `dddd`, and month names are English only.
   - **More checks at save:**
     - Hexadecimal or binary only for Int and Long, and only with white space.
     - Date styles .NET refuses together.
     - Exact formats .NET can't use.
     - The culture is kept only for numbers and dates; Booleans don't use it.
   - **The server:** `POST /api/projects/{id}/converters/test` takes the Converter as it's being
     edited, saved or not, and up to 50 values of at most 1,000 characters each. Settings
     problems answer 400 `invalid_converters`. Any project member can test.
   - **The Test panel:** sample values, one per line.
     - Re-tested 400 ms after typing stops, or after any setting changes.
     - Each value shows its result, "nothing (empty)", or its problem. Opening it lists the steps.
     - Settings problems show in place of the results.
   - **Tests:** 17 runner tests.
     - Cultures: de-DE, en-US, fr-FR, de-CH, and Invariant with parentheses.
     - Number styles and defaults, and hexadecimal.
     - Exact formats in order; dates read in the culture.
     - The date pattern: nine fractional digits, words around it, am and pm, month names, `yy`,
       an impossible date.
     - Zones; extract and casing; Booleans and GUIDs; typed values; how values are shown; the
       new save checks.

     Checked on the check server: the endpoint, the panel, and a bad extract shown live.
3. **The Conversions tab:**
   - a property's ordered Converters, offering those whose output fits its type;
   - each tied to a data source, or to any;
   - reordering, and the chain's order explained (the source's first, then the rest);
   - the tab's "Coming later" text goes.

   **Built 2026-11-12.**
   - **Kept on the property.** `PropertyModel.Conversions` (a list of `PropertyConversion`: a
     Converter by name, and a data source or none for any). The model document carries them, as
     it carries form settings, so a model or property rename keeps them and removing the property
     drops them. A model save writes them to `.gears/converters.json`'s `uses` (by model and
     property), keeping its Converters; the Converters' save keeps the uses.
   - **Checked when the model is saved** (`ConverterUses.Validate`), on
     `models[i].properties[j].conversions[k]`:
     - the Converter exists, and its output is the property's type exactly;
     - no Converter twice for the same source;
     - lists and files take none; at most 20 per property.

     A changed set of Converters is a safe change ("Its Converters changed."), so it saves like a
     form setting change: through the model's save and build.
   - **Data sources.** A renamed External Data Source is followed. Converters tied to a data source
     that's gone are dropped, since they could never be used.
   - **Converters' renames and removals** (Schema › Converters):
     - Each Converter is sent with the name it was read with (`originalName`, never saved), so a
       rename moves its uses. The commit says "Converters: Renamed EU Money to Euro Money".
     - Removing a used Converter asks first, then drops its uses.
     - Changing a used Converter's output is refused on Gives: "It's used by Category.Name
       (String): remove it there first, or keep its output."
     - The editor says which properties use the Converter.
   - **The chain** (`ConverterUses.Chain`): a source's own Converters, then those for any source,
     each in their order. Step 4 runs it.
   - **Studio:** `PropertyConversionsTab.vue`, the Conversions tab, now shown only for properties.
     - Each row: the Converter (only those whose output fits), the source ("Any source" or an
       External Data Source), up, down, remove.
     - "Add a Converter" picks one not used yet, for any source first. With none left it's
       disabled and says why. With no fitting Converter, it links to Schema › Converters.
     - "Tried in this order" lists the chain for each source, then the rest.
     - A save's issue on a Converter opens the property's Conversions tab.
   - **Tests:** 7 in `ConverterUsesTests`.
   - **Checked on the check server:**
     - a bad save (a wrong type, a missing Converter);
     - a good save, and the uses in the file and back on the model;
     - a refused output change, and a rename there and back;
     - the tab at desktop and phone width.

     There's no External Data Source in the check project, so tying a Converter to a source is
     covered by the unit tests only.
4. **Converting External Data Source reads:**
   - `DataSourceLoads` runs each property's chain instead of the plain provider. The source is
     the External Data Source being read, so its own uses come first.
   - Failed values are empty and reported, as today.
   - A load is redone when the Converters change.
   - An integration test: a CSV with European numbers and odd dates, read through the API's
     external routes.

   **Built 2026-11-12.**
   - **`DataSourceLoads`:**
     - Each property's chain is built once per read: its Converters for the source being read,
       then those for any source (`ConverterUses.Chain`).
     - Converters that are gone, or don't give the property's type, are skipped.
     - A property with no Converters is read as before, with the plain provider.
     - A builder's load takes the draft's Converters (`PropertyModel.Conversions`) with the saved
       definitions. Pages and the API's external routes take the uses and definitions at the
       environment's commit.
   - **Reading a value:**
     - The Converters are tried in turn on the CSV text, or on a workbook's typed cell, which a
       Converter takes as it is when it's already the output's type.
     - The first that succeeds wins.
     - An empty cell is empty, as before.
     - A Converter that leaves the value empty makes it empty: a required property reports it.
   - **Failed values** are left empty and listed like other problems:
     - "EU Money couldn't read it: …" for one Converter;
     - "None of its Converters could read it. ISO stamp: … Delivery stamp: …" for several.
   - **Read again when the Converters change.** Pages' shared loads include, in what they were
     read from, each property's chain and the definitions it uses. Saving a used Converter, or a
     property's Converters, reads the file again on the next query. A builder's own load is read
     again when they reload it, as with a changed model.
   - **The load's properties** list the Converters each went through
     (`DataSourceLoadProperty.Converters`). The Studio's load card shows "Read with Converters: …".
   - **Callers:**
     - `PageDataService` reads `.gears/converters.json` like the data sources (the working copy in
       Development, else at the applied commit).
     - `ApiAccess` reads it at the commit into its cached table.
     - The load endpoint reads the working copy.
   - **Test:** `ConverterLoadTests`, with one CSV:
     - `1.234,50 €`, `-12,5` and `n/a`;
     - "Delivered 31.12.2026 23:59 sharp", an ISO stamp, and "soon".

     The test checks:
     - read plainly, the values don't convert;
     - a builder's load with the draft's Converters: the source's ISO stamp tried first, and the
       problems' messages;
     - the API's external route after saving them with the model;
     - after a Converter changes, the same route reads the file again.

     The data source, page data and API access integration tests still pass.

##### Not yet

- **Migrating into the Project Database.** It's the main use, but it comes with the import and
  automation work. The Project Database properties' Converters are saved and testable from
  step 3, and run once migration lands.
- **Converters in the generated app,** as generated C#. That's needed when writes through the
  app's API (`Ternary.Data.Api`) convert values.
- **External destinations,** such as sending to an API through its own model.
- String formats, name splitting and fuzzy matching.
- The Advanced (script) path.

#### Database Data Sources (planned 2026-11-13)

A **Database Data Source** is an External Data Source that connects live to another database: one
Gears doesn't own, such as a CRM's SQL Server or a warehouse's Postgres. Unlike a file, it's often
a long-lived integration that supplements or complements the project's own data.

##### Decided

- **Connect live.** Copying an external database into the Project Database belongs to the
  automations and data migration work, later.
- **Read-only is the Builder's choice.** They mark the connection a **Read-Only Data Source** as
  they add it (glossary), or leave it read-write, because data sometimes needs to move to an
  external connection.
  - **Read-only:** no create, update or delete anywhere: in the API, in forms, or in the
    generated data source (`[ReadOnlyAccess]`).
  - **Read-write:** writes go to the external database through its models.
- **Gears never changes the external schema.** `DatabaseSettings.Mode = ExistingDatabase`: no
  migrations and no drops, whether the connection is read-only or not.
- **Typed models, built on Ternary.Data.** Gears reads the schema into models, and the
  generated app gets their classes and a data source. These are the classes that automations and
  worker services share later.
  - **Where the code goes:** the app's Models library, which the API and the Worker already
    reference. Each Database Data Source gets its own record interface and data source in
    `Data/Generated/`, as each category does, with its own connection string.
  - **Providers first:** the current ones (SQL Server, PostgreSQL, MySQL, SQLite, then MongoDB
    and LiteDB). Ternary.Data's libraries are improved as needed.
  - **External-only providers (added 2026-12-13):** DuckDB, Snowflake and Azure Cosmos DB (for
    NoSQL) are Database Data Source providers only, never the Gears database or a Project Database
    (`ExternalDataSources.DatabaseProviders` beside `ProjectService.ProjectProviders` and
    `GearsDatabaseExtensions.SupportedProviders`).
    - DuckDB: a file on Gears' server, opened read-only (`access_mode=READ_ONLY`; a missing file
      isn't made). DuckDB lets one process write a file, so Gears can't read it while the app writes it.
    - Snowflake: the connector's connection string; queries bind `:p0` parameters and roll back.
    - Cosmos DB: a document database, like MongoDB. Its connection string is the account's with
      the database added (`AccountEndpoint=…;AccountKey=…;Database=crm`), as MongoDB's names its
      database; the client ignores the key, and the app's `ModelLibrary.DatabaseSettings` takes
      `DatabaseName` from it. A container's model is keyed by its text `id`, which the app gives; a
      container not partitioned on `/id` gets a warning, since Ternary.Data finds and saves a
      record by its id as its partition key. Raw queries name their container in `FROM`
      (`SELECT * FROM orders o`), and the Query Builder's text does too.
  - **Durable** (github.com/jchristn/Durable) is looked at again after them, for a provider EF
    Core doesn't cover. It's beta, with breaking minor versions, and has no change tracking, which
    Ternary.Data's providers rely on.
- **The external schema is the truth.** The models follow the database, not the other way round.
  - A model's properties are read-only in the Model Builder: their names in the database, types,
    nullability and keys come from the schema. The property's name in C# and its label can still
    change; its column name stays.
  - **Form tab:** each property can be read-write or read-only on forms (always read-only when the
    connection is read-only).
  - **Conversions tab:** only on a read-write connection, for values written to it.
  - **Check again:** reads the live schema, compares it with the models, and shows the
    differences the way a model save does (added, changed, removed), for the Builder to accept.
- **Detecting the schema, by provider:**

  | Provider | How | What it gives |
  |---|---|---|
  | SQL Server, PostgreSQL, MySQL, SQLite | EF Core's design-time model factory (`IDatabaseModelFactory`, what `dotnet ef dbcontext scaffold` uses), called in code | tables and views, columns, store types, nullability, primary keys, foreign keys, indexes and unique constraints, defaults, comments |
  | MongoDB | sampling documents per collection, read with the JSON importer's shape inference (`ModelImport.Tree`); the collection's `$jsonSchema` validator when it has one; `listIndexes` | inferred types, nested shapes as relations, indexes |
  | LiteDB | sampling, as for MongoDB, with its collections and indexes | the same |
  | DuckDB, Snowflake | EF Core's design-time model factory, as for SQL Server (their EF providers' design-time services) | the same as SQL Server, less Snowflake's indexes (it has none) |
  | Azure Cosmos DB | sampling, as for MongoDB (`SELECT TOP 1000 * FROM c`), without its system fields; unique keys as unique indexes | the same; ISO 8601 text with a time is a date |
  | none reachable | a script the Builder provides: DBML (built), later SQL `CREATE TABLE` per dialect | what it declares |

  Each provider's options are checked when its step comes. Detection needs only a login that
  reads the database's catalog.

##### Ternary.Data changes

Ternary.Data's records assume tables it made: `IRecord` has a `Key Id`, a `Version` and a
`TimeStamp`, and `[Key]` is an empty marker. An existing table has its own key (an `int`
identity, a `char(10)` code, a composite, or none for most views) and none of Gears' columns.

- **A record base for tables Ternary.Data doesn't own** (name to settle, such as
  `IExternalRecord`): no `Version` or `TimeStamp`, and the key with the column's real type.
- **Options on `[Key]`:** the kind (Int, Long, Guid, String, ObjectId), how it's generated
  (identity, sequence, the database's default, or none), and an order for composite keys. `Key`
  stays the default for Gears' own databases. Keyless tables and views are read-only models.
- **Names:** `DbTable` and `DbColumn` carry the schema's own names (and the schema, `dbo`,
  `public`) so the C# names can be PascalCase.
- **Read-only enforcement** on the data source for a Read-Only Data Source.
- Ternary.Data is its own repository, and its Conversion library and Core pointer have your
  work in progress: changes there are made beside it, not over it.

##### Steps

Each ends with a review before the next.

1. **Ternary.Data groundwork:** the external record base, `[Key]` options, schema-qualified
   names and read-only enforcement, in Ternary.Data.Core and the four SQL providers, with tests
   on SQLite and on the providers the test setup can reach.

   **Built 2026-11-13** (Ternary.Data.Core; the providers needed no change):
   - **`ExternalRecord`:** the base for a table Ternary.Data doesn't own.
     - Its key is its own columns, typed as stored and marked `[Key]`: `int`, `long`, `Guid`,
       `string`, or several for a composite key (`[Key(Order = n)]`).
     - `Id` isn't a column: it gets and sets those values as a `Key`, so every data source call
       works with it.
     - No `Version` or `TimeStamp` columns.
     - With no `[Key]` property (a view) it has no key: it can be queried, but not fetched by
       key or written.
   - **`[Key]` options:** `Order`, and `Generated`:
     - `Default`: EF's conventions (a single whole number is the database's, a single Guid is
       made by EF);
     - `Database`: an identity, sequence or default, read back after the insert;
     - `None`: the application gives it.
   - **`Key`** also holds a text key (`Key.Of("NZ")`) and a composite (`Key.Of(7, 2)`). Keys
     holding an existing store's values now compare by value. Before, two such keys were never
     equal, and an `int` one serialized as -1.
   - **Writes:** an external record's insert adds it, an update updates it, and an upsert looks
     it up by its key. A `Key`ed record's "has a key means it exists" doesn't fit keys the
     application gives.
   - **Relations:** `ForeignKey` on `DbHasOne`/`DbHasMany`, for foreign keys EF's conventions
     wouldn't find (`cust` for a customer).
   - **Schema-qualified names:** `DbTable(Schema = ...)` already did it.
   - **Read-only:** `[ReadOnlyAccess]` was checked only by the provider. Now the data source's own
     write calls refuse too, saving changes made to its tracked records throws, and disposing it
     discards them.
   - **Found on the way:** one provider kept only the last-registered settings. A Postgres
     Project Database and a Postgres Database Data Source in one app would have shared one
     connection. Each record interface now keeps its own settings; a file store uses the first
     registered. The LiteDB, CSV and Spreadsheet factories still share one (step 7 for LiteDB).
   - **Tests:**
     - A shared suite, `ExternalRecordTestsBase`. Each SQL host makes the tables with its own
       SQL, as an existing database would have them:
       - an identity key, a text key and a Guid key;
       - a composite key with an unconventional foreign key;
       - a view.
     - It passes on SQLite, SQL Server (LocalDB), PostgreSQL and MySQL (containers).
     - Also tested: `Key`, the data source's read-only refusals, and two interfaces keeping their
       own settings.
     - Every Ternary.Data test project passes.
     - Full-solution runs failed at random because the test hosts called the drivers'
       process-wide `ClearAllPools()`. Fixed: each clears only its own pool, as SQLite's
       `DeleteDatabase` now does (it closed every SQLite connection in the process).
2. **Adding a connection:**
   - `DataSourceKind.Database` in `.gears/datasources.json`: the provider, Read-Only, and the
     name of the Vault secret holding each environment's connection string. Connection strings
     are never in git.
   - The External Data Sources page: "Add a database", a Test connection button, and the
     read-only choice.

   **Built 2026-11-13:**
   - **In `.gears/datasources.json`:** `Kind: Database` with `database: { provider, readOnly,
     secret }`. The connection string is only in each environment's Vault, under that secret.
     - The default secret is named like the source's record interface:
       `CrmDatabase.ConnectionString`.
     - Read-only is on by default.
     - SQL Server, PostgreSQL, MySQL and SQLite for now.
     - A database's models keep their stored names and relations in the file. A file's models
       still lose them.
   - **Checks on save:** the provider is one Gears connects to, and the secret's name is one the
     Vault takes. The review says "New read-only PostgreSQL database, connected with the Vault
     secret …". A removal says the database isn't touched and the secret stays.
   - **Test connection** (`POST …/environments/{kind}/data-sources/test-connection`, Builders):
     - It tests the string typed, or the environment's value of the secret.
     - It opens the connection, runs `SELECT 1`, and reports the server version and database.
     - It gives up after 15 seconds.
     - A SQLite file is opened read-only, so a missing one fails rather than being made.
   - **The wizard:** External Database is no longer "coming soon". It has three steps:
     - Kind and database.
     - Connection: the connection string, Test connection, and read-only or read and write.
     - Details: name, description and the Vault secret, with a warning when the secret already
       exists.
     - Finishing writes the connection string to the environment's Vault, then adds the data
       source to the Models draft.
   - **The list:**
     - A database shows its provider, a Read-only badge, the secret and whether this environment's
       Vault has a value.
     - Test tries the saved connection.
     - Connection sets this environment's connection string and changes read-only or read and
       write, in the draft.
   - **Not yet:**
     - The Model Builder lists a database but can't add models to it: its tables come in step 3.
     - The Query Builder leaves databases out until step 5.
     - Loading a database like a file is refused.
   - **Tests:**
     - Core: options round trip, JSON without a connection string, validation, the review's
       wording, the default secret, and the connection test on SQLite (missing file not made).
     - Server, end to end (`DatabaseDataSourceTests`): the test typed and from the Vault,
       Builders only, MongoDB refused, the save, the options file without the connection string,
       and a bad secret name refused.
3. **Detecting the schema (SQL providers):**
   - Pick tables and views from the live database; Gears makes their models: keys, relations
     from foreign keys, indexes, and Title Case labels (`ModelImport.Label`).
   - Reviewed in the Model Builder like a file import, then saved with the data source.

   **Built 2026-11-13:**
   - **`DatabaseSchemaReader`** (Gears Core) reads the schema with EF Core's
     `IDatabaseModelFactory`. It's built from each provider's own design-time services, so the
     `Microsoft.EntityFrameworkCore.Design` package (and its Roslyn) isn't needed. Oracle's MySQL
     provider keeps its services internal, so they're loaded by name.
   - **What becomes a model:**
     - A table or view, PascalCase and singular, keeping its table's name and schema. MySQL's
       "schema" is the database itself, which each environment names its own way, so it's
       dropped.
     - A column becomes a property:
       - its type comes from the provider's own type mapping, as scaffolding does;
       - SQLite, which takes any declared type, falls back to its affinity rules
         (`NUMERIC(10, 2)` is a decimal);
       - it keeps its nullability, length, and precision and scale;
       - text that's NOT NULL with no default is required;
       - it keeps the column's name;
       - its label is in Title Case, and its description is the column's comment.
     - A column named `id` becomes `{Model}Id`, since every record has an `Id`.
     - A column of a type models don't hold (binary, spatial) is left out with a warning. If it's
       in the key, the model has no key.
   - **New model fields** (kept in `.gears/datasources.json`):
     - `RecordModel.Schema` and `View`;
     - `PropertyModel.Key` (its place in the primary key), `Generated` (`Database` or `None`) and
       `StoreType`;
     - `RelationModel.ForeignKey`.
   - **Keys:**
     - an identity, a sequence or a default is `Database`;
     - a text key or a composite key is `None`;
     - other single keys keep EF's convention;
     - a view or a table without a key has none, and a warning says it's read-only.
   - **Indexes and relations:**
     - Single-column indexes and unique constraints are kept.
     - A single-column foreign key becomes a has-one (single-sided, with `ForeignKey`) to a model
       read now or before (`existing`). A key to a table not read yet, or a composite key, gives a
       warning instead.
   - **Checks on save, for a database's models:**
     - values only, each column read once;
     - a table named, not read by two models;
     - the key numbered from 0;
     - relations to the same database's models, through a property of the model.
   - **Endpoints** (Builders, using the connection string typed or the environment's Vault value):
     `POST …/environments/{kind}/data-sources/schema` lists the tables and views, and
     `…/schema/models` reads models for those picked. Nothing is saved.
   - **The Studio:**
     - A database's row gets **Tables**, which the wizard also opens after adding a database. It
       lists the live tables and views, and those already read show their model.
     - Picking some reads them into models in the Models draft and lists the warnings.
     - The Model Builder says where a database's model and properties read from, and links to
       Tables while there are none.
   - **Tests:**
     - On SQLite (`DatabaseSchemaTests`): the listing, types, keys, composite and text keys,
       `id`, indexes, foreign keys (also to a model read before), a BLOB left out, a view, and
       nothing made or changed.
     - On SQL Server (LocalDB), PostgreSQL and MySQL (`DatabaseSchemaServerTests`, needing
       `TERNARY_PGSQL`/`TERNARY_MYSQL`): a `crm` schema with an identity key, a Guid, a decimal, a
       composite key, a foreign key and a view. All passed, PostgreSQL and MySQL in throwaway
       containers.
     - End to end, the server test now also lists the tables, reads two into models, and saves
       them.
   - **Not yet:**
     - Properties are still editable in the Model Builder; step 4 makes the schema's parts
       read-only and adds Check again.
     - Relations on composite foreign keys.
     - A has-many on the other side.
4. **The Model Builder for database models:** read-only schema properties, the Form tab's
   read-write or read-only setting, the Conversions tab on read-write connections only, and
   Check again.

   **Built 2026-11-13:**
   - **Read-only schema parts.** For a database's models, these can't be changed:
     - the kind and type;
     - length, precision and scale;
     - optional or required;
     - unique and indexed;
     - relation targets and the other side.

     The default value isn't shown, and the Property and Relation buttons give way to **Check
     again**. These stay editable: name, label, description, display format and long text's
     format.
   - **Each property shows its column**, with the database's type and its place in the key ("made
     by the database"). A relation says which property holds the key. "Remove property" becomes
     "Don't read it": the column stays in the database, and Check again adds it back.
   - **Form tab:** an "On forms" setting, read and write or read-only (`PropertyForm.ReadOnly`).
     - It's always read-only on a read-only connection.
     - It's always read-only for a key the database makes.
     - Gears' generated forms follow it once they're made for databases (steps 5 and 6).
   - **Conversions tab:** only on a read-write connection. Saving refuses Converters on a
     read-only one.
   - **Check again** (`DatabaseSchemaReader.Check`, `POST …/data-sources/schema/check`,
     Builders):
     - It reads the live schema and compares the draft's models with it, by table and column
       names.
     - The schema's parts follow the database. The Builder's names, labels, descriptions, form
       settings and Converters are kept.
     - New columns and new single-column foreign keys are added.
     - A table, column or foreign key that's gone is kept, marked missing (`Missing`), and is
       Risky: nothing that uses it changes unseen, and it isn't read or written. The Builder
       changes the pages and forms that use it, then removes it. If it comes back, Check again
       clears the mark. If it's still gone, Check again gives a warning, not a change. (User's
       decision, 2026-11-13.)
     - A narrower or stricter column is Risky.
     - The changes show as a save's review does. Accepting puts the updated models in the draft;
       nothing is saved until the Builder saves in Models.
   - **Tests:**
     - Core: Check again on SQLite. It covers a renamed and relabelled property, a form setting
       kept, a new column, a recreated table (narrower, optional, a column gone), a dropped table,
       no changes when nothing changed, warnings for what's still missing, and a column coming
       back. Also Converters refused on a read-only connection.
     - Server: the check endpoint after the CRM adds a column, Builders only.
5. **Reading live in Gears:** the Query Builder, pages and the API's external routes read the
   database with `QueryRunner`, as they read the Project Database, under the schema's names
   (`QuerySchema`), with the connection's string.

   **Built 2026-11-13:**
   - **`DatabaseReads`** (Gears Core) reads a Database Data Source live:
     - with the environment's connection string from its Vault, under the source's secret;
     - with the data source's settings as the environment has them (Development's saved ones,
       or those at another environment's applied commit);
     - every query read-only: builder queries are `SELECT`s, and queries written by hand run in
       a read-only transaction and can't change data.
   - **Schema names:** `QuerySchema.ForDatabase` makes a model's query source: its table, its
     schema, and each property's column, typed as the model has it. It has no `Id`, since its keys
     are its own columns. `QuerySource.Schema` (Ternary.Data.Query) qualifies the table:
     `[crm].[customers]`, `"crm"."customers"`.
   - **Missing:** what Check again marked missing isn't read. A missing table's model says why
     when it's queried. A missing column isn't in the fields; a page that uses it gets the page
     check's usual "isn't in" issue.
   - **The Query Builder** lists databases beside files.
     - A database is queried live, with no load. It uses its dialect and shows the SQL.
     - Any member runs builder queries, and those can be saved and shared for pages.
     - The editor is for Builders and only reads. A query written there isn't saved, since a saved
       editor query keeps only its text.
     - `?dataSource=` on `/query/schema`, `/translate` and `/run`, and `dataSource` on `/query/raw`.
     - The Project Database's schema no longer lists External Data Sources' models.
   - **Pages:** a data item on a database's model reads it live.
     - A foreign key's column names the record it points to, read from the same database by the
       target's key and display property.
     - Forms and Editable tables still refuse a database: writes come in step 6.
   - **The API's external routes** answer a database's models live: lists and `POST …/query`. Keys
     reach them once the API Builder includes them. There's no fetch by key or write yet (step 6).
   - **Tests:**
     - Ternary.Data.Query: a schema qualifies the table on SQL Server, PostgreSQL and MySQL.
     - Core, SQLite: reading by the table's and columns' names, and leaving out what's missing.
     - Core, servers: a Guid filter on a `crm` table, live, on SQL Server (LocalDB), PostgreSQL
       and MySQL (throwaway containers).
     - Server, end to end:
       - the Query Builder's schema, a run by an Editor, and raw queries (Builders, read-only);
       - a page's data item with its contacts' account names;
       - the page data schema's relation;
       - the API's list and query, with writes refused.
6. **Generated code and writes:** the models, record interface and data source in the app's
   Models library. The API serves them, with create, update and delete on read-write connections
   only. Converters run on writes.

   Split in three, each with a review (user's decision, 2026-11-13):
   - **6a:** the generated code, and the app's API reading and writing through it.
   - **6b:** forms and Editable tables on a database's models.
   - **6c:** Converters on writes, as generated C#.

   Gears owns `ModelLibrary.cs` from 6a (user's decision): it keeps the databases' interfaces off
   the Project Database, so `gears-db` never migrates or drops another application's database.

   **6a built 2026-11-13:**
   - **Ternary.Data.Code:**
     - `HasExternalRecord` (an `ExternalRecord` class with `[DbTable]` and its schema);
     - `AsKey` (`[DbKey(Order, Generated)]`), `ForeignKey` and `StoreType`;
     - `HasDataSource(…, readOnly)`, which adds `[ReadOnlyAccess]`.
   - **Ternary.Data.Core:** `[DbKey]`, `[Key]` under a name of its own. Generated records import
     DataAnnotations (`[Required]`, `[Display]`), whose `KeyAttribute` made `[Key]` ambiguous.
     Ternary.Code only qualifies names the spec itself has twice. `ExternalRecord`'s `Id`,
     `Version` and `TimeStamp` aren't in its JSON: its key columns are.
   - **Ternary.Data.Api:** an external record's key in routes is its own columns' values, typed
     as they are: `GET …/crm-contact/10`, `…/crm-region/NZ`, `…/order-line/7,2` (a composite's in
     key order). Locations and JSON write text and composite keys the same way. A view has no key
     and answers 400 by key.
   - **`DatabaseCode`** (Gears Core) generates each Database Data Source into the Models library's
     `Data/Generated`, apart from the spec's models (`.gears/datasources.json` is their truth,
     and nothing reads this code back):
     - an interface, `[DatabaseDataSource("CRM Database")]`;
     - an `ExternalRecord` per model, with the columns, the store types, the keys and the foreign
       keys' relations;
     - a data source and provider for the database's own provider, `[ReadOnlyAccess]` on a
       read-only connection;
     - what Check again marked missing is left out: a missing table's model, a missing column, and
       a relation whose key or target is missing.
   - **The app:**
     - `ModelLibrary.cs`, now Gears-owned, leaves the databases out of `Categories`. Its
       `Databases` lists them, and `DatabaseSettings` makes their settings: `ExistingDatabase`,
       never deleted, no migrations.
     - `GearsDatabases.cs` (the API, written by Gears) registers each database with its
       provider's `Use…DataSource`, when `TernaryData:DataSources:{Name}:ConnectionString` is set.
     - `GearsDb.cs` skips them too.
     - A provider the project doesn't use gets its package, in a labelled `ItemGroup` and
       `Directory.Packages.props`.
   - **Hosting:** Gears starts the app with each database's connection string from the
     environment's Vault. One without a value is logged, and the app starts without it.
   - **The API:**
     - On a commit with the code, the app answers a database's models: list, query, fetch by key,
       and on a read-write connection create, update and delete.
     - Gears refuses writes on a read-only connection.
     - A commit from before the code is still read live by Gears.
     - The API Builder has a `Database` kind: left out and read only by default. Writes can be
       turned on for keys only on a read-write connection.
   - **Saving** writes the code. A save without changes still runs when `GearsDatabases.cs` isn't
     what the data sources make.
   - **Tests:**
     - Ternary.Data.Code: the generated text, and a CRM library compiled and run on an existing
       SQLite file: an identity key read back, a composite key, the foreign key, an update, and the
       read-only data source refusing an insert.
     - Core (`DatabaseCodeTests`): the classes, keys, columns, relations and what's missing, the
       registration, and the API Builder's writes only on a read-write connection.
     - Server, end to end:
       - the generated files;
       - the hosted app reading the CRM by its own keys, refusing writes while read-only;
       - after switching to read-write and the app restarting, a contact created (the
         database's key comes back), updated, refused with a different key in the body, and
         deleted;
       - a text-keyed region created and fetched.

   **6b built 2026-11-13:** forms and Editable tables save a read-write database's records.
   - **Their `id`:** an external record's JSON has `id`, its key as text (`10`, `NZ`, `7,2`),
     read only (`ExternalRecord.KeyText`, Ternary.Data.Core). A database model's page rows get the
     same `Id` column, made from the key columns (it can't be filtered or sorted on). So forms
     and tables find, fetch and update each row's record in the app as they do the Project
     Database's.
   - **The runtime** lists a read-write database's models once the commit has their code, at
     their interface's route (`api/crm-database/crm-contact`; an acronym stays one word).
     Relation keys aren't pickers there yet: a foreign key is edited as its value.
   - **Page checks:** a form or Editable table on a read-only connection's model is refused
     ("a database on a read-only connection"), as on a file or a saved query. A key the database
     makes (marked so, or a single whole-number key, as EF's conventions have it) isn't edited by
     a form input or a table column. A property marked missing isn't in the fields, so an input
     on it gets the page check's "isn't in" issue.
   - **The Page Builder** offers a read-write database's data items to forms and tables
     (`savesTo`), lists its fields for a form's inputs (not a key the database makes), and
     describes it as "Database, read and written live".
   - **Tests (server, end to end):** a table page refused while read-only, then refused on the
     generated key and saved on Email and AccountId; the rows' `Id`s; the runtime's route; a
     table's save (the records read by their ids, then updated whole).

   **6c built 2026-11-13:** Converters run on values written to a read-write database, as
   generated C#.
   - **`DatabaseConversions`** writes `GearsConversions.g.cs` beside the database's code:
     - a `GearsConverter` per Converter its properties use: the same steps as Gears'
       `ConverterRunner` (replace, trim, then read as the output with its culture and options;
       the date pattern's regex is worked out by Gears and written in);
     - `GearsValueJson<T>`, and a class per property (`CrmContactEmailJson`), which the property
       names with `[JsonConverter(typeof(…))]`.
   - **On a write** (the API, forms, tables), a text value is tried with the property's
     Converters in order; the first that reads it gives the value. One none reads is refused (400,
     each Converter's problem). A JSON number or yes/no is read as it is.
   - **On a database, all of a property's Converters apply,** whichever data source each is tied
     to: they're for values written to it. A read-only connection's properties get none.
   - **Saving Converters** (Schema › Converters) writes the code again, in the same commit, so the
     running app restarts on it.
   - **Tests:**
     - Core: the generated file compiled with Roslyn gives what `ConverterRunner` gives for
       numbers in a culture, a date pattern, exact formats, extract and casing, yes/no and a
       whole number; a property reads text through them, reads a number as it is, and refuses
       what none reads; only a read-write database's properties get them.
     - Server, end to end: Converters for the CRM's Email (lower case) and AccountId (`#1`), a
       contact added with `"  DEE@New.Test "` and `"#1"`, and `"one"` refused naming Hash number.
7. **MongoDB and LiteDB:** detecting by sampling, then the same steps 4 to 6.

   **Decided 2026-11-14:** one step, with one review. A nested object or an array of objects is
   an **Embedded Model** (glossary), saved inside the document; an array of values is an Array
   property. A MongoDB ObjectId is held as text (a String with store type `objectId`), not a new
   property type.

   **Built 2026-11-14:**
   - **Ternary.Data:** `ExternalRecord` on MongoDB and LiteDB (see its CLAUDE.md).
     - The key property is `_id`. `[DbColumn(TypeName = "objectId")]` on a string stores an
       ObjectId, and a key with it is made on insert. Text and whole-number keys are the
       application's on MongoDB; LiteDB numbers a whole-number one.
     - Embedded documents are `[DbOwnsOne]`/`[DbOwnsMany]` classes, with their fields'
       `[DbColumn]` names.
     - Updates keep the fields a model doesn't map. On MongoDB, a changed embedded document is
       written whole, so its own unmapped fields are lost (EF's provider); LiteDB merges them too.
     - Found on the way: EF's MongoDB provider ignores `ToTable`, so external records use
       `ToCollection`. The LiteDB factory now gives each record interface its own settings (the
       step 1 gap).
     - Tests: a shared `ExternalDocumentTestsBase` (documents written below Ternary.Data, read
       back, updated keeping unmapped fields), on LiteDB and on MongoDB (a container).
   - **Adding a connection:** MongoDB and LiteDB are in the wizard. Test connection pings MongoDB
     (its connection string must name the database) and opens a LiteDB file read-only.
   - **Detecting the schema** (`DocumentSchemaReader`, behind `DatabaseSchemaReader`'s calls):
     - A collection is sampled: MongoDB's `$sample` of 1,000 (sorted by `_id`, so reads are
       stable); LiteDB's first 10,000 documents.
     - Types come from the BSON values. Whole numbers widen to the largest met (Int, Long), and
       to Double or Decimal with those. A field of mixed types is left out with a warning, and
       writes keep it.
     - Every field is optional unless MongoDB's `$jsonSchema` validator requires it: a sample
       can't prove a field is always there, and a non-nullable property missing from a document
       fails its read. The validator also gives lengths, and types for fields not sampled.
     - Nested objects make Embedded Models (`{Model}{Field}`, `ShopOrderShipTo`; a list's is
       singular, `ShopOrderLine`), to a depth of 4. Single-field indexes, nested ones too.
     - A view (MongoDB) or a collection whose `_id` isn't one value is read-only.
   - **The model document:** `RecordModel.Embedded`, `RelationKind.EmbedsOne`/`EmbedsMany`,
     `RelationModel.StoredName` (the field). Checks: an embedded model is a document
     database's and something embeds it; an embedding relation targets an embedded model; a
     database's model can have Array properties only on a document database.
   - **Check again:** the collection is sampled again and merged as tables are ("field" for
     "column"), embedded models too; a new embedded field adds its models after the others. A
     field the sample misses is looked for in the whole collection (`$exists`; LiteDB reads it
     all) before it's called missing.
   - **Reads:** the Query Builder and pages list collections, not embedded models. An ObjectId is
     queried as a key; arrays aren't fields to filter or sort on. LiteDB files are opened shared
     (and read-only for reads), so the application using the file isn't locked out.
   - **Generated code:** an embedded model is a plain class; the record has `[DbOwnsOne]`/
     `[DbOwnsMany]` with the field's `[DbColumn]`; an array is a plain `List<T>`; only an
     ObjectId's store type is written. The API registers `UseMongoDbDataSource` or
     `UseLiteDbDataSource`. Forms, Editable tables and Converters go through the same code as
     on SQL databases (6b, 6c), on the collection's own fields; the tests cover the app's API,
     not a form's or a Converter's write on a document.
   - **The Studio:** the wizard's MongoDB and LiteDB; the Tables picker says collections and
     fields; the Model Builder shows embedded models ("Embedded"), "Embeds one" and "Embeds a
     list of", and accepts the models Check again adds.
   - **Tests:**
     - Core, on LiteDB and on MongoDB (`TERNARY_MONGODB`, skipped without it): sampling into
       models (types, widening, mixed fields, embedded models, arrays, keys, indexes), the
       generated code and the checks; Check again finding new fields, a new embedded part, and a
       field gone from every document.
     - Server, end to end on LiteDB and MongoDB: connection test, collections, models with
       embedded ones, the save and its code, the Query Builder and page rows by ObjectId, the
       app's API fetching, updating (keeping an unmapped field), adding and deleting documents,
       and Check again.

##### Open

- The external record base's name, and whether a Database Data Source's models live in their own
  category.
- Whether a read-write connection's writes go through the Project Database's audit (who changed
  what), since the external table has no `Version`.
- Relation key pickers (and a has-one's choices) on a database's forms and tables: a foreign key
  is edited as its value for now.
- A running app keeps the connection string it started with: a new Vault value reaches it when it
  restarts.
- Saving a query written by hand on a database: it would need to keep its data source.
- Document databases (step 7):
  - An embedded model's fields aren't queryable or shown in pages and forms (only the
    collection's own fields are); they're read and written with the record.
  - Converters apply to the collection's own fields, not an embedded model's.
  - On MongoDB, a changed embedded document is written whole, losing fields its model doesn't
    have. Ternary.Data could write changed fields by path instead.
  - A composite `_id` (a document) makes the model read-only.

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
  - A live connection uses `Mode = ExistingDatabase`: no migrations, no drops. It's read-only
    (`[ReadOnlyAccess]` on the generated data source) when the Builder marks it so. See
    [Database Data Sources](#database-data-sources-planned-2026-11-13).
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
- **User Groups from the identity provider** (added 2026-11-23, File-Storage-Plan decision 7): an
  identity provider's group claim maps to a Gears User Group per environment, so the groups give
  roles and permissions (models, pages, queries, file categories). Groups made in the Studio keep
  working beside them.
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
