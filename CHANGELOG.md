# Gears changelog

Everything the plans recorded as built, newest first, by the day it landed. Each entry names the
plan it came from; the plans themselves are in [archive/](archive/). What's still to do is in
[Gears-Roadmap.md](Gears-Roadmap.md).

Gears has no released versions yet: packages are packed locally at 10.0.6
(`build/pack-local.ps1`).

## December 2026

### 2026-12-29
- **API Data Sources: Google Sheets, Excel and Supabase (Connectors plan, C7's record source).** The
  third kind in Data Sources' wizard, connected live like a database.
  - **Google Sheets** (in the Google Drive connector) and **Excel** in OneDrive or SharePoint (in the
    Microsoft 365 connector): each sheet is a table, its header row the columns. **Supabase** (a
    connector of its own): the project's database, with its tables and views.
  - A Builder picks the credential, the spreadsheet, workbook or project, read-only or read and
    write, and then which sheets or tables become models. The Query Builder, pages, the app's API,
    pipelines (External API) and workflows read them; a read-write one is written by the app.
  - Sheets are read whole and queried in memory, and a change made in the spreadsheet shows within
    about 10 seconds. There's no raw query on them.
  - The connectors are installed ones: the wizard says which a project lacks.
- **Nodes for them:** 11 for Google Sheets, 15 for Excel and 7 for Supabase: get, add, update, add or
  update and delete rows; make, clear and delete sheets; workbooks and Excel tables; Supabase's
  database functions.
- **Workflows run installed connectors' nodes.** Until now only Gears' own and the shipped ones did.
  Execute step runs one when it can run without changing anything (its class takes
  `NodeRunOptions`).
- **Connector pickers** can be searched, read their choices again when a setting before them changes
  (a spreadsheet's sheets), and take a typed value: an id, an address or `{{ }}`.

### 2026-12-24
- **Elasticsearch (Search plan, SR6).** A shipped connector, in every edition, beside OpenSearch.
  - An **Elasticsearch** credential: an address or an Elastic Cloud id, with an API key or a user
    and password. Its Test checks it's Elasticsearch 9.x (not OpenSearch, nor Serverless).
  - **Moving an environment between engines:** pick the other engine and its credential in the
    search pipeline's Index for search node (both are lists now), then Rebuild. The database
    answers until the rebuild is done, and the Search card says the indexes are on the other engine.
  - The Set up search template asks which engine, and lists that engine's credentials.
  - `docker/docker-compose.yaml` runs Elasticsearch too, when asked for (`--profile elasticsearch`).
  - On Elasticsearch, a files search for part of a metadata value (contains, starts or ends with)
    is answered by the database, as Elasticsearch can't match those case aside.
- **Search engine features (Search plan, SR5).** When OpenSearch answers a search:
  - **Typos are forgiven:** "acne" finds Acme Corp. Exact matches still come first.
  - **The matched words are highlighted** in each result.
  - **Facets:** each model's results show the values of its facet fields with how many results have
    each; choosing one narrows the search and the other counts follow. A model's facets are ticked
    in the Model Builder's Search settings (text, yes or no, whole-number and dataset fields); the
    files' are File type, Tags and Storage. A criterion's choices say how many were found.
  - **Sort by:** best match, or any field up or down.
  - Gears UI 1.0.6: `SearchFacets`, and facets, highlights and Sort by in `SearchForm` and
    `SearchResults`.
- **Search falls back to the database for what isn't indexed:** a model the search pipeline
  doesn't send, or files it sends only some of, are searched by the database, and the Search card
  says which. Unclassified is a file with no type in both searches. The Files search and Link to
  record say what answered. The Set up search template and the search nodes pick credentials,
  models, file types and storages from lists.

### 2026-12-23
- **OpenSearch (Search plan, SR4).** A shipped connector, in every edition.
  - An **OpenSearch** credential (address, user, password) with Test. HTTPS, or plain HTTP to
    this machine only.
  - Once an environment's search pipeline has built its indexes, **searches run on OpenSearch**:
    ranked, the last word matched as a beginning, with the same criteria and access as before
    (hits are checked against the database). External Data Sources' models still search the
    database. While OpenSearch can't be reached, the database answers, and the search says so.
  - **The Search card** on the Environment page: what answers searches, the pipeline's last run,
    the engine, what's waiting, each index's documents, and Rebuild.
  - `docker/docker-compose.yaml` runs OpenSearch and OpenSearch Dashboards on this machine for
    trying it.
- **The search pipeline (Search plan, SR3).** Runs in the project's Worker; a real search engine is
  SR4's.
  - **Set up search** (a pipeline template) keeps an environment's search engine up to date: every
    so many seconds the records and files that changed are read and sent; each night, and on
    Rebuild, everything goes into new indexes, which are switched to when they're done.
  - New nodes under Search: Search changes (a trigger the server fires when there are changes),
    Take search changes, Read records for search, Read files for search, Index for search and
    Finish rebuild.
  - Records' changes are queued (`gears_search_changes`) by the app's API, workflows and the
    Worker's pipelines; files' come from the catalog's events. Nothing's lost while the engine is
    down: what fails is tried again after a wait.
  - Connectors can add a **Search** capability: a kind of search engine.
  - Generated projects build again after `build/pack-local.ps1`: Roslyn is back at 5.12.0 and EF
    Core Design at 10.0.15, as Ternary.Data 10.0.6 has them.
- **The search experience (Search plan, SR2).**
  - **The search form,** in Gears UI 1.0.5 (`SearchForm`, `SearchResults`): a model or Files,
    any text, and criteria rows with the comparisons that suit each field; files also by tag,
    metadata and linked record. A search is built, then run.
  - **Link to record… finds the record by search** instead of asking for its id, in the Studio's
    File Explorer and in the app's Files page, which gains the details panel (Details, Metadata,
    Tags, Linked, History). Linked records show their titles.
  - **The Studio's Files page** searches files across every drive and lists them in the explorer.
  - **A Search component for pages,** with its own results, or a table's: tables gain Set
    criteria and Clear criteria.
  - **Settings:** the Model Builder's Search (found by search, the text fields, the title); a
    Search column and role grants in a model's Access; a Search column in the API Builder.
  - Gears UI's searchable SelectMenu no longer opens with its search filled with the chosen value.
- **The database search (Search plan, SR1).** Every edition, no setup.
  - `POST /api/projects/{id}/environments/{kind}/search` searches an environment's records and
    files, for the Studio and the apps: text across every searchable model and the files, or
    named models (and Files) with criteria on their properties. The UI is SR2.
  - Files are found by tag (exactly: `invoice` isn't `invoices`), by a metadata property
    (`Metadata.source.pdf.author`), and by the records they're linked to. Deleted files aren't.
  - The app's API searches a model too: `POST …/api/{category}/{model}/search`, answered by Gears.
  - **Search is a fifth operation** in model access and in the API Builder, beside Create, Read,
    Update and Delete. It follows Read unless it's turned off, so files saved before search
    search as they read. It needs Read.
  - **Model grants can name a role,** Viewer or Editor, as File Category grants can: every
    Viewer, with no group to keep up. A role grant is that role's exactly.
  - `.gears/search.json` keeps the models whose search differs from the default (left out, or
    their own text fields and title); it follows renamed models.
  - The Query Builder's Files source gains Tags and Metadata, as the JSON text they're kept as.

### 2026-12-20
- **The Studio and the apps it builds on Gears UI 1.0 (Gears UI plan, U0–U6).** Gears UI is
  rebuilt on shadcn-vue (Reka UI, Tailwind CSS v4, Tabler icons) and released as 1.0.0.
  Bootstrap and Tabler are gone.
  - The Studio has a new frame: a sidebar that folds to icons, light in light mode, with one
    switcher for the project and its environment. Every page is on 1.0's components.
  - App themes take shadcn-vue's accents, base colours and fonts, or a custom colour. The
    densities stay. Themes saved before keep working: 0.x's names are mapped to the nearest
    (azure becomes sky, the comic font becomes Figtree) until the theme is saved again.
  - **HTML components:** Tabler's classes (`card`, `btn btn-primary`) and variables
    (`var(--tblr-primary)`) no longer style anything. The default HTML and the CSS help use the
    theme's tokens (`var(--primary)`, `var(--border)`).
  - Rich text is edited with Tiptap. The toolbar presets stay; the menu bar is gone, and the
    status bar is a word count.
  - Studio's `npm run typecheck` and `npm run build` fail if a 0.x tag, class or variable comes
    back.

### 2026-12-19
- **Fixes to sign-in.**
  - A server with a database from before AU9 didn't start: the SCIM token's column was
    indexed, and creating the database makes indexes before it adds new columns. It isn't
    indexed now.
  - A provider refusing the sign-in request before the browser goes there (Pocket ID's pushed
    authorization requests, for a redirect URI it doesn't know), or a discovery document that
    can't be read, was an error page. It's now the login page's sign-in failure, with the
    provider's reason in the sign-in log.
- **Apps for people who aren't on the project (Authentication plan, AU11; issue #6).** Every
  edition.
  - A project's Owners give an environment's app to users or Gears groups (Members › App
    access). They open it as Viewers, take no seat, and see nothing of the project in the
    Studio.
  - An Apps page lists the apps someone can open. People with only apps land there.
  - A page can be opened by anyone signed in to Gears, view only (the Navigation Builder's "Who
    can open it"): a shared dashboard, a landing page or a contact form.
  - A form in Create mode can let people who only view submit it ("Viewers can submit"),
    uploads into its file inputs included. The server checks the form, its page and its fields.
- **A second factor for passwords (Authentication plan, AU10).** Every edition.
  - Anyone with a password can add an authenticator app from Account: a QR code, then a code
    from the app. Ten recovery codes are shown once.
  - Signing in with a password then asks for the app's code, or a recovery code. Each code
    works once, and wrong codes count toward the lockout.
  - Settings › Sign-in can require it of break-glass admins, who then set it up before
    anything else.
  - An admin resets a lost one from Users; `reset-admin` on the server does too.
- **Provisioning over SCIM (Authentication plan, AU9).** Department and Enterprise.
  - Identity providers such as Pocket ID and Entra ID send users and groups to
    `/scim/v2`, each with its own token from Settings › Sign-in.
  - People are created before their first sign-in, linked by the provider's id for them.
  - Turning someone off at the provider disables them in Gears. Removing them also unlinks
    them and revokes their access tokens.
  - A provider sees only the people linked to it. Its groups count through its group
    mappings, and decide them once it sends any.
- **Groups on the server (Authentication plan, AU12).**
  - Admins make groups and say who's in them, on Administration › Users › Groups. Identity
    providers' group mappings put people in them.
  - Projects give groups roles on their Members page. A user's role is the highest of their own
    and their groups', and seats count the same way.
  - Pages, models and file categories still name groups. Each environment can map a name to
    other groups, or to nobody. A name it doesn't map is the group of the same name.
  - Provider mappings give instance admin or a group, and can make the group.
  - Per-environment groups and the old project-role mappings convert at start.
- **`gears login` in the browser, or with a device code (Authentication plan, AU8).**
  - The CLI opens the Studio's approval page, and gets its token back on a loopback address with
    PKCE. Signing in there works by any method, SSO included.
  - On a machine with no browser (`--device`, or when none opens), it shows a code to enter at
    `/cli/device`. Pasting a token still works (`-t`, `--paste`).
  - Tokens of people who sign in through an identity provider last 90 days at most, an instance
    setting on Settings › Sign-in. Older tokens stop at the limit too.
  - The sign-in log shows each CLI sign-in.
  - The server tells the CLI where the Studio is (`Gears:StudioUrl`; `npm run dev`'s
    `http://localhost:5173` in Development).

### 2026-12-18
- **Google, Microsoft Entra ID and GitHub sign-in (Authentication plan, AU7).**
  - Presets for each in Settings › Sign-in.
  - Google: Workspace domains (`hd`) as groups and for allowed domains.
  - Entra: people known by object id; multi-tenant providers limited to the tenants listed;
    groups past Entra's limit read from Microsoft Graph.
  - GitHub (and GitHub Enterprise Server): OAuth with PKCE, people known by their numeric id,
    organizations and teams as groups.
  - At providers anyone can join, just-in-time users need an allowed domain or a mapped group.
- **Sign-in with SAML 2.0 identity providers (Authentication plan, AU6), for Department and
  Enterprise.**
  - Set a provider up from its metadata, and give it Gears' metadata.
  - Answers must be signed, with SHA-256 or better, by the provider's own certificates. They're
    checked against signature wrapping, and for audience, issuer, recipient, destination,
    expiry, the request this browser sent, and replays.
  - Encrypted assertions are taken. Single logout works both ways when it's on.
  - Group mappings and just-in-time users work as for OpenID Connect.
  - New library: ITfoxtec.Identity.Saml2 (BSD 3-Clause). IdentityModel moves to 8.23.0.
- **Logout with identity providers (Authentication plan, AU5).**
  - Signing out of Gears can go on to the provider's sign-out page.
  - The provider's back-channel logout (OpenID Connect Back-Channel Logout 1.0) ends the Gears
    sessions it names, after the token is checked as strictly as an ID token. Front-channel logout
    is taken too, as best effort.
  - The sign-in log shows sessions the provider ended.
- **Group mappings for identity providers (Authentication plan, AU4).**
  - A provider's group gives instance admin, a role on a project, or a User Group.
  - At each sign-in, what the provider gave follows the person's groups. What's given by hand is
    never touched.
  - A role the license has no seat for is skipped, and the person signs in as a Viewer.
  - Once a provider has mappings, it creates only people in a mapped group.
  - Project › Members and Users show what came from a provider.
- **Sign-in with OpenID Connect (Authentication plan, AU3).** In every edition.
  - **Administration › Sign-in** adds identity providers: the issuer (checked against its
    discovery document), a client id and secret, and the redirect URI to register.
  - **Each provider can:**
    - create users at their first sign-in;
    - link an existing user by a verified email in its allowed domains;
    - require a second factor (`amr`).
  - **Account › Sign-in methods** links and unlinks providers.
  - **The sign-in page** has a button for each provider. Passwords can be kept for break-glass
    admins only.
  - **Matching:** by the provider's subject id and issuer, never by email.
  - **Every check** on a token is enforced, and a refusal is logged with its reason.
  - **Fixed along the way:** ASP.NET would accept an unsigned ID token from the token endpoint,
    and Gears now refuses one.
- **Fixed: the Docker image's package feed.** Projects built in the image couldn't restore the
  built-in connectors or Ternary.Data.Cosmos, Snowflake and DuckDb ("NU1101 … source(s): gears").
  - The image and `build/pack-local.ps1` now pack and download from one list,
    `build/package-feed.txt`.
  - `build/check-feed.cs` fails the build if a listed package, or a `Ternary.*` package one depends
    on, is missing from the feed.
- **Sessions on the server (Authentication plan, AU2).**
  - The cookie carries only a session id, and the ticket is kept in the database.
  - Every sign-in starts a new session.
  - **Account › Sessions:** ends one session, or all the others.
  - **Users › Sign out everywhere.**
  - Disabling a user, a password reset, or changing your password ends sessions.
- **Sign-in (Authentication plan, AU1).** Gears signs people in itself, and the Ternary platform
  only licenses.
  - **Fixed:** a new user's temporary password left them on the sign-in page with "Change your
    temporary password first".
  - **Removed:** "Sign in with Ternary". A Ternary account only activates the license.
  - **Setup** has three steps: Instance, Admin (email, name, password), Activate.
  - **Break-glass admins:**
    - the first admin is one, and Gears keeps one enabled;
    - a recovery link appears in the server's log while no admin has a password;
    - `reset-admin <email>` gives an admin a temporary password from the server.
  - **Limits:**
    - a lockout after 10 failed sign-ins for one email from one address;
    - a rate limit of 30 a minute an address;
    - 8 hours idle and 7 days absolute session timeouts.
  - **Proxies:** `Gears:PublicUrl` and `Gears:TrustedProxies`. The cookie is `SameSite=Lax`, and
    Secure behind an HTTPS public address.
  - **Sign-in log:** on the Users page, kept 90 days.
- **Connectors:** a personal OneDrive works against a real account, through the OneDrive
  personal sign-in. (Connectors plan, C9)
- **PR #8 merged:** C9–C11 and the fixes below reached `main`.

### 2026-12-17
- **OneDrive personal sign-in:** a new Microsoft credential, "OneDrive personal sign-in"
  (`microsoft-personal`), with `consumers` in its addresses and no SharePoint scope. A personal
  sign-in set to SharePoint says to choose OneDrive. The sign-in's test spots a guest sign-in
  (`#EXT#`), and Graph's "SPO license" answer says how to fix the credential.
- **Pickers:** a connector's own error comes back as the service's message, not "Something went
  wrong on the server". This works on the server and in the Worker.
- **Storage location form:** honors `[ShownWhen]`, as the pipeline inspector does, and shows
  choices with a capital (OneDrive, SharePoint). Microsoft's Site and Library show for
  SharePoint only, User for OneDrive only, and a library left over from SharePoint is ignored.
- **Runs started by hand:** a pipeline with several entry nodes starts at its one Manual
  trigger, so an index pipeline (a schedule plus Scan now) runs from the editor.

### 2026-12-16
- **C11 Dropbox** (installed connector):
  - sign-in with PKCE and a lasting refresh token;
  - the person's own space or the team space, and a folder by id or path;
  - content-hash checks, single uploads up to 4 MB and 8 MB session chunks above;
  - a change feed from cursors;
  - a folder picker and a Share link node.
- **C10 Box** (installed connector):
  - the Client Credentials Grant (Core's new `TokenParameters` on OAuth 2 client credentials)
    or a sign-in;
  - `As-User`, SHA-1 checks, and upload sessions from 20 MB;
  - the events change feed and `global/properties` metadata;
  - a folder picker, and Share link and Set metadata nodes.
- **C9 OneDrive and SharePoint** (installed connector):
  - an Entra ID app (secret) and a sign-in;
  - one storage kind for a SharePoint library or a OneDrive;
  - site, library and folder pickers;
  - Export as PDF, Share link and Set columns nodes.
- **Exit tests:** `HandlerHost` forwards a body on any method. A sign-in can be connected
  through Connect in an exit test (Dropbox's).
- **Planned:** C9–C13 (OneDrive and SharePoint, Box, Dropbox, Hyland OnBase).

### 2026-12-15
- **C8 file servers, shipped like S3:**
  - SMB (the Linux message for `\\server\share` paths);
  - SFTP (host key pinning);
  - WebDAV, which pins a self-signed certificate.
- **C6 Google Drive** (installed connector): a service account and OAuth, Drive storage with the
  changes feed, shared-drive and folder pickers, and nodes. Fixes came from trying it against
  real Google.
- **C5 installed connectors:** an admin installs a connector package from a feed. It loads into
  a context of its own, and a project adds it. This added the Studio's Installed connectors page.
- **C4 database connections:** a connector can resolve a Database Data Source's connection.
  External Database connections are shown as details, for every database kind.
- **Storages:**
  - Index pipelines are made on purpose (Create Index Pipeline on a storage's setup);
  - the File Explorer says when a drive isn't scanned, with Scan now.
- **Node packages:** kept as `{Id}.{Version}.nupkg`, so projects restore them.

### 2026-12-14
- **C3 OAuth 2:** both OAuth 2 kinds, `/api/oauth/callback`, the Connect button, the token store,
  and refresh on the server only.
- **C2:** the `gears-connector` template, with `gears connectors new`.
- **C1:** node projects became connectors (`[GearsConnector]`, `Gears.Connectors`),
  with providers and the node package structure changed to match.

### 2026-12-13
- Page data fixes.

### 2026-12-07
- **The Studio is installable** as a progressive web app: a manifest, icons, a service worker that
  caches only the offline page, and an offline toast. (PWA plan, phase 1)

### 2026-12-06
- **Page data format 4** (page data plan, phases 3–4):
  - on the test components, and on modules (data inputs the page gives them);
  - container filters, the other data components, the docs and the AI builder;
  - a handler sets a Record item's record, and forms check versions again;
  - an exit test.
- **Page Builder:**
  - split panels take room from the canvas instead of running off it;
  - the Hero component;
  - a page can hide its header, so a full-width hero reaches the navigation.

### 2026-12-05
- **Page data format 4:**
  - on the server: Model, Record and Query items, and child items;
  - in the Studio: the runtime, and a builder that compiles;
  - the Page Builder's setup modal and related items.
- **Generated projects** are pinned to the Ternary.Data version Gears builds with.
- **Studio:**
  - one database connection form, and imports build Development;
  - a fix for a discard loop (how unsaved changes were kept in the browser).

### 2026-12-03
- **Docker:** a container image for Gears, and package references read for a first release.

### 2026-12-01
- **Related records** (all 6 steps):
  - a data item includes has-one relations, and has-many relations as lists;
  - rows carry the included records in the page;
  - `record('Model', key)` in the `{{ }}` language, on pages, and in workflows and pipelines.
- **Studio:**
  - Expand on `{{ }}` fields opens them in a dialog;
  - Gears UI 0.18.0, where the app's top menu puts what doesn't fit under More.

## November 2026

### 2026-11-30
- **Trigger models, step 9:** runs are checked against the trigger's model.

### 2026-11-29
- **Trigger models** (steps 1–8):
  - Schema Builder's Event Triggers removed (Record changed covers it);
  - Manual, Page action and Record changed triggers name their model, and Explorer action takes
    one file type;
  - what a trigger sends, and rule-based test data, saved with the flow;
  - Execute step runs the source shown, and JSON shows the values only;
  - a page action runs once per row, or once for all rows;
  - completion, a live preview and Insert field for `{{ }}`.
- **Project dashboard** (all 5 steps): the sidebar's two containers, each scrolling on its own;
  opening a project lands on its dashboard, with Workers, Versions and recent changes.
- **Converters:** steps in tabs, and cultures found by their name.
- **Datasets:** values set by name (page selects and Import resolve them to keys).
- **S3:** a whole read is a GET, and a part read uses the known size (no HEAD).

### 2026-11-28
- **Better AI builds** (all 7 steps):
  - dataset filters by value, resolved per environment;
  - design guidance and worked examples;
  - design warnings;
  - the turn log (Administration › AI);
  - the database first, and planning as a Q&A;
  - the staged build;
  - the exit test.
- **File viewer and share links** (all 7 steps):
  - opening a file shows it in `TFileViewer`;
  - share links (public or signed-in, with an expiry), and the project's public-links switch
    and its list of links;
  - the share page, and sharing from the viewer;
  - the exit test.
- **AI in the Studio:** a foldable scaffold page, and providers' full errors.
- **Tables:** a row click reads its row, and breadcrumbs stay as saved.

### 2026-11-27
- **AI in the Studio** (all 8 steps):
  - the install's AI provider (Messages and Chat Completions);
  - a turn's draft, committed as one `AI:` commit, with the tools and the generated reference;
  - the chat, with Ask AI in the Model Builder, App Builder and Automations;
  - sample data;
  - "What do you want to build?";
  - what the AI remembers;
  - the exit test.
- **Page records** (all 6 steps):
  - dates in the `{{ }}` language;
  - one-record data items and the page's record;
  - expression filters and When empty;
  - query placeholders;
  - suggestions in the expression field;
  - the exit test.
- **Project export and import** (all 7 steps): the export document and an import's plan, pieces
  and their dependencies, Administration › Export and import, NuGet feeds and node packages by id,
  and Keep both through a forced rename.
- **Revisions Review 1:** S3 errors, pickers, model groups, breadcrumbs and trigger shapes.

### 2026-11-26
- **File Storage S8:**
  - copy and move rules, and read-only catalog storages;
  - the List files and Move nodes;
  - the Gather and Zip nodes;
  - copies and actions in the explorer;
  - templates;
  - the exit test.
- **File Storage S7, steps 6–7:** the app's Files page and the explorer's exit test.

### 2026-11-25
- **File Storage S7, steps 1–5:**
  - the File Explorer plan;
  - the explorer's routes on the Gears server and in the app;
  - the Studio's explorer.
- **File Storage S6b, File Categories:**
  - categories and their grants per environment, enforced on Gears' file routes, in the app's
    catalog and in queries;
  - classifying at upload;
  - folder rules;
  - the exit test.
- **File Storage S6a, step 4–5:** model access per User Group, and the User Groups exit test.

### 2026-11-24
- **File Storage S6a, steps 1–3:** User Groups per environment, groups reach the app, and pages
  (and the modules on them) limited to groups.
- **File Storage S5, metadata and links:**
  - File properties' links;
  - file types;
  - the Organize nodes;
  - a record's files and the Record files component;
  - Files in the Query Builder;
  - the exit test.
- **File Storage S4, scans:**
  - scans in the catalog;
  - the Storage nodes;
  - file events through the catalog's outbox;
  - the Index pipeline and the Studio's scans;
  - the exit test.
- **File Storage S3:** the S3 exit test.

### 2026-11-23
- **File Storage S1–S3:**
  - Ternary.Data groundwork (the storage provider interface, the catalog, streaming);
  - the integration SDK, and S3 hosted by Gears with credentials in the Studio (exit test on
    RustFS);
  - `.gears/storage.json`, the Storages page, and the server's and app's files through the
    catalog.
- **File Storage plan** written and decided.
- **The app's address** opens its pages.
- **Query Builder:** unfinished filters on pages, and the editor's SQL.

### 2026-11-22
- **Query joins** (steps 1–5):
  - joins along relationships and manual joins, with the Join tab;
  - MongoDB and LiteDB;
  - joined saved queries on pages;
  - the exit test.
- **App footer and menu color** (steps 1–4):
  - menu and footer colors in the theme;
  - the footer document;
  - the Page Builder's Footer, and the footer in the app.
- **Saving and building** (project build plan, steps 2–6):
  - `[ Save | Build | Discard ]` everywhere, and one Build that stops what runs and restores it;
  - the Worker and node projects in the code, the build script, `gears build` and the feed check;
  - several Workers per environment;
  - the exit test.
- **API settings** take effect when saved on Development, and editors keep drafts.
- **Automation groups:** pipelines and workflows in collapsible, searchable groups.
- **Studio:** the dataset editor and Query Builder in tabs.

### 2026-11-21
- **Automation A5:**
  - pipeline runs in the Studio, read from the environment's database;
  - Reviews and the Gate node;
  - rerun and roll back;
  - Analyze's profile;
  - Schedule and Page action triggers;
  - the exit test at 100,000 rows, with reruns ten times faster.
- **Workers:** an old Worker moves off `Gears.Runtime` when an app starts.
- **Project build plan, step 1:** save without building.

### 2026-11-20
- **Node projects** (steps 1–5):
  - the `gears-node` template, node package push and the generated Worker (generated outside
    the repository);
  - the palette with no build;
  - Add to pipeline, and pipelines without default stages;
  - the Code node, generated into the Worker.
- **Automation A4, step 5:** Import by lineage, and the A4 exit test.

### 2026-11-19
- **Automation A7, workflows:**
  - the canvas for both builders, Execute step on the server, and the node modal;
  - workflows on the Gears server and the Workflows page;
  - web hooks, Respond, and runs in every environment;
  - File arrived and Record changed triggers;
  - Set values, Branch, Script, HTTP request, mail servers, Email and Notify;
  - the Import node and the A7 exit test.
- **Automation A4, step 4:** the engine moved into `Gears.Core`.
- Legacy code removed.

### 2026-11-18
- **Automation A3–A4:**
  - the pipeline canvas;
  - shapes, the shared engine, and what a Worker reaches;
  - standard nodes, with the Data Source and External Database nodes;
  - the Conversion and Map nodes.

### 2026-11-17
- **Automation A1–A2:** the pipeline engine, and the Worker hosted by Gears.
- **App Builder:** a larger script editor, and Documentation.

### 2026-11-15
- **App design** (phases 5–6): rows and columns, devices, and every component on the density's
  scale; a gap between columns and Stretch; content capped and centred, with the navigation at
  the edge.
- **API documentation** (steps 1, 2 and 4): the API address by key, the OpenAPI document, and
  the documentation page and Studio sections.
- **Models** can be named like a framework type (`Task`).
- Followed Ternary.Data's storage renames.

### 2026-11-14
- **App design** (phases 1–4): density tokens, the Page Builder's canvas drawing with the app's
  components, sizing contracts and a container Height, and the grid's rows and gutter on the
  density's scale.
- **Database Data Sources** (steps 6b, 6c and 7): saving forms and tables to a database, with
  Converters on writes; MongoDB and LiteDB, with embedded models.
- **Releases,** app address names, and Studio builder fixes.

### 2026-11-13
- **Database Data Sources** (steps 1–6a): connection, Vault secret and test; reading tables and
  views into models; the Model Builder for database models; live reads; generated code, with the
  app reading and writing them.
- **Imports** write labels in Title Case.

### 2026-11-12
- **Converters** (steps 1–4): the Conversions tab, and External Data Source reads converted.
- **API Builder:** Api Endpoints enforced for keys; external sources read only.
- **Files properties** and the Schema Builder menu.

### 2026-11-11
- **Page Builder:** data, events and state, forms, modules and scripts.
- **Model Builder tools:** upload validation, the Form tab's validations, and New from file (CSV
  and XLSX inference).
- **API Builder:** Api Endpoints settings and Api Keys.
- **Known gaps fixed:**
  - single-sided has-many relations get a key and can be listed;
  - apps end with Gears;
  - versions written outside Ternary.Data;
  - `nuget.config` follows the package feed;
  - files a record lets go of are cleaned up.

### 2026-11-07
- **Vault:** secrets per environment, encrypted in the Project Database.
- **Page Builder:** component types, storage and the builder; the View builder was removed.
- Gears UI 0.3.1.

### 2026-11-05
- **File Storage:** Database Storage and Files pages, file endpoints, and data source files in the
  file store.
- **XLSX data sources.**

### 2026-11-03
- **External Data Sources (CSV),** dataset values and display values.

### 2026-11-02
- **Datasets:** the schema, values and dataset fields in the app.
- **App Builder:** corner radius up to 2.5, with 1.5 as the default.
- The Studio moved to `web/studio`, with Gears UI checked out at `web/gears.ui`.

### 2026-11-01
- **Studio enhancements:**
  - navigation and the App Builder (Theme Designer, Navigation Builder, Page Sorter);
  - named environments (up to five, promoted in order);
  - categories removed;
  - the Database section;
  - the app runtime on Gears UI;
  - summarizing queries.
- Gears UI from npm (`@ternarytech-io/gears-ui` 0.2.x).

## October 2026

### 2026-10-31
- **Phase 6, milestones 1–3:**
  - environments and promote (a preview build and the migration SQL);
  - app hosting behind a YARP proxy, with the log viewers;
  - the view builder and the app runtime.
- Error handling (`BuildResult`), and the Studio on Gears UI.

### 2026-10-28
- **Phases 1–4:**
  - Ternary.Data and Ternary.Code groundwork, and the new Ternary.Data.Code;
  - the Gears server, setup (guarded by a one-time code), members and the Studio shell;
  - the model designer, generation into a git repository per project, migrations and the
    Development database;
  - the `gears` CLI and the code round trip (git bundles, read back from `Models/Generated`).
- **Phase 5:** the Studio redesign, and the query page (the Data tab) with Ternary.Data.Query,
  the Monaco `CodeEditor` and the Code tab.
- **Phase 0:** the Ternary platform's scope and its frozen Gears contract; `DevLicensingClient`
  stands in for the platform.
