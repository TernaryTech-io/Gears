# Gears

A self-hosted low-code builder for data-driven apps. What's left to build is in
[resources/Gears-Roadmap.md](resources/Gears-Roadmap.md), and what's built is in
[resources/CHANGELOG.md](resources/CHANGELOG.md); the earlier plans are in
[resources/archive/](resources/archive/). Licensing comes from the Ternary platform
([resources/archive/Ternary-Platform-Plan.md](resources/archive/Ternary-Platform-Plan.md)).

## Layout

| Path | What |
|---|---|
| `src/Core` | The Gears database: records and a data source per provider. Also licensing (token verification, the platform client, the dev stub), setup, users, access tokens, projects and members. No ASP.NET or CLI dependencies. |
| `src/Server` | ASP.NET Core host: the `/api` endpoints, cookie and access-token sign-in, the check-in loop. Serves the Studio from `wwwroot` when it's built there; in Docker the Studio is a service of its own. |
| `src/Studio/` | Gears Studio (Vue 3, Vite, TypeScript, on Gears UI). Builds into the server's `wwwroot`. |
| `web/gears.ui/` | Gears UI, the Studio's and generated applications' Vue components on Tabler: its own repository ([Gears.UI](https://github.com/TernaryTech-io/Gears.UI)), published to npm as `@ternarytech-io/gears-ui`. Not tracked here. |
| [Gears.Cli](https://github.com/TernaryTech-io/Gears.Cli) | The `gears` command-line tool: its own repository, published to nuget.org. Not tracked here. |
| `src/Connectors/` | The connectors: S3, SFTP, SMB, WebDAV, OpenSearch and Elasticsearch ship with Gears; Box, Dropbox, Google Drive, Microsoft 365 and Supabase are installed as packages. |
| `src/Templates` | The templates generated projects and connectors are made from. |
| `src/Framework` | Gears.Data (the data layer, its query engine and API, and a provider per database) and Gears.Code (the code generator). Formerly Ternary.Data and Ternary.Code. |
| `src/Server/tests` | xunit.v3: the server's tests, in its own repository like the rest of it. |

Everything under `src/` is a git submodule, each its own repository (`.gitmodules`); the framework
has submodules of its own. Get them all with `git clone --recurse-submodules`, or in a clone:

```
git submodule update --init --recursive
```

**Versions:** every project has one version, `VersionPrefix` in `Directory.Build.props`; no project
sets its own. Package versions are in `Directory.Packages.props`, the framework's included.

## Run it locally

Needs the .NET 10 SDK, git and Node 22 (20.19 at least, for Vite).

```
cd src/Studio && npm install && npm run build      # builds the Studio into the server's wwwroot
cd ../Server && dotnet run                     # http://localhost:5180, Development environment
```

Generated projects restore the released Gears packages.

### Trying package changes that aren't released

`build/pack-local.ps1` packs Gears.Framework, Gears.Core and the connectors from their repositories,
cloned beside this one, into `artifacts/packages`, all as `0.1.0-local`. Then start the server with that
feed:

```
.\build\pack-local.ps1
$env:Gears__Workspaces__PackageFeed = "$PWD\artifacts\packages"
$env:Gears__Workspaces__GearsDataVersion = '0.1.0-local'
.\start-gears.ps1
```

New projects get these packages. An existing one keeps its versions (`Directory.Packages.props` in its
repository) until **Update database**. After changing a package, run the script again. The server
itself keeps the released Gears.Core and connectors that its own `Directory.Packages.props` names.

### With start-gears.ps1

On Windows, `start-gears.ps1` starts the server (port 5180) and the Studio's dev server (port 5173),
each in its own window, and opens the browser. Close a window to stop its server.

```
.\start-gears.ps1                      # -NoBrowser: don't open the browser
.\start-gears.ps1 -EnvFile other.env   # settings from another file than .env
```

It gives the server the settings in `.env`, when there is one. Without one, the server uses SQLite in
`src/Server/data`.

### Settings: .env

One `.env` controls Gears in Docker and through `start-gears.ps1`. `dotnet run` by itself doesn't
read it.

```
cp .env.example .env
```

| Setting | What |
|---|---|
| `GEARS_HOST` | The host name people use, `gears.domain.com`. It sets `Gears:PublicUrl` to `https://gears.domain.com`, which the redirect addresses for identity providers are made from (Settings › Sign-in shows them). `GEARS_SCHEME=http` for one without TLS. |
| `GEARS_DB_PROVIDER` | `PgSql`, `MsSql`, `MySql` or `Sqlite`. |
| `GEARS_DB_NAME` | The database's name (`gears`). For Sqlite, its file's, without `.db`. |
| `GEARS_DB_HOST` | The database server; for Sqlite, the folder its file is in. |
| `GEARS_DB_USER`, `GEARS_DB_PASSWORD` | Its user (`gears`, or `sa` for MsSql) and password. Not for Sqlite. |
| `DB_ARGS` | More for the connection string, separated by `;`: `Port=5433;Timeout=30`. |
| `GEARS_LICENSING_MODE`, `GEARS_DEV_EDITION` | `Dev` or `Platform`, and the edition `Dev` licenses. |
| `GEARS_DATA_PATH` | The folder for Gears' files. |

The connection string is made from the parts. What differs with `start-gears.ps1`:

- `GEARS_DB_HOST`, when unset, is this machine (for Sqlite, `GEARS_DATA_PATH` or `src/Server/data`), and
  in Docker the compose file's own database. Leave it unset to use one `.env` for both.
- For MsSql, this machine is `127.0.0.1`: with `localhost`, SQL Server's client times out on a
  container. Use `GEARS_DB_HOST=localhost` for a SQL Server installed here that doesn't have TCP on.
- The database server must be running already. `docker compose up -d postgres` starts only the compose
  file's (`mssql` or `mysql` for the others). On a port other than its usual one, add
  `DB_ARGS=Port=…`, or for MsSql `GEARS_DB_HOST=127.0.0.1,…`.
- `GEARS_PORT` and the other Docker settings don't count: the server is always on 5180.
- A variable set in the shell wins over `.env`, as in Docker Compose.

## Run it in Docker

```
cp .env.example .env          # then change GEARS_DB_PASSWORD
docker compose up -d
docker compose logs server    # the first start prints the setup link
```

Then open http://localhost:8080. In `.env`, `GEARS_DB_PROVIDER` picks the database and
`GEARS_SEARCH_PROVIDER` a search engine. The server and the Studio are two images, each published by
its own repository on every merge to main. More: [docker/using-docker.md](docker/using-docker.md).

## Sign-in

- **The first admin** is made in the setup wizard, always with a password. It's a
  **break-glass admin**: it signs in with its password whatever other sign-in is set up, and
  can't be linked to an identity provider. Gears keeps at least one enabled. The Users page marks
  others, and lists every sign-in, failed sign-in and sign-out of the last 90 days.
- **No admin can sign in?**
  - An instance set up when Ternary accounts signed in may have admins with no password. While
    none has one, the server's log has a one-time recovery link (`/recover?code=…`).
  - A forgotten password: run `reset-admin` on the server. It prints a temporary password,
    which must be changed at sign-in. It also takes away a lost second factor.

    ```
    dotnet run --project src/Server -- reset-admin you@example.com
    docker compose exec server gears-entrypoint dotnet Gears.Server.dll reset-admin you@example.com
    ```
- **A second factor for passwords:** anyone with a password can add an authenticator app
  (TOTP) from Account, with ten recovery codes. Settings › Sign-in can require it of
  break-glass admins. An admin resets a lost one from Users. People who sign in through an
  identity provider use its own multi-factor sign-in.
- **Identity providers** (OpenID Connect, every edition): add them in Settings › Sign-in.
  - Each one needs:
    - its issuer (**Check** reads its discovery document);
    - a client id and secret from the provider;
    - the redirect URI the page shows, registered at the provider:
      `{PublicUrl}/api/auth/sso/{slug}/callback`.
  - Gears knows someone by the provider's subject id, never by email.
  - People link a provider from Account › Sign-in methods. A provider can also:
    - create users at their first sign-in (just in time);
    - link an existing user by a verified email, in the allowed domains.
  - **Group mappings,** on a provider's edit card: a group in its groups claim gives instance
    admin, or a place in a Gears group (which can make one for it).
    - At each sign-in, what the provider gave follows the person's groups.
    - What was given by hand is never touched. Adding someone to a group by hand makes the
      provider's membership yours.
  - **Provisioning over SCIM 2.0** (Department and Enterprise), at `{PublicUrl}/scim/v2` with
    a token made on the provider's card. Pocket ID and Entra ID can send it.
    - The provider creates people before their first sign-in, linked by its id for them, and
      keeps them current. Removing someone disables and unlinks them and revokes their tokens.
    - It sees only the people linked to it. Its groups count through its group mappings.
  - **Groups** are the server's (Administration › Authentication › Groups).
    - Projects give groups roles on their Members page. A user's role is the highest of their
      own and their groups'.
    - Pages, models and file categories name groups. A name is the group of the same name,
      unless an environment maps it to others (the environment's Groups card), so Development's
      Finance can be a group of testers.
    - Groups made per environment before this convert at start.
  - **Apps for people who aren't on the project:** a project's Members page gives an
    environment's app to users or groups (App access). They open it as Viewers, take no seat,
    and land on an Apps page with nothing of the Studio.
    - A page can be open to anyone signed in to Gears (the Navigation Builder), view only.
    - A form in Create mode can let viewers submit it ("Viewers can submit"), with its file
      inputs' uploads.
    - Once a provider has mappings, it creates and lets in only people it created who are in a
      mapped group, unless it's set to let everyone in.
  - **Logout:**
    - A provider can be set to sign people out there too when they sign out of Gears.
    - Its back-channel logout ends the Gears sessions it names, and its front-channel logout is
      taken as best effort.
    - The provider's edit card lists the logout URIs to register at the provider.
  - **SAML 2.0 providers** (Department and Enterprise): **SAML 2.0** on Settings › Sign-in.
    - Read the provider's metadata from its address, or paste it.
    - Register Gears' metadata (`/api/auth/sso/{slug}/metadata`) at the provider.
    - Gears signs its requests. It takes only signed answers, from the provider's own
      certificates, and identifies people by a persistent NameID or an attribute you name, never
      an email.
    - Single logout can be turned on per provider.
  - **Google, Microsoft Entra ID and GitHub** have presets in **Add a provider**.
    - Google's groups are the Workspace domain (`hd`).
    - Entra identifies people by object id. A provider for any tenant takes only the tenants you
      list, and groups past Entra's limit are read from Microsoft Graph
      (`GroupMember.Read.All`).
    - GitHub (github.com or Enterprise Server) identifies people by user id, and its groups are
      organizations and teams (`acme`, `acme/ops`, with `read:org`).
    - At providers anyone can join, new users need an allowed email domain or a mapped group.
  - **`gears login`** opens the Studio in the browser. Sign in there by any method, and allow
    the CLI. On a machine with no browser it shows a code to enter at `/cli/device` instead.
    Tokens of people who sign in through an identity provider last 90 days (Settings ›
    Sign-in), so someone removed there loses CLI access in time.
  - Settings › Sign-in can keep passwords for break-glass admins only.
  - Every refused sign-in, with its reason, is in the Users page's sign-in log.
  - A provider must be HTTPS. To try one at an `http://` address on your own machine, set
    `Gears:SignIn:AllowHttpIdentityProviders` (it's always allowed in Development).
- **Behind a reverse proxy,** set:
  - `Gears:PublicUrl` (`Gears__PublicUrl`) to the address people use; `GEARS_HOST` in `.env` sets it
    in Docker and with `start-gears.ps1`. When it's HTTPS, Gears treats every request as HTTPS,
    always marks the cookie Secure, and sends HSTS.
  - `Gears:TrustedProxies` (`Gears__TrustedProxies__0`, …) to the proxy's address or network
    (`172.16.0.0/12` covers Docker's default networks); in Docker, set `GEARS_TRUSTED_PROXY` in `.env`
    instead. Without it, everyone seems to come from
    the proxy's address, so they share the sign-in rate limit, and the log shows the proxy.
- **Sessions** are kept in the Gears database: the cookie holds only an id. Account › Sessions
  lists yours and ends them, and Users › Sign out everywhere ends someone else's. Disabling a
  user, resetting a password (`reset-admin` too) or changing your own ends sessions.
- **Limits,** under `Gears:SignIn`:
  - `IdleTimeout` (8 hours) and `AbsoluteTimeout` (7 days);
  - `MaxFailures` (10) failed sign-ins in a row, for one email from one address, locks that
    email out from there for `Lockout` (15 minutes), even for the right password;
  - `RequestsPerMinute` (30) to the sign-in, setup and recovery endpoints from one address.

## Projects, models and builds

- **The repository:** each project is a git repository under `data/repos/{slug}`, created from
  `src/Templates/content/gears-solution` on its first save. It contains:
  - `.gears/model.json`: the spec, which is the source of truth;
  - `src/{Root}.Models`: the generated `Models/Generated/*.g.cs`, the developer's partial classes
    in `Models/`, and `Migrations/{Category}`;
  - `src/{Root}.Api`: the API host, with a `gears-db` mode for database commands.
- **Saving the model** (`ModelService`):
  1. Validates the document and diffs it, with a risk per change. Risky and destructive changes
     need confirmation.
  2. Merges the document into the spec, keeping whatever the designer doesn't manage.
  3. Writes the code and builds.
  4. Adds a migration for relational providers, then commits.
  5. Updates the Development database.

  Steps 3 and 4 run as a `BuildRun`, one per project at a time. New models get their default
  views in the same commit.
- **Relations' keys:** each has-one relation (other than one-to-one) gets a generated foreign key
  property beside it (`public Key? OrderId`), which EF pairs with the navigation. Apps and views
  read, filter and set relations through it, without loading the related record.
- **Renames keep data on every provider** by pinning the stored name (`[DbTable("Old")]`,
  `[DbColumn("Old")]`), so nothing is renamed in the database.
- **The Development database:** SQLite and LiteDB projects default to a file under
  `data/environments/{slug}`. Other providers need a connection string, which is stored encrypted
  with Data Protection. Until one is set, saves commit code but don't update a database.

- **Environments** (the project's Environments section):
  - Every project has Development, Testing and Production, each with its own database and pinned
    commit. Studio saves and CLI pushes land on Development.
  - Promote moves Development's commit to Testing, and Testing's to Production. Each promotion is
    a preview run, then a promote run:
    - the preview checks the commit out in the environment's worktree
      (`data/deployments/{slug}/{environment}`), builds it, and shows the pending migrations'
      SQL (`gears-db script`);
    - the promote run applies those migrations to the target database and pins the commit.
  - `GearsDb.cs` and `GearsHost.cs` in the API host are Gears-owned: saves and "Update database"
    refresh them from the template.
- **Apps** (`AppHostManager`; the App card on each environment):
  - A Builder starts an environment's app (the generated API host). The start is a build run: it
    checks the environment's commit out (Development runs the working copy), builds it, copies
    the API host's output to `data/hosts/{slug}/{environment}/{timestamp}`, and runs the copy on
    a free local port. Running a copy keeps later builds from being blocked by the app.
  - Users reach it through the server at `/apps/{environment}/{stub}/…` (the stub names the app;
    the old `/apps/{project id}/{environment}/…` redirects), signed in as themselves. Reads (GET,
    HEAD, OPTIONS) need Viewer, anything else Editor. The app's builder routes
    (`api/{interface}/builder`) are refused, since Gears manages the database. The address
    itself, opened in a browser, goes to the app's pages (`/projects/{id}/app/{environment}`):
    the app answers only under `api/…`.
  - Api Keys use the short address `/{environment}/api/{interface}/{model}`: a key belongs to one
    project and one environment, so the address needn't name the project, and the interface names
    the data source in it (the project's own, named after the project, or an External Data
    Source's). It takes only Api Keys; a key for another environment is refused. The long address
    takes keys too. Gears' own `/api/…`, `/apps/…` and `/docs/…` win over it, so no environment
    may be named `api`, `apps` or `docs`.
  - **API documentation:** Gears keeps each environment's OpenAPI document for what its Api Keys
    may do, built as the environment moves to a commit. Members read it in the Studio. When a
    Builder publishes it (a switch kept in `.gears/api.json`, so it follows promotions), anyone
    can download it at `/docs/{environment}/{stub}/openapi.json` (or `.yaml`). See
    `resources/archive/Api-Documentation-Plan.md`.
  - The proxy adds a per-start host key, and `GearsHost.cs` (a hosting startup, so `Program.cs`
    needn't call it) refuses requests without it. It also signs in the user the proxy names
    (`X-Gears-User`, `X-Gears-Role`), so `[Authorize]` endpoints work, with their group names in
    that environment (`X-Gears-Groups`) as `groups` claims (`GearsHost.GroupClaim`). Responses can't set
    cookies or run scripts on the Studio's origin.
  - A model can be limited to groups (the Model Builder's **Access**, kept in
    `.gears/model-access.json`). Below Builder, the proxy then also needs a group that grants each
    operation, on top of the role; so do pages' data and the Studio's queries, for Read. Service keys
    aren't limited.
  - Every file type is in one File Category (Schema › File Categories, kept in
    `.gears/file-categories.json`): the page makes the categories, and each file type model chooses
    its own in the Model Builder. External Data Sources' files get the system type Data source
    file, in the reserved Data Sources category; Unclassified files are in Unclassified.
  - A started app stays wanted (`app.json` next to its copies): it restarts when its environment
    gets a new commit (a save, an update, a promotion), and starts again with Gears. Stop ends that.
  - Builders see the app's output (the last 2000 lines) live under it.
- **History** lists every run (saves, updates, promotions, app starts) with its full log.
- **Update database** (Development) also brings the Gears files and the project's Gears.Data
  packages up to the current versions, and commits them. Older projects need it once for the app
  runtime, whose tables use Gears.Data.Api's query route.
- **Views and pages** (the View builder section, `ViewService`, `/api/projects/{id}/views`):
  - Stored as `.gears/views/{name}.json` (`ViewDefinition`, by `kind`): tables (columns, default
    sort and filter, page size, the form and detail view their actions use), forms and detail
    views (sections of one or two columns; detail views add related lists), and pages (views top
    to bottom, in the app's menu). A view on a page can follow a table above it: by a foreign key
    to the table's model, or by `Id` for the selected record itself.
  - Saving commits to Development without a build, and keeps Development applied when it was.
    A running app isn't restarted for a commit that only changes views.
  - Views are checked against the model when saved (a broken one is refused), and model saves and
    pushes log the views they broke. Deleting a view another one uses is refused.
  - Each new model gets a table, a form, a detail view and a page; older models get them from
    "Add default views".
- **The app runtime** (`/projects/{id}/app/{environment}/{page}`, `GET …/environments/{kind}/runtime`):
  the pages at the environment's commit, in their own frame with the pages as the menu.
  - Data goes through the proxy to the environment's app: lists through
    `POST api/{category}/{model}/query` (the proxy treats it as a read), forms through the
    insert and update routes.
  - Has-one fields are pickers over the related model (searched by its name-like property); has-one
    columns show the related record.
  - Viewers get no create, edit or delete actions, and the proxy refuses their writes anyway.
  - The view builder's preview renders the unsaved view with the Development app.
- **Querying data** (the project's Query builder section, `/api/projects/{id}/query/…`):
  - The filter builder sends a neutral query. `Gears.Data.Query` (in Gears.Data.Core)
    translates it for the provider, and `QueryRunner` runs it on the Development database.
  - The editor runs SQL, a MongoDB command (JSON) or LiteDB queries as written; on an Azure Cosmos
    DB data source, its SQL, naming the container in `FROM`.
  - Every member can read. Only Owners can run queries that change data ("Allow changes"), and
    only on Development.
  - Queries can be saved (`/api/projects/{id}/queries`). Each is its author's until it's shared
    with the project; only its author or a project Owner can change a shared one.
  - Reads are read-only in the database: a read-only SQLite or DuckDB file, read-only transactions
    on PostgreSQL and MySQL, a rollback on SQL Server and Snowflake. Raw queries are also checked before they run.
- **The Code section** shows `Models/Generated` read-only, in the same Monaco editor
  (Gears UI's `TCodeEditor`).

- **Setup:** on first start the server logs a setup link (`/setup?code=…`).
- **Licensing:** Development uses the dev licensing stub (`Gears:Licensing:Mode = Dev`). It
  approves the Ternary sign-in by itself and licenses the Community edition. Set
  `Gears:Licensing:DevEdition` to try another edition.
- **Data:** the default database is SQLite at `src/Server/data/gears.db`. Change
  `TernaryData:DataSources:Gears` for PgSql, MsSql, MySql, MongoDb or LiteDb, or set the first three in
  `.env` ([above](#settings-env)). Delete `data/` to
  start over.
- **Studio development:** for hot reload, run `npm run dev` in `src/Studio/` (port 5173, proxying
  `/api` and `/apps` to the server).
- **Studio look:** components come from Gears UI (`@ternarytech-io/gears-ui` on npm, the source in
  `web/gears.ui/`), on Tabler with Tabler Icons. The palette (primary #3673d1, darkest black
  #1c1d1d) is Gears UI's; the Studio's stylesheet is `src/Studio/src/assets/main.css`. A Gears UI
  change reaches the Studio once it's published and the Studio's dependency is updated.
- **Density:** what an app draws takes its spacing from Gears UI's density tokens (`--t-space-1…6`,
  `--t-gap`, `--t-control-*`, `--t-row-height`, `--t-cell-*`, `--t-item-*`, and the `t-p-3`,
  `t-gap-2`, … classes), never fixed sizes (`resources/archive/App-Design-Plan.md`). In `src/Studio/`:
  - `npm run check:sizes` lists fixed paddings, margins and gaps, and Tabler spacing classes, in
    the app's components.
  - `npm run test:density` opens the kitchen sink (`/kitchen-sink` under `npm run dev`: every
    component, with fixed data and no server) at each density, width and mode. It checks that sizes
    grow with density, that controls of a size line up and that nothing scrolls sideways, and
    compares screenshots with `e2e/__screenshots__` (`-- --update-snapshots` after an intended
    change). Once: `npx playwright install chromium`. `e2e/canvas.spec.ts` does the same for the
    Page Builder's canvas (`/kitchen-sink?builder=1`), which draws pages with the app's own
    components: each component must take the same columns as in the app, and selecting, steps,
    folding and dragging must work.
  - The kitchen sink's copy of the component catalog is checked by Gears.Core's `CatalogFixtureTests`; after a
    catalog change, run that test with `GEARS_UPDATE_FIXTURES=1`.

## The gears CLI

It's in its own repository, [Gears.Cli](https://github.com/TernaryTech-io/Gears.Cli). Install the
released tool:

```
dotnet tool install -g Gears.Cli      # later: dotnet tool update -g Gears.Cli
```

Or run it from source, with that repository cloned beside this one:

```
dotnet run --project ../Gears.Cli -- <command>
```

```
gears login --server http://localhost:5180      # signs in in the browser; --device for a code, --paste for a token
gears projects
gears clone online-shop                         # your role on the project must be Developer or Owner
cd online-shop
# edit Models/Generated/*.g.cs (declarations) or Models/*.cs (behavior), then commit
gears build                                     # local build + what the push would change
gears push                                      # --confirm for risky changes, --rename Product.Name=Title
gears pull                                      # the Studio's and others' changes
gears status
gears db migrate                                # your own database; gears db update for the server's
```

- **Transport:** git goes through the server as bundles. A clone's server, project and last-synced
  commit are in its local git config (`gears.server`, `gears.project`, `gears.base`).
- **Pushing:** the server reads `Models/Generated/*.g.cs` back into the model. Code the model can't
  express (method bodies, fields, …) refuses the push; put it in the partial class files.
- **Renames:** a renamed property keeps its data when you add `[DbColumn("OldName")]` or pass
  `--rename Model.OldName=NewName`.
- **After a push:** the server regenerates, adds a migration and commits, and `gears push` pulls
  that commit back down. A failed run rolls the push back.
- **Tokens:** they're stored in `~/.gears/credentials.json` (or `GEARS_CONFIG_DIR`).

## Tests

```
cd src/Server
bash eng/test-feed.sh      # once, and after a package version changes: the packages for tests that build projects
cd tests
dotnet test --project Gears.Server.Tests
```

These are the server's tests. Gears.Core's, the pipelines' and each connector's are in their own
repositories.

The tests marked `Category=Integration` include:
- `RoundTripTests` runs the CLI workflows against an in-memory server: a Studio save, clone, push,
  pull, then the refused cases.
- `PromotionTests` promotes a SQLite project through Testing and Production:
  - the preview's migration SQL and the confirmation;
  - Testing's data stays out of Development;
  - a later model change migrates Testing without losing its rows.
- `AppHostingTests` runs the apps behind the proxy:
  - an Editor creates a record and a Viewer reads it but can't write;
  - builder routes, strangers and anonymous callers are refused;
  - Testing runs its own app on its own database;
  - a saved change restarts the running Development app on the new commit.
- `ViewRuntimeTests` runs Phase 6's view exit criteria (except renames):
  - new models get default views; a Builder saves an order page whose lines follow the selected
    order, and a two-column form;
  - saving a view doesn't restart the running app;
  - in Testing, an Editor creates an order and a line through the app, and a Viewer finds the
    order's lines with the query route but can't write;
  - Development's data stays apart.
- `QueryEndpointTests` runs Phase 5's exit criteria on a SQLite project:
  - an Owner adds rows with a raw query;
  - a Viewer runs a nested, two-key-sorted builder query and sees the SQL;
  - the Viewer runs hand-written SQL;
  - the Viewer is refused writes.

Each takes about a minute and needs the packages `eng/test-feed.sh` gets. Use
`--filter-not-trait "Category=Integration"` to skip them.

Gears.Core's `ProviderTests` also runs the core flow against database servers when these hold a connection
string with a `{db}` placeholder:
- `GEARS_TEST_PGSQL`, e.g. `Host=localhost;Port=5432;Username=postgres;Password=…;Database={db}`
- `GEARS_TEST_MONGODB`, e.g. `mongodb://localhost:27017/{db}?directConnection=true`
- `GEARS_TEST_MSSQL`
- `GEARS_TEST_MYSQL`

MongoDB needs a replica set.

## Notes

- Gears.Data finds a record interface's data sources only in the interface's own assembly.
  That's why `GearsDataSources.cs` has a pair per provider next to `IGearsRecord`.
- The Gears database is created with `IDataSourceBuilder.CreateDatabase(false)`, which every
  provider implements as "create what's missing". There are no schema migrations for the Gears
  database yet (Phase 10).
- Gears records refer to each other by `Key`, never by navigation, and `Key` columns are compared
  in memory, so behavior is identical on every provider.
