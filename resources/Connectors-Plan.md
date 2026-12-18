# Connectors: a plan (2026-12-14; questions decided the same day)

Today `gears-node` makes a node project, and with `--integration` it also adds credentials and a
client for an outside system. This plan turns it into **`gears-connector`**: one project type for
everything Gears connects to. A connector can supply any mix of the following:

- **credentials** for the outside system;
- **API calls** to it;
- **storage** (a drive in File Storage and the File Explorer);
- **database connections** (a Database Data Source on one of the 9 providers);
- **nodes** for pipelines and workflows;
- **options** (pick lists for settings).

A connector can ship with Gears (like S3), be a project's own in `nodes/`, or be a NuGet package
installed from a feed.

**Google Drive is the example to design against.** It's API-first, but it's also storage. One
connector gives:
- a Google credential;
- a `GoogleDriveClient`;
- a **Google Drive** storage kind, listed in File Storage and with a drive in the File Explorer;
- nodes such as Export as PDF and Share file;
- folder and shared-drive pickers.

## What there is today

Most of this is already built. The File Storage plan (decisions 5 and 9) and the S3 work did it
under the name **integration**.

| Part | Where | State |
|---|---|---|
| Descriptor | `[assembly: GearsIntegration]` (`Core/Integrations/GearsIntegrationAttribute.cs`) | done; one per assembly |
| Discovery | `IntegrationRegistry.FromAssemblies`, `IntegrationCatalog`; the Worker describes its own | done |
| Credential shapes | `[CredentialShape]`, `[CredentialField]`, `CredentialJson`, `IIntegrationCredentials` | done. Kinds: ApiKey, Basic, Bearer, Custom. **No OAuth 2.** |
| Auth functions | `ICredentialAuthentication<T>`, `ICredentialTest<T>` | done |
| HTTP pipeline | `IntegrationHttp`: signing, retries, rate limits, logging | done |
| Storage capability | `IStorageCapability`, `StorageCapability<TSettings, TCredentials>`; `Path` is built in, `S3` comes from its package | done; shows in File Storage (`StorageModal`) |
| Options | `IIntegrationOptions`, `[Picks(SettingPicks.Option, Source = …)]` | done |
| Running project code from the server | `IntegrationCommands`: test-credential, options, test-storage, create-storage, run in the Worker | done |
| App (API) | `GearsStorage.cs` loads the integration assemblies the build names (`GEARS_INTEGRATION_REFERENCES`) | done for `nodes/` projects |
| Test kit | `Integrations/Testing/IntegrationTestKit.cs` | done |
| Packages from a feed | `NodePackageSources`, `.gears/nodes/packages.json` | done, for node packages |
| Template | `gears-node` with `Integration/{Authentication,Functions,Nodes}` | done; no storage or database parts |
| Database Data Sources | `DatabaseConnection { Provider, ReadOnly, Secret }` in `.gears/datasources.json`. The 9 providers are MsSql, PgSql, MySql, Sqlite, DuckDb, Snowflake, MongoDb, LiteDb and Cosmos. | **built in only.** A connector can't supply one. |

**The gaps:**
1. **Naming:** the user-facing name, the template and the code all say "integration" or "node".
2. **No database capability:** a connector can't supply or resolve a Database Data Source's
   connection.
3. **No OAuth 2:** Google Drive, Microsoft 365, Dropbox and Box all need it.
4. **Connectors that aren't shipped can't run on the server.** `EnvironmentCatalogs` opens only
   kinds in `ProjectIntegrations.ServerRegistry`. A project's or a NuGet connector's storage is
   reported as "runs in the app, not on the Gears server". The Studio's File Explorer and server
   workflows can't use it.
5. **The template can't scaffold storage, a database, options or tests.**
6. **No single view of what a connector provides,** and no Studio page for installed connectors.

## The shape of a connector

```
nodes/Acme.GoogleDrive/                    a connector project; a NuGet package to share
  Acme.GoogleDrive.csproj
  Connector.cs                             [assembly: GearsConnector("Google Drive", Icon = "brand-google-drive")]
  Authentication/
    GoogleCredentials.cs                   [CredentialShape]: the fields, kept in the Vault
    GoogleAuthentication.cs                ICredentialAuthentication<T>, ICredentialTest<T>
  Functions/
    GoogleDriveClient.cs                   every call to the service; everything below uses it
  Storage/              (--storage)
    DriveStorage.cs                        StorageCapability<DriveLocation, GoogleCredentials>
    DriveStorageProvider.cs                IStorageProvider (+ ChangesAsync over the Drive changes feed)
  Database/             (--database)
    DatabaseConnection.cs                  DatabaseCapability<TSettings, TCredentials> (below)
  Options/              (--options, on by default with storage or database)
    DriveOptions.cs                        IConnectorOptions: shared drives, folders
  Nodes/                (--nodes, on by default)
    ExportPdfNode.cs                       Node<TSettings>, [NodeType], listed under the connector
tests/Acme.GoogleDrive.Tests/              the test kit, against a fake or a real account
```

**Every part uses the same credential.** One Google credential in the Vault serves the storage,
the nodes and the pickers. Each capability names its credentials shape, as `StorageCapability`
already does.

## Capabilities

### Credentials (extend)

The two OAuth 2 kinds are built-in kinds a shape can be (built in C3):

- **OAuth 2 client credentials** (`CredentialKind.OAuth2ClientCredentials`):
  - Fields: client id, client secret, token URL, scopes, and whether the client goes in the
    form or a Basic header.
  - Whatever host signs a request in gets the token itself and keeps it in memory until a
    minute before it expires. Nothing but the client goes in the Vault.
- **OAuth 2 authorization code** (`CredentialKind.OAuth2AuthorizationCode`):
  - Adds the authorization URL, PKCE (on by default) and extra sign-in parameters (Google's
    `access_type=offline&prompt=consent`).
  - The Studio's **Connect** button opens the provider's sign-in in a pop-up. The provider
    returns to `/api/oauth/callback` on the Gears server, which exchanges the code. The page
    posts the result back to the Studio and closes.
  - **The token is kept inside the credential's own Vault secret**, under `"$token"`, next to
    `"$shape"`. That's simpler than the separate secret first planned:
    - promotion copies names without values, so a token never moves;
    - deleting the credential deletes the token;
    - listing needs no hidden secrets;
    - re-saving the credential keeps the token unless the client, its secret, the URLs or the
      scopes changed.
- **Tokens are refreshed in one place: the server.**
  - `OAuth2Connections` keeps an index of what to refresh in the Gears database
    (`gears_oauth_connections`: due time, last refresh, last error).
  - `OAuth2RefreshService` refreshes what's due every minute. A token is due a quarter of its
    life before it ends, at most 10 minutes. There's also a lock per credential, and a Refresh
    now button.
  - A refresh token the provider refuses (`invalid_grant`) stops the retries. The Studio then
    says to Connect again.
  - The Worker and the app only read the token (`IConnectorCredentials`). An expired one fails
    with a message instead of being refreshed there.
- **A shape extends a built-in kind** by deriving from `OAuth2SignInCredentials` or
  `OAuth2ClientCredentialsBase`, with the provider's URLs and scopes as defaults.
  - For example, `GoogleSignInCredentials : OAuth2SignInCredentials` fills in the Google URLs,
    Drive's scope and `access_type=offline&prompt=consent` (built in C6).
  - The OAuth fields' JSON names are fixed, so the server signs a project's own shape in from
    the Vault's JSON without its class.
  - The registry refuses a shape whose kind and base class disagree.
- **Google service accounts** use the JWT bearer flow. That's a Custom shape inside the Google
  connector, not a built-in kind. Its `Subject` (Act as) is for domain-wide delegation.
- **A capability can take several shapes** (built in C6): `TCredentials` is then an interface or
  base class marked `[CredentialShapes(typeof(A), typeof(B))]`. The Vault's `$shape` picks the
  class a credential is read into. A kind's `Credentials` (and a picker's `Kinds`) lists the
  keys separated by commas, and the Studio's pickers take any of them. Google Drive's storage
  takes `IGoogleCredentials`: a service account or a sign-in.

### API connections (keep and polish)

The `Functions/` client over `ConnectorHttp` already does this.

- **Built in C3:**
  - `OAuth2Authentication`: a sign-in's kept token, or a client credentials token it gets and
    keeps.
  - The HTTP request node's new **Credential** authentication: any of Gears' own shapes,
    OAuth 2 included.
- **Still to do:** paging helpers (page number, offset, cursor, link header) on `ConnectorHttp`.
- **Left out:** retrying once after a 401. Only the server may refresh a sign-in, so a retry
  can't get a new token. A client credentials token is replaced a minute before it expires.

### Storage (keep)

`IStorageCapability` stays as it is. The only change is the server-side gap, which is solved by
installed connectors (below).

### Database connections (new)

**A connector doesn't bring a database driver.** It resolves a connection for **one of the 9
providers** Gears already reads and queries. That covers the real cases:
- Azure SQL with an Entra service principal;
- AWS RDS with IAM tokens;
- Snowflake with a key pair;
- Supabase, Neon or PlanetScale from an account and project picker;
- a vendor's reporting replica whose address comes from their API.

```csharp
public interface IDatabaseCapability
{
    string Kind { get; }                       // "AzureSqlEntra"
    string Name { get; }                       // "Azure SQL (Entra ID)"
    string? Description { get; }
    DataSourceProvider Provider { get; }       // one of the 9
    Type SettingsType { get; }                 // server, database, pickers…
    Type? CredentialsType { get; }
    Task<ResolvedConnection> ConnectAsync(object settings, object? credentials, IServiceProvider services, CancellationToken token);
}

public sealed record ResolvedConnection(string ConnectionString, DateTimeOffset? ExpiresAt = null);
```

- **In `.gears/datasources.json`,** a Database Data Source keeps its connection in one of two
  ways:
  - a connection string in the Vault secret `secret`, as before;
  - a connector's database kind: `"connector": "azure-sql-entra", "credential": "crm-sp"`
    beside `secret`. Each environment's Vault value of `secret` is then the kind's settings,
    as JSON marked `{"$database": kind, ...}` (`DatabaseLocation`), as a storage's location is.
    So Testing and Production can point at different servers. The credential's name is the
    same in every environment.
- **The server resolves every connection** (`DatabaseResolver`):
  - A **shipped** kind resolves in-process. A **project's own** kind resolves through the
    Worker command `resolve-database <kind> --settings <json> [--credential <name>]`, which
    returns only the string and its expiry. **Installed** kinds (C5) resolve in-process too.
  - The result is kept in memory until a minute before `ExpiresAt`, and for at most five
    minutes. It is never written to disk.
  - The server's own reads (the test, schema import, the Query Builder, page data and
    workflows) query with its own providers, as before.
- **The Worker and the app get the resolved string at launch,** as the
  `TernaryData__DataSources__{Name}__ConnectionString` variable they already read:
  - The Worker resolves its own kinds with the build it's launching.
  - The app's kinds are resolved by the running Worker.
  - So the generated `GearsDb` and `GearsWorkDatabases` don't change.
  - **Limitation:** a connection that expires (an IAM or Entra token) stays fixed until the app
    or Worker restarts. Gears logs when that will be. Renewing it in a running process needs
    Ternary.Data to read the connection string per connection rather than once. That is a
    follow-up, done when a shipped kind needs it.
- **In the Studio,** the Database Data Source wizard lists the connectors' kinds for the picked
  provider ("How it connects"). The connection-string field becomes the kind's settings form
  (`ConnectorDatabaseForm`), with its pickers and a credential picker. "Connection" on a row
  edits the environment's settings, and the credential in the draft. After that come the schema
  reader, the models and the queries, unchanged.

### Later capabilities (named here, so the manifest leaves room)

- **Record source:** an API Data Source that the Query Builder and pages read, such as Google
  Sheets rows or a CRM's contacts. It fills the API Data Source stub.
- **Trigger source:** web hooks or change notifications that start scans or workflows.
- **Declarative connectors:** A6's JSON node templates, run by the same generic layers.

## Where connector code runs

| Where it comes from | Server (Studio, workflows, File Explorer) | Worker (pipelines) | App (API) |
|---|---|---|---|
| **Shipped** (S3, Path) | in-process | referenced | referenced |
| **Installed** (NuGet, added to the instance by an admin) | **in-process (new)** | referenced | referenced |
| **Project** (`nodes/`, or a project's `.gears/nodes` package) | through Worker commands: test, options, create storage, resolve database | referenced | referenced |

**An installed connector is S3's path for any package** (built in C5; this is what was built).
- **Install (Administration › Connectors, admins only):**
  - The package comes from the install's package feeds, like a node package. It must be a
    connector: one of its assemblies has `[assembly: GearsConnector]`, read from its metadata
    without loading it (`NodePackage.Connector`).
  - It must be built against this Gears' Ternary.Gears.Core or an older one (the lower bound of
    its Core range).
  - `InstalledConnectors` keeps its package and publishes it with its dependencies into
    `{ConnectorsPath}/{id}/{version}/lib`, for the server's runtime (a portable id such as
    `linux-x64`). It does that through a project of its own, restoring from the version's package,
    Gears' package feed and the install's feeds. The temporary `nuget.config` holding feed
    passwords is deleted afterwards. Assemblies the server has itself are left out.
  - It's loaded into a load context of its own (`ConnectorLoadContext`). What the server has
    (Core, the framework, the shipped connectors' packages) comes from the server, matched by
    name whatever its version, so the connector's types are Gears' own and it can't replace one of
    the server's assemblies. Its other dependencies come from its folder.
  - Its keys (its own, its shapes', storages', database kinds' and pickers') mustn't be a shipped
    connector's or another installed package's.
  - `installed.json` in the connectors folder records each version: id, version, feed, authors,
    description, the file's hash, who installed it and when. Several versions of one package sit
    side by side. Installing the same file again does nothing; a different file under the same
    version is refused.
- **A project adds one** (its Connectors page, Builders, Development). The installed package
  file is kept in `.gears/nodes` as a commit, which is today's node package flow
  (`NodePackageSources.AddInstalledAsync`).
  - **That's the pin** (decision 6). It's in the project's existing package record instead of a
    new `.gears/connectors.json`: one place for a project's packages, it's promoted with the
    commit, and an export takes it along, so the project builds anywhere. An install without it
    installed runs it as the project's own.
- **The server runs it for an environment that keeps the same file** (`ServerConnectors`): the
  environment's checkout (Development's working copy) keeps a package whose hash is an installed
  one's. The same id and version from another file is the project's own, run in its Worker.
  `ProjectConnectors.ServerRegistry(project, environment)` is then built-ins, shipped and those
  installed ones. The credential tests, pickers, storages (Test, Create, the File Explorer) and
  database kinds (`DatabaseResolver`) all use it. `Known` lists them first, marked `installed`.
- **The Worker and the app** reference the kept package as any other. The app's targets now also
  reference each kept package that's a connector, and name its assembly (`GearsConnector`
  metadata), as they do for a connector in `nodes/`.
- **Its nodes run in the Worker,** as a project's own do. The server's standard node types stay
  the engine's and the shipped connectors'.
- **Removing a version** is refused while any project's repository or environment checkout keeps
  it. Otherwise it's taken off the list at once. Its assemblies stay loaded until the server
  restarts; its files go when nothing holds them.
- **Trust:** the code runs in the Gears server, so only an instance admin installs one, and the
  Studio shows the package's id, version, authors and feed. A project can still bring its own
  connector, but only the Worker and the app run it.

**This closes gap 4.** An installed storage connector is a drive in the Studio's File Explorer.
A project's own storage connector still shows "use it through the app". A later step can proxy
list and read through the Worker.

## The template: `gears-connector`

*Built in C2; this section is what was built.*

- **Rename:**
  - `gears-node` → `gears-connector`;
  - identity `Ternary.Gears.Nodes` → `Ternary.Gears.Connector`;
  - `sourceName` `GearsNodes` → `MyConnector`. `GearsConnector` would also have replaced the
    `[GearsConnector]` attribute's name.
- **The key:** a `connectorKey` parameter (`my-connector` in the template) is filled from the name
  (`GearsConnectorAttribute.KeyOf`: Acme.Dropbox is `acme-dropbox`). Everything that needs a key
  uses it:
  - the connector itself;
  - the credentials shape;
  - the storage kind;
  - the options source (`acme-dropbox.folders`);
  - the example node type (`acme-dropbox.get`). Keys default to the class name, which would
    collide between connectors.
- **The options** are `choice` and `bool` symbols with conditional sources in `template.json`:

  | Option | Adds | Default |
  |---|---|---|
  | `--auth` `none\|apikey\|basic\|bearer\|custom\|oauth2-client\|oauth2-code` | `Authentication/` (the shape, its sign-in and its test, for the kind) and `Functions/` (the client on `ConnectorHttp`). `none` has neither: node types only. The OAuth 2 kinds derive from the SDK's bases and sign in through `OAuth2Authentication`. | `custom` |
  | `--storage` | `Storage/`: a capability, and an `IStorageProvider` doing list, get, read, write and delete, with `Capabilities` none and the rest throwing `StorageNotSupportedException`. It brings `Options/` with it, for its folder picker. | off |
  | `--options` | `Options/`: a folder picker | off, but on with a storage |
  | `--no-nodes` | leaves out `Nodes/`: the Get node, or Greeting with `--auth none` | nodes on |
  | `--no-tests` | leaves out `{Name}.Tests/`, which tests sign-in, the credential test, the node, the storage and the picker against `FakeHttpHandler` | tests on |
  | `--database` | `Database/`: a database kind (PostgreSQL) whose address and expiring login come from the service's API, built with `DbConnectionStringBuilder`. Needs `--auth`. | off |

  - **`--api` was folded into `--auth`:** a connector has a client exactly when it has a
    service to sign in to.
  - **The options are checked** (`ConnectorTemplateOptions.Problems`): a storage, a picker or
    a database needs `--auth`, and `--auth none` needs the nodes.
- **One example per part, each kept small and working:** each combination builds and its tests
  pass as generated (`ConnectorTemplateTests`, five cases covering every branch).
- **Tests sit inside the connector's folder,** as `{Name}.Tests/`:
  - the project file leaves them out (`DefaultItemExcludes`);
  - `WorkerProject.NodeProjects` skips `*.Tests.csproj`;
  - `gears build` runs them (`nodes/**/*.Tests.csproj`).
- **The template engine** (`TemplateEngine`, not `dotnet new`) learned the conditions it needed,
  in `dotnet new`'s own form, so the folder still works with `dotnet new`:
  - `bool`, `choice` and `computed` symbols;
  - `sources.modifiers` with a `condition` and `exclude` globs;
  - `#if (…)`/`#elif`/`#else`/`#endif` blocks, also as `<!--#if (…) -->`. A file's own
    `#if DEBUG` stays.
- **The test kit gained a node runner,** and the HTTP pipeline changed how it handles a handler
  it's given:
  - `ConnectorTestKit.RunNodeAsync<TNode>(services, settings, input)` runs a node as a pipeline
    would, so a connector's tests can run its nodes.
  - `ConnectorHttp` leaves a handler it's given open when the client is disposed, so a test's
    or DI's handler can be shared.
- **CLI:**
  - `gears connectors new <Name> [--auth …] [--storage] [--options] [--no-nodes] [--no-tests]`;
  - `gears connectors list [-e env]`: what an environment's connectors bring;
  - `gears nodes new <Name>`: node types only (`--auth none`). Its `--connector` flag from C1
    is gone.
  - There's no `gears connectors pack`: `dotnet pack`, as the README says.
- **Server:**
  - `GET /api/projects/{id}/connectors/template?name=&auth=&storage=&options=&nodes=&tests=`
    (Builders);
  - `/nodes/template` stays for older CLIs.
- **The README** describes only the parts that were generated, and how to test and share it.

## The manifest: what a connector provides

`IntegrationInfo` becomes `ConnectorInfo`, one record per connector. It holds:
- its key, name, icon, version, docs and source (shipped, installed or project);
- its credential shapes;
- its storage kinds;
- its database kinds;
- its node types;
- its options sources.

The Worker's catalog and the server's registry both produce it, so the Studio shows one list.

**A Connectors page** under Settings lists each connector, its source and version, and what it
provides as chips: *Credentials · Storage · Database · 6 nodes*. Admins also get **Add from
feed** for the instance. Builders get **Add to project**, which is today's node package flow.

## File servers: SMB, SFTP and WebDAV (C8, 2026-12-15)

**Why.** File Share storage is a path the OS already reaches. On Windows a `\\server\share\folder`
path works, using the Windows sign-in's connection to the share. On Linux it's only a strange file
name: a share must be mounted first (`mount -t cifs` needs root; a file manager's gvfs mount lives
under `/run/user/<uid>/gvfs/` and only that login session sees it). In a container neither works
well. Gears can't sign in to a share the same way everywhere, so File Share **doesn't take
credentials**. Each file server gets a connector that speaks its protocol in-process, with its
credential in the Vault, and works the same on Windows, Linux and in containers.

**Shipped, like S3.** Each is its own project, `Ternary.Gears.Connectors.{Smb,Sftp,WebDav}`,
referenced by the server and added to `ShippedConnectors`. One connector per package (decision 5).
FTP/FTPS (FluentFTP, MIT) waits until someone asks.

| Connector | Library | Credential shapes | Location | Capabilities |
|---|---|---|---|---|
| **SMB** (Windows shares, NAS, Samba) | SMBLibrary (LGPL-3.0, used unmodified from NuGet) | `smb`: server, port (445), domain, user (empty for a guest), password | share, folder, make the folder | Folders, Rename, ServerMove, RangeReads |
| **SFTP** (Linux servers, NAS) | SSH.NET (MIT) | `sftp-password`; `sftp-key`: host, port (22), user, password or private key (secret) and passphrase, **host key fingerprint** | folder (in the home, or a full path), make the folder | Folders, Rename, ServerMove, RangeReads |
| **WebDAV** (Nextcloud, ownCloud, Synology; Box dropped WebDAV in 2019, so it gets C10) | none: `PROPFIND`, `MKCOL`, `MOVE`, `COPY` over `ConnectorHttp`, as the Drive connector does | `webdav-basic`; `webdav-bearer`: the address (the WebDAV folder the credential opens), and user name and password or token | folder (under the address), make the folder | Folders, Rename, ServerMove, ServerCopy, RangeReads (when the server honours `Range`) |

- **Pickers:**
  - SMB has a **shares** picker: it lists the server's shares with the credential.
  - Each connector has a **folders** picker, like Google Drive's.
- **SFTP host keys:**
  - The fingerprint is pinned, never trusted blindly.
  - Test shows the server's fingerprint when the field is empty, and Save keeps it.
  - After that, a different key is an error that says so.
- **IDs:** the IDs are paths, as for File Share. The shared contract's `Move_Rename_AndCopy` already
  takes path-like IDs.
- **No nodes in C8.** Storage covers what pipelines do with these servers: scan, read, write, move.
- **Generated projects:**
  - `GeneratedWorker.ShippedConnectorPackage` is a single constant today, for S3. It becomes a list.
  - `WorkerProject`'s refresh adds every shipped package.
  - The `gears-solution` template's `Directory.Packages.props`, Api and Worker reference them all.
  - `NodePackageFile` keeps rejecting any of them as a node package.
- **Licence:** SMBLibrary's LGPL-3.0 notice ships with Gears. If there's no third-party notices
  file by then, C8 adds one.
- **File Share on Linux:**
  - A `\\server\share` path on a non-Windows server gets its own message: "Linux doesn't open
    `\\server\share` paths: use the folder where the share is mounted, or SMB storage."
  - The message replaces "isn't there, or can't be reached".
  - It comes first in C8, since it's small.
- **Tests:**
  - Each connector runs `StorageProviderTestsBase` against a Testcontainers server: a Samba image,
    an SFTP image (`atmoz/sftp` or similar) and a WebDAV image (Apache `mod_dav` or `rclone serve
    webdav`).
  - The images are chosen when each connector is built.
  - Like S3's MinIO tests, they're skipped when Docker isn't there.

## Cloud drives and OnBase (C9–C13, planned 2026-12-16)

**Installed, like Google Drive.** None of these is referenced by the server or shipped in
generated projects. Each is its own package under `src/Ternary.Gears.Connectors.*`, which
`build/pack-local.ps1` packs into the local feed. It gets published to NuGet, and an admin installs
it from a feed (C5).

**What they share with Google Drive.**
- **REST over `ConnectorHttp`, no vendor SDK**, so a package brings only itself and a test's
  handler stands in for the vendor. Each has a fake for the storage contract and an environment
  variable (`GEARS_MICROSOFT_365`, `GEARS_BOX`, `GEARS_DROPBOX`) that runs the contract against a
  real account.
- **IDs are the vendor's own IDs**, and they stay the same when a file moves. Paths are worked
  out through the folders, up to the storage's folder, as Drive's are. Anything outside that folder
  isn't found.
- **Large writes are chunked upload sessions.** A wrong length or a cancelled write abandons the
  session, so nothing is kept.
- **Change feeds** (`ChangesAsync`) are kept to the storage's folder. Scans still walk the storage
  until the File Storage follow-up uses change feeds.
- **Throttling:** each vendor answers 429 (Microsoft also 503) with `Retry-After`.
  `ConnectorHttp` already waits and retries on those, except on the upload client, which doesn't
  retry. An upload session's chunk has to be retried by the provider itself.
- **Shared code, maybe:** once C9 is done, compare it with Drive. Pieces both use (the folder-path
  cache, the upload-session loop) move to Core before C10, and only if they really are shared.
  The storage contract in Ternary.Data stays as it is.

### C9: OneDrive and SharePoint, one connector (`Ternary.Gears.Connectors.Microsoft365`)

**One connector, one storage kind.** In Microsoft Graph, a user's OneDrive and a SharePoint
document library are both a *drive*: `/drives/{drive-id}/items/{item-id}`. The same storage code
serves both, and only the first picker step differs.

- **Location:**
  - **Where:** OneDrive (a user's: the signed-in person, or a user picked by email for app-only) or
    SharePoint (a site, then one of its document libraries);
  - **Folder:** a folder in that drive (empty for all of it), picked by id, so there's no
    make-the-folder option;
  - **Delete for good:** otherwise deleting goes to the recycle bin (`permanentDelete` when it's on).
- **Pickers:**
  - Sites: search when the permission allows it. A site's address can be pasted instead
    (`/sites/{host}:/{path}`), which is the only way with `Sites.Selected`.
  - Document libraries (drives) of a site, and folders, as Drive's.
- **Credentials (Microsoft Entra ID app):**
  - `microsoft-app` (client credentials): tenant, client ID and secret. The token URL is
    `https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token` with the scope
    `https://graph.microsoft.com/.default`. The help points to `Sites.Selected` for admins who
    want only some sites, and `Files.ReadWrite.All` / `Sites.ReadWrite.All` otherwise.
  - `microsoft-sign-in` (authorization code): tenant (`organizations`, `common` for personal
    accounts too, or a tenant ID), and the scopes `Files.ReadWrite.All Sites.ReadWrite.All
    offline_access`.
  - `microsoft-personal` ("OneDrive personal sign-in", added 2026-12-17): the same sign-in with
    `consumers` in its addresses and no `Sites.ReadWrite.All`. Through a tenant's address, a
    personal account signs in as that tenant's guest, and Graph answers "Tenant does not have a
    SPO license".
  - Both extend C3's built-in kinds with Microsoft's addresses as defaults. The tenant goes into
    those addresses.
  - **Later:** a certificate instead of a secret (a signed client assertion, a Custom shape like
    Google's service account), when a tenant that forbids secrets asks.
  - `MicrosoftCredentialTest`: who it signs in as, and the drives it reaches.
- **Storage (`MicrosoftDriveStorageProvider`):**
  - Folders, Rename, ServerMove, ServerCopy and RangeReads.
  - A copy is asynchronous in Graph: it returns 202 and a monitor address that the provider polls
    until it finishes.
  - Name conflicts use `@microsoft.graph.conflictBehavior`: `fail`, or `replace` with Overwrite.
  - Small files go in one `PUT …/content`, larger ones through an upload session in chunks that are
    multiples of 320 KiB.
  - The hash Graph gives is the entry's hash. A SHA-256 (some personal drives) is checked on whole
    reads. A QuickXorHash (business drives) isn't yet: it's checked once it has been tried against a
    real tenant.
  - A write's properties set SharePoint columns (the item's `listItem/fields`), which must be
    columns of the library. That's what makes it useful for document management. Listing doesn't
    read columns back; entries carry the web link and the drive id.
  - The web link is the item's `webUrl`.
  - The change feed is the drive's `delta`. Business drives give delta only from the root, so it's
    kept to the folder, as Drive's is.
- **Nodes (3–4):** Export as PDF (`…/content?format=pdf`), Share link, and Set SharePoint columns.
- **Exit:** the storage contract passes against the fake. Installed from the local feed into a
  project, the File Explorer browses a SharePoint library and a OneDrive, and a Worker scan reads
  them. `GEARS_MICROSOFT_365` runs the contract against a real tenant.

### C10: Box (`Ternary.Gears.Connectors.Box`)

- **Location:** a folder (empty for All Files, Box's folder `0`), and Delete for good (otherwise
  deleting moves to Box's trash; for good also empties it from the trash). No make-the-folder
  option, as in C9.
- **Credentials:**
  - `box-app` (Box's Client Credentials Grant): client ID and secret, plus a subject, either the
    enterprise (its service account) or a user, and that subject's ID.
    - **C3 gap, closed:** these go into the token request as `box_subject_type` and
      `box_subject_id`, through the new **extra token parameters** (`TokenParameters`) on
      `OAuth2ClientCredentialsBase`. They're sent only with the client credentials grant, can't
      replace the grant's own fields or the client's id and secret, and are part of the kept
      token's key.
  - `box-sign-in` (authorization code, no PKCE: Box's sign-in doesn't take it). Box's refresh
    tokens work only once and are replaced on each refresh. C3 already keeps the new one; the fake
    spends a used refresh token, and the tests show the rotation.
  - **Later:** Box's JWT app (a key in Box's config JSON, encrypted with a passphrase), when asked.
  - An `As-User` field on both shapes lets an app or admin act as a managed user.
- **Storage:**
  - Folders, Rename, ServerMove, ServerCopy (folders too), RangeReads and ProviderMetadata.
  - Paths come from each item's `path_collection`, from the storage's folder down: no folder cache.
    Box compares names ignoring case. As there's no lookup by name, a write asks Box's preflight
    check (`OPTIONS files/content`) what holds the name, and Overwrite makes a new version of that
    file (same id and name).
  - Box gives each file's SHA-1, which is checked on whole reads. The ETag is the file version.
  - Up to 20 MB, one multipart upload (`upload.box.com`), streamed at the given length; from 20 MB,
    an upload session: each part carries its SHA-1 digest, and the commit carries the whole file's
    (and is asked again while Box answers 202). A stream of unknown length over 4 MB is kept in a
    temporary file first. A wrong length abandons the session.
  - Custom properties use the `global/properties` metadata instance, and entries carry it.
  - The change feed is `/events` (`changes`) with its stream position. Each named item is read as
    it is now: Changed when it's in the folder, otherwise Removed. Box names only the folder when a
    folder is moved, renamed, copied or restored, so the feed reads what's in that folder too. A
    folder sent to the trash comes alone.
- **Folder picker:** All Files' folders (for a service account, what's shared with it), or a search
  by name, each with its path.
- **Nodes:** Share link (company, anyone, or collaborators), and Set metadata (an enterprise
  template's fields, numbers sent as such; or free-form properties).
- **Exit:** as C9's, with `GEARS_BOX`.

### C11: Dropbox (`Ternary.Gears.Connectors.Dropbox`), lower priority

- **Location:** a space and a folder in it (picked, or a path; empty for all of the space), and
  Delete for good (`permanently_delete`, Dropbox for teams only; otherwise Dropbox keeps a deleted
  file for its recovery window). No make-the-folder option, as in C9 and C10.
  - **Space:** the person's own Dropbox, or their team's space (the `Dropbox-API-Path-Root` header,
    with the root namespace from `users/get_current_account`), where team folders are.
  - **Later:** a member's folder through a team app (`Dropbox-API-Select-User`), when asked: it
    needs a team-scoped app and an admin's sign-in.
- **Credentials:** `dropbox-sign-in` only, since Dropbox has no app-only access to files. It uses
  PKCE, the connector's scopes, and `token_access_type=offline` as an extra sign-in parameter, so
  there's a refresh token. Dropbox's refresh tokens last (none comes back on a refresh), so C3
  keeps the one it has.
- **Storage:**
  - Folders, Rename, ServerMove, ServerCopy and RangeReads. No ProviderMetadata: Dropbox's
    property templates aren't free-form, so a write's properties aren't kept (as SMB's aren't).
  - IDs are Dropbox's `id:…`. Paths are case-insensitive. Paths come from `path_display`, with
    the name from `name`, since only the last part of `path_display` is sure to have its case.
    Overwrite keeps the file's id and name.
  - `content_hash` (SHA-256 over 4 MB blocks) is checked on whole reads. The ETag is `rev`.
  - Up to 4 MB, one `upload` request with its content hash. Larger writes use an upload session
    in 8 MB parts, each with its content hash, whether or not the length is known (a session
    doesn't need it up front, so nothing is spooled); the file's hash is checked after `finish`.
    A wrong length isn't finished, and Dropbox lets the session expire.
  - The change feed is a recursive `list_folder` cursor on the folder (`get_latest_cursor` to
    start, then `list_folder/continue`). Files and folders come as Changed. A deleted entry has
    only a path, so a deleted file's id comes from its last revision (`list_revisions`): Removed,
    or Changed when it was moved within the storage. **A deleted folder has no revisions, so it
    doesn't come;** what was in it leaves the catalog at the next scan. An expired cursor
    (`reset`) says to scan again.
- **Folder picker:** the space's top folders, or a search by name, each with its path.
- **Nodes:** Share link (anyone, the team, or no one new; view or edit), which gives the link
  there is when there's one already.
- **Exit:** as C9's, with `GEARS_DROPBOX`; the sign-in connects through Connect against the fake.

### C12 and C13: Hyland OnBase (waiting for the user's notes)

**Two ways in**, both from the user's experience with OnBase and their earlier code:
- **C12, the REST API:** through the OnBase REST API, to find documents, get them, archive new
  ones and change keywords.
- **C13, bare metal:**
  - Gears **reads the OnBase database** with a Database connection (C4) on SQL Server or Oracle.
  - It **ingests by writing tagged index files** with the documents into a folder that OnBase's
    import process sweeps. That folder can be any Gears storage, such as an SMB share (C8).
  - Gears never writes the OnBase database itself.

**Before work starts**, the user writes notes on both ways, covering what's hard to find on the
web. The plan for C12 and C13 is written from them. These questions are for those notes:
- **REST:** which API, and which versions to support? How does it sign in (Hyland's identity
  provider, OAuth, a service account)? Which licences does each way need?
- **Index files:** the tag format, how documents are referenced, keyword types, multi-value and
  keyword-type-group keywords, dates, and how errors come back from the import process.
- **The database:** which tables to read for document types, keywords and documents, how
  versions differ, and where a document's files are kept on disk.
- **Shape:** one package with both ways, or two packages sharing a common one (decision 5's
  Google example)?
- **Capabilities:** documents in OnBase sit in document types with keywords, not folders. So
  storage may not fit, at least at first. The likely first shape is nodes (Archive, Find, Get,
  Update keywords), plus option sources for document types and keyword types. Then a record
  source (C7) for queries.
- **Testing:** what can stand in for OnBase in tests (a fake REST server; a database built from a
  script), and whether there's an OnBase system to run against.

## Phases

| # | Phase | What it delivers | Exit |
|---|---|---|---|
| C1 | **Rename** | `[GearsConnector]`, the `Ternary.Gears.Connectors` namespace, `ConnectorInfo`, the glossary and Studio wording, and `Ternary.Gears.Connectors.S3`. Generated Workers and apps are rewritten to the new package on their next refresh. | All tests pass under the new names. An existing project builds after a refresh. |
| C2 | **Template** | `gears-connector` with the options above, `gears connectors new`, the generated test project | Each option combination builds and its tests pass (a template test matrix in `Ternary.Gears.Templates` tests) |
| C3 | **OAuth 2** | both OAuth 2 kinds, `/oauth/callback`, the Connect button, the token store, server-only refresh, `OAuth2Authentication` | A test provider signs in, its token refreshes, and the Worker gets the new token without refreshing it itself |
| C4 | **Database capability** | `IDatabaseCapability`, `Connector` on `DatabaseConnection`, `resolve-database`, the server cache, `GearsDb` and Worker resolution, the Studio modal | A test connector that resolves a SQLite or PostgreSQL connection drives schema import, a query and a page, in both its project and installed forms |
| C5 | **Installed connectors** | admin install from a feed, a load context per connector, `ServerConnectors`, generated references, the Connectors page | A connector package from a local feed adds a storage kind that the Studio's File Explorer browses |
| C6 | **Google Drive** | `Ternary.Gears.Connectors.GoogleDrive`, **published to NuGet and installed through C5**, not referenced by the server: service-account and OAuth credentials, Drive storage with the changes feed, shared-drive and folder pickers, 3–4 nodes | The File Storage plan's scan, move and explorer tests pass against a Drive test account |
| C7 | *Later* | record source (API Data Source), trigger source, declarative JSON connectors, Worker-proxied browsing for project storage | — |
| C8 | **File servers** | the Linux message for `\\server\share` paths; shipped `Ternary.Gears.Connectors.Smb`, `.Sftp` and `.WebDav` (above): credentials, storage, shares and folders pickers; every shipped package in generated projects | Each passes the storage contract against its container. From a Linux server, the File Explorer browses an SMB share with a Vault credential, and a Worker scan reads it |
| C9 | **OneDrive and SharePoint** | installed `Ternary.Gears.Connectors.Microsoft365` (above): app and sign-in credentials, one storage kind for a OneDrive or a SharePoint library, site, library and folder pickers, 3 nodes | The storage contract passes against the fake; installed into a project, the File Explorer browses a library and a OneDrive, and a Worker scan reads them |
| C10 | **Box** | installed `Ternary.Gears.Connectors.Box`: extra token parameters on OAuth 2 client credentials, Box's app and sign-in credentials, storage, folder picker, 2 nodes | As C9's (a folder shared with an app's service account) |
| C11 | **Dropbox** | installed `Ternary.Gears.Connectors.Dropbox`: sign-in, storage (team space too), folder picker, Share link | As C9's |
| C12 | **OnBase, REST** | planned from the user's notes | — |
| C13 | **OnBase, bare metal** | planned from the user's notes: reading the OnBase database, ingesting through tagged index files | — |

**Order:** C1 and C2 first, so new work starts in the new shape. C3 and C4 are independent of
each other. C6 needs C3 and C5.
C8 needs only C1; within it the order is SMB, SFTP, then WebDAV.
C9, C10 and C11 need C3 and C5 (as C6 did), and come in that order.
C12 and C13 wait for the user's notes, and are independent of C9–C11. C13 needs C4.

S3 proves the shipped path, and Google Drive proves the installable path. That's the reason
Google Drive isn't shipped.

## Decisions (the user, 2026-12-14: all as recommended)

1. **Rename everywhere, or only the template?** *Recommended: everywhere* (attribute, namespace,
   packages, glossary, Studio), with no `[GearsIntegration]` alias, since S3 is the only
   connector today. One name for one thing. The cost is C1's churn, and existing generated
   projects need a refresh.
2. **Should installed connectors run on the server?** *Recommended: yes, admin-only.* The other
   choice is proxying everything through the Worker. That keeps outside code off the server, but
   streaming files through Worker commands is slow and hard to get right.
3. **Database capability scope:** *Recommended: resolve connections for the 9 providers only.*
   New engines stay in Ternary.Data or Gears' own providers (as Cosmos and Snowflake are), never
   in connectors.
4. **Google Drive's first credential:** a service account with a shared drive (the File Storage
   plan's decision 3: shared service accounts), or OAuth authorization code? *Recommended:
   service account first, then OAuth in C3.* C6 can then start before C3 is done.
5. **One connector per package?** *Recommended: yes* (`AllowMultiple = false`, as now). Google
   Drive and Google Sheets would be two packages sharing a `Ternary.Gears.Connectors.Google.Common`
   for credentials.
6. **Connector versions across environments:** do installed connectors pin a version per project
   (promoted with the commit), or follow the instance? *Recommended: pin per project in
   `.gears/connectors.json`.* An instance can hold several versions side by side, as `.gears/nodes`
   does for node packages.

### C8 decisions (the user, 2026-12-15)

7. **Credentials on File Share?** No. Signing in to a share is the OS's job. File servers get their own
   connectors instead.
8. **SMB, SFTP and WebDAV: shipped or installed?** Shipped, like S3.
9. **SMBLibrary's LGPL-3.0:** fine, used unmodified from NuGet, with its notice shipped.

### C9–C13 decisions

The user, 2026-12-16:
10. **Shipped or installed?** Installed, like Google Drive.
11. **OneDrive and SharePoint: one connector or two?** One, if it can offer both. Graph makes
    them the same kind of drive, so it's one connector with one storage kind whose location picks
    either.
12. **OnBase:** two ways in, REST and bare metal (database reads plus tagged index files). Work
    starts after the user's notes on both.

Decided as recommended, the user, 2026-12-16:
13. **Microsoft's first credentials:** *an app's secret and a sign-in, both in C9.* A
    certificate comes when a tenant asks for it.
14. **Box's first credentials:** *the Client Credentials Grant and a sign-in.* JWT
    comes when asked.
15. **Personal OneDrive accounts:** *yes, by signing in with the `common` tenant.*
    It costs only the tenant field's help text.

## Tracker

| # | Phase | State |
|---|---|---|
| C1 | Rename | done, 2026-12-14 (tests below) |
| C2 | Template | done, 2026-12-14 |
| C3 | OAuth 2 | done, 2026-12-14 |
| C4 | Database capability | done, 2026-12-14; its installed form with C5 |
| C5 | Installed connectors | done, 2026-12-15 |
| C6 | Google Drive | done, 2026-12-15, against the fake Drive; a real account runs the contract with `GEARS_GOOGLE_DRIVE`. Not yet published to nuget.org |
| C8 | File servers | Done, 2026-12-15: SMB, SFTP and WebDAV, each shipped, with its exit test |
| C9 | OneDrive and SharePoint | done, 2026-12-16, against the fake Graph; a real tenant runs the contract with `GEARS_MICROSOFT_365`. A personal OneDrive works for real (2026-12-18, the OneDrive personal sign-in); SharePoint not yet tried for real. Not yet published to nuget.org |
| C10 | Box | done, 2026-12-16, against the fake Box; a real enterprise runs the contract with `GEARS_BOX`. Not yet published to nuget.org |
| C11 | Dropbox | done, 2026-12-16, against the fake Dropbox; a real account runs the contract with `GEARS_DROPBOX`. Not yet published to nuget.org |
| C12 | OnBase, REST | waiting for the user's notes |
| C13 | OnBase, bare metal | waiting for the user's notes |

## Log

- 2026-12-14: Plan written from the current code (integrations, S3, `gears-node`, Database
  Data Sources with 9 providers) and the user's brief.
- 2026-12-14: All six questions decided as recommended.
- 2026-12-14: **C1 done.**
  - **Code:** `Ternary.Gears.Integrations` became `Ternary.Gears.Connectors` (folder
    `Core/Connectors`).
    - `[GearsIntegration]` is `[GearsConnector]`, with no alias.
    - Renamed types: `ConnectorRegistry`, `ConnectorCatalog`, `ConnectorInfo`,
      `ConnectorDescriptor`, `ConnectorCommands`, `ConnectorHttp`, `IConnectorCredentials`,
      `IConnectorOptions`, `ProjectConnectors`, `EnvironmentConnectors`, `ShippedConnectors`
      (to become `ServerConnectors` in C5) and `ConnectorTestKit`.
    - The `Integration` properties are `Connector`.
  - **Packages:** the S3 package and its tests are `Ternary.Gears.Connectors.S3`, with
    `S3Connector`. The API targets' metadata key is `GearsConnector` (`GEARS_CONNECTOR_REFERENCES`).
  - **Server and Studio:** the endpoints are `…/environments/{kind}/connectors`, the JSON says
    `connector` and `connectors`, and the Studio's wording follows.
  - **The `gears-node` template:** its `Integration/` folder is `Connector/`. The template itself
    is renamed in C2. The CLI flag is `gears nodes new --connector` until C2 replaces it.
  - **Existing data and repositories:**
    - Catalogs kept with the old JSON keys (`integrations`, and each node type's, shape's and
      storage's `integration`) are read as connectors (`NodeCatalogs.Renamed`).
    - `UpdatePackages` moves a Worker off `Ternary.Gears.Integrations.S3`
      (`WorkerProject.MoveOffOldPackages`, which also handles the old `Ternary.Gears.Runtime`).
      When both names are present, the old line is removed.
    - A project's own node project that uses `[GearsIntegration]` or
      `using Ternary.Gears.Integrations` has to be updated by hand: Gears doesn't rewrite the
      project's code.
  - **Docs:** the glossary's Integration entry is now Connector. Older plans keep their wording.
  - **Before release:** `Ternary.Gears.Connectors.S3` must be published to NuGet beside Core.
    `build/pack-local.ps1` already packs it under the new id.
- 2026-12-14: Ternary.Gears.Core and Ternary.Gears.Connectors.S3 10.0.5 published to nuget.org
  and the gitea feed (the user).
- 2026-12-14: **C2 done** (see [The template](#the-template-gears-connector)).
  - **Tests:**
    - `TemplateEngineTests` (new): expressions, `#if` blocks, symbols and modifiers, option
      checks.
    - `ConnectorTemplateTests`: five combinations generated, built, and their own tests run.
    - Passing too: `WorkerProjectTests`, `WorkerHostingTests`, `CredentialTests` and
      `ConnectorsExitTests`. The last one now runs `gears connectors new`, pushes, builds the
      Worker, and tests the connector's credential through it.
  - **Release:** generated tests call `ConnectorTestKit.RunNodeAsync`, which is new in Core.
    A project restoring Core 10.0.5 from nuget.org lacks it until the next Core release.
    `build/pack-local.ps1` has it locally.
- 2026-12-14: **C3 done** (see [Credentials](#credentials-extend)).
  - **SDK (Core):**
    - `OAuth2.cs`: the kinds, the base shapes, the built-in `oauth2Client` and `oauth2Code`
      shapes, `OAuth2Token`, the protocol (`OAuth2`), `OAuth2Authentication`, and
      `OAuth2CredentialTest`.
    - `CredentialJson` reads and writes `$token`.
    - `ProjectVault.Replace` lets Gears rewrite a value: it keeps the description and the
      last editor, and isn't refused on a read-only license.
  - **Server:**
    - `OAuth2Connections`: Connect, the callback, Disconnect, refresh and status.
    - `OAuth2RefreshService` runs every minute.
    - Endpoints: `…/credential/connect`, `/disconnect` and `/refresh`, and the anonymous
      `/api/oauth/callback`. The credential view gains `signIn` and `redirectUri`.
    - `Gears:PublicUrl` sets the redirect URI when a proxy hides the server's address.
      Otherwise each request's address is used.
    - A deleted project's sign-ins go with it.
  - **Studio:** `CredentialModal` shows sign-in shapes' status, the redirect URI to register,
    and Connect, Refresh now and Disconnect.
  - **Template:** `--auth oauth2-client` and `oauth2-code`.
  - **HTTP request node:** Credential authentication.
  - **Tests:**
    - `OAuth2Tests` (new): the shapes, the token in the JSON, the sign-in address, PKCE (RFC
      7636's example), exchange, refresh, refusal, client token caching, and expiry messages.
    - `CoreNodeTests`: the HTTP request node with credentials.
    - `ConnectorTemplateTests`: seven combinations, both OAuth kinds among them.
    - `OAuthExitTests` (new) is the exit test:
      - a provider on Kestrel checks PKCE and rotates refresh tokens, refusing an old one;
      - Connect goes through the provider's sign-in to the callback;
      - the server refreshes the token when it's due;
      - the Worker's pipeline then calls the provider's API with the refreshed token, and the
        provider saw only the server's token grants.
  - **Release:** the HTTP node's Credential option and the OAuth types are new in Core. A
    Worker needs the next Core release for them.
- 2026-12-14: **C4 done** (see [Database connections](#database-connections-new)).
  - **SDK (Core):**
    - `DatabaseCapability.cs`: `IDatabaseCapability`, the two `DatabaseCapability` bases,
      `ResolvedConnection`, and `DatabaseLocation` (the Vault value `{"$database": kind, ...}`).
    - `ConnectorRegistry` finds the kinds (`DatabaseKinds`, `DatabaseKind`,
      `ResolveDatabaseAsync`). Two kinds with one key are refused.
    - The catalog's `ConnectorInfo.Databases`; the Worker command `resolve-database`.
  - **Model:** `DatabaseConnection` gains `Connector` (the kind) and `Credential`. They're
    validated, shown in the change summary, and an export needs the credential.
  - **Resolution:** `DatabaseResolver`:
    - shipped kinds in-process, a project's own through the Worker;
    - a memory cache, kept until a minute before expiry and for at most five minutes.
    - `DatabaseReads` (queries and page data), `NodeHost` (workflows), the data source
      endpoints and `AppHostManager` (launch) all use it.
    - The Worker resolves its own kinds with the build being launched. The app's are resolved
      by the running Worker.
  - **Server:** the test, schema and schema-check requests take `connector`, `settings` and
    `credential`. `GET`/`PUT …/data-sources/connection/{secret}` read and write a kind's
    settings in the Vault.
  - **Studio:**
    - the wizard's "How it connects" step;
    - `ConnectorDatabaseForm`, for the settings and the credential;
    - Connection on a row edits them;
    - the tables and check calls pass the kind.
  - **Template:** `--database` (`Database/ServiceDatabase.cs` and its test).
  - **Tests:**
    - `ConnectorSdkTests`: a sample kind, resolution and its refusals, `DatabaseLocation`,
      the command, and the catalog.
    - `DataSourceTests`: the kind and credential are kept and validated.
    - `TemplateEngineTests`: `--database` needs `--auth`.
    - `ConnectorTemplateTests`: the OAuth client case adds `--database`.
    - `DatabaseConnectorExitTests` (new): a project's own connector resolves a SQLite file
      through the Worker. It drives the test (refusing a wrong key), the settings in the Vault,
      tables, models, saving, a query, page data, and the launched app's API.
    - `DatabaseDataSourceTests` still passes. The server suite: 137 passed. The one other
      failure, `MovingFilesExitTests`, expects Windows file locking and fails on Linux.
  - **Follow-up:** a connection that expires stays fixed in a running app or Worker until it
    restarts (see above). Renewing it needs Ternary.Data.
  - **Test hygiene:** the Core tests' `GearsHost` now deletes its work folder. Its built
    projects (1.2 GB each) had filled the `/tmp` tmpfs.
- 2026-12-15: **C4 committed** (`72c1397`), with Ternary.Data 10.0.6. `build/pack-local.ps1`
  now skips NuGet's HTTP cache: it keeps a feed's version list for 30 minutes, so a version
  pushed just before was "not found".
- 2026-12-15: **C5 done** (see [Where connector code runs](#where-connector-code-runs)).
  - **Core:**
    - `InstalledConnectors` (install, list, describe, remove, load), `ConnectorLoadContext` and
      `ServerConnectors` (which installed connectors an environment uses, and its registry).
      `ShippedConnectors` keeps its name: it's still the static list of what ships;
    - `WorkspaceOptions.ConnectorsPath`, by default the data folder's `connectors`;
    - `NodePackage.Connector` and `NodePackageFile.Identify`. `Ternary.Gears.Connectors.*`
      packages other than S3 may be kept now, so Google Drive can be installed (C6);
    - `ProjectConnectors.ServerRegistry(project, environment)` replaces the static registry, in
      storages, the File Explorer's catalogs and `DatabaseResolver`. `ConnectorInfo.Installed`;
    - `NodePackageSources.AddInstalledAsync`. `ApiProject` references kept connector packages;
    - `PackageFeeds.Password`, and `ProjectWorkspace.PublishAsync`, `CoreVersion` and
      `PackageFeed`.
  - **Server:** `GET`/`POST /api/installed-connectors` (the list for anyone signed in, the
    projects using each for admins only; installing is for admins).
    `DELETE /api/installed-connectors/{package}/{version}` (admins; refused while used).
    `POST /api/projects/{id}/installed-connectors` (Builders).
  - **Studio:** Administration › Connectors (install from a feed, what each provides, who uses
    it, remove). A project's **Connectors** page (under Project) lists the environment's
    connectors, marked Shipped, Installed or Project, with what each provides. Builders add an
    installed one there.
  - **CLI:** `gears connectors list` says "installed". There are no install or add commands yet.
  - **Tests:**
    - `InstalledConnectorTests` (new): the connector assembly read from metadata, Gears' own
      connector ids, a checkout using an installed connector only with the same file, the app's
      references, and the Core range.
    - `InstalledConnectorExitTests` (new) is the exit test:
      - a `--storage --database` connector is packed into a folder feed;
      - a Builder can't install it, an admin installs it, and a package no feed has is not found;
      - a Builder adds it to a project. Without a Worker, the server lists it as installed, tests
        the storage, takes an upload into the drive (the file lands in the folder), lists the
        drive, and resolves its database kind in-process (C4's installed form), reading tables;
      - the Worker builds with it and scans the storage, and the drive lists all three files;
      - the app builds with it (its targets reference the package);
      - admins see the project using it, Builders don't, and removing it is refused.
    - Passing too: the connector, data source, storage, explorer, node package, OAuth,
      credential and feed server tests (23, one MongoDB case skipped with no server), and the
      Core unit tests (the de-CH converter test still fails, as before).
  - **Release:** nothing new is needed in a Worker's Core. The server's own Core reads the
    packages.
- 2026-12-15: **C5 committed** (`bf88804`).
- 2026-12-15: **C6 done**: `Ternary.Gears.Connectors.GoogleDrive` (`src/`, with its tests in
  `tests/`). It isn't referenced by the server or shipped: `build/pack-local.ps1` packs it into the
  local feed, and an admin installs it (C5).
  - **No Google SDK:** a REST client over `ConnectorHttp` (`GoogleDriveClient`), so the package
    brings nothing but itself, and a test's handler stands in for Google.
  - **Credentials (decision 4, both kinds):**
    - `GoogleServiceAccountCredentials` (`google-service-account`, Custom): the key file's JSON,
      Act as (domain-wide delegation), scopes. `GoogleAuthentication` signs an RS256 assertion,
      trades it at the key's `token_uri`, and keeps the token until a minute before it expires.
      Google's refusals say what to check (delegation, a deleted key, the clock);
    - `GoogleSignInCredentials` (`google-sign-in`, OAuth 2 sign-in): Google's addresses, Drive's
      scope and the offline parameters as defaults. C3's Connect and refresh do the rest;
    - both have an API address (Google's by default), for a proxy or the fake;
    - `GoogleCredentialTest`: who it signs in as, and how many shared drives it sees.
  - **Core:** `[CredentialShapes]`, `CredentialJson.ShapeTypesOf`/`ShapesOf`, and `Read` picking the
    class by `$shape` (see Credentials above). The Studio's storage and database forms and the
    new-credential modal take a comma-separated list (`shapeKeys`). **A Worker's Core needs this**
    to load Google Drive: pack-local's Core has it.
  - **Storage (`GoogleDrive`, `DriveStorageProvider`):**
    - the location is a shared drive (empty for My Drive), a folder in it (empty for all of it),
      and Delete for good (otherwise deleting moves to Drive's trash);
    - ids are Drive's file ids, which stay the same when a file moves; paths are worked out
      through the folders (kept as they're read) up to the storage's folder. Anything outside
      it isn't found, listed, read or changed;
    - folders, rename, server move and copy (files; Drive doesn't copy folders), ranges, the
      file's SHA-256 checked on whole reads, custom properties (`properties`), and the web link;
    - writes are resumable uploads sent 8 MB at a time. A stream of the wrong length, or a
      cancelled write, abandons the upload, so nothing is kept. A taken name is refused, or its
      content replaced with Overwrite (the id stays);
    - Google's own files (Docs, Sheets, Slides, Drawings) are listed and read as their
      Office or PDF exports, with no size. Shortcuts, Forms and the like are left out;
    - **the change feed:** `ChangesAsync` over Drive's `changes`, kept to the folder. Drive
      doesn't say what's new, so a file there comes as Changed, and one gone, trashed or moved
      out as Removed. **Scans don't use change feeds yet:** they walk the storage, as they do
      S3's. Using the feed is a File Storage follow-up.
  - **Pickers:** `google-drive.drives` (shared drives, filtered by name) and
    `google-drive.folders` (a drive's folders, found by name, each with its path).
  - **Nodes:** Find files (by folder, name and type, newest first, into a list), Export as PDF
    (a Google file saved as a PDF in Drive), Share (with someone, as reader, commenter or writer),
    and Create folder (or the one of that name that's there). Their ids and names take `{{ }}`;
    Execute steps change nothing.
  - **`FakeGoogleDrive`** (in the package, `Testing`): an in-memory Drive as an
    `HttpMessageHandler`. It covers the API the connector uses (resumable uploads, ranges, exports,
    the trash, shared drives, permissions, the change feed) and the token endpoint, which checks
    the assertion's signature. It uses nothing else of the connector, so a test can compile it in.
  - **Ternary.Data (tests only):** the storage contract's move test expected the old id to find
    nothing after a move. That holds where ids are paths; Drive's stay with the file. The
    contract now accepts either. No package changes.
  - **Tests:**
    - `Ternary.Gears.Connectors.GoogleDrive.Tests` (75 passed):
      - the storage contract on a shared drive's folder and on My Drive, in the fake, plus a
        large write in three parts;
      - the same contract against a real Drive when `GEARS_GOOGLE_DRIVE` names a settings file
        (a service account key and a folder), skipped otherwise. **It hasn't run against Google
        yet**;
      - the registry entry and either shape read through `IGoogleCredentials`; the service
        account's signed assertion and its token kept; refused sign-ins; a sign-in's kept token;
      - the storage keeping to its folder; Google files as exports; the trash; an abandoned
        upload; the change feed; the pickers; the nodes, and Execute steps.
    - `GoogleDriveExitTests` (new, server) is the exit test, against the fake served over HTTP:
      - the connector is packed from the repository and an admin installs it from a folder
        feed. A Builder adds it;
      - the service account tests, the drive picker lists the shared drive, and the storage
        tests;
      - on the server, the File Explorer uploads, makes a folder, renames, moves into the
        folder, and moves to App files, each in Drive;
      - the Worker builds with it and scans the folder: the drive lists the Google Doc, the
        PDF that was there, and the new folder;
      - admins see the project using it.
    - Passing too: the connector, credential, storage, explorer, node package, OAuth, data
      source and feed server tests (24, one MongoDB case skipped), the S3 tests with the changed
      contract (77), the Core unit tests (the de-CH converter test still fails, as before), and
      the Studio's typecheck and build.
  - **Still to do:**
    - publish the package to nuget.org (`dotnet pack src/Ternary.Gears.Connectors.GoogleDrive
      -c Release -p:Version=…`, then push);
    - run the real-account contract;
    - use the change feed in scans (File Storage).
- 2026-12-15: **C6 tried against real Google**: installed from a feed in Administration › Connectors and added to a project.
  - Both credential types connected: "Google sign-in" with a personal account, and "Google service account".
  - A file was written to Drive storage through the sign-in credential.
  - Two fixes it found:
    - An install's `nuget.config` gave a feed with a token but no user name an empty `Username`, which NuGet refuses, so every install failed. Such a feed now gets `token`, and folder feeds get no sign-in.
    - Google's sign-in sends `Cross-Origin-Opener-Policy`, which leaves the callback page no `window.opener`, so the Studio kept waiting. The page now also posts on a `BroadcastChannel`. The credential form listens on it, rechecks the sign-in when the Studio window gets focus back, and resets when it opens.
  - **Still to do:** a service account against a shared drive, and the real-account contract.
- 2026-12-15: **C8 planned**, after File Share failed from Linux on a mounted, password-protected
  share while it worked from Windows. The user decided: no credentials on File Share; SMB, SFTP and
  WebDAV ship like S3; SMBLibrary's LGPL is fine. FTP waits.
- 2026-12-15: **C8: SMB done.**
  - **Linux message:** Folder or share storage refuses a share path (`\\server\share`,
    `//server/share`, `smb://…`) off Windows, saying to use the folder where the share is
    mounted, or SMB storage (`PathStorageCapability.ShareNotOpenedHere`).
  - **`Ternary.Gears.Connectors.Smb`:**
    - **Connection:** a session through SMBLibrary 1.5.8.1, one request at a time on the thread
      pool. A subclass reaches its connect-with-port, which it keeps `protected internal`. A dropped
      session signs in again.
    - **Storage:** follows `PathStorageProvider`'s rules:
      - IDs are `/` paths, and names are those Windows and Linux both accept;
      - a write goes to a hidden working file and is renamed into place on the same handle;
      - the ETag is length and write time, and a write gives a SHA-256;
      - case-only renames go through a working name;
      - reads are seekable chunks.
    - **Pickers and test:** a shares picker, a folders picker (the folder typed so far), and a
      credential test that signs in and lists the shares.
  - **Changes from the design above:**
    - **The server and port are in the credential** (like S3's service address), so Test signs in
      and the shares picker knows where to ask.
    - **No "require encryption" option:** SMBLibrary negotiates SMB 3's encryption itself, and the
      server enforces it.
  - **Shipped:**
    - **Packages:** `GeneratedWorker.ShippedConnectorPackages` is a list (S3, SMB), used by the
      generated Worker, `NodePackageFile` and the package versions. `UpdatePackages` moves every
      shipped package with the engine (S3's stayed behind before) and adds any that are missing.
      `WorkerProject.AddShippedConnectors` puts SMB beside S3 in a repository Worker.
    - **Templates:** the Api targets, Worker and package versions reference both.
    - **Server:** it references the project and adds it to `ShippedConnectors`.
    - **Packing:** `pack-local.ps1` packs it.
  - **Licence:** `THIRD-PARTY-NOTICES.md` (SMBLibrary, LGPL-3.0-or-later) is copied beside the server.
  - **Tests:**
    - `Ternary.Gears.Connectors.Smb.Tests` runs the storage contract (at a folder, and two deep)
      and the connector tests against `dockurr/samba:4.23.10`: 72 passed, 8 skipped (uploads in
      parts).
    - `SmbExitTests` passed in 33 s: the credential test, the share picker, the storage test, the
      File Explorer's upload, folder, rename and move, and the Worker's scan.
    - Core: 570 passed; the 1 failure is the known de-CH test.
    - `MovingFilesExitTests` fails on Linux at its held-open file (Linux deletes an open file),
      using Folder or share storage only: not from this change.
  - **Still to do:** SFTP, then WebDAV.
- 2026-12-15: SMB committed (`15390bf`).
- 2026-12-15: **C8: SFTP done.**
  - **`Ternary.Gears.Connectors.Sftp`, on SSH.NET 2026.0.1:**
    - **Credentials:** two shapes, `sftp-password` and `sftp-key`, under `[CredentialShapes] ISftpCredentials`.
    - **Like SMB:** the server, port and host key are in the credential.
    - **Keys:** OpenSSH or PEM. A key pasted into the one-line secret field gets its line breaks back.
    - **Folder:** in the user's home unless it starts with `/`.
    - **Storage:** follows `PathStorageProvider`'s rules, and leaves out links. A write is renamed into place,
      with OpenSSH's POSIX rename when it replaces a file.
    - **Picker and test:** a folders picker, and a credential test that signs in and reads the home folder.
  - **Host keys:**
    - **Learned:** a test with Host key empty connects anyway, says the server's key (`SHA256:…`, as
      OpenSSH shows it), and returns it in the new `CredentialTestResult.Fill`. The Studio puts it in
      the empty field, and Save keeps it: trusted on first use, as the plan says.
      Fill reaches the form from a Worker too (`ConnectorCommands`, `ProjectConnectors`).
    - **Required:** a storage won't connect without a host key. A different key is refused, with
      both keys in the message.
  - **Found on the way:** `ConnectorRegistry` didn't find a credential test written for a
    `[CredentialShapes]` interface (Google Drive's test names each class). It now registers that
    test for each listed shape.
  - **Shipped like SMB:** the shipped packages list, templates, server and `pack-local`.
    THIRD-PARTY-NOTICES.md adds SSH.NET and Bouncy Castle (MIT), with the MIT text.
  - **Tests:**
    - `Ternary.Gears.Connectors.Sftp.Tests` runs against `atmoz/sftp:alpine` (pinned by digest)
      with a password user and an RSA key made for the run: 78 passed, 8 skipped (uploads in parts).
      It covers the contract (by password at a home folder, by key two deep at a full path), the
      host key learned then held to, a wrong key, a key on one line, the picker and making the folder.
    - `SftpExitTests` passed. It saves the password with no host key, tests it, saves again with the key
      the test gave, then runs the storage test, the File Explorer and the Worker's scan.
    - Core: 570 passed; the 1 failure is the known de-CH test.
    - S3, SMB and Google Drive suites, the server's connector, credential and storage tests, and the
      Studio's typecheck and build all pass.
  - **Still to do:** WebDAV.
- **2026-12-15, fix: a project with an installed connector didn't build.**
  - **The fault:** kept packages were saved in `.gears/nodes` as `{Id}.nupkg`. The Worker and the app
    restore them through the `gears-nodes` folder source, which only finds `{Id}.{Version}.nupkg`
    (NU1101). This dates from C5.
  - **The fix:**
    - `NodePackageFile.Keep` writes the versioned name and removes the same id's other files.
    - `NodePackageFile.NameKept` renames files kept the old way. `RefreshInfrastructure` runs it for
      every checkout.
  - **Tests:** a new Core test covers the naming. Core, export and installed-connector tests pass.
- **2026-12-15, C8: WebDAV, shipped like S3. C8 is done.**
  - **What it is:** `Ternary.Gears.Connectors.WebDav`, with no library of its own: `PROPFIND`,
    `MKCOL`, `PUT`, `GET`, `MOVE`, `COPY` and `DELETE` over `ConnectorHttp`.
    - **Credentials:** `webdav-basic` (user name and password; an app password for Nextcloud) and
      `webdav-bearer` (a token), one test for both through `IWebDavCredentials`.
    - **The address is on the credential,** not the location (the plan had it there): the test needs
      somewhere to sign in, as SMB's and SFTP's do. The location's Folder is under it.
    - **Capabilities:** Folders, Rename, ServerMove, ServerCopy and RangeReads. A range read isn't
      seekable, and a server that ignores `Range` is read past the start.
    - **Writes:** a hidden working file, then `MOVE` into place with `Overwrite: F` (or `T` to replace).
    - **Uploads stream:** they go through a client that doesn't retry, since `ConnectorHttp`'s retry
      buffers the whole content.
    - **Redirects:** a folder's address without its `/` gets a 301 (Apache, for every method). Such a
      redirect is followed on the same server only, so the credential isn't sent elsewhere.
  - **Tests:**
    - The storage contract (75 passed, 10 skipped: multipart, and seeking in a range) against Apache
      `mod_dav` (`httpd:2.4`, pinned), plus names that need escaping, a token sent as Bearer and a
      redirect elsewhere refused (a fake server).
    - `WebDavExitTests`: the Vault test, the picker, the storage test, the File Explorer's changes and
      the Worker's scan.
    - Core's shipping tests pass.
  - **Later:** a self-signed certificate (common on a NAS) isn't accepted. Pinning one, as SFTP pins a
    host key, would be the way. (Done the same day: see the next entry.)
- **2026-12-15, WebDAV: a self-signed certificate is pinned.**
  - **The field:** both WebDAV credentials have an optional **Certificate**: the server certificate's
    SHA-256 fingerprint, as browsers and `openssl x509 -fingerprint -sha256` show it (`8A:AB:…`). It's
    read with or without colons or a `SHA256:` in front.
  - **When it's used:** a certificate the system trusts is always taken. A pin is only used to take
    one it doesn't trust (self-signed, or for another name), so a server whose real certificate
    renews never breaks.
  - **The test:** with nothing pinned and a certificate the system doesn't trust, it signs in anyway,
    shows the fingerprint and fills it in (`Fill["certificate"]`). Saving pins it, as SFTP's host key.
  - **A storage or picker:** with no pin it refuses, saying why the certificate isn't trusted and to
    test the credential. With another certificate than the pinned one, it says so.
  - **Tests:**
    - The test server also serves HTTPS with a self-signed certificate made for the run. The storage
      contract runs over it, pinned. A test covers learning, pinning, a wrong pin and a refused storage.
    - WebDAV tests: 113 passed, 15 skipped.
    - `WebDavExitTests` runs over HTTPS now: the Vault test fills the fingerprint, saving pins it, and
      the Worker's scan goes through the pin.
- **2026-12-16: C9–C13 planned** from the user's brief: OneDrive and SharePoint as one connector,
  Box, Dropbox (lower priority), and Hyland OnBase two ways (REST, and bare metal: database reads
  plus tagged index files).
  - All are installed, like Google Drive (decisions 10–12). Decisions 13–15 were decided as
    recommended.
  - OnBase waits for the user's notes.
  - The WebDAV row no longer lists Box, which ended WebDAV in 2019.
- **2026-12-16: C9 done**: `Ternary.Gears.Connectors.Microsoft365` (`src/`, with its tests in
  `tests/`). Like Google Drive, it isn't referenced by the server or shipped: `build/pack-local.ps1`
  packs it, and an admin installs it.
  - **No Microsoft SDK:** a REST client over `ConnectorHttp` (`GraphClient`). Addresses Graph hands
    out already signed (downloads, upload sessions, copy monitors) go through a second client without
    the credential. Next pages and delta links come back from outside as cursors, so they're used only
    when they're on the credential's API address.
  - **Credentials (decision 13):**
    - `MicrosoftAppCredentials` (`microsoft-app`, Custom): tenant, client id and secret, scope,
      sign-in and API addresses. It's Custom rather than a built-in client credentials shape so the
      tenant is a field of its own. Its token comes from C3's `OAuth2Authentication`, and Entra ID's
      usual refusals (`AADSTS7000215` and others) say what to check. The tenants `common`,
      `organizations` and `consumers` are refused for an app;
    - `MicrosoftSignInCredentials` (`microsoft-sign-in`, OAuth 2 sign-in): Microsoft's addresses for
      `organizations`, and the scopes, as defaults. Its help says what to put for one tenant, or
      `common` for personal accounts (decision 15);
    - `MicrosoftCredentialTest`: an app's tenant and how many sites it finds (or, with
      `Sites.Selected`, that it can't search and the site is pasted); a sign-in's person and OneDrive.
  - **Storage (`Microsoft365`, `GraphStorageProvider`):** as designed above: SharePoint (a site by id
    or pasted address, its Documents or a picked library) or OneDrive (the person's, or a user's for an
    app), a folder, and Delete for good. Uploads up to 4 MB go in one request, larger ones in 10 MB
    parts of a session. A stream of unknown length over 4 MB is kept in a temporary file first, since
    a session needs the length up front. Names are compared ignoring case, as SharePoint does.
  - **Pickers:** sites (search, or a pasted address), libraries (a site's, or a user's drives), and
    folders (the top's, or a search), each with its path.
  - **Nodes:** Export as PDF (Graph's conversion), Share link, and Set columns (numbers and true/false
    are sent as such).
  - **Shared code:** nothing moved to Core yet. The folder-path cache and the upload loop look like
    Drive's but differ in the details; Box (C10) will show what's really shared.
  - **Tests:**
    - `FakeMicrosoftGraph` (in `Testing/`, compiled into the server tests as Drive's fake is).
    - The storage contract on a SharePoint library through an app, and on a personal OneDrive through
      a sign-in (106 run with the real-tenant class, 42 skipped: that class without
      `GEARS_MICROSOFT_365`, parts, and seeking in a range).
    - 22 connector tests: sign-in and refusals, locations, the recycle bin, case, columns, the change
      feed across pages, pickers and nodes.
    - `Microsoft365ExitTests`: installed from a feed, the app's test, the site and folder pickers, a
      library storage and a OneDrive storage, the File Explorer's changes, and the Worker's scan. The
      fake host Drive's exit test had is now `HandlerHost`, shared by both.
  - **Not yet tried against a real tenant.**
- **2026-12-16: C10 done**: `Ternary.Gears.Connectors.Box` (`src/`, with its tests in `tests/`),
  installed like C9's, and packed by `build/pack-local.ps1`.
  - **Core (C3):** `OAuth2ClientCredentialsBase.TokenParameters`, extra `name=value&…` fields for a
    client credentials token request (Box's subject; Auth0's `audience`). They can't replace the
    grant's fields or the client's id and secret, and they're part of the kept token's key.
    `OAuth2.Pairs` reads them, and the sign-in's extra parameters too. One new Core test.
  - **No Box SDK:** `BoxClient` over `ConnectorHttp`, with an upload client that tries once (so
    content streams) and a plain client for Box's signed download address.
  - **Credentials (decision 14):**
    - `BoxAppCredentials` (`box-app`, Custom): client id and secret, the enterprise or a user and its
      id, As-User, and Box's addresses. It becomes an `OAuth2ClientCredentials` with the subject as
      token parameters. Box's refusals say what to check (the admin's authorization, the secret, the
      subject's id);
    - `BoxSignInCredentials` (`box-sign-in`): Box's addresses, no PKCE, and As-User;
    - `BoxCredentialTest`: who it signs in as, and how many items All Files has at the top.
  - **Storage (`Box`, `BoxStorageProvider`):** as designed above. Paths come from `path_collection`,
    a write asks the preflight check what holds the name, whole reads are checked against the
    SHA-1, and the change feed reads moved and renamed folders' contents.
  - **Picker:** `box.folders`. **Nodes:** `box.share-link` and `box.set-metadata`.
  - **Shared code:** still nothing moved to Core. Box's paths come with each item (no folder cache)
    and its sessions differ from Graph's and Drive's (Box sets the part size and wants SHA-1
    digests), so the loops have little in common. The stream helpers (`PrefixStream`,
    `PartStream`) are copied in each connector. If Dropbox (C11) needs them too, they move to Core.
  - **Tests:**
    - `FakeBox` (in `Testing/`, compiled into the server tests): accounts see their own items and
      folders shared with them, as a service account does. It covers As-User, rotating refresh
      tokens, preflight checks, multipart and session uploads with digests and a commit that answers
      202 once, metadata templates, the trash and the event stream.
    - The storage contract on a folder shared with an app's service account, and on a person's All
      Files through a sign-in. Its 127 tests in all: 85 pass and 42 are skipped (the real-Box class
      without `GEARS_BOX`, and parts). Large writes go through sessions whether or not the length
      is known; a wrong length abandons the session.
    - 17 connector tests and 4 cases: the app's subject and kept token, As-User, refusals, the
      sign-in's rotation, the folder and its paths, what a service account sees, the SHA-1 check,
      the trash, case and new versions, properties, moves and copies, the change feed across pages
      (with a renamed folder and one moved out), the picker and the nodes.
    - `BoxExitTests`, as C9's. `HandlerHost` now forwards a body on any method, since Box's
      preflight check is an `OPTIONS` with a body.
    - Core: 595 tests, with only the known de-CH culture failure.
  - **Not yet tried against a real Box enterprise.**
- **2026-12-16: C11 done**: `Ternary.Gears.Connectors.Dropbox` (`src/`, with its tests in
  `tests/`), installed like C9's and C10's, and packed by `build/pack-local.ps1`. No Core changes.
  - **No Dropbox SDK:** `DropboxClient` over `ConnectorHttp`. JSON calls go to the API address;
    uploads and downloads go to the content address, with their arguments in `Dropbox-API-Arg`
    (non-ASCII escaped). Uploads use a client that tries once. `DropboxContentHash` works out
    Dropbox's hash as content goes by.
  - **Credentials:** `DropboxSignInCredentials` (`dropbox-sign-in`): Dropbox's addresses, scopes,
    PKCE and `token_access_type=offline` as defaults. `DropboxCredentialTest` says who's signed
    in, whether there's a team space, and what's at the top.
  - **Storage (`Dropbox`, `DropboxStorageProvider`):** as designed above. A deleted folder isn't
    reported by the change feed (Dropbox gives no id for it).
  - **Picker:** `dropbox.folders` (either space). **Node:** `dropbox.share-link`.
  - **Shared code:** the stream helpers aren't copied again; Dropbox uses Ternary.Data's
    `StorageStreams.Range` for a range a server answers whole. What's left that the cloud
    connectors share is small (the hash-checking stream's shape), so nothing moves to Core.
  - **Tests:**
    - `FakeDropbox` (in `Testing/`, compiled into the server tests): accounts with their own space
      and a team's, metadata by path or `id:` (with a path after it), list and change cursors that
      expire on request, revisions that keep a moved or deleted file's id, uploads and sessions
      that check each content hash and their offsets, deleting (for good only on a team), search,
      shared links, and the sign-in: an authorize address with PKCE, the code exchange, and
      refreshes.
    - The storage contract on a folder of a person's own space, and on all of a team space. Its
      123 tests in all: 81 pass and 42 are skipped (the real-account class without
      `GEARS_DROPBOX`, and parts). Large writes of 4 MB + 1, 16 MB and 16 MB + 17, with the
      length known or not; a wrong length is never finished.
    - 13 connector tests: the sign-in and its lasting refresh token, the folder by id or path,
      the team space, the content hash check, deleting (recoverable, refused for good on a
      personal account, for good on a team), case and overwrite, moves and copies, listing pages,
      the change feed across pages (a rename, a folder rename, a file moved out, a deletion, and
      an expired cursor), the picker in either space, and the node.
    - `DropboxExitTests`, as C10's, but the sign-in connects through Connect (PKCE, the callback,
      a refresh token) against the fake.
  - **Not yet tried against a real Dropbox.**
- **2026-12-17: fixes from trying a personal OneDrive**
  - **Pickers:** a connector's own exception in an options source comes back as a Platform error
    with its message (`ConnectorRegistry.OptionsAsync`, so on the server and in the Worker), not
    "Something went wrong on the server".
  - **Studio's location form:** it honors `[ShownWhen]` as the pipeline inspector does, and shows
    choices with a capital (OneDrive, not oneDrive). Microsoft's Site and Library show for SharePoint
    only, and User for OneDrive only.
  - **Microsoft 365:**
    - the Site picker asks Graph nothing for a OneDrive, and a library left over from choosing
      SharePoint is ignored there;
    - Graph's "SPO license" answer says how to sign in as the account itself;
    - the sign-in's test spots a guest (`#EXT#`);
    - a new `microsoft-personal` shape, "OneDrive personal sign-in". With it, SharePoint is
      refused, with what to set.
  - **Runs started with no node** (the editor's Run): with several entry nodes, a run starts at
    the one Manual trigger, as an index pipeline's schedule and Scan now have. Before, it was
    refused.
  - **Tests:**
    - Microsoft 365: 128, with 42 skipped;
    - Pipelines: 325, with 33 skipped;
    - Core: 595, with only the known de-CH failure;
    - `Microsoft365ExitTests` passes.
- **2026-12-18:** the user signed in to a real personal OneDrive with the OneDrive personal
  sign-in, and set up its storage and an index pipeline. They report that everything works.
  SharePoint and a work or school OneDrive are still untried against a real tenant.
