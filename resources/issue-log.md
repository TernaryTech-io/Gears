# Issue Log

Known open issues across Ternary.Gears, Ternary.Data and Ternary.Code, as of 2026-10-29 (Phase 6,
after milestone 3). Fixed bugs are recorded in [Gears-Plan.md](Gears-Plan.md#progress), not here.

Each issue lists what goes wrong, a suggested fix, and any attempts that didn't resolve it.

## Data and runtime

### 1. Online Shop's Product list fails (rows with an invalid `Version`)

- **Area:** Ternary.Data, the Online Shop project.
- **Description:** Six Product rows were inserted with a raw query and have `Version = '1'`.
  Ternary.Data stores `Version` as JSON, so loading those rows throws. Because of that, the app's
  list and query routes return 400 for the whole Product table. Customer isn't affected.
  Product's default views weren't added, because their preview can't load.
- **Suggested fix:**
  - Short term: update the six rows with a valid `Version` value (Development database, an
    Owner's raw query with "Allow changes").
  - Long term: make Ternary.Data read a malformed `Version` as a default value (and log it), so
    one bad row can't break a whole table. Raw inserts in the Query builder could also fill in
    `Version` themselves.
- **Attempts:** none yet. The row fix is waiting for your go-ahead.

### 2. One-sided has-many relations can't be listed in views

- **Area:** Gears views, Ternary.Data.
- **Description:** A has-many relation without a has-one back (such as Online Shop's
  `Customer.PurchasedProducts`) keeps its foreign key in an EF shadow property. The app's API and
  query route can't filter on it, so a detail view can't show it as a related list. The view
  builder doesn't offer it.
- **Suggested fix:** generate an explicit `Key? {Owner}{Relation}Id` property on the target model
  for single-sided has-many relations (as has-one relations already get), or have the designer
  suggest adding the has-one side.
- **Attempts:** none.

### 3. One-to-one relations can't be shown or set in views

- **Area:** Gears views.
- **Description:** Has-one relations whose other side is also has-one get no generated foreign key
  property, because EF puts the key on only one side and the designer doesn't record which.
  Views can't show or set them.
- **Suggested fix:** let the designer mark which side owns the key, and generate `{Name}Id` on that
  side only.
- **Attempts:** none.

### 4. Queries fall back to filtering in memory

- **Area:** Ternary.Data.Api (`POST api/{category}/{model}/query`).
- **Description:** When a provider can't translate part of a query (SQLite comparing or sorting
  `decimal` properties, for example), the route loads the whole table and filters, sorts and
  pages it in memory. The result is right, but it's slow on large tables.
- **Suggested fix:** store SQLite decimals in a sortable form (a value converter to `double` or
  scaled integers) or translate those comparisons to SQL; add a row cap or a warning for the
  fallback.
- **Attempts:** none. The fallback itself is the current workaround.

## Hosting and access

### 5. App processes outlive a killed Gears server

- **Area:** Gears hosting (`AppHostManager`).
- **Description:** App processes aren't in a Windows job object. If Gears is killed rather than
  stopped, they keep running until the next start replaces them. A normal stop leaves nothing
  behind.
- **Suggested fix:** assign each app process to a job object with "kill on job close" on Windows;
  use a process group or `prctl(PR_SET_PDEATHSIG)` on Linux.
- **Attempts:** none.

### 6. No app sign-in for people who aren't project members

- **Area:** Gears runtime.
- **Description:** Only Studio users with a project role can open a project's app. There's no
  separate app sign-in for end users.
- **Suggested fix:** an app-level user list (Viewers and Editors) and a sign-in page in the
  runtime frame; planned with the SSO work in Phase 9.
- **Attempts:** none.

### 7. Testing more than one project needs a second Gears instance

- **Area:** Gears licensing (development).
- **Description:** The Community license allows one project, so trying a scratch project means
  running a second instance.
- **Suggested fix:** document the workaround, or let the dev licensing stub pick the edition in
  the Studio.
- **Attempts:** the workaround used in milestone 3 was a second server on port 5191, with
  `Gears__Licensing__DevEdition=Enterprise` and a temporary data folder.

## Model designer and code

### 8. Owned types and enums can't be edited in the designer

- **Area:** Gears model designer.
- **Description:** `DbOwnsOne`/`DbOwnsMany` and enum properties are kept when the code is parsed,
  but the designer can't show or edit them. They stay editable in code.
- **Suggested fix:** add them to the designer's property kinds.
- **Attempts:** none.

### 9. Moving a model to another category leaves its data behind

- **Area:** Gears model designer, migrations.
- **Description:** The model's rows stay in the old category's tables. The change is reported as
  risky, but the data isn't moved.
- **Suggested fix:** emit a migration that copies the rows into the new table, or pin the stored
  table name, the way renames do.
- **Attempts:** none.

### 10. Ternary.Code writes `double` attribute arguments without a suffix

- **Area:** Ternary.Code.
- **Description:** A `double` like `1.0` is written as `1`, so it reads back as `int`.
  Ternary.Data.Code works around it for `[Range]`.
- **Suggested fix:** write doubles with a decimal point or a `d` suffix in Ternary.Code's literal
  writer.
- **Attempts:** only the `[Range]` workaround; the root cause is untouched.

### 11. An advanced select grows taller while it has focus

- **Area:** Gears UI (`TAdvancedSelect`), seen in the model builder.
- **Description:** Right after a kind is picked on a property's line, that line's kind select is
  a few pixels taller than the others until it loses focus. Tom Select shows its search input in
  the control while it's focused, and the input adds height in the small size.
- **Suggested fix:** in Gears UI's Tom Select styles, keep the focused control's input from adding
  height (zero its vertical padding and margin, or position it over the selected item) for every
  size.
- **Attempts:** none.

## Projects

### 12. Deleting a project only partly deletes it

- **Area:** Gears Core (`ProjectService.Delete`), Studio Settings › Delete project.
- **Description:** Seen 2026-11-28. After a project was deleted, it still showed in the Studio,
  even after a server restart, but most requests against it failed. So part of it was gone and
  part wasn't.
- **Likely cause (not confirmed):** `Delete` works in steps with no transaction:
  1. It stops the app host, archives the workspace, and deletes the environments, files and loads.
  2. It deletes the memberships, groups, saved queries, API keys, specs and settings.
  3. It deletes the project row last.

  If any step throws (a locked workspace folder on Windows, for example), the steps before it
  have already run, but the project row is left. The project then still lists, and its requests
  fail because its environments, workspace or members are gone. The Studio's call may have
  shown the error, or it may not have.

  Separately, `Delete` doesn't name some newer records, so they may never be cleaned up. These
  include AI notes, samples and sample loads, and possibly pipeline and workflow runs and
  storages, unless the environment and file cleanup removes them.
- **Suggested fix:**
  - Delete the project row (or mark it deleted) first, so a failure afterward can't leave a
    half-working project in the list. Clean up the rest afterward, and retry what fails.
  - Delete every project-scoped record. A test that lists each record type with a `ProjectId`
    can catch new ones.
  - Let an Owner finish deleting a partly deleted project from the Studio.
- **Attempts:** none. The server log from the delete should show which step failed.

## Not built yet (tracked in the plan)

- **No Gears database migrations:** these come in Phase 10.
- **CLI sign-in is a pasted token only:** device sign-in for `gears login` isn't built.
- **No settings form from `[Display]` metadata:** the Studio shows a connection-string field instead.
- **Relations can't be queried:** the Query builder queries only a model's own fields, `Id` and
  generated foreign keys.
- **LiteDB sorts by one field:** a warning says so.
