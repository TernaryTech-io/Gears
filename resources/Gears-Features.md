# Ternary.Gears Features

**Status:** draft for review (2026-11-02). It reorganizes [Gears-Plan.md](Gears-Plan.md) by feature
to match the project board. Nothing has been dropped: every item here comes from the plan, and the
plan stays the reference until this document is adopted. Decision numbers (D4, D11c, …) and
issue numbers (#5) point to the plan's [Decisions](Gears-Plan.md#decisions) and to
[issue-log.md](issue-log.md). Terms follow [glossary.md](glossary.md).

**Marks:**
- **Done** (with its date): built and tested.
- **Stub:** the screen exists, but the back end doesn't yet.
- **Planned:** agreed, not started.
- **Open:** a question still to settle.
- *(placement?)*: an item I wasn't sure where to put. Move it if it belongs elsewhere.

Items that don't fit any feature in the outline are in
[Not yet placed](#not-yet-placed-platform-and-cross-cutting) at the end.

---

## Feature: Gears UI

`@ternarytech-io/gears-ui`: the Vue 3 component library on Tabler 1.7.1. It lives in
`web/gears.ui`, in its own repository, and is published to npm. The Studio and every Application
are built on it.

- **Done 2026-10-31: Gears UI replaces Nuxt UI and Tailwind.** It has its own brand colors
  (primary `#3673d1`, darkest black `#1c1d1d`), dark and light modes, and Lucide icons bundled at
  build time (no CDN).
- **Done 2026-10-28: the Studio shell** (first on Nuxt UI, now on Gears UI):
  - a dark sidebar headed "Gears Studio", collapsible to an icon rail;
  - a top bar with ⌘K search over pages and projects;
  - card pages, stat cards and progress meters;
  - stepper wizards (setup, new project).
- **Done 2026-11-01: theme pieces** (built for the Theme Designer):
  - `TRadioGroup variant="tiles"`;
  - `TAccentPicker`, `TFontPicker`, `TRadiusPicker`, `TThemeBasePicker`;
  - `TNavPositionPicker`, `TDensityPicker`, `TContainerPicker`;
  - `TThemeScope`, `TImageUpload`, `TScaledFrame`.
- **Done 2026-11-01: `TAppLayout`,** the Application's frame, laid out by the theme. Since 0.2.1
  it has a menu button on small screens.
- **Done 2026-11-01: `TSortableTree`** (on SortableJS), used by the Navigation Builder.
- **Done 2026-11-01 (0.3.0): data components:**
  - `TChart` in the plugins entry, on ApexCharts 7 (an optional peer):
    - line, area, bar, column, pie and donut charts; `stacked`, `format`, `point-click`, and
      `options` for anything else;
    - colors come from the theme where the chart sits, and the chart redraws when the theme
      changes.
  - `TSparkline`: a wrapper over Tabler's own sparkline.
  - `TStatCard`: gains `trend` (with `trend-good="down"`) and `sparkline`.
  - `TDataGrid` / `TDataGridItem`: Tabler's datagrid (labels and values).
  - `TEditableTable`: search, pages, column kinds, `truncate`, selectable rows (with the count in
    the footer), editable cells (the whole cell is the target), and `manual` mode for paging on
    the server.
  - `TTable` gains `cellClickable` and `cell-click`.
- **Done: the theme radius scale.** The scale has six steps: 0, 0.5, 1, 1.5, 2 and 2.5. They map to
  Tabler's 0, xs, sm, md, lg and xl, and every button and field size follows the setting.
- **Done 2026-10-28: `CodeEditor`,** a generic Monaco component: language, text, read-only,
  completions, and the light/dark theme. It's bundled, and loads on first use. *(placement? It's a
  Studio component today, not part of Gears UI.)*
- **Release routine:** bump the version, commit and push, then publish with `npm publish --otp`
  (run by the user, who has the 2FA code).
- **Known issue #11:** an advanced select grows taller while it has focus.
- **Planned:** dialogs and toasts in the app runtime should open in the app's theme, not the
  Studio's.

## Feature: New Project Wizard

- **Done 2026-10-28: the wizard** at `/projects/new` (it replaced the dialog).
- **Done 2026-11-01: the base interface comes from the project's name.** The wizard derives the
  root namespace from the name ("Online Shop" → `OnlineShop` → `IOnlineShop`). Renaming the
  project later doesn't rename the interface.
- **Done:** the database provider, with PgSql as the default (D7).
- **Done 2026-11-01: the Development connection string.** It's required for server databases (the
  API checks it too), and optional for SQLite and LiteDB, which default to their own file.
- **Done 2026-11-01:** every new project starts with a Development environment.
- **Planned:**
  - the project's parts: Domain and API always; Worker and Application optional;
  - Has Application on the wizard *(placement? it's a Settings switch today)*;
  - a connection settings form built from `DatabaseSettings`' `[Display]` metadata, instead of
    one connection-string field (not done in Phase 3).

## Feature: Authentication Screen

- **Done (Phase 2): setup on first run (D6).** The admin signs in with their Ternary account, which
  activates the instance and makes them the first admin. Setup is guarded by a one-time code the
  server logs. Offline activation uses a license file. *(placement? Setup could be its own
  feature.)*
- **Done (Phase 2):**
  - cookie login for the Studio (D24);
  - Ternary-account sign-in, for users already linked to their account.
- **Done 2026-10-28:** a signed-out visit no longer loops on 401s.
- **Planned (Phase 9): SSO** for Gears users: OpenID Connect first, then SAML.
- **Planned:** linking a Ternary account by email, once the platform guarantees verified emails.
- **Known issue #6:** there's no app sign-in for people who aren't project members.

## Feature: Schema

Everything that defines a project's data: models, datasets, triggers and the generated code. The
git repository is the source of truth (D1), with the spec in `.gears/model.json`.

- **Done 2026-11-01: categories are removed.** A project's schema is one flat list of models, with
  one base interface (`IHelpdesk`) and one data source (`HelpdeskDb`). The API's routes are
  `api/{project}/{model}`. Older projects are moved onto the project's interface on their next
  save, with confirmation.

### Sub Feature: Model Builder

- **Done (Phase 3): the designer.**
  - It edits models, properties, relations and indexes. Validation errors map to fields by spec
    path.
  - A save generates the code, creates a migration, commits, and updates the Development
    database.
  - A diff view shows the changes with their risk (safe, risky, destructive). Risky and
    destructive changes need confirmation.
- **Done: migrations.** There's one migration per model change, and environments apply
  migrations rather than diffing. MongoDB and LiteDB skip migrations.
- **Done: renames.** A rename pins the stored name (`[DbTable]`/`[DbColumn]`), so data is kept on
  every provider.
- **Done 2026-11-01:** models are listed directly, with a search, instead of the category tree.
- **Done 2026-11-02:** the **Dataset** property kind (see [Datasets](#sub-feature-datasets)).
- **Planned (milestone 2):** group access per model (Create, Read, Update and Delete).
- **Open: Number Min and Max values.** They're shown under a number's advanced settings but are
  disabled. Still to decide:
  - whether they become `[Range]`, check constraints, or both;
  - which number types they apply to;
  - how forms enforce them.
- **Known issues:**
  - #2: one-sided has-many relations can't be listed in views.
  - #3: one-to-one relations can't be shown or set.
  - #8: owned types and enums can't be edited in the designer.
  - #10: Ternary.Code writes `double` attribute arguments without a suffix.
  - #9 (moving a model between categories leaves its data behind) is moot now that categories are
    gone.

### Sub Feature: Model Builder Advanced

**Not started** (added 2026-11-03; reviewed and clarified the same day). Not planned for a step
yet.

**Layout:** the Model Builder's center container gets a tabbed header.
- **Basic:** the properties list, as today. It also has a **"Make model abstract"** toggle.
- **Advanced:** advanced options, starting with the base model.

**Base models** (decided 2026-11-03): C#'s rules.
- A model has at most **one base model**. The base can be:
  - an **abstract model**: an abstract class, used only as a base, with no records of its own;
  - a **record model**: an ordinary model with its own records, extended by the new one.
- A base model can have its own base, so shared shapes are built by chaining (Person → Employee
  → Manager). Abstract models aren't interfaces, so a model can't combine two of them.
- The inherited properties are listed first on the Basic tab: **read only**, and not sortable.
  Overriding them (virtual or abstract properties) waits until after MVP.

**Abstract models** (decided 2026-11-03): built but never stored. They're shortcuts for common
shapes, such as people or addresses.
- They can have properties, relations, indexes and dataset properties, as in code. That saves
  setting these up again on each derived model.
- An existing model **can't be made abstract**. The toggle is only for new models.
- Applied to a model on the Advanced tab, as its base.
- **Finding (from reading the code, still to prove with a test):** this may need little from
  Ternary.Data.
  - Ternary.Data maps only concrete record classes (`IsValidType` skips abstract ones).
  - EF Core doesn't map an abstract base class that nothing maps, so its properties become
    columns in each derived model's table.
  - The CSV, MongoDB and LiteDB paths also read inherited properties.

**A record model as a base: how it's stored.** The builder chooses on the hierarchy's root model;
EF needs one strategy per hierarchy.
- **Table per hierarchy (TPH):**
  - The whole hierarchy is in one table, with a discriminator column naming each row's type.
  - Querying the base model is simple. The table gets wide, with nullable columns.
- **Table per type (TPT):**
  - Each type has its own table. The base table holds the shared properties.
  - A derived table holds only its own properties, linked to the base table's row by a foreign
    key.
  - Suits derived models that differ a lot.
- **Table per concrete type (TPC):** each concrete model has its own table, with every property,
  inherited or its own. It avoids joins, but repeats the base's columns in each table, and
  changing the base changes every table.
  - *Lowest priority (decided 2026-11-03):* it's a poor fit for querying a base model, and may
    never be built. It's listed because it might suit someone.
- **Querying a base model** returns the derived models' records too.

**Findings (2026-11-03):**
- **Ternary.Data needs changes for a record model as a base.**
  - Today it maps each concrete record class on its own: its own table (`ToTable`) and its own
    key setup.
  - With `Employee : Person`, EF makes Person the base type of Employee. Setting up a key on the
    derived type then throws, and giving it its own table quietly makes it TPT.
  - It needs a way to name the strategy on the root (an attribute, say). It should only set up
    the key on the root, and name the discriminator for TPH.
  - Keys are generated in code (`KeyValueGenerator`), not by the database, which TPC needs.
- **Providers:**

  | Provider | TPH | TPT | TPC |
  |---|---|---|---|
  | PgSql, MsSql, MySql, SQLite (EF Core) | yes | yes | yes |
  | MongoDB (MongoDB's EF Core provider) | yes, a discriminator in one collection | no | no |
  | LiteDB (Ternary.Data's own mapping) | needs work in Ternary.Data.LiteDb | doesn't apply | roughly today's behavior |
  | CSV (one record type per file) | no | no | no |

  Abstract bases work on every provider, CSV included.
- **Elsewhere in Gears:**
  - **Ternary.Data.Query's SQL translator** assumes one table per model. TPH needs a
    discriminator filter, TPT a join to the base table, and querying a base model under TPC a
    UNION. EF's LINQ queries handle this themselves; "Edit as SQL" doesn't.
  - **The review and migrations:** a change to a base changes every derived model's table, and
    renames pin `[DbColumn]` there. Changing a hierarchy's strategy once it has data moves rows
    between tables, which is destructive.
  - **The code round trip:** Ternary.Code would have to write base classes, and the CLI's code
    ingest would have to read them back instead of refusing them.

**A data source model saved in the Project Database** (clarified 2026-11-03). A data source's
model is loaded into memory to do something with its data. Keeping it in memory, or reloading it
again and again, isn't efficient.
- **The project's interface marks where a record is stored.** To migrate a data source's model
  into the Project Database, the model must also implement the project's interface (`IHelpdesk`,
  `IOnlineShop`). Otherwise it can't be sent or saved through the service.
- The project's interface **isn't needed** when the data is only loaded for a while, or is sent
  to another database or an API.
- **Conversion options:**
  - Values whose types don't match need conversion options set.
  - Conversion can also be set when the types match.
  - Options can be assigned to one or more data sources.
- This leads into automations that move data between systems. See
  [Migration and conversion options](#migration-and-conversion-options-added-2026-11-03).
- **One class in two data sources** (clarified 2026-11-03): Ternary.Data allows it, but a record
  is migrated, not simply saved again.
  - A record's `Key` must be unique and generated by the system.
  - So a record is copied with `IRecord.Clone()` (Ternary.Data.Core's `ReflectionExtensions`).
    It copies the values and leaves out `Key`, `Version` and `TimeStamp`, so the target gives
    the copy its own.
  - **Leaning (2026-11-03): a model per data source.** Each data source the data goes to gets its
    own model class, rather than one class with several record interfaces (where the first
    interface would be the primary data source).
    - It fits the planned import processes: a data source's model is mapped onto a Project
      Database model, with conversions between them.
    - Each model stays ordinary for its own data source. A CSV model reads columns by position;
      a Project Database model has a table, a key and migrations.
  - **It must feel fluid in the Studio.** The Studio's audience is mostly not developers;
    developers will likely prefer the CLI.
    - **Planned: a button that copies a model to another data source,** such as a CSV model to
      the Project Database, with its properties. The copy is a new model on that data source's
      interface (`IHelpdesk`), with its own key and migrations.
    - *Open:* whether the copy and the original share an abstract base model, so their common
      properties are defined once. The lean is a plain class per data source.
    - *Open:* whether the copy stays linked to the original (offering to carry later changes
      across, and setting up the conversion mapping), or is independent once made.
- *Open:* whether this section's conversion options and the External Data Sources migration
  options are one feature. If so, keep it in one place.

**Changing a schema that's in use** (raised 2026-11-03; worth its own discussion).
- Some schema changes aren't possible on a database that has data in it, such as making a model
  abstract or changing a hierarchy's strategy.
- *Idea: a "Publish" step.*
  - Before a schema is published, the builder can make any change, and Gears recreates the
    database from the spec. That's why the schema, dataset values and other configuration are
    kept in the spec.
  - Once published, Gears treats the schema as in use, and only some changes are allowed.
- *Later:* processes that back up the existing database, create the new schema and migrate the
  data in. To be discussed when the automation features are built.

**Pasting a C# class** (after MVP, if ever; still an early idea).
- It's for taking properties from existing contracts and DTOs.
- Gears assigns the interfaces and the rest.
- The Phase 4 code reader already parses C#, and may be reusable.

### Sub Feature: Datasets

Lists of values that properties choose from, such as Priority (Low, Medium, High) or Tags. Each
dataset is a class on the base interface (`Priority : IHelpdesk`), and its options are kept in
`.gears/datasets.json`.

- **Done 2026-11-02, step 1: datasets in the schema.**
  - The options: backing kind (Text, or Int, Long, Double or Decimal from the grouped type list),
    select one or multi-select, allow creating new values, and promote values.
  - A property using a dataset is a relation: select one is a has-one; multi-select is a
    one-sided many-to-many with a join table.
  - Multi-select isn't offered on MongoDB or LiteDB yet.
  - The Model Builder's Dataset kind picks which dataset a property uses.
- **Done 2026-11-02, step 2: values in the app.**
  - App pickers (`DatasetPicker`) choose one value or several, and can add a new one when the
    dataset allows it.
  - Ternary.Data.Api gains related-records routes for has-many relations.
- **Done 2026-11-02, step 3 (reworked after review): values in the draft.**
  - Values are edited with the model and committed with it.
  - Saving writes them to Development after migrating, through `gears-db datasets` in the app's
    own process.
  - The section has two columns: settings, and the values.
  - Promotion copies the values of datasets with Promote values on.
- **Done 2026-11-02, step 5: data and display values, and sorting.**
  - Each value has three fields:
    - Order: read only, renumbered when values are dragged or sorted;
    - Data Value: typed to match the dataset;
    - Display Value: always text.
  - Five sort options: by data value or display value, ascending or descending, or None (use the
    order I set). The chosen sort becomes an index in its direction.
  - Data and display values are both unique, ignoring case.
  - **Retired values:** a removed value that records still use is kept, marked `Retired`.
    - Pickers don't offer it.
    - A record that has it shows the field in error and can't be saved until the field is
      changed.
    - Once nothing uses it, a later save or promotion deletes it.
- **Planned, step 4: query-backed datasets.** A dataset is given a saved query, and its options are
  the query's rows. Allow creating new values doesn't apply.

### Sub Feature: Event Triggers

- **Stub (milestone 1, 2026-11-01):** the menu entry and a placeholder page.
- **Planned:**
  - model triggers: On Create (before the new record is saved), On Before Save (custom
    validation), On After Save (more logic, such as updating another record) and On Delete;
  - query triggers: On Before Execute and On After Execute.

### Sub Feature: Code

- **Done 2026-10-28:** a read-only view of `Models/Generated`, in the `CodeEditor`.
- **Done (Phase 4): developers edit models in code (D2)** and push the changes with the CLI. The
  server reads the code back into the spec and refuses code the spec can't express. *(placement?
  The CLI round trip could also sit with [Developer CLI](#developer-cli-and-the-round-trip).)*
- **Planned:** editing in the Studio.

## Feature: Query Builder

A page where project members query an environment's Project Database. Its engine is the
**Ternary.Data.Query** library (in the Ternary.Data repository, with no dependencies). It
translates a provider-neutral `QueryModel` into SQL for PostgreSQL, SQL Server, MySQL and SQLite,
into MongoDB commands, and into LiteDB queries.

- **Done 2026-11-01:** the query uses the environment selected in the top bar (the Query Builder's
  own select is gone).
- **Planned: a Data Source select,** defaulting to the Project Database, ready for
  [External Data Sources](#feature-external-data-sources).
- **Known issue #4:** some queries fall back to filtering in memory.

### Sub Feature: Filter UI

- **Done (Phase 5): the filter builder.**
  - Pick a model and its columns.
  - Nest all/any groups up to three levels, with the operators each type supports.
  - Sort on several fields.
- **Done 2026-10-29:** relations can be queried through their generated foreign keys.
- **Done 2026-11-01: Summarize.** Group by fields (dates by year, month or day), with totals:
  count, sum, average, minimum and maximum. The database works the totals out. LiteDB's totals are
  worked out in memory, over every document. *(placement? It could be its own sub feature.)*
- **Known limit:** LiteDB sorts by one field.

### Sub Feature: Query Editor

- **Done (Phase 5): "Edit as SQL/JSON".** It opens the translation in the Monaco editor to run a
  hand-written query.
- **Done: read-only by default,** enforced by the database where it can be. Raw SQL must be one
  statement, and raw MongoDB commands are limited to read commands.
- **Done:** only Owners can turn on "Allow changes", and only on Development.
- **Known issue #1:** rows written with a raw query need a valid `Version`, or the app's list route
  fails for the whole table.

### Sub Feature: Query Saving

- **Done: saved queries.** Since 2026-11-01 they open in the environment selected in the Studio.
- **Planned:**
  - Saved queries are available to the whole system. In an Application, a group must be given
    access to one.
  - Queries are assigned to components that show data (tables, data grids, charts, stat cards).
  - Queries stay in the Gears database and become promotable through configuration export and
    import (see [Not yet placed](#configuration-export-and-import)).

### Sub Feature: Query Results

- **Done (Phase 5):**
  - pages of results, with the total;
  - at most 1,000 rows per query;
  - the live translation (the native SQL or command) shown beside the results.
- **Done 2026-11-01: summarized results.** The groups come first, then the totals, and the total
  count is the number of groups. Columns and sort follow the summary.
- **Done 2026-10-28 (Phase 6):** any environment can be queried: read-only outside Development,
  against the model at that environment's commit.

## Feature: External Data Sources

A top-level menu entry beside Schema and the Query Builder. It's a data feature, not part of the
App Builder.

- **Stub (milestone 1, 2026-11-01):** the menu entry and a placeholder page.

### File-based data sources: CSV first (added 2026-11-03)

A file-based data source is a kind of file, such as a regular export from another system, whose
shape a builder models once. The kinds so far are CSV and XLSX; more come later.

**What it's for (clarified 2026-11-03).** A CSV usually means a one-time import, or a regular import
of data exported from another system. So the model, and the queries, modules and processes built
on it, matter more than any one file's data. A builder uses a sample file to:
- design the model (columns, types, conversions);
- build queries, then modules and components to view the data;
- build processes that import it.

Two examples of where that leads:
- **An ad-hoc import, by an app user.** A page made for one kind of file, such as new customers
  exported from another system, has a drop zone.
  - The user drops this week's file. The app parses it with the model (types and conversions)
    into an in-memory database, for that user's session only; past files aren't needed.
  - The builder's components on the page work over it: charts summarizing the data, a table to
    filter and review it, and buttons that start an automation (store it in the Project Database,
    or send it to another system).
  - This is quicker than opening the file in Excel, formatting columns and turning on filters.
- **A process, by a builder.** An automation's trigger watches a folder for new files.
  - A new file is imported into memory with the model, and the file moves to a "processed" folder.
  - The data is written to the Project Database with the right types, values converted to the
    formats the models need.
  - An id in the file decides whether a record is updated or created.

**The External Data Sources page** lists the project's external data sources (name, kind,
description, file) and has a **New data source** wizard:
1. **Kind:**
   - **File Based**, with the sub options **CSV** and **XLSX** (more later);
   - **External Database:** a stub;
   - **API Data Source:** a stub.
2. **Options** for the kind. For CSV these are the Csv library's `CsvOptions`, one field each:
   - Rows to skip (`RowsToSkip`);
   - Separator (`Separator`; empty means detect it from the header row);
   - Trim data (`TrimData`);
   - Headers: present or absent (`HeaderMode`);
   - Validate the column count (`ValidateColumnCount`);
   - Return empty for a missing column (`ReturnEmptyForMissingColumn`);
   - Aliases (`Aliases`: groups of names for one column);
   - Allow new lines in quoted values (`AllowNewLineInEnclosedFieldValues`);
   - Allow `\"` to escape a quote (`AllowBackSlashToEscapeQuote`);
   - Allow single quotes to enclose values (`AllowSingleQuoteToEncloseFieldValues`);
   - Allow quoted values (`AllowEnclosedFieldValues`);
   - Rename duplicate headers (`AutoRenameHeaders`);
   - New line (`NewLine`).

   `SkipRow` (a function) and the header comparer aren't offered: Gears keeps the defaults (skip
   empty rows and rows starting with `#`).

   For XLSX (decided 2026-11-03), the Spreadsheet provider's one option:
   - Header row (`HeaderRow`, 1-based): rows above it, such as a title, are skipped. A sheet with
     an Excel Table is read from the table instead, with its own header row and columns.
3. **Name, description and file:** a drop zone, or a file picker.

**Finishing the wizard:**
- The file goes into the **Project Database's file store** for the selected environment.
- The server reads the header row with the Csv library and the chosen options. Without headers,
  the columns are named `Header0`, `Header1`, … by index.
- The user lands in the **Model Builder** with the new data source selected and its one model
  drafted. Each column is a property, and every property defaults to text for now.

**Decided (2026-11-03):**
- **The definition lives in git beside the schema** (`.gears/datasources.json`): kind, options, name,
  description and the file's name. It's committed and promoted with the schema, since the
  generated code depends on it. The file itself isn't in git.
- **Each environment uploads its own file.** Promotion carries the definition and the model, not the
  file. An environment without a file says so, and its app can't read that data source until one
  is uploaded.
- ~~Queries go through the app's API, which loads every CSV at startup.~~ Replaced 2026-11-03:
- **Files are loaded into memory on demand, not at startup** (revised 2026-11-03).
  - Neither the app nor Gears loads every stored file when it starts.
  - In the Studio, a builder loads a data source's file when they need it. Gears parses it once,
    typed by the model, into memory on the Gears server, and keeps it for the session.
  - Large files (500k rows of 10–15 columns) take time to parse, so a load is reused, not
    repeated.
  - A load can take only the first rows (the first 1,000, say) when the aim is building the
    model, queries or processes rather than reading all the data.
  - Disposing of a load nobody is using (stale) is worked out later.
- **Queries on a data source run in the Studio, against its loaded data** (revised 2026-11-03), so
  queries, then modules and components, can be built for external data sources, CSV included.

**Model Builder:**
- A **Data Source** select sits above "+ New model". It always lists the Project Database, then the
  external data sources.
- Selecting a data source lists only its models.
- A CSV data source has exactly one model, since a CSV file holds one record type, so "+ New model"
  is unavailable there.
- Its properties can be renamed and retyped; renaming keeps the column. Relations and datasets
  aren't offered on it.

**Code (on save and build):**
- **The base interface:** the data source's name in Pascal case (`I` + name, for example "Customer
  List" → `ICustomerList`), through the same identifier rule as the project's interface.
- **The model:** a record class on that interface. Each property reads its column **by position**
  (`[DbColumn(0)]`), with or without headers (decided 2026-11-03). The Csv provider checks the
  position before the name, so renaming a property, or its label, never loses its column. The
  drafted label is the header in title case (`FIRST_NAME` → "First Name"), and the name follows it
  (`FirstName`).
- **The data source and provider:** `{Name}Db : CsvDataSource<{Model}>` and
  `{Name}Provider : CsvDataSourceProvider<{Model}>`. The CSV provider is registered for the record
  class, not the interface.
  - Ternary.Data.Code gains the CSV provider shape.
  - Gears allows a record interface per external data source, beside the project's own.
- **No migrations:** CSV has no database to migrate.
- **In the app** (revised 2026-11-03): no file is loaded at startup. The app reads a file when one
  is imported: by a user on a page (the ad-hoc import), or by a process. It reads into an
  in-memory database for that session or run, with the generated model and the data source's
  options.

**Loading in the Studio** (planned 2026-11-03):
- **What's loaded:** the selected environment's file, from the copy Gears keeps, or a file the
  builder drops in. No app or build is needed.
- **How:** with the Csv library and the data source's options. Each value is converted to its
  property's type with Ternary.Data.Conversion, the converters the Csv provider uses.
  - A value that doesn't convert doesn't stop the load. It's counted and listed by line, column
    and value, so the builder can fix the model's types and conversions.
- **How much:** all rows, or only the first N (1,000 by default when building).
- **Shown:** rows read, how long it took, and roughly how much memory it holds. A Reload button,
  and an Unload button.
- **Whose:** each builder's own (decided 2026-11-03). One builder can load the first 1,000 rows
  while another loads the whole file; Reload and Unload affect only your own load.
- **Kept:** until it's unloaded, or the Gears server restarts.
  - It's marked stale when the environment's file or the model changes, and offers to reload.
  - Disposing of an idle load automatically comes later.

**Query Builder:** a **Data Source** select above "+ New query", listing the Project Database and
the external data sources. With a data source selected:
- the model list is its model;
- queries run on the Gears server against the loaded data, in memory: filters, sorts, pages and
  summaries, with Ternary.Data.Query's in-memory evaluation (`LinqTranslator`, `QuerySummarizer`);
- when nothing is loaded, it offers to load the file (all of it, or the first rows);
- there's no "Edit as SQL";
- saved queries on a data source can be used by modules and components, like any other.

**Studio menu:** a **File Storage** entry, built 2026-11-04 (see [File Storage](#feature-file-storage)).
Since then a data source's file is uploaded straight into the environment's file store; Gears no
longer keeps its own copy.

**Steps** (a review after each):
1. **Studio UI:**
   - the External Data Sources list and wizard (the kind, the CSV options, the name, description
     and drop zone);
   - the Data Source selects in the Model Builder and Query Builder;
   - the File Storage stub.

   Stubbed where the back end isn't there yet.

   *Built 2026-11-03, waiting for review:*
   - **External Data Sources page** (`DataSourcesPanel`): the list, and the wizard at `?new=1`.
     - Kind: File Based with CSV; XLSX, External Database and API Data Source are shown as coming
       soon.
     - CSV options: every `CsvOptions` field, in Header row, Values and Columns groups.
     - Details: a file drop area (`TFileUpload`), a preview of the columns and first rows as
       they'll be read, then the name (it shows the interface, such as `ICustomers`) and
       description.
   - **Model Builder:** finishing the wizard lands here with the data source selected and its
     model drafted, one text property per column.
     - Each property keeps its column's position (`PropertyModel.column`), shown on its line as
       `column 1 (FIRST_NAME)`. A property added by hand gets the next column.
     - The Data Source select lists the Project Database and the external data sources.
     - On a data source, "New model" is off once it has its model, and relations and datasets
       aren't offered.
   - **Query Builder:** the Data Source select. An external data source shows a "coming" state.
   - **Menu:** File Storage, as a planned section.
   - **Stubs:**
     - data sources are kept per project in the browser (`dataSources.ts`);
     - the file is only read in the browser, for its columns (`previewCsv`, close to the Csv
       library's rules);
     - models gain `source` (the data source's name), but Save and build is off while the draft
       has a data source's model.
2. **Definitions and files:**

   *Built 2026-11-03, waiting for review:*
   - **Data sources are part of the model document**, drafted and saved like datasets
     (`ModelDocument.DataSources`; a model's `Source`; a property's `Column`).
     - The wizard adds the data source and its drafted model to the Model Builder's draft.
     - Save and build commits them to `.gears/datasources.json`: the definition, the columns it
       was made from, and its model, until step 3 generates the code.
     - The spec keeps only the Project Database's models (`ExternalDataSources.Without`).
     - Validation:
       - names unique, and their interfaces too;
       - one model each, with values only and no relations;
       - each column read once.

       Issues point at the full document's models.
     - The review lists data source changes, all safe.
   - **The preview is read by the server** with the Csv library (`CsvPreview`): the wizard sends
     the file's first 256 KB.
   - **Files, per environment** (`DataSourceFiles`, the `gears_data_source_files` table):
     - An upload is kept by Gears under `data/files/{project}/{environment}/{source}/`. A new
       upload replaces the old one.
     - It's written into the Project Database's file store by the app's new `gears-db files`
       command. That command creates the file store's tables when missing, and replaces the data
       source's earlier file (found by the `gears.dataSource` metadata).
     - When it's written:
       - if the data source is already saved in that environment, by a run of its own
         (`DatabaseService.UploadFileAsync`);
       - otherwise, by the save (Development) or promotion that brings the data source there;
       - Recreate database writes every file again.
     - Endpoints: `POST /api/projects/{id}/data-sources/preview`, plus GET and PUT on
       `…/environments/{kind}/data-source-files[/{source}]?fileName=`.
   - **Studio:**
     - The list reads the draft and marks data sources that aren't saved yet. It shows each one's
       file in the selected environment (written, or waiting), with Upload or Replace.
     - Removing a data source takes it and its model out of the draft.
     - The Model Builder saves data source models.
     - The Query Builder lists the saved data sources.
     - New `modelDraft.ts` shares the draft between pages.
   - **Tests:**
     - core `DataSourceTests`: options round trip, issue paths, checks, the review, previews;
     - server `DataSourceTests`, on SQLite:
       - the preview;
       - a file uploaded before the save, waiting, then written by it;
       - a replacement written straight away;
       - Testing's file written by the promotion.

   *Reviewed 2026-11-03: works as expected.*

   The steps below were re-planned on 2026-11-03, after the clarifications above. Code
   generation moves after the Studio's loading and queries, and the app no longer loads files at
   startup.
3. **Loading into memory in the Studio** (above):
   - loading an environment's file (all of it, or the first rows) into memory on the Gears
     server, typed by the model;
   - conversion problems listed;
   - the load's status, Reload and Unload, and marked stale when the file or the model changes.

   *Built 2026-11-03, waiting for review:*
   - **`DataSourceLoads`** (Gears.Core, a singleton) keeps each builder's loads in memory, one
     per environment and data source.
     - A load reads Gears' copy of the environment's file, streamed with the Csv library and the
       data source's options. Rows are kept as typed values (`object?[]`), ready for step 4's
       in-memory queries.
     - It's typed by the model **as the builder has it in the draft**, saved or not, so types can
       be tried before saving.
     - Values convert with Ternary.Data.Conversion's `DataTypeConversionProvider`, as the Csv
       provider does. A value that doesn't convert is left empty and listed (line, column,
       property, value, why). So is an empty value for a required property. The first 500 are
       listed, and all are counted.
     - All rows, or the first N. A new load replaces the builder's earlier one; loads of the same
       data source by the same builder wait for each other.
     - Unloaded on request, when the project is deleted, or when Gears restarts.
   - **Endpoints** (Builders, each acting on their own loads):
     `GET|POST /api/projects/{id}/environments/{kind}/data-source-loads`,
     `GET …/{source}/rows?skip=&take=` and `DELETE …/{source}`.
   - **Studio:** a **Data** button on each data source opens its load card below the list:
     - rows to load (the first N, 1,000 by default, or every row), then Load, Reload and Unload;
     - the file, rows read, time taken, rough memory, when it was loaded, and how many values
       didn't convert;
     - the values that didn't convert, then the rows, 25 a page;
     - **out of date** when the environment has another file (checked by the server), or the CSV
       options or the model changed in the draft (checked by the Studio), with Reload;
     - the list notes "You've loaded n rows" on the data source.
   - **Measured:** 500,000 rows of 12 columns (53 MB) loaded in 3.1 s and hold roughly 250 MB;
     the first 1,000 rows took 16 ms.
   - **Tests:** server `DataSourceTests` loads a file typed by an unsaved model: problems by
     line, typed pages, the first rows only, stale after a new upload, and unload.
4. **Queries on loaded data:**
   - the Query Builder's Data Source select running queries in memory against the load;
   - saved queries on data sources, ready for modules.

   *Built 2026-11-03, waiting for review:*
   - **Ternary.Data.Query gains `MemoryQuery`.** It runs a `QueryModel` over records in memory,
     each a lookup of a stored name's value, as `QuerySummarizer` takes them. No LINQ provider or
     typed class is needed, so the app's ad-hoc import (step 6) can use it too.
     - It follows `LinqTranslator`'s rules: text matching ignores case, and "not" conditions and
       comparisons don't match empty values.
     - Sorting puts empty values first. Summaries go through `QuerySummarizer`.
     - Tests: `MemoryQueryTests` (5).
   - **Gears:** `DataSourceLoads` gives a load as a query source (the model, with a field per
     property) and runs queries on it, at most 1,000 rows like the Query Builder.
     - A load now records its model's name, which queries name as their source.
     - New endpoints: `GET …/data-source-loads/{source}/schema` and
       `POST …/data-source-loads/{source}/query`.
   - **Query Builder:**
     - The Data Source select lists the data sources as the Model Builder's draft has them.
     - With one selected and nothing loaded, it offers to load the first N rows (1,000 by
       default) or every row.
     - Once loaded:
       - the builder works as for the Project Database: model, columns, filters, summaries, sort
         and pages;
       - a strip shows the rows loaded, notes when only the first rows were loaded, and marks the
         load out of date, with Reload and Manage (the load card on External Data Sources).
     - There's no Editor tab and no "Edit as SQL" for a data source.
     - The out-of-date check is shared with the load card (`staleReasons`).
   - **Saved queries:** a data source's query keeps `dataSource` in its definition, and opens on
     that data source. No new columns were needed. Running saved queries for modules comes with
     the Module Builder.
   - **Measured:** over 500,000 rows (in `MemoryQuery`):
     - a filter with a page: 0.27 s;
     - a filter, sort and page: 0.2 s;
     - sorting every row: 0.25 s;
     - grouping by month with a count and a sum: 0.57 s.
   - **Tests:** server `DataSourceTests` also queries the load: the schema, a filter, and a sum.
5. **Code generation:**
   - Ternary.Data.Code's CSV shape;
   - Gears merging and generating a record interface per data source, with its CSV data source
     and provider (pushes allowed to carry them);
   - no loading at startup.
6. **The ad-hoc import in the app:**
   - a page component with a drop zone, which parses the file with the model into an in-memory
     database for the user's session;
   - the page's components (tables, charts) and buttons working over it.

   It needs the Page Builder and Module Builder.
7. **Import processes:**
   - the Migration and conversion options (below);
   - a process that imports a file and writes it to the Project Database, converting values and
     updating or creating records by an id;
   - a trigger that watches a folder, and moves processed files.

   It needs the work engine (Phase 8).
8. **XLSX:** its options page, and the spreadsheet provider (`SpreadsheetDataSource`: a sheet per
   model).

   *Built 2026-11-03, waiting for review* (steps 1–4 for a workbook; its code generation comes with
   step 5's):
   - **Ternary.Data.Spreadsheet gains `WorkbookSheet`.** It reads a sheet without a record type:
     where the data sits (an Excel Table's range, or the header row and its used cells), the headers
     by position, and the data rows, skipping blank ones. The provider's own `SheetLayout` now uses
     it, so both read a sheet the same way. Tests: `WorkbookSheetTests` (3).
   - **A sheet per model.**
     - A workbook data source keeps its header row (`xlsx.headerRow`) and its sheets with their
       columns (`sheets`), as CSV keeps `columns`.
     - Each of its models names its sheet (`RecordModel.Sheet`, the generated `[DbTable]` to come).
     - In `.gears/datasources.json` a workbook has `models`; a CSV file keeps `model`.
     - Validation: a model per sheet, with a sheet name Excel allows; the header row is 1 or more.
   - **The wizard:** XLSX is offered under File Based.
     - Options: the header row.
     - Details: the server reads the dropped workbook (`XlsxPreview`, at
       `POST …/data-sources/preview-xlsx`) and lists its sheets with their columns and row counts.
       The builder chooses which become models (all with a header row, at first), with a preview
       of each.
     - A blank header is named by its column's letter. Sheets with nothing on the header row
       aren't offered.
     - Finishing drafts a model per sheet chosen, named after it.
   - **Model Builder:** on a workbook, "New model" drafts a model for the next sheet without one,
     until every sheet has one. A model shows the sheet it reads, and its columns' headers come
     from that sheet.
   - **Loads:** a load reads every model of a data source at once: the workbook is opened once,
     and each model reads its sheet through the Spreadsheet provider's cell conversion
     (`CellValueConverter`).
     - Cells keep their types: a number cell converts straight to a number, a date cell to a date.
     - Text cells go through Ternary.Data.Conversion, as the provider does.
     - Error cells (such as `#N/A`) and values that don't convert are listed by row, like CSV's.
     - The first N rows apply to each sheet.
     - The load card shows a tab per model.
     - The request now carries `models` (a list), and the rows, schema and query endpoints take
       `?model=`.
   - **Query Builder:** a workbook's loaded models are its model list. Loading reads them all.
   - **Tests:**
     - core `DataSourceTests`: the options round trip and checks for a workbook, and the preview;
     - server `DataSourceTests`: a workbook previewed, uploaded and loaded as two models (a
       title row above one header, an Excel Table on the other), with problems, typed rows, the
       schema and a sum.

**Open:**
- Whether a CSV data source becomes writable: saving changes back to the file store.
- When an idle load is disposed of, and how much memory loads may hold in all. Loads are per
  builder, so large files count once for each builder who loads them.

**Decided (2026-11-03):** each environment's file stays in its Project Database too (step 2), so the
app and its processes can read it there.

### Migration and conversion options (added 2026-11-03)

For a data source whose data is meant to move into the project, such as an old system's export
converted into the Project Database's models.

- **Planned: the wizard asks.** The wizard's last page (Name, description and file) gets a checkbox:
  **"Create a migration process for this data source"**, off by default.
- **Planned: a migration and conversion step.** With the box checked, the wizard has another step
  after the details page. Its options are still to be decided: for example, the target models,
  column mappings, and value conversions.
- **Planned: a shell migration process.** Finishing the wizard with the box checked also creates an
  empty migration process for the data source, once migration processes exist. They will most
  likely be built on the work engine's workflows (see
  [Work engine and workflows](#work-engine-and-workflows-phase-8)).

**Open:**
- What the migration and conversion step asks.
- What a migration process is: a workflow on the work engine, or something of its own.
- Where migration processes are listed and run, and whether they're promoted.
- Whether the box can be checked later for a data source that already exists.

### Other external data sources
- **Planned (Phase 7): existing database → model (D11b, D12).**
  - Read the schema with EF Core's design-time model.
  - **Import** the schema (optionally with data) into the project, or **connect** to it live as an
    `ExternalConnection`.
  - A live connection is always read-only: `[ReadOnlyAccess]`, no migrations, no drops.
- **Planned (Phase 7): CSV and spreadsheet → model.**
  - Property types are inferred from sampled rows.
  - The user reviews the result in the Model Builder, then optionally imports the rows.

  *(placement? This creates models, so it might belong under Schema instead.)*
- **Planned (Phase 7): an API connector framework (D13)** for developers:
  - an `ApiDataSource` base and pluggable auth;
  - paging, rate limits and retries;
  - a file connector base (`IFileStore`);
  - one reference connector.
- **Planned (v2): pre-built connectors** for Supabase, Airtable, Google Sheets, Google Drive and
  more.

## Feature: File Storage

A top-level menu entry beside External Data Sources (added to the plan 2026-11-04). The first phase
covers **Database File Storage** (see [glossary.md](glossary.md)): the file store in the Project
Database of the environment selected in the top bar. External and API file storage come later.

- **Stub (2026-11-03):** the menu entry and a placeholder page.
- **Built 2026-11-04, waiting for review:** steps 1–3 below.

**What Ternary.Data has today:**
- Every provider has a file store (`IFileStore`): upload, download, update and delete.
- Each file has a record (`FileRecord`, in the `storage` schema):
  - its file name, MIME type and size in bytes;
  - `Metadata`: text keys and text values (`FileMetadata`, a `Dictionary<string, string>`), stored
    as one JSON value.
- A file record has **no upload date and no uploader** of its own.
  - Every record's `Version` holds created and updated dates and names, but they're core system
    properties: the names are the process's Windows or Linux user (`Environment.UserName`).
  - `TimeStamp` is the record's concurrency token, not a date.
- **Where Gears keeps data source files today** (step 2 of External Data Sources): in two places.
  - **Gears' own copy,** on the Gears server's disk (`data/files/{project}/{environment}/{source}/`),
    recorded in Gears' database (`gears_data_source_files`). Studio loads read this copy.
  - **The Project Database's file store,** written by the app's `gears-db files` command, for the
    app and its processes.
  - The copy exists because Gears writes to a Project Database only through the built app (which
    creates the file store's tables), and a file can be uploaded before its data source is saved
    in that environment. Gears does read Project Databases directly: the Query Builder's
    `QueryRunner` uses each provider's own driver, read-only.
- The metadata is already used two ways:
  - Gears marks an external data source's file with `gears.dataSource`.
  - `FileRecord.AddMetaData(record)` links a file to a record: the record's id is the key, and its
    type's name is the value.

**Decided (2026-11-04): Gears opens the file store directly,** with Ternary.Data's own file store
classes for the environment's provider, not through the app.
- The Files browser, the storage page and the Recycle Bin read it; upload, delete, restore and
  purge change it.
- `FileRecord` is a Ternary.Data type, so no generated code or build is needed. Gears.Core already
  references every provider.
- Gears creates the file store's tables when they're missing, as `gears-db files` does today.
- **Data source files follow** (a change to External Data Sources' step 2):
  - An upload goes straight into the environment's file store, marked with `gears.dataSource`.
  - Gears' own copy (`data/files/…`, `gears_data_source_files`) goes, and with it the "waiting to
    be written" state and `gears-db files`.
  - Studio loads read the file from the file store.
  - Recreate database would delete the files with the database, so it keeps them and writes them
    back afterwards.
  - Promotion still doesn't carry files: each environment uploads its own.

**Steps** (a review after each; started 2026-11-04):
1. **Ternary.Data:**
   - `FileRecord` gains `Status` (`FileStatus` flags), `UploadedAt`, `UploadedBy`, `DeletedAt`,
     `DeletedBy` and `Tags`. Uploads stamp `UploadedAt`.
   - File store helpers: list files without their content, delete (hide), restore, purge, and set
     tags.
   - The EF builders' `UpdateTables` also adds missing columns to existing tables, so file stores
     made before this get the new columns. MongoDB and LiteDB need nothing.
2. **Gears, back end:**
   - opening an environment's file store directly;
   - endpoints: list, totals, upload, download, delete, restore, purge, and tags;
   - data source files moved onto the file store: Gears' copy and `gears-db files` go, loads read
     the file store, and Recreate database keeps the files.
3. **Studio:** the Database Storage and Files pages. Until the Recycle Bin exists, the Files page
   has a Deleted filter with Restore and Purge.
4. **Later:** the File property kind, linking and orphans (`Attached` and `Orphaned` are set
   then), the Recycle Bin, and Retention.

*Built 2026-11-04, waiting for review* (steps 1–3):
- **Ternary.Data:**
  - `FileRecord` gains `Status` (`FileStatus`: `None`, `Attached`, `Orphaned`, `Deleted`),
    `UploadedAt`, `UploadedBy`, `DeletedAt`, `DeletedBy` and `Tags` (`FileTags`, stored as JSON like
    the metadata). Uploading or replacing the content stamps `UploadedAt`.
  - *Renamed 2026-11-15, for folders:* `FileStatus`, `FileTags` and `FileMetadata` are
    `StorageStatus`, `StorageTags` and `StorageMetadata`, shared by `FileRecord` and the new
    `FolderRecord` (`IStorageRecord`, with a `ParentFolderId`).
  - `FileStoreExtensions`: `ListFiles`, `FetchFileRecord`, `HideFile` (delete), `RestoreFile`,
    `SetTags` and `SaveFileRecord`. Purging stays `IFileStore.DeleteFile`.
  - The EF builders' `UpdateTables` adds the columns existing tables lack. A column that can't be
    null is added as nullable and filled with its default (MySQL allows no default on text).
    PostgreSQL's hidden `xmin` is checked by name, not taken as missing.
  - Tests in the shared file store suite (5 new), passing on all six providers.
- **Gears, back end:**
  - **`ProjectFiles`** opens an environment's file store with its own small service collection,
    kept for the Gears run. Reads never create anything: before the environment's database exists,
    the store reads as unavailable. The first write creates its tables; each store is brought up to
    date once per run.
  - **Endpoints** at `…/environments/{kind}/files`: list (`?deleted=true`), `/totals`, `/tags`,
    `/{file}/content`, upload (`?fileName=&tags=`), delete, `/{file}/restore`, `/{file}/tags`,
    `/{file}/purge` (only once deleted).
  - **Roles:** anyone on the project browses and downloads; Editors and up upload, tag, delete and
    restore; Builders and up purge.
  - **Data source files** go straight into the file store, marked `gears.dataSource`. A new upload
    deletes (hides) the one it replaces. Gears' copy, the "waiting" state and `gears-db files` are
    gone; loads read the file store. A copy left from before is moved in the first time the
    environment's files are read.
  - **Recreate database** keeps the file store's files aside and writes them back, with their tags,
    status and upload dates (they get new ids).
  - Tests: server `FileStorageTests` (new) and `DataSourceTests` (updated). All 25 server tests and
    94 core tests pass.
- **Studio:** File Storage has two pages.
  - **Database Storage:** stat cards (files, total size, data source files, orphaned, deleted),
    size by file type, size uploaded by month, and the largest files.
  - **Files:** upload (several files, with tags); tabs for all files, data source files, orphaned
    and deleted; a search and a tag filter; download, tags, delete; on the Deleted tab, Restore and
    Purge (until the Recycle Bin exists).

### Sub Feature: Database Storage

**Planned:** a page for watching how much storage the environment uses.
- Stat cards: the number of files, the total size, and the largest file.
- Charts:
  - size and count by file type (MIME type);
  - files and bytes added over time. This needs an upload date (see Open).
  - the largest files.
- Files kept for external data sources are shown apart from the rest.

### Sub Feature: Files

**Planned:** browse the environment's files.
- A table with search and pages: name, type, size, uploaded, tags, and linked records.
- A built-in **Orphaned files** filter: files that were attached to a record and no longer are.
- The Database Storage page counts orphaned and deleted files and their size, since both still
  take up storage until they're purged.
- Upload (a drop zone), download and delete. Deleting hides the file (`Deleted`). A file
  attached to a record says so before it's deleted.
- Deleted files are restored or purged from the [Recycle Bin](#recycle-bin), its own feature.
- Add and remove a file's tags. Gears' own metadata (`gears.` keys) is shown, but read-only.
- Replace an external data source's file, per environment. This moves here from External Data
  Sources.

### Sub Feature: Tags and linked records

**Decided (2026-11-04):** data about a file belongs in a model, not in the file's metadata.
- **Data a user fills in goes in a model.** If users have to give the same details with each
  upload (a tax document's year and client, say), the builder makes a model for them, such as
  Tax Document.
  - The file is attached to the model's record, on its view or form.
  - The record holds the data, so files use the system Gears already has for data: forms,
    validation, queries, access and automations.
  - A file can also be linked to a record that already exists.
- **Users tag files.** The open key/value metadata gives way to a plain list of **tags** a user puts
  on a file. Tags are for finding and grouping files, not for governance.
- **Retention is a `FileRecord` column,** not a tag or a metadata key. That keeps it simple to set,
  query and enforce. It's built later (see Retention below).
- **The metadata stays for Gears' own use.** Gears already marks a data source's file with
  `gears.dataSource`. Keys starting `gears.` are reserved for Gears, and users don't edit them.

- **Files are linked from the record** (decided 2026-11-04). The relation is on the record's
  model, as a **one-sided relation** to `FileRecord`. The file store doesn't need to know every
  model that has files.
  - One file is a has-one; several files use a join table, as a multi-select dataset does.
  - **The link back stays in the file's metadata.** `FileRecord.AddMetaData(record)` stores the
    record's id and its type's name. From a file, that finds its records without knowing their
    models in advance. It's slower to query than the relation, but it's only for finding a file's
    records.
- **A detached file is kept** (decided 2026-11-04). When its record is deleted, or the file is
  removed from the record, the file stays in the file store, unattached.
  - The link back to that record is taken out of the file's metadata.
  - Cleaning orphans up, or attaching them to new records, waits for automations.
- **A file's status is a flags column on `FileRecord`** (decided 2026-11-04; the names are a
  proposal):

  | Flag | Meaning |
  |---|---|
  | none | Standalone: never attached to a record, such as a data source file or a Studio upload. |
  | `Attached` | Linked to one record or more. |
  | `Orphaned` | Was attached, and no links are left: its records were deleted, or it was removed from them. |
  | `Deleted` | Deleted by someone, and hidden. The file is kept until it's purged. |

  - `Attached` and `Orphaned` don't go together. `Deleted` combines with either, or with none, so
    restoring a file brings back what it was.
  - An orphan attached to a record again goes back to `Attached`.
- **Deleting hides a file; purging removes it** (decided 2026-11-04). Someone who deletes a file and
  then realizes they needed it can restore it.
  - A deleted file keeps its content and its links. `DeletedAt` and `DeletedBy` record when and
    by whom.
  - **A deleted file is hidden everywhere** (decided 2026-11-04), including its record's file list.
    It's seen only in the [Recycle Bin](#recycle-bin).
  - **Purging** removes the content and the file record for good. It's what
    `IFileStore.DeleteFile` does today.
  - Who can purge, and when deleted files are purged automatically, waits for access and
    automations.
- **Who and when are `FileRecord` columns** (decided 2026-11-04): `UploadedAt`, `UploadedBy`,
  `DeletedAt` and `DeletedBy`.
  - `Version` stays a hidden, system property of every record, as it is in Ternary.Data; Gears
    doesn't read people's names from it.
  - **Ternary.Data has no users, and keeps it that way.** `UploadedBy` and `DeletedBy` are text
    (a user id) that the caller sets; Gears fills them in.
  - They're on the file, not on a record: not every file has a record (data source files, Studio
    uploads).
  - The Database Storage page counts and charts files from the file store alone, without joining
    to every model.
- **The retention date is a `FileRecord` column** (built with Retention, later).
- With the status flags, these are a Ternary.Data change and a migration for existing file
  stores.

**Planned:**
- **A File property kind** in the Model Builder: one file or several on a record, a one-sided
  relation to `FileRecord`. It's shown as an upload field on forms and a file list on views.
  Saving writes the link back (`AddMetaData`) on each file.
- **Tags** on a file: added and removed in the Files browser, and offered when uploading. Files can
  be searched and filtered by tag.
- **Linked records:** a file shows the records it's attached to.

**Open:**
- **File types** (still being thought through, 2026-11-04). This could be a named kind of document
  that pages and lists share, or simply a model with a File property, such as Tax Document. The
  lean is the model.
- **Tags:**
  - stored in Ternary.Data, as a column or a table of their own;
  - free text, or chosen from a dataset;
  - project-wide, or set per model.
- **Folders:** whether files need folders or paths for browsing, or whether tags and linked
  records are enough.
- **Where soft delete lives:** in Ternary.Data's file store (a delete that hides, beside a purge),
  so every app gets it, or only in Gears.
- **Access:**
  - which Studio roles can browse, download, upload and delete;
  - how app users are given access to files. A file attached to a record could follow the
    record's model access.
- **Promotion:** files stay per environment, like data source files.
- **Limits:** a largest file size, and whether a project or environment has a storage quota for
  the Database Storage page to show.

### Sub Feature: Retention

**Planned, later (2026-11-04):** after the work engine and workflows.
- A file's retention date is a `FileRecord` column.
- Retention rules aren't built into Gears. They come as **workflows from the Marketplace** on the
  Gears Platform website (see
  [Work engine and workflows](#work-engine-and-workflows-phase-8)).
  - Example: a builder gets a workflow spec for DoD 5015.2, or another records-management
    standard, imports it into the project, and changes it to fit.

## Feature: App Builder

Shown only when the project's **Has Application** setting is on. The App Builder's files live in
git beside the schema, and are committed to Development and promoted like it.

- **Done 2026-11-01: the app runtime** is on Gears UI (`TThemeScope` + `TAppLayout`). It uses each
  environment's saved theme, logo and menu, read at the environment's commit. "Launch" opens it in
  a new tab. It stays as the App Builder's preview until a separately deployed Application exists.
- **Done 2026-11-01: `AppBuilderService`** and `/api/projects/{id}/app-builder`, with tests through
  promotion.
- **Planned: Applications launched from the Studio, not run inside it.** An Application is
  deployed separately. **Open:** D5 (Gears hosting the Application).

### Sub Feature: Theme Designer

- **Done 2026-11-01:**
  - a live preview of an application at 1440 px, in light or dark, with a full-size window;
  - Save and Discard (each save is a commit to `.gears/theme.json`).

#### Sub Feature: Look Menu

- **Done 2026-11-01:** accent color (Tabler's named colors or a custom one), font family
  (sans-serif, serif, monospace), corner radius (0–2.5, see [Gears UI](#feature-gears-ui)) and
  theme base (Slate, Gray, Zinc, Neutral, Stone, Mist). These map to Tabler's `data-bs-theme-*`
  settings.
- **Done 2026-11-01: the logo.** It's square, 128–768 px, at most 2 MB, and checked on the server.
  It's stored at `.gears/assets/logo.*`.

#### Sub Feature: Layout Menu

- **Done 2026-11-01:**
  - navigation left (foldable) or top (sticky, floating);
  - density (compact, comfortable, spacious);
  - container (boxed, fluid).

### Sub Feature: Navigation Builder

- **Done 2026-11-01:** the menu saved as one file, `.gears/navigation.json`, checked against the
  pages. Renaming or deleting a page updates it in the same commit.

#### Sub Feature: Page Sorter

- **Done 2026-11-01:** pages and one level of sub-pages in a tree.
  - Pages are reordered and nested by dragging, or from each row's menu: move up or down, make a
    sub-page, move to the top level.
  - "New page" opens the Page Builder.

#### Sub Feature: Page Options

- **Done 2026-11-01:** the selected page's place in the menu, and whether it's shown. A hidden page
  still opens by its address.
- **Stub:** who can open the page. "Everyone" works; groups wait for the security screens.

### Sub Feature: Module Builder

Shaped like Retool:
- **Components** are the building blocks (table, data grid, chart, stat card, form, detail). The
  ones that show data are given a saved query.
- **Modules** are reusable collections of components. Changing a module changes it on every page
  that uses it.
- **Pages** are laid out from modules and loose components.

The View builder was removed on 2026-11-07 (see Gears-Plan.md, *The Page Builder*).

- **Done 2026-11-01, step 1:** summarizing queries (see
  [Filter UI](#sub-feature-filter-ui)).
- **Done 2026-11-01, step 2:** the Gears UI components (see [Gears UI](#feature-gears-ui)).
- **Planned, step 3: the Module Builder.**
  - Modules are files in git (`.gears/modules/`), each a grid of components.
  - Chart, data grid and stat card components get their inspectors and a saved query.
  - Modules are previewed against the selected environment's database. Queries run for the app
    through the server.
- **Planned, later:** modules take inputs (such as a customer's key) from the page.
- **Planned, step 4: the Page Builder.** *(placement? The outline has no Page Builder; it's here
  for now.)*
  - Pages are built from modules and loose components, on a grid, and the app runtime renders
    them.
  - **Done 2026-11-07: the View builder is removed.** Its views weren't converted: Gears removes
    them from each project when it starts. Tables, forms and details come back as Page Builder
    components. The views were (built 2026-10-29: tables, forms, detail views,
    master-detail pages in `.gears/views/`) become table, form and detail components.
  - **Planned 2026-11-07, started ahead of the Module Builder:** laid out like Retool's editor:
    a Components and Modules panel on the left, a 12-column canvas in the centre, and the
    selected item's properties on the right. Phase 1 covers the canvas, the components and their
    properties. Phase 2 adds event handlers; phase 1 declares each component's events and
    methods. The first components are frames: the side panel, the modal panel and the split
    panel. Details in Gears-Plan.md, *The Page Builder*.
- **Planned (v2):** custom components and scripted actions.
- **Superseded:** D11c's minimal view builder, and Phase 6 milestone 4's app appearance settings
  (replaced by the Theme Designer). Rename handling in views carries over to components.

## Feature: Settings

Project settings.

- **Done (Phase 2):** project details (create, edit, delete).
- **Done 2026-11-01: Has Application.** On by default, set by Owners, saved in
  `.gears/application.json`. When it's off, the App Builder is hidden.
- **Stub: API keys.** A key gives services access to the API. Each key lists the models, each with
  Read, Write and Delete checkboxes. Planned for milestone 2.

## Feature: Environment

The environment selected in the top bar. Every project starts with Development, and Owners can add
more, up to five in all. Promote moves a commit along them in order (D4, revised 2026-11-01).

### Sub Feature: Overview

- **Done 2026-11-01: the environment selector** beside the project selector, remembered per project.
  Its "New environment" wizard asks for a name and description.
- **Done 2026-11-01: named environments.** Each has a slug, a name, a description and an order, and
  is promoted from the one before it. Older projects keep their Development, Testing and
  Production.
- **Done 2026-10-28: promote.**
  - A preview run builds the commit and shows the pending migration SQL.
  - Database changes need confirmation.
  - A source that moved on since the review is refused.
  - Since 2026-11-02, promote also copies dataset values.
- **Done 2026-10-29: app hosting (D5).**
  - Each environment's API runs as a child process, behind a YARP proxy that enforces roles.
  - Started apps restart on each new commit, and when Gears restarts.
  - The App card has start, restart, stop, the address and the live output.
- **Planned:** renaming, reordering and deleting environments.
- **Planned:** Vault and Repository steps in the wizard.
- **Known issues:**
  - #5: app processes outlive a killed Gears server.
  - #7: testing more than one project needs a second Gears instance.

### Sub Feature: Database

- **Done 2026-11-01:**
  - the environment's connection (moved here from the Overview);
  - **Recreate database** (Owners, with a typed confirmation): build, stop the app, delete the
    database, migrate, and restart the app if it was running.
  - "Update database" applies migrations, refreshes `GearsDb.cs` and updates packages *(placement?
    It's on the Overview today.)*
- **Planned:** backups, seed data and the migration history.
- **Open:** how environments other than Development get their database settings.

### Sub Feature: History

- **Done 2026-10-29:** a run log viewer (runs in the side panel, the full log in the work area)
  and the commits.
- **Planned (D25):** build, run and work logs stored as Gears records through an `ILogger` sink.

### Sub Feature: Members

- **Done (Phase 2):** project members and roles (D9): Owner, Builder, Developer, Editor and
  Viewer.
- **Decided 2026-11-01: members are per environment.** A member's role and groups can differ
  between environments. Planned for milestone 2.
- **Planned:** assigning groups to members (see [Groups](#sub-feature-groups)).

### Sub Feature: Vault

- **Stub (milestone 1):** the menu entry and a placeholder page.
- **Decided 2026-11-06:**
  - **Storage:** each environment's secrets are in its Project Database (`gears_vault`), apart
    from the project's models. Values are encrypted with a key per environment (D23 settled for
    the vault); Gears keeps the keys in its own database, protected with Data Protection.
  - **The app reads them itself:** Gears gives the environment's app its key when it starts it
    (`Gears:VaultKey`), and code in the app injects `IGearsVault`. No HTTP endpoint serves values.
  - **Roles:** everyone on the project sees the names; Builders and up add, change, reveal and
    delete secrets.
  - **Promotion** brings names and descriptions to the next environment, never values.
- **Built 2026-11-06, waiting for review:**
  - **Gears core:** `ProjectVault` (its own record type and data sources on the Project
    Database, like the file store), `VaultKeys` (`gears_vault_keys` in the Gears database) and
    `VaultCipher` (AES-256-GCM, the name as associated data). Recreate keeps the secrets; promotion
    adds missing names without values; starting an app makes the table and passes the key.
  - **The app:** `GearsVault.cs` (from the template: `IGearsVault` with `Get`, `Require` and
    `Names`, registered as a hosting startup) and `GearsVault.Data.cs` (written for the project's
    provider). Gears owns both and refreshes them with `GearsDb.cs` and `GearsHost.cs`.
  - **Endpoints** at `…/environments/{kind}/vault`: list, `PUT /{name}` (a value of none keeps it,
    an empty one clears it), `/{name}/value`, `DELETE /{name}`.
  - **Studio:** Environment › Vault: the secrets (values masked, "Not set" for those without),
    search, add, edit, reveal with copy, delete, and how the app's code reads them.
  - **Tests:** `VaultCipherTests` (core) and `VaultTests` (server, with a running app).
- **Later:** showing an environment's key to Owners, for running the app outside Gears;
  rotating keys; an imported certificate instead of a generated key; who revealed what, and when.

### Sub Feature: Repository

- **Stub (milestone 1):** the menu entry and a placeholder page.
- **Planned:** connect the project to a git repository on GitHub, GitLab or Gitea. Whether that
  needs one integration per provider is still to decide.
- **Planned (v2):** remote git mirroring (GitHub, Azure DevOps). *(placement? It may be the same
  thing.)*

## Feature: Administration

Instance-wide. Only the instance Admin manages these (D9).

### Sub Feature: Users

- **Done (Phase 2):** users, the instance admin flag and disabled accounts.
- **Done:** sign-ins linked to users are stored in their own record, `UserLogin`.
- **Done (Phase 2): personal access tokens for the CLI (D24).** *(placement?)*

### Sub Feature: Groups

- **Planned (milestone 2):** members put in groups for finer security, with groups created in the
  Studio. Groups are used by:
  - model access (Model Builder);
  - page access (Navigation Builder);
  - query access (Query Saving);
  - members (Environment).

  *(placement? Groups could be per project rather than per instance.)*

### Sub Feature: License

- **Done (Phase 2):**
  - the license page with seat usage and progress meters;
  - `ILicenseService`: verify the signed token, enforce project and seat limits by type, check
    in;
  - a dev licensing stub (`DevLicensingClient`).
- **Done: seats (D10).** Owners, Builders, Developers and Editors take a seat, and Viewers are
  free.
- **Planned (Phase 9):** the real platform instead of the stub.
- **Planned:**
  - a refresh-license action;
  - a grace period for a missed check-in (for example 30 days) before read-only.

---

## Not yet placed (platform and cross-cutting)

These items don't fit a feature in the outline. They might become features of their own, or move
under one.

### Ternary platform

- **Done (Phase 0):** [Ternary-Platform-Plan.md](../../resources/Ternary-Platform-Plan.md) has the
  scope and the frozen contract:
  - device-flow sign-in;
  - activate, check-in and refresh;
  - the license token;
  - the offline file.
- **Open:** identity (build with OpenIddict, or buy), billing provider, hosting (Supabase or a VPS),
  and viewer caps and seat pricing.
- **Planned:** Site, Portal, Identity, Licensing API and Billing, with row-level security tenancy
  (D15).

### Developer CLI and the round trip

- **Done (Phase 4):**
  - `gears login | logout | projects | clone | pull | build | push | status | db migrate | db update`,
    on Ternary.Command;
  - pushes travel as git bundles and must fast-forward.
- **Planned:**
  - `gears new <item>` (waits for the templates in Phase 8);
  - device sign-in for `gears login`;
  - the migration SQL in the `gears build` preview.

### Generated solution and templates

- **Done:**
  - the project template: Domain (`{Name}.Models`) and API (`{Name}.Api`);
  - the Gears-owned files: `GearsDb.cs` (the `gears-db` commands) and `GearsHost.cs`;
  - Ternary.Data packages from a local feed (`build/pack-local.ps1`) until they're on nuget.org.
- **Planned:** Worker and Application parts.
- **Planned:** container support (Aspire, Docker, or both). Until then, keep choices that allow it:
  separate processes, settings from configuration, and no hard-coded ports.

### Configuration export and import

- **Planned (next phase):** a project's configuration as JSON, exported and imported into another
  system. Saved queries become part of the configuration promoted between environments.
  *(placement? It could sit under Environment or Settings.)*

### Recycle Bin

**Planned, not designed (2026-11-04):** one place to see deleted files and deleted records, and to
restore or purge them. Deleted files are hidden everywhere else (see
[File Storage](#feature-file-storage)), and kept until they're purged. The name, its place in the
menu, and how records are soft-deleted are still to work out.

### Work engine and workflows (Phase 8)

- **Planned:**
  - `Ternary.Gears.Runtime`: work records and queue, `WorkerBase`/`WorkRunner`, step chains, leases,
    retries, resume and cancellation;
  - runner registration on push (D11);
  - steps saved as workflow versions in the database and promoted (D11a);
  - observability in the Studio.
- **Planned (v2):** a visual workflow builder (n8n/Make-style).
- **Planned, later (idea 2026-11-04): a Marketplace** of workflow specs, likely hosted on the Gears
  Platform website (see [Ternary platform](#ternary-platform)). A builder imports a spec into a
  project and changes it to fit. An example is records retention for DoD 5015.2 or another standard
  (see [Retention](#sub-feature-retention)).
  - *Open:* who publishes specs (Ternary, or anyone), how they're versioned, and what an import
    asks for, such as which models and file types it applies to.

### Groundwork in the other Ternary libraries

- **Done (Phase 1):**
  - Ternary.Code: constructor initializers and `HeaderNote`;
  - Ternary.Data: the attribute gaps, the capability API, `BuildResult`, and headless
    `CreateMigration`;
  - the new Ternary.Data.Code.
- **Done 2026-11-01:** Ternary.Data.Query grouping and aggregates. Ternary.Data.Api: the query
  route, related records, and 409s for key failures.
- **Done 2026-11-02:** Ternary.Logging and Ternary.Command have their own repositories.

### Hardening for the Community alpha (Phase 10)

- **Planned:**
  - an install guide and a Docker image;
  - backup and restore;
  - Gears database migrations, which also removes the "add tables, not columns" limit;
  - an upgrade path for generated projects;
  - telemetry opt-in.

### Renames to finish

- **Planned:** rename the Studio and the code to the glossary's terms. Examples: the app Gears runs
  is the project's **API**, and an environment's database is the **Project Database**.
