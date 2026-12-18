# File Storage: a plan (2026-11-23; all questions decided the same day)

Today an environment's File Storage is one store, in its Project Database. This plan adds
**connected storage**: shares and paths, S3-compatible buckets, and file services' APIs
(SharePoint and OneDrive, Google Drive, Dropbox, Box). Each is either **managed** by the app or
**connected** to storage that's managed elsewhere.

Gears keeps a **file catalog** over all of them. The catalog holds:
- the metadata read from each system;
- the Builder's own metadata;
- the files' links to project records.

Most of the work is done by the Automation engine, as nodes and ready-made pipelines and
workflows. The **File Explorer** is an app page for browsing all of it.

## What there is today

- **Ternary.Data's file store** (`Ternary.Data.Core/FileStorage`):
  - `IFileStore` uploads, downloads, updates and deletes a `FileRecord`.
  - The content is kept as chunk rows: `StorageItem` holds the length, chunk size and SHA-256,
    and `DataChunk` holds the bytes. The chunks are 255 KiB by default.
  - Every provider has its own file store: SQLite, SQL Server, PostgreSQL, MySQL, MongoDB and
    LiteDB. (The remark on `EFCoreFileStore` that says otherwise is out of date.)
  - `FileStoreExtensions` lists files, hides and restores them, and sets their tags.
- **The records** (schema `storage`):
  - `FileRecord` has a name, MIME type, size, `Metadata` and `Tags`. Metadata is a
    string-to-string dictionary saved as one JSON column, so it can't be queried. Tags are a JSON
    list.
  - It also has `Status` (Attached, Orphaned, Deleted), who uploaded or deleted the file and when,
    and `ParentFolderId`.
  - `FolderRecord` exists, but nothing uses folders yet.
- **Attached and Orphaned are never set.** The Database Storage page reads them, but no code
  writes them. So today nothing records which record a file belongs to.
- **Gears** (`ProjectFiles`, `FileEndpoints`):
  - It serves the environment's store to the Studio: list, totals, tags, download, upload, delete,
    restore, tags and purge.
  - An upload is read whole into memory, and the limit is 100 MB (`ProjectFiles.MaxBytes`).
  - `gears.`-prefixed metadata is the system's own, for example `gears.dataSource`.
- **The app**:
  - `DynamicController` (Ternary.Data.Api) has `files`, `files/{key}` and `files/{key}/info` under
    each interface.
  - File and Files properties keep `{ id, name, size, type }` JSON on the record. That value is a
    copy, not a link the catalog knows about.
- **Automation**:
  - There's a **File arrived** trigger, and the Data Source node reads a file by name.
  - The Automation plan's node list already names Unzip, Match files, Verify file, Move file and
    Write file, but they aren't built.
  - A5's Reviews and page actions with a role exist.
  - **A6 isn't built:** there are no OAuth 2 credential kinds, no connector package format and no
    node templates.
- **The glossary** has File Storage sections:
  - Database File Storage;
  - owned "External File Storage" (S3, folders, UNC);
  - Integrated External File Storage;
  - API File Storage (a harness).

## Decisions (the user, 2026-11-23)

1. **The File Explorer is our own,** built from Gears UI, not SVAR's file manager. SVAR was
   liked but not loved, and it would only have been worth it for the hours it saved (see
   [The File Explorer](#the-file-explorer)).
2. **File types, with a Category layer on top.** A file has one file type. A **Category** groups
   file types, and access is granted to groups and roles by category (see
   [Custom metadata](#custom-metadata)).
3. **API storages use a shared service account** with Gears' own roles. Personal accounts are a
   possible later feature.
4. **Storages are drives.** Each storage is a top-level folder in the explorer. A file moved to
   another storage lives there, in that storage's folder tree, and leaves nothing behind.
5. **Reusable layers wherever possible.** File services are reached through **integrations**: a
   .NET package with an authentication component (a credentials shape and functions), functions
   (the service's calls) and nodes. Generic layers underneath make every integration predictable
   to Gears. Integrations that don't ship with Gears can be added as NuGet packages. File storage
   is one thing an integration can provide, and it helps shape the external connection structure
   (see [Integrations](#integrations-the-external-connection-structure)). The model is n8n's node
   starter (`.node-template-example/n8n-nodes-starter`), in .NET and arranged a little
   differently.
6. **Unclassified is the fallback file type** (question 14). File components in the App Builder
   classify at upload: they either pre-assign a category and file type, or ask with a prompt or
   form during the upload (see [Classifying at upload](#classifying-at-upload)).
7. **User Groups are their own security layer** (question 15). Roles stay predefined, as they
   are now. A group can be defined outside Gears (by SSO) and is used to give people roles or
   permissions. Groups were planned on 2026-11-01 (Gears-Plan, Studio enhancements item 3, and
   the "Security screens" milestone) but not built. Phase 9 (SSO) now also says groups come from
   the identity provider.
8. **A file type belongs to exactly one category** (question 16).
9. **An integration is a node project** (question 17). It's the existing mechanism with more in
   it: almost every integration adds nodes and automation anyway.
10. **Unclassified files can be seen by everyone who may see their drive,** and only Editors and
    up may classify them (question 18).
11. **Ask at upload gives several files one answer** (question 19).
12. **Folder rules are set per storage in `.gears/storage.json`** (question 20).
13. **The rest as recommended** (questions 1, 4, 5, 7, 8, 11, 12 and 13):
    - **1:** managed and connected as defined; a storage is writable unless it's marked read-only.
    - **4:** permissions per storage first, with read and write separate; categories refine them.
    - **5:** downloads always go through the app, so they're checked and audited. Presigned S3
      links may come later, as an option per storage.
    - **7:** scans run hourly by default, using change feeds where the system has them. Watch
      folder comes later, not in S4.
    - **8:** Records Management scope for S9 as listed. Native protection (S3 Object Lock,
      SharePoint labels) comes later.
    - **11:** the Studio's Database Storage page becomes the File Explorer for Builders, across
      all storages.
    - **12:** full-text search, versions in the explorer and thumbnails are out of scope for now.
    - **13:** the glossary terms are added (done 2026-11-23): a rewritten File Storage section,
      Records Management, Integration, and Members and Security (Role, User Group).

## Does Ternary.Data need major changes?

**Yes, one structural change, and the rest is additive.** The store mixes two things: the
**catalog** (records about files) and the **content** (the bytes). Connected storage keeps the
content somewhere else, so the two have to be split.

### 1. A storage provider interface (new)

`IStorageProvider` is the content side. Each kind of storage implements it:

| Member | What it does |
|---|---|
| `Capabilities` | flags: Folders, Rename, ServerMove, ServerCopy, Versions, Changes (a delta feed), ProviderMetadata, DirectUrls (presigned), Multipart, NativeHold |
| `ListAsync(folder, cursor)` | one page of `StorageEntry`s in a folder |
| `GetAsync(path or id)` | one entry, or null |
| `OpenReadAsync(entry, range?)` | a stream; a byte range for previews and resumed downloads |
| `WriteAsync(folder, name, stream, length?, options)` | streamed; multipart where the provider has it |
| `CreateFolderAsync`, `DeleteAsync`, `MoveAsync`, `CopyAsync` | inside one storage; moving between storages is a node's job |
| `ChangesAsync(token)` | what changed since the token, and the next token (Graph delta, Drive changes, Dropbox cursor, Box events) |

A **`StorageEntry`** holds:
- the provider's id and the path;
- name, folder or file, size and content type;
- created and modified, and by whom;
- ETag or version, and hash (kind and value);
- `Properties`: the provider's own metadata, such as SharePoint columns, S3 object metadata and
  tags, or file attributes.

**Credentials stay outside Ternary.Data.** A provider gets its access from the integration's
authentication component. Gears fills that from the Vault, and a developer's app can fill it
its own way.

### 2. Providers

**Ternary.Data holds the interface and the two providers that need no external service.**
Every other storage is a capability of an **integration** (decision 5).

| Provider | Where | Library |
|---|---|---|
| Database (the chunk store, as today) | Ternary.Data Core | — |
| Path: local folder or UNC share | Ternary.Data Core (no new dependencies) | `System.IO` |
| S3-compatible: AWS, MinIO, Wasabi, R2, Backblaze | the S3 integration, shipped with Gears | AWSSDK.S3 (Apache 2.0), with a service URL and path-style addressing |
| SharePoint and OneDrive | the Microsoft 365 integration | Microsoft.Graph (MIT) |
| Google Drive | the Google Drive integration | Google.Apis.Drive.v3 (Apache 2.0) |
| Dropbox | the Dropbox integration | Dropbox.Api (MIT) |
| Box | the Box integration | Box .NET SDK (Apache 2.0) |

An integration's functions may wrap the service's official SDK or make the REST calls
themselves. The rest of Gears only sees the integration's layers.

This takes the place of Phase 7's "file connector base that implements `IFileStore`" in the
planned `Ternary.Data.Http`.

### 3. The catalog (changes to the `storage` schema)

- **`FileRecord`**, and `FolderRecord` likewise, gains these columns:
  - `Storage`: the storage's name; empty means the Project Database;
  - `ExternalId`, `Path`, `ETag`, `Hash`;
  - `ExternalModifiedAt` and `LastSeenAt`;
  - `FileType`: the name of the file's metadata model (see Custom metadata).

  `StorageStatus` gains **Missing**: the file was in the catalog, but a scan didn't find it. It's
  cleared when the file comes back, as Database Data Sources do with a table that's gone.
- **The catalog's id is the file's identity.** It stays the same when the file is renamed, or
  moved within or between storages. So links, metadata and history follow the file.
- **`FileLink`** (new) ties a file to a record: file id, record type, record key, the property it
  came from (or none), and who linked it and when.
- **`FileEvent`** (new) is the audit trail: file id, action, when, who, and a detail. The actions
  are uploaded, viewed, downloaded, changed, moved, linked, held, disposed, and so on.
- **Records Management tables** come in their own phase: holds, retention assignments, disposal
  certificates.
- **Upgrading:** existing project databases gain the columns and tables through Ternary.Data's
  usual storage-schema update, which `ProjectFiles.EnsureUpdated` already calls.

### 4. Streaming end to end

- `IFileStore` and the new catalog take and return streams, never `byte[]`.
- The Gears and app endpoints stream the request body.
- Large uploads use **upload sessions** in chunks, which can be resumed. Behind a session is S3
  multipart, the Graph upload session or Drive resumable upload, or chunk rows in the Project
  Database.
- The 100 MB limit becomes a setting per storage.

### 5. The rules are enforced in the catalog, not in nodes

Holds, declared records, read-only storages and permissions are checked in Ternary.Data's
catalog. So the app's API, pages, workflows, pipelines and a developer's own code all obey them.
A node can't get around a hold.

**What stays as it is:** `IFileStore`'s methods and `FileStoreExtensions` keep working. The
Database provider is the current chunk store behind the new interface, so existing files and File
properties don't move.

## Integrations (the external connection structure)

An **integration** packages everything Gears needs to work with one outside system. File
storage is the first thing integrations provide, but the same structure carries data sources and
plain automation nodes. It supersedes A6's "connector package" in the Automation plan. A6's
remaining work, the OAuth 2 credential kinds and the Connect button, becomes the integration's
authentication layer.

### Its parts

Laid out after n8n's starter (`credentials/`, `nodes/…/resources/…`, `shared/transport.ts`,
`listSearch/`), in .NET:

```
nodes/Gears.Integrations.Dropbox/           (a node project; a NuGet package to share)
  DropboxIntegration.cs                     [assembly: GearsIntegration] name, icon, docs, version
  Authentication/
    DropboxCredentials.cs                   the credentials shape: fields and their kinds
    DropboxAuthentication.cs                the functions: sign in, apply, refresh, test
  Functions/
    DropboxClient.cs                        every call to the service, used by everything below
  Capabilities/
    DropboxStorage.cs                       IStorageProvider over DropboxClient
  Nodes/
    UploadFileNode.cs, GetFileNode.cs, ...  Node<TSettings> over DropboxClient
  Options/
    FolderOptions.cs                        pick lists for the inspector (n8n's listSearch)
```

- **The authentication component:**
  - **The credentials shape** is a class whose properties are the fields: an app key, a secret, a
    tenant, scopes. Attributes say which are secret, how they're shown, and which built-in kind
    they extend. The kinds are API key, Basic, Bearer, OAuth 2 client credentials, OAuth 2
    authorization code, and Custom. The values live in each environment's Vault.
  - **The authentication functions** sign in, attach credentials to a request, refresh a token
    (in one place, for the server and the Worker alike), and test the connection.
- **Functions:** a client class holding every call the integration makes. Nodes, capabilities and
  pick lists all call it, never the service directly. It's given an HTTP pipeline from the
  generic layer, with retries, rate limits (`Retry-After`), paging helpers and logging per run.
- **Capabilities:** the generic interfaces an integration implements, so Gears knows what to do
  with it without code written for that system:
  - `IStorageProvider`: a connected storage and a drive in the File Explorer;
  - later, a data source: Query Builder reads, as Database Data Sources have now;
  - later, change notifications: web hooks that start scans or triggers.
- **Nodes:** ordinary node types (`Node<TSettings>`, `[NodeType]`), tagged with their
  integration. They appear in the palette under the integration's name.
- **Options:** dynamic pick lists for node and storage settings, such as choosing a site, a
  library or a folder.

### The generic layers underneath (`Ternary.Gears.Integrations`)

- The descriptor and its discovery. This reuses the node catalog: the Worker and the server
  describe what's installed.
- The credential kinds, the OAuth 2 flows (`/oauth/callback`), the token store and refresh.
- The HTTP pipeline: authentication, retries, rate limits, paging and logging.
- The capability interfaces and what Gears does with each one:
  - Storage: Settings › Storage, the explorer and the Scan node;
  - Nodes: the palette;
  - Options: the inspector.
- A test kit, so an integration's author can run its nodes and capabilities against a fake or
  a real account.

### Where integrations come from

**An integration is a node project (decision 9).** It's a node project that also declares
`[assembly: GearsIntegration]` and its authentication component. It lives in the same places,
built and discovered the same way:
- **Shipped with Gears:** S3, then Microsoft 365, Google Drive, Dropbox and Box.
- **A project's own:** a node project in the repo's `nodes/` folder. It's started with
  `gears nodes new --integration` (the `gears-node` template with the integration's folders), and
  the Worker and the app reference it by project reference.
- **Shared:** a node package (`.nupkg`) in `.gears/nodes`, or from a feed.
- **The app needs it as well as the Worker,** for its storage and data source capabilities. Today
  only the Worker references node projects, so the app's project gains the same references.
- **Declarative:** A6's JSON node templates can become a declarative integration later, run by
  the same generic layers.

**S3 proves the format first.** It needs only an access key, not OAuth, so the integration SDK
is tested on a real storage before the OAuth work is needed for the file services.

## Managed and connected storage

| | Managed by the app | Connected (managed elsewhere) |
|---|---|---|
| Who writes | Gears and the app only | other systems and people too |
| The catalog | authoritative: written as files are written | a mirror, updated by a scan |
| Created by Gears | yes: the folder, bucket or library, in each environment | no: Gears points at what's there |
| Deleting and purging | as today | only if it isn't read-only; read-only is the Builder's choice, as with Read-Only Data Sources |
| Changes made outside | not expected | expected: a scan finds them and marks files Missing or Changed |
| Use | File properties (large files to S3), app uploads, archives | existing shares, SharePoint libraries, departmental drives |

## Where things live

- **`.gears/storage.json`** (committed and promoted like the other config) lists each storage:
  - its name, kind (Path, S3, SharePoint, OneDrive, Google Drive, Dropbox, Box), and managed or
    connected;
  - whether it's read-only, and its upload limit;
  - the credential's name;
  - the scan's schedule and filters (folders, patterns, skip hidden files and temp files);
  - its **folder rules**: a folder (and optionally a name pattern) and the file type its files
    get (decision 12).
- **Each environment's location and credential** live in the Vault, as a Database Data Source's
  connection string does. Location means the path, the bucket and prefix, or the site, library
  and folder. So Testing can point at a test share and Production at the real one.
- **A path must be reachable from the machine that uses it:** the server for workflows and
  the Studio, and the Worker for pipelines. Adding a storage checks that from the server.
- **The catalog** is in each environment's Project Database, in the `storage` schema, beside the
  Database File Storage it already holds.

## Collecting metadata (scans)

When a connected storage is added, Gears creates an **Index pipeline** for it from a template.
The Builder can change it like any other pipeline.

1. **Trigger:** a schedule (hourly by default) and a manual run. Optionally, for paths, a
   **Watch folder** trigger (a `FileSystemWatcher` in the Worker) for near-real-time changes.
2. **Scan storage:** lists entries, incrementally where the provider has a change feed (Graph,
   Drive, Dropbox, Box). Otherwise it walks the whole tree and compares size, modified time and
   ETag; that's the case for Path and S3. It saves the cursor or token between runs.
3. **Read properties** (optional, per file type):
   - a hash, if the provider doesn't give one;
   - EXIF for images;
   - PDF document information;
   - Office document properties;
   - text extraction, later.
4. **Record files:** adds or updates catalog records and marks the ones that weren't seen as
   Missing. It raises **File arrived**, File changed and File missing events, so workflows can
   react to files made outside Gears too.

**Provider metadata** is saved as the system's own (`source.*`). It's read-only in Gears and
refreshed by each scan. It's kept apart from the Builder's metadata, so a scan never overwrites
what people entered.

## Custom metadata

Three layers:

1. **Tags,** as today: free labels, in any storage.
2. **Ad hoc key-value metadata** (today's `Metadata` dictionary): kept for developers and
   nodes. It isn't shown as a form.
3. **File types** (recommended as the main tool). A file type is a **model in the Model Builder
   whose records describe files**: Contract with Counterparty, Signed on and Expires; or Invoice
   with Vendor, Number and Amount. It's a new model kind beside Shape. Each of its records is
   keyed by the file's catalog id.
   - **The Builder already has every tool it needs:** properties and validation, datasets for
     pick lists, Converters, forms (the Form tab), and the Query Builder. Joins are planned, so
     "Contracts expiring this quarter" becomes a query.
   - **A file has at most one file type.** A folder, a scan rule or a node can set it, and a
     person can change it in the File Explorer.
   - **Retention rules hang off file types** (see Records Management), as SharePoint content
     types and records classes do.

### Categories (decision 2)

A **Category** sits above file types: for example, HR holds Employment Contract, Review and
Timesheet. Access is granted by category:
- **A category is given to groups and roles,** with what they may do: see, add, change metadata,
  move, delete, and manage holds.
- **A file's category comes from its file type,** and a file type is in exactly one category
  (decision 8). Every file has a type: until it's classified, its type is **Unclassified**
  (decision 6). Unclassified is a system file type with no fields, in a system **Unclassified**
  category, and neither can be removed. Everyone who may see a drive sees its Unclassified
  files, and only Editors and up may classify them (decision 10).
- **Categories are where Records Management policy can live too:** a default retention rule, and
  who may approve disposals.

**User Groups (decision 7)** are groundwork that this plan needs but doesn't own:
- **Roles** stay the predefined ones (Viewer, Editor, Builder…), held per environment.
- **A User Group** is a named set of members per environment. It's either made in the Studio, or
  comes from SSO: an identity provider's group claim, mapped to a Gears group in Phase 9.
- **A group is given roles or permissions:** "Finance gets Editor", or "Finance may see and
  add in the Finance category". A member's access is their own role, plus what their groups give
  them.
- **It's already planned and not built:** Gears-Plan's Studio enhancements item 3 and its
  "Security screens" milestone. Those cover groups in the Studio, group access per model,
  pages limited to groups, and saved queries for groups. Categories are one more thing a group is
  given. Phase S6 builds the groups part of that milestone if nothing has by then.

### Classifying at upload (decision 6)

File components in the App Builder classify files as they arrive. That means the File and
Files form inputs, the record's Files tab, an upload area on a page, and the File Explorer. A
component's **Classify** setting is one of:
- **Fixed:** a category and a file type are set by the Builder. Every upload gets them, and if the
  file type has fields with defaults, those are filled in. For example, the Signed contract input
  on a Deal form is always Contract, in the Legal category.
- **Ask:** the upload opens a short step. The person picks the file type from a list the Builder
  allows (limited to categories they may add to), and fills in that type's form, drawn by the
  page form renderer. Required fields must be filled before the upload finishes. Several files
  dropped at once share one answer (decision 11).
- **None:** the file arrives Unclassified. It can be classified later in the File Explorer, or by
  an Intake workflow.

What arrives by other routes:
- **Scans and API uploads** arrive Unclassified unless a rule or node sets the type. Those are a
  storage's folder rule in `.gears/storage.json` (for example everything under `/Invoices` is
  Invoice; decision 12), Set file type in
  the Intake template, or the API's own `fileType` field.
- **A file type's form can also run in workflows:** an Intake review shows the same form to the
  reviewer.

**The name:** the glossary lists **Category** as removed. It used to mean a group of models, and
`ModelLibrary.Categories` still uses the word internally. If it comes back as File Category, the
glossary entry should say so, so the two meanings aren't confused.

## Links to project records

- **`FileLink`** is the one place that says which records a file belongs to. One file can link to
  several records, and one record to several files.
- **File and Files properties write links** when a record is saved, and remove them when the
  file is taken off. That finally sets **Attached** and **Orphaned**, which the Database Storage
  page already shows.
- **A link without a property**: "this drawing belongs to Project 1042" doesn't need a File
  property on Project. It's made:
  - in the File Explorer (Link to record…);
  - by the **Link to record** node, for example matching `PRJ-1042_*.pdf` to Project.Number;
  - or through the API.
- **A record's files** become a page component: a Files tab on a record, showing both kinds of
  link.
- **The Query Builder** can read the catalog as a model (Files), with joins to file types and to
  linked records, once the Query Joins plan's cross-model joins work on it.

## Automation: nodes

A new **Storage** category, with nodes that run in both pipelines and workflows:

| Group | Nodes |
|---|---|
| Triggers | File arrived, File changed and File missing (from uploads and scans; filtered by storage, folder, pattern and file type), Watch folder (Path, Worker only) |
| Read | Scan storage, List files (a folder or a query over the catalog), Read file, Read properties |
| Organize | Set file type, Set metadata, Set tags, Link to record, Unlink, Match files (to records by a rule) |
| Move | Copy file, Move file (between any two storages; verify by hash; keep the catalog id, links and metadata; the file then lives in the target storage's tree, with nothing left behind), Rename, Delete file, Zip and Unzip, Verify file |
| Records Management | Apply retention, Place hold and Release hold, Declare record, Disposition review (an A5 Review), Dispose (delete or purge, and write a disposal certificate) |

**Large files:** a node passes a **file reference** in the state, never the bytes. Copy and Move
stream from provider to provider, and use a server-side copy when both ends are in the same
storage.

## Automation: ready-made templates

Templates are pipeline and workflow definitions shipped with Gears. The Builder picks one, fills
in its parameters, and gets an ordinary definition in `.gears/`. This "start from a template"
step is new to the Studio, and small.

1. **Index a storage:** made automatically when a connected storage is added.
2. **Hot to cold tiering:** moves files of chosen types, untouched for N days, from one
   storage to another (for example Database or SharePoint to S3 Glacier or Wasabi). Links stay
   the same.
3. **Backup and replicate:** copies new and changed files to a second storage every night,
   verified by hash, with a report.
4. **Intake and classify:** File arrived, then set the file type from the folder or name, Read
   properties, Link to record by a match, and a review where nothing matched.
5. **Retention and disposition:** finds the files due daily, sends them to a review, disposes of
   the approved ones, and reports.
6. **Orphan clean-up:** finds Orphaned files older than N days, sends them to a review, and
   purges them.

## Records Management and governance

**Phase 1 scope:**
- **Retention schedules:** a rule per file type, such as "keep 7 years after Signed on (or a
  linked record's Closed on), then review" or "then dispose".
- **Holds:** a legal hold on files, a folder, a file type or a query. A held file can't be
  changed, moved or disposed of, by anyone or by any node.
- **Declared records:** made immutable; only versions or annotations can be added.
- **Disposition review** goes through A5 Reviews. Disposal writes a **certificate** (what, when,
  under which rule, approved by whom), which is kept after the file is gone.
- **Audit:** `FileEvent`, viewable per file and exportable.

**Limits on connected storage:**
- Gears can't stop a change made outside it. It finds the change on the next scan and flags it,
  for example as "a held file changed outside Gears".
- Where the system has its own protection, a later step uses it: S3 Object Lock, or SharePoint
  retention labels. The `NativeHold` capability is for that.

## The File Explorer

### Our own, not SVAR's (decision 1)

What we'd have built anyway, even with SVAR:
- the info panel (its own is key-value only);
- the uploader (it has no chunking);
- the id translation (its ids are paths);
- the drives (several roots aren't documented);
- the theme and density mapping;
- the icon mapping.

What SVAR would really have given us is a tree, a file list, selection and keyboard handling,
the clipboard, inline rename and a context menu. Gears UI already has most of the parts:

| Need | Gears UI today | New |
|---|---|---|
| Panes | `TSplitter` (remembered sizes) | — |
| Folder tree | `TSortableTree` / `TSortableTreeList` (drag to move) | loading children when a folder opens |
| File list | `TDataGrid`, `TAdvancedTable`, `TPagination` | a grid (cards) view; virtual scrolling for large folders, if the grid lacks it |
| Upload | `TDropzone`, `TFileUpload`, `TProgress` | upload sessions in chunks, with a queue |
| Preview | `TLightbox`, `TPdfViewer`, the media views | — |
| Tags, forms, tabs | `TInputTags`, the page form renderer, `TTabs`, `TSlideover` | — |
| Menus | `TDropdown`, `TSelectMenu`, `TCommandPalette` | **`TContextMenu`** (right-click and keyboard) |
| Path | — | **`TBreadcrumbs`** |

So the explorer is mostly composition. The new pieces are `TContextMenu` and `TBreadcrumbs`,
which are generally useful too. Behind them are a selection model (shift and ctrl, the
keyboard), clipboard cut, copy and paste, inline rename, and drag between the tree and the list.
It's all ours to theme in both modes and densities, with Tabler icons, and it sits on stable
catalog ids.

### What SVAR's Vue File Manager offered (read 2026-11-23, for the record)

**For:**
- **MIT license, with no paid edition** (`@svar-ui/vue-filemanager` 2.6.0, released
  2026-06-04). It needs Vue 3.
- It loads folders lazily.
- It does create, rename, copy, cut and paste, move, delete, upload, download, search, and a
  split view.
- `menuOptions(mode, item)` builds the context menu for a file, a folder, the background or a
  selection, and can extend the defaults.
- `api.intercept` and `api.on` hook every action, so we can drive our own back end, not SVAR's
  REST contract.
- Willow and WillowDark themes, styled through `--wx-*` CSS variables.
- Localization.

**Against:**
- **Very new:** about 17 stars and a couple of commits on main. The Vue port arrived in May 2026,
  following the Svelte version.
- **The info panel shows key-value pairs only** (`extraInfo`). It has no slot for our own
  content, so linked records and a metadata form don't fit inside it.
- **Ids are paths, and change** on rename, copy and move. Our catalog ids are stable, so the
  adapter has to translate between them.
- **One file per upload request, with no chunking.** Large files need our own uploader, which
  intercepts the upload action.
- **Several roots aren't documented.** Each storage would be a top-level folder.
- **Not confirmed yet:** drag and drop, custom toolbar buttons, handling clicks on custom menu
  items, and how it performs with very large folders.

### The design

- **`TFileExplorer` lives in Gears UI,** so the Studio and the app share it.

- **An app page the Builder switches on** (and gives roles), not a page in the page designer.
  The Studio's Database Storage page could use the same component (question 11).
- **Each storage is a drive (decision 4):** a top-level folder, shown only to people who may
  see it. The Project Database's own File Storage is the "App files" drive.
- **Moving a file to another drive** moves it into that drive's tree, through the Move file
  machinery. It keeps its id, links and metadata, and leaves nothing behind.
- **The info panel's tabs:**
  - **Details:** size, dates, who, storage and path, plus the provider's metadata;
  - **Metadata:** the file type's form, drawn by the same renderer as page forms;
  - **Tags;**
  - **Linked records:** each one opens its record's page;
  - **History:** the file's `FileEvent`s;
  - **Retention:** its rule, its holds, and when it's due.
- **The context menu:**
  - Tags…, Set file type…, Link to record…;
  - Run workflow… (page actions with a role);
  - Place hold… (for a Records Manager role);
  - plus the standard file actions, where the storage allows them.
- **Its API** is a storage controller in Ternary.Data.Api, where the app's page data APIs already
  live. It covers:
  - folder listing, paged;
  - info, and content with ranges;
  - upload sessions;
  - rename, move, copy and delete;
  - tags, metadata, file types and links.

  `TFileExplorer` takes a small data-provider interface, so the Studio (the Gears server's
  endpoints) and the app (Ternary.Data.Api) can each plug in their own API.

## Phases (each step with a review, as before)

| Phase | What | Depends on |
|---|---|---|
| **S1: Ternary.Data groundwork** | `IStorageProvider` and `StorageEntry`; the catalog split with the Database provider behind it; streaming and upload sessions; the new catalog columns, `FileLink` and `FileEvent`; rules checked in the catalog; the Path provider | — |
| **S2: Integration SDK, and S3** | `Ternary.Gears.Integrations` (the descriptor, discovery through the node catalog, the credentials shape with the non-OAuth kinds, the HTTP pipeline, capabilities, options, the test kit); `dotnet new gears-integration`; the **S3 integration** as the first (tested on a throwaway MinIO container) | S1 |
| **S3: Connected storage in Gears** | `.gears/storage.json`, per-environment locations and credentials in the Vault, the Studio's Storage pages (add, test, managed creation), File properties that store to a chosen storage, streamed endpoints | S2 |
| **S4: Scans** | Scan storage, Read properties and Record files nodes; File changed and File missing triggers; the Index template; Missing status (Watch folder later, decision 13) | S3 |
| **S5: Metadata and links** | File types (the model kind, forms), `FileLink` written by File properties (Attached and Orphaned), Link to record and Match files, the record Files component, Files in the Query Builder | S3 |
| **S6: Groups, Categories, classifying** | User Groups (the Gears-Plan "Security screens" milestone's groups part, if not built by then); Categories over file types, with Unclassified, and permissions by category enforced in the catalog; the Classify setting (Fixed, Ask, None) on file components; folder rules | S5 |
| **S7: The File Explorer** | `TContextMenu`, `TBreadcrumbs`, a lazily loaded tree, `TFileExplorer` with its data-provider interface, the storage controller in Ternary.Data.Api, the info panel, the context menu actions, the app page switch, the Studio's use | S5 (S6 for permissions by category) |
| **S8: Moving files, and templates** | Copy, Move, Rename, Delete, Zip and Verify nodes; "start from a template"; the tiering, backup, intake and orphan templates | S4 |
| **S9: Records Management** | retention rules, holds, declared records, disposition reviews, certificates, the audit view, the retention template | S6, S8 |
| **S10: OAuth and the API storages** | the integration SDK's OAuth 2 kinds, token refresh in one place, Connect in the Studio (A6's credentials); then the Microsoft 365 (SharePoint and OneDrive), Google Drive, Dropbox and Box integrations, with their change feeds | S2, S4 |

**S10's OAuth work can move earlier** if the API storages matter sooner. It doesn't depend on
anything after S2.

### S8: Moving files, and templates, in steps (drafted 2026-11-26)

**Decided by the user, 2026-11-26:**
- **A copy keeps the file type, its fields, the tags and people's metadata,** but not the links.
  It's a new file with an id of its own, linked to nothing until something links it.
- **A move between storages keeps the catalog id** (as decided before). It writes the target,
  checks the hash, switches the record to the target, then deletes the source. If that last
  delete fails (the source is offline or read-only), the move still counts. Gears retries the
  delete later, and if it still can't, records a **left behind** event on the file, which shows
  in its history.
- **The File Explorer gets Copy to… and Move to…:** pick a drive and a folder. They run the
  same code as the nodes, as a background job with progress in the explorer's queue, through
  the caller's rules.
- **Templates are Gears' own for now.** New pipeline and New workflow get Start from a
  template. Templates a project makes come later.
- **Run workflow… shows in both explorers,** the Studio's and the app's (the app's while it's
  running), with the actions the caller's role allows.
- **Moving a folder with its contents to another storage comes later.** In S8, files move
  between storages, and a folder moves within its storage.
- **Zip takes a folder, or the run's files:** a new Gather node collects a run's items into one,
  so Zip can take what List files found.

**What's there:**
- **The catalog renames, moves within a storage, deletes, restores and purges** (S1, S7). It
  can't copy, or move a file to another storage.
- **Providers** have `CopyAsync` and `MoveAsync` inside one storage, by `ServerCopy`,
  `ServerMove` and `Rename`, and every provider reads and writes streams. Nothing yet streams
  from one provider into another.
- **Storage nodes:** Scan storage, Read properties, Record files (S4).
- **Files nodes:** Set file type, Set metadata, Set tags, Link to record, Unlink, Match files
  (S5). They find their file by a value holding its id (`file.id` by default).
- **There's no List files node,** so a pipeline can only reach files a trigger or a scan hands it.
  The tiering, backup and orphan templates need one.
- **No node gathers items into one,** so nothing can take "the run's files" yet (step 3 adds
  Gather).
- **New pipeline and New workflow** start from a blank canvas. The Index pipeline (S4) is the
  only definition Gears writes for a project.

**The steps:**
1. **Ternary.Data: copy, move between storages, and verify** (`FileCatalog`):
   - **`CopyAsync(id, storage, folder, name?, by)`:** streams the content from its provider into
     the target's. Inside one storage that has `ServerCopy`, the provider copies it. The copy
     keeps the file type, tags and metadata (not `source.*`, which belongs to the original's
     storage). The file type's fields are Gears' (step 2).
   - **`TransferAsync(id, storage, folder, by)`:** a move to another storage, keeping the id:
     1. write the target (in parts where the target needs them);
     2. check the hash (SHA-256 as it streams, against the stored one, or the target's own);
     3. switch the record to the target (`Storage`, `ExternalId`, `ParentFolderId`), with a
        `moved` event naming both drives;
     4. delete the source.

     If step 4 fails, a `StorageCleanup` row keeps what's left, and `CleanUpAsync` retries it
     with a backoff. After the last try it writes a `left-behind` event. A failure before step 3
     deletes what was written to the target, and the file stays where it was.
   - **`VerifyAsync(id)`:** reads the content whole and compares its hash. A mismatch is a
     `verify-failed` event, and the result says so.
   - **The rules:** a copy needs See on the source and Add in the target; a move needs Move on
     the source and Add in the target; a read-only target refuses both. They're `FileAction`s
     `Copy` and `Transfer`, so `Allows` answers them too.
   - **Tests:** `FileCatalogTestsBase` (Database ↔ memory storage, and within one), the Path
     storage, a source whose delete fails (left behind after the retries), and a hash mismatch.

   *Built and committed (2026-11-26):* the server Integration suite passed (110 passed, 4 skipped,
   38 minutes), as did Core (377) and Pipelines.
   - **The calls:** `IFileCatalog.CopyAsync`, `TransferAsync`, `VerifyAsync` and `CleanUpAsync`,
     with `FileVerification` and `FileCatalog.CleanupDelays` (1 minute, 10 minutes, 1 hour,
     6 hours, 1 day). The content streams through `Sha256ReadStream` (`WriteCopy`), or the
     storage copies it inside one with `ServerCopy`. A hash that doesn't match the catalog's or the
     target's removes what was written.
   - **What a move changes:** the file gets a fresh content id outside the Database, loses its
     `source.*` metadata (the new storage's next scan writes its own), and stops being Missing.
     A deleted file is refused (restore it first). A move into the file's own storage is
     `MoveAsync`.
   - **Read-only storages:** `CatalogStorage.ReadOnly` is new, so the catalog itself knows a
     read-only storage, whatever its provider could do. A move out of one leaves the original and
     writes `left-behind` at once. Gears sets it in `EnvironmentCatalogs`, `GearsStorages` and the
     app template's `GearsStorage`.
   - **The rules:** `FileAction.Copy` and `Transfer` are new, and `FileChange.To` names the target
     storage. `FileRules.ReadOnly` refuses them only into a read-only storage. Gears'
     `CategoryRules` needs See and Add for a copy, and Move and Add for a move to another storage.
     It allowed actions it didn't know, so it had to learn these two now.
   - **The cleanup:** a `StorageCleanup` table is new, and every store makes it, as `StorageScan`
     was made. The events `copied`, `left-behind`, `verified` and `verify-failed` are new. The
     memory storage gains `FailDeletes` and `Tamper` for the tests.
   - **Tests:**
     - five new catalog tests: copies (into a folder of another storage, inside Share by the
       storage, inside the Database streamed), moves (the Database → Share → Disk → the Database,
       with the original gone each time), retries then left behind, read-only storages, and
       content changed outside the catalog (copy and move refused, Verify fails, good files pass);
     - the upgrade test drops `StorageCleanup` too;
     - the catalog suite passes on SQLite, MsSql, PgSql and MySql (42 each), and on LiteDB and
       MongoDB (41, 1 skipped). The containers were throwaway ones and were removed;
     - `CategoryRulesTests` covers copies and moves, Gears Core passes (377), and
       `FileExplorerAppTests` passes on the repacked feed.
2. **The Move nodes and List files** (Gears Core, category Storage):
   - **List files:** a storage and folder (subfolders or not), or the whole catalog, filtered
     by file type, status (Attached, Orphaned, Missing…), tags, and "not changed in N days".
     An item per file, out of Files, each with `file.id` as the other nodes expect, read a page
     at a time.
   - **Copy file, Move file, Rename file, Delete file, Verify file:** each finds the item's file as
     the Files nodes do. Copy and Move take a storage and a folder path, made if missing. Copy
     also copies the file type's fields (the record in its table, keyed by the new file). An
     Execute step changes nothing.
   - **Cleanup:** the server runs `CleanUpAsync` for each environment on a timer, so a move's
     source is retried whether or not a pipeline runs.
   - **Tests:** the nodes in Pipelines' unit tests over a memory catalog; a pipeline in the server
     suite that moves files from App files to a Path storage.

   *Built and committed (2026-11-26):* the server Integration suite passed (111 passed, 4 skipped,
   40 minutes), as did Core (377) and Pipelines (233).
   - **The nodes:** `Standard/MoveNodes.cs` has List files, Copy file, Move file, Rename file,
     Delete file (with Purge) and Verify file, all in Storage. `FileItems` holds what they share:
     - storages by the names settings use (App files is the Database's);
     - a file as an item's `file`, the same shape as a File trigger's;
     - folders by their paths, made when missing;
     - `{{ }}` in Folder and Name, read on the item's values.
   - **How they behave:**
     - List files walks the folders a page at a time, from one storage's folder or across every
       storage, and filters in memory (name pattern, file type with Unclassified, status, every
       tag, not changed for N days, changed in the last N days). It sends at most Most files
       (10,000 by default), and says when there are more.
     - A failed Verify fails the item, with the hash found.
     - Copy, Move and Rename fill in the item's `file` from the catalog first (when they find
       their file by `file.id`), so `{{ file.name }}` works when a run was given only an id.
     - Move and Rename update the item's `file`; Copy writes `copy`.
     - Copy also copies the file type's fields (`FileTypes.CopyFields`).
   - **A race fixed in the making:** two items that need the same new folder made two of them in
     App files, where names needn't be unique. Making a folder is now one at a time in a process,
     and a storage that says the folder already exists gets it found instead.
   - **The cleanup:** `StorageCleanups` (Gears Core) and `StorageCleanupService` (the server)
     retry each minute. They open an environment's storages only when its catalog has rows due
     (`IFileCatalog.CleanupsDueAsync`, new in Ternary.Data). `CleanUpAsync` now skips a row whose
     storage the catalog doesn't have, such as one that runs only in the app: it isn't tried, or
     counted as a try.
   - **Tests:**
     - `MoveNodeTests` (Pipelines, 3): List files' filters and limit; move by type into folders
       made as needed, copy back with a new name, Verify, Rename by a value, Delete and Purge;
       content changed outside (Verify fails, Move is refused), and an Execute step;
     - `MoveNodeServerTests`: a workflow on the server copies a Contract with its fields and
       moves every App file to a Path storage, then verifies them;
     - the catalog's retry test gains a catalog without the share, which leaves its rows alone.
       The catalog suite passes on SQLite, SQL Server, PostgreSQL and MySQL (42), and on LiteDB
       and MongoDB (41, 1 skipped);
     - Core (377) and Pipelines (233) pass, with the node list updated.
3. **Gather, Zip and Unzip:**
   - **Gather** (category Flow): waits for every item of the run to reach it, then sends one item
     out, holding the others' values as a list (`items`). It holds only values, never content
     (files go by id). A limit on the count (10,000 by default) fails the run rather than hold
     too much. It's a pipeline and workflow node both.
   - **Zip:** a storage folder (subfolders or not), or the files in a gathered item's `items`
     (each one's `file.id`), into one `.zip` in a target folder. The content is streamed
     through a temporary file (ZIP needs to seek to write its index), and there's a size limit
     (a setting, 2 GB by default).
   - **Unzip:** a `.zip` file's entries into a folder, made if missing. Names are checked as
     uploads' are, and an entry that would leave the folder (`../`) is refused. There are limits
     on the entry count and the expanded size, against zip bombs.

   Both are Storage nodes; Unzip sends an item per new file out of Files.

   *Built and committed (2026-11-26, with steps 3-7):*
   - **Gather** (`Standard/ZipNodes.cs`, Rules & Routing) is a set node with `NodeGather.Run`,
     the barrier the engine already had (it runs once nothing before it is queued or running).
     It sends one item on, with the values under `items` (Into) and `count`. The items it
     gathered end as Skipped ("Gathered with N others."), so they don't go on as well. A run
     with more than Most items (10,000) fails them all.
   - **Workflows run set nodes now:** the server refused nodes that take items in sets. Its
     runner goes node by node, each after every node feeding it, so each node is already a
     barrier there. `NodeHost.RunSetAsync` runs a set node once with every item that reached it,
     and `WorkflowRunner` sends each item's result and the combined items on. Execute step still
     refuses set nodes.
   - **Zip:**
     - From is a folder (Storage, Folder, Subfolders, kept as folders in the archive) or a
       gathered list (Items, each value's `file.id`);
     - Save to storage and Save to folder (made when missing), and a Name with `{{ }}` (`.zip` is
       added);
     - Largest (2 GB) caps the files' total before compressing. The same name twice in one folder
       becomes `name (2).ext`;
     - the archive is written to a temporary file (deleted on close), then stored like an upload.
       It writes `zip` into the item.
   - **Unzip:**
     - into Storage and Folder; by default beside the archive, in a folder named after it;
     - every entry is checked before anything is written. A root, `..`, `.` or a drive (`:`) in
       any part fails the whole archive, as does more than Most files (10,000) or a declared total
       over Largest (2 GB);
     - the bytes are counted as they arrive too, so an archive whose sizes lie still stops at
       Largest;
     - the archive's folders become folders, and each new file goes out of Files with `file`.
   - **Tests:**
     - `ZipNodeTests` (Pipelines, 4): List files → Gather → Zip of the gathered files (three
       items in, one on, a repeated name made unique); a folder zipped with its subfolder,
       unzipped into App files and beside itself; `../` refused with nothing written, too many
       files, too many bytes, not a ZIP; Gather over its limit, and Zip with nothing gathered;
     - `GatherWorkflowTests` (server): a workflow lists, gathers and zips three App files, and
       unzips the archive beside itself;
     - Pipelines passes (237), with Gather, Unzip and Zip in the node list.
4. **The explorer's Copy to… and Move to…:**
   - **Gears UI** (0.14.0, which you publish):
     - `ExplorerProvider` gains optional `copy` and `transfer`;
     - `TFileExplorer` gains Copy to… and Move to… in the menu, and a destination dialog with the
       drives' tree, folders only;
     - the uploads queue shows these jobs too.
   - **The Studio's routes:** `explorer/copy` and `explorer/transfer` start a job for the chosen
     items, and `explorer/jobs/{id}` reports its progress and each item's outcome. Moves within a
     drive keep using `move`.
   - **The app's routes (Ternary.Data.Api):** `storage/copy` and `storage/transfer` take one item
     per request, and the explorer's queue runs them in turn. The app has nowhere to keep a job,
     and a request per item keeps each one short.
   - **Where it shows:** both explorers, the Studio's Files page and the app's Files page.

   *Built and committed (2026-11-26, with steps 3-7):*
   - **Gears UI 0.15.0** (e307011, pushed; 0.14.0 was a version bump only):
     - `ExplorerProvider.copy` and `transfer` take one file a call;
     - Copy to… and Move to… are in the menu, with a dialog of the drives' folders. Read-only and
       unavailable drives are disabled. A folder to another drive, a move into the folder it's
       in, or a folder into itself is refused, with why;
     - within a drive, Move to… uses `move`, folders too;
     - the uploads queue takes copies and moves, one at a time, showing where each goes and its
       outcome;
     - the in-memory preview has a writable Backup drive. A Playwright smoke of the preview
       passes, as does the explorer's earlier one.
   - **One request per file, in both explorers, not server jobs:**
     - the Studio's routes are `explorer/copy` and `explorer/transfer`
       (`FileExplorer.CopyAsync`, `TransferAsync`); the app's are `storage/copy` and
       `storage/transfer` (Ternary.Data.Api);
     - the explorer's queue runs them in turn and shows each one's outcome, so the progress is per
       file, not per byte;
     - a job kept on the server would survive the page being closed. A file's request finishes
       on the server even if the page goes; the files still waiting don't start.
   - **A copy's fields come too:** the Studio's route copies the file type's record
     (`FileTypes.CopyFieldsAsync`), and the app's controller fetches the original's record of its
     type and inserts it under the copy's key.
   - **The Studio:**
     - `api.explorerCopy` and `explorerTransfer`, and `appStorage.copy` and `transfer`;
     - both providers gain `copy` and `transfer`;
     - `package.json` takes `^0.15.0`.
   - **Tests:** `ExplorerSendTests` covers both routes:
     - a Contract copied to a Path storage's folder with its fields, and a memo moved there (on
       disk, gone from App files);
     - a folder refused to another drive, and a name the folder has refused;
     - through the app: a copy back with its fields, and the memo moved back.

     It passes, as does `FileExplorerAppTests`;
   - with 0.15.0 published and installed, the Studio type-checks, and `e2e/explorer.spec.ts` gains
     Copy to… and Move to… (a copy to Backup, a move from a folder, the read-only share disabled,
     a folder refused). All four explorer tests pass.
5. **Run workflow…:**
   - **The trigger:** an **Explorer action** trigger, like Page action (A5): a label, the
     role that may run it, and which items it takes (files, folders, either; by file type).
   - **The menu:** the explorer's menu lists the actions the caller may run for what's chosen.
     Running one sends the chosen items to the workflow, one item each, and the queue shows the
     run's outcome.
   - **Where it shows:** the Studio's explorer, and the app's while it's running.

   *Built and committed (2026-11-26, with steps 3-7):*
   - **The trigger:** Explorer action (`ExplorerActionTriggerNode`, with the Page action trigger)
     has a Label (the automation's name by default), Who may run it (Editor by default), Takes
     (Files, Folders or Either) and File types (any when empty, Unclassified allowed).
   - **The server** (`AutomationTriggers`):
     - `ExplorerActionsAsync` lists the actions the caller's role may run;
     - `RunExplorerActionAsync` checks the role and that every item is what the action takes.
       A workflow then runs once per item (at most 100), each holding `file` (as a File trigger's,
       from `FileItems.Write`) or `folder`. A pipeline starts in the Worker with an item per one
       (`--rows-file`), as page actions do.
   - **The items:** `FileExplorer.DescribeAsync` reads them through the caller's records catalog,
     so an item they can't see isn't there.
   - **Routes:** `explorer/actions` and `explorer/actions/run`, with the explorer routes. Both
     explorers use these Gears routes. The app's Files page runs in the Studio's runtime as a
     project member, so it needs nothing from the app, and its actions work whether or not the
     app is running.
   - **The Studio:**
     - `explorerActions.ts` (`fits`, `actionMenu`, `runAction`) builds a Run workflow… submenu of
       the actions that fit the chosen items;
     - both explorers show it, and a toast says how it went. A workflow shows each failed item;
       a pipeline points to the Runs page;
     - the context menu already had submenus, so Gears UI needed no release.
   - **Tests:**
     - `ExplorerActionTests` (server): the Editor sees the action by its label and the Viewer
       doesn't; two Contracts run once each and are tagged; a memo of another type and a folder
       are refused (400), the Viewer is refused (403), and an unknown action is 404;
     - `e2e/explorer.spec.ts` gains Run workflow…: none for a folder, and the submenu runs the
       action on a file, with its toast;
     - the earlier Studio test waits for the explorer to reload after saving tags; it had raced
       one run in two;
     - all five explorer tests pass three times over; Core (377) and Pipelines (237) pass.
   - **Not yet tested:** a pipeline started by an Explorer action (an item per file in the
     Worker). The exit test (step 7) runs one.
6. **Templates:**
   - **The catalog:** Gears ships definitions with their parameters (`Ternary.Gears.Core`,
     `Automation/Templates`).
   - **Start from a template:** New pipeline and New workflow show the templates. Picking one
     asks for its parameters (storages, folders, file types, days, a reviewer), then writes an
     ordinary definition. Nothing links it to the template afterwards.
   - **The four templates:**
     - **Hot to cold tiering:** Schedule, List files (types, not changed in N days), Move file
       to the cold storage.
     - **Backup and replicate:** Schedule, List files (changed since the last run), Copy file to
       the second storage, Verify file, and an Email with the counts.
     - **Intake and classify:** File arrived, Set file type (from the folder or name), Read
       properties, Match files, and a Review where nothing matched.
     - **Orphan clean-up:** Schedule, List files (Orphaned, older than N days), a Review, then
       Delete file.

   *Built and committed (2026-11-26, with steps 3-7):*
   - **The catalog:** `Automation/AutomationTemplates.cs` builds each template in code (as the
     Index pipeline is). Each has its parameters, each with a type (Text, Number, Storage,
     FileType, Model, Email, Time, Boolean), whether it's needed, and a default.
     `AutomationTemplates.Create` refuses a missing value or a number that isn't one, fills in
     the defaults, and names the definition. Positions lay the nodes out left to right.
   - **The routes:**
     - `GET /projects/{id}/automation-templates?kind=` lists them;
     - `POST …/automation-templates/{template}` ({ name, values }, Builders) returns the definition
       and what a check finds in it. Nothing is saved: the Studio opens it in the editor unsaved,
       and it saves like any other.
   - **The Studio:**
     - New pipeline and New workflow open `NewAutomationModal`: Blank, or a template;
     - a template's form lists the storages for Storage, the file type models for FileType, and
       the models for Model;
     - values go to the server as text.
   - **How the four came out, and where they differ from the draft:**
     - **Hot to cold tiering** (pipeline): Schedule (each day) and Manual → List files
       (storage, file type, untouched for N days) → Move file to the cold storage,
       `{{ file.folder }}` keeping the folders.
     - **Backup and replicate** (pipeline): Schedule and Manual → List files (changed in the last
       day) → Copy file (same folder, **replacing** the earlier copy) → Verify file (`copy.id`) →
       with an email, Gather → Email with the count. Copy file gains **If it's there** (Fail, the
       default; Replace, which purges the file there first; Keep both, as `name (2).ext`), because
       a changed file's second backup would otherwise hit its first.
     - **Intake and classify** (workflow, since File arrived starts workflows only): File arrived
       (storage, folder) → Set file type → Match files (pattern, model) → No match → Email. Two
       changes from the draft: Read properties is left out, because it reads a scan's items and a
       File arrived item isn't one. The "review where nothing matched" is an email, because
       workflows don't hold items for a Review.
     - **Orphan clean-up** (pipeline): Schedule (each Monday) and Manual → List files (Orphaned,
       untouched for N days) → Gate (approve each) → Delete file (or purge).
   - **Tests:**
     - `AutomationTemplateTests` (Pipelines): each template checks clean, the values fill the
       settings and the defaults stand in, and a missing value is asked for;
     - `MoveNodeTests` gains If it's there: Fail, Keep both and Replace;
     - `AutomationTemplateRouteTests` (server): listed by kind, built, saved as a pipeline, and the
       refusals (a missing value 400, an unknown template 404, a Viewer 403);
     - `e2e/templates.spec.ts`: New pipeline → Hot to cold tiering → the form (Create waits for
       what's needed) → the editor, unsaved. It found the number field sending a number, which the
       server would refuse; values now go as text;
     - all six Studio e2e tests pass; Core (377) and Pipelines (241) pass.
7. **The exit test:**
   - copy and move between App files, a Path storage and S3 (MinIO, a throwaway container),
     with ids, links, fields and hashes checked;
   - a source whose delete fails, then the retry that clears it;
   - the explorer's Copy to… and Move to… by both routes, with the grants;
   - each template written and run once;
   - a Playwright run of Copy to… and Run workflow… in the Studio (`e2e/explorer.spec.ts`).

   *Built and committed (2026-11-26, with steps 3-7):* the server Integration suite passed (116 passed, 4
   skipped, 53 minutes), as did Core (377) and Pipelines (241). S8 is complete. `MovingFilesExitTests`
   passes, in about 6.5 minutes:
   - **The setup:** SQLite, App files, a folder (Share), and a managed S3 bucket (Cold, on a
     RustFS container from Testcontainers; MinIO no longer publishes images, as `StorageExitTests`
     notes), with an app and a Worker.
   - **Copies and moves:**
     - a Contract (with Counterparty, linked to a Note) is copied to the bucket's `/Copies`: a new
       id, the fields, no links, the same content;
     - it's moved App files → Share → Cold → App files, keeping its id, link and fields, the same
       content each time, and gone from where it was (on disk, in the bucket).
   - **A held original:** a file held open on disk (no delete sharing) is moved to App files. The
     move stands, and the server's cleanup deletes the original within a couple of minutes of
     its being let go.
   - **The grants:** Finance, who may only see Contracts, is refused Copy to… by both routes.
   - **The templates, each built by the route, saved and run:**
     - tiering moves the App files' Contracts to the bucket;
     - backup copies the bucket's two files to the folder twice, replacing the first copies,
       with every Verify done and no Copy failed;
     - orphan clean-up holds a just-orphaned memo at its Gate, and on approval purges it;
     - intake gives a file that arrives in the share's `/Inbox` the type Contract, and links it to
       the Note its name names (`NOTE-{Text}_*.pdf`).
   - **An Explorer action that starts a pipeline:** two files, an item each in the Worker, both
     tagged.
   - **A bug it found:** List files compared times SQLite gives back without their kind as if
     they were local, so files looked up to five hours newer than they were, and "untouched for 0
     days" found none. `FileItems.Utc` now reads the catalog's times as UTC. `MoveNodeTests`
     checks it: untouched for 0 days finds every file.
   - **Your dependency update (Ternary.Data and Ternary.Code, 2026-11-26) needed Gears to
     follow:**
     - Gears' `Directory.Packages.props` takes Microsoft.Extensions.* and Mvc.Testing 10.0.15, and
       Testcontainers 4.17.0;
     - the solution template takes Hosting and EF Core Design 10.0.15, and its
       `Directory.Build.targets` lifts Roslyn's Workspaces to 5.12.0 (Ternary.Code's), from 5.9.0;
     - `ProjectWorkspace.FrameworkPackages` now holds those versions. `UpdatePackages` raises an
       existing project's pins to them, never lowers them, so older projects build against the
       new Ternary.Data;
     - the test stack stays at Ternary.Data's (xunit.v3 3.2.2, Test SDK 17.14.1, runner 3.1.4).
       Ternary.Code's xunit 4 needs Microsoft.Testing.Platform, which `dotnet test` on the .NET 10
       SDK runs only when opted in (global.json), and that changes every test command.
   - Core (377) and Pipelines (241) pass on the new versions.

**Left for later:**
- project-made templates (Save as template);
- moving a folder with its contents between storages (a folder moves within its storage, as now;
  between storages, List files and Move file do it file by file);
- copying versions or holds (S9).

### S7: The File Explorer, in steps (drafted 2026-11-25)

**Decided by the user, 2026-11-25:**
- **The app's explorer uses a storage controller in Ternary.Data.Api,** as the design
  section says. The app's users reach it through the proxy, where its catalog applies the grants
  (S6b step 4b). The Studio's explorer uses Gears' own routes. `TFileExplorer`'s data provider
  is what lets one component work over both.
- **The app gets a built-in Files page,** switched on in the Navigation Builder and limited
  like pages (as recommended).
- **The Studio's Files page becomes the explorer;** Database Storage stays the usage page (as
  recommended, in place of decision 13.11's wording).
- **Run workflow… comes with S8,** with the file nodes and templates (as recommended).

**What's there:**
- **The catalog has most of what an explorer does:**
  - listing a folder in pages (`ListAsync`, with what the caller may see);
  - folders (`CreateFolderAsync`), rename, move within a storage, delete, restore and purge;
  - tags, metadata, file types and links;
  - history (`EventsAsync`), reads with ranges, and uploads in parts.

  Every change goes through the File Category grants (S6b).
- **What it doesn't have yet:** copy, and moving between storages (S8's Move file machinery).
- **Gears' file routes** (`FileEndpoints`) cover the flat App files list, uploads, types, tags,
  links, delete, restore and purge. They have no folder listing, new folder, rename or move.
- **The app's pages already use Gears' file routes,** through the page runtime and the
  caller's session, not the app's own API.
- **The Studio has:**
  - **Files**, a flat list of App files;
  - **Database Storage**, how much the store holds;
  - **Storages**, the drives.
- **Gears UI** (`web/gears.ui`, its own repo, published to npm by the user) has `TSplitter`,
  `TSortableTree`/`TSortableTreeList`, `TDataGrid`, `TAdvancedTable`, `TDropzone`,
  `TFileUpload`, `TLightbox`, `TPdfViewer` and `TSlideover`. It has no `TContextMenu`,
  `TBreadcrumbs` or lazily loaded tree.

**Steps** (proposed):
1. **Gears UI, the parts:**
   - `TBreadcrumbs`;
   - `TContextMenu`: right-click and the keyboard (the Menu key, Shift+F10), nested items,
     disabled items with a reason, and separators;
   - a tree that loads a folder's children when it opens (on `TSortableTree`, or a `TTree` of
     its own).

   Each gets a preview page. Then a release, which pauses for the user to publish.

   *Built and released as Gears UI 0.12.0* (2026-11-25, committed and published by the user):
   - **`TBreadcrumbs`:** steps that link (`to`, `href`) or act (`onSelect`), the last one
     plain text (`aria-current`). With `max`, the middle steps fold into a "…" menu. It has a
     separator icon and two sizes.
   - **`TContextMenu`:** the area it belongs to is its slot.
     - It opens on right-click, the Menu key or Shift+F10, at the pointer or the focused
       element, drawn on the body and kept inside the window.
     - Items are a dropdown's, with `kbd` (a shortcut shown), `children` (submenus, which open to
       the left when there's no room) and, for a disabled item, `reason`.
     - `items` can be a function of the event, so each row of a list gets its own menu, and an
       empty list opens nothing. `open(x, y, items?)` opens it from code (a "…" button).
     - The keyboard: arrows, Home and End, Enter and Space, Right into a submenu, and Left and
       Escape out. Tab closes it, as do a click outside, scrolling, resizing and leaving the
       window. Focus goes back where it was.
     - **Found on the way:** the panel can't use Bootstrap's `.dropdown-menu` class, because
       Bootstrap's keyboard handler then looks for a toggle that isn't there and throws. It has
       the look of its own.
   - **`TTree`:** a tree that opens and closes (`v-model:selected`, `v-model:expanded`).
     - A node's children are its `children`, or what `load` gives the first time it opens. A
       folder loaded empty shows "Empty", and a failed load shows why, with Try again.
     - It follows the ARIA tree pattern: Up and Down, Right opens or goes in, Left closes or goes
       up, Home, End, Enter or Space chooses, and typing a letter jumps to a node.
     - Nodes can take drops (`droppable`, highlighted on dragover) and be dragged (`draggable`).
       It has `label` and `actions` slots, `reload(id)` and `reveal(ids)`.
   - **Types:** `BreadcrumbItem`, `ContextMenuItem` (a `DropdownItem` with `kbd`, `children` and
     `reason`), and `TreeNode`. All three are registered globally.
   - **Preview pages:**
     - Breadcrumbs: a trail, and one folded;
     - Context menu: an area with a submenu, shortcuts and a disabled item, and rows with their
       own menus plus a "…" button;
     - Tree: folders loaded as they open, with a failing one and Reveal, and drop targets.
   - **Checked:** `vue-tsc` and `vite build` pass. A Playwright smoke run of the three preview
     pages (Chromium) right-clicks, uses the submenu and the keyboard, checks that a disabled
     item stays and Escape closes, and gives rows their own menus. On the tree it opens and
     navigates with the keyboard, retries the failing folder and reveals a path. It also opens
     the folded breadcrumbs. It passes with no page errors.
2. **Gears UI, `TFileExplorer`:**
   - the panes: the tree with each drive at the top, the folder's contents as a list or as
     cards, the breadcrumbs, and a toolbar;
   - selection with Shift, Ctrl and the keyboard;
   - inline rename, and drag between the tree and the list to move;
   - cut and paste to move;
   - an upload queue with progress, and an info panel slot.

   It's driven by a small data-provider interface: drives, listing in pages, upload, new
   folder, rename, move, delete, restore, the download address, and what each item allows. A
   preview runs on an in-memory provider. Then a release.

   *Built and committed 2026-11-25* (Gears UI 102d652, version 0.13.0, pushed; the user publishes it):
   - **The provider** (`ExplorerProvider`): `drives` and `list` (a folder's contents in pages,
     folders first), and as it can `createFolder`, `rename`, `move` (within a drive), `remove`,
     `upload` (with progress and an abort signal) and `href`.
     - Items (`ExplorerItem`) say what they are, their size, kind and change time, and what the
       person may do (`can`).
     - A drive can be read-only, or unavailable with why.
     - What the provider leaves out is left out of the toolbar and the menus.
   - **`TFileExplorer`** (`v-model:location`, `v-model:selection`, `v-model:view`):
     - **The layout:** a `TSplitter` with the tree (drives at the top, folders read as they open,
       and a folder's node read again after a change) beside the breadcrumbs, a toolbar (New
       folder, Upload, list or cards, the details pane) and the contents. The contents are a
       list (name, kind, size, changed) or cards, with Show more for the next page. An `info`
       slot is the details pane, and a `toolbar` slot adds buttons.
     - **Selection:** click, Ctrl, Shift, the arrows, Home and End, and Ctrl+A.
     - **The keyboard:** Enter opens (a folder goes in, a file emits `open`), F2 renames in place,
       Delete deletes (after a confirmation dialog), Ctrl+X and Ctrl+V move, Backspace goes up,
       and Escape clears the selection.
     - **Dragging:** items drag onto a folder in the list or the tree to move (never into
       themselves, and only within the drive). Files from the computer drop onto the contents to
       upload.
     - **Uploads** go through a queue, one at a time, each with progress and Cancel, and Clear
       finished.
     - **The context menu:** Open, Download, Rename, Cut, Paste into, `menu`'s groups and
       Delete. A disabled item says why (the read-only drive, or "You may not"). On the
       background: New folder, Upload files…, Paste and Refresh.
   - **`TTree.reveal`** no longer emits `select`. A reveal from code that finished late had
     navigated the explorer back to the folder it revealed.
   - **Found by the smoke run:**
     - with `v-model:selection` bound, the model's new value only reads back once the parent
       re-renders, so the menu and dragging work out their items directly;
     - `TContextMenu` has two roots, so a parent's scoped styles don't reach it. The explorer
       keeps its own element around it.
   - **The preview:** an in-memory provider with App files (folders, a locked file), a read-only
     Share with 60 files (pages of 25), and a Bucket that can't be opened.
   - **Checked:** `vue-tsc` and `vite build` pass. A Playwright run on Chromium covers:
     - the listing order, double-click into folders, and the breadcrumbs and tree following;
     - the locked file's reason, F2 rename, and New folder;
     - drag onto a folder, Ctrl+X then Backspace then Ctrl+V, and Delete with its dialog;
     - an upload with its queue;
     - the read-only drive's disabled Upload, Show more, the cards, and the unavailable drive.

     It passes with no page errors, and step 1's run still passes.

3. **Gears' routes for the Studio's explorer:**
   - the drives the caller may use (App files and the storages that open here);
   - a folder's contents in pages (through the caller's rules);
   - new folder, rename, and move within a drive;
   - a file's details (storage, path, the provider's metadata) and its history.

   Each checked by the grants (Change, Move), with integration tests.

   *Built and committed 2026-11-25* (Gears; the full suite, Scale aside: 108 passed, 4 skipped):
   - **`Files/FileExplorer.cs`** works over `EnvironmentCatalogs`, with the caller's rules:
     - **drives:** App files (id "") and each storage in `storage.json`, with its kind, whether
       it's read-only, and why it can't be opened here (`Unavailable`);
     - **a folder's contents** in pages (1 to 500, 100 by default; folders first), only what the
       caller may see;
     - **new folder, rename, move and delete:** moves stay within the folder's drive, and on a
       connected storage they happen in its own folders too. Several items are taken one at a
       time, so those already done stay done when one is refused;
     - **details:** the entry, drive, path, status, who added it and when, tags and metadata;
     - **history:** its events, oldest first, by name.
   - **What each item allows** (`ExplorerAllows`: Rename, Move, Delete):
     - a file: its category's Change, Move and Delete under the grants, else the role (Editor
       and up);
     - a folder: the role;
     - a read-only drive: no rename or move (deleting is the catalog's own, so it stays allowed).
   - **The routes:** `/api/projects/{id}/environments/{kind}/explorer`.
     - Viewer: `GET /drives`, `GET /list?drive=&folder=&cursor=&pageSize=`, `GET /items/{item}`,
       `GET /items/{item}/history`.
     - Editor: `POST /folders`, `PUT /items/{item}/name`, `POST /move`, `POST /delete`.
     - Uploads, content, types, tags and links stay on the `files` routes.
   - **`EnvironmentCatalogs`:** `Run`, `TryKey` and `NoFile` are internal now, for the explorer.
   - **Tests:** `FileExplorerTests` (Integration):
     - the drives: read-only, and with no location;
     - App files: a folder, moves into it, renames of a file and a folder, folders first, and
       pages of one;
     - details and history (uploaded, moved, renamed);
     - the share: a folder and a move on disk, and a move across drives refused;
     - the read-only drive refusing a new folder, and the drive with no location refusing a
       listing;
     - a Viewer allowed nothing;
     - the grants: HR's file hidden from an Editor, and Finance allowed to rename but not move or
       delete;
     - deleting a folder.

     `StorageFilesTests`, `FileCategoryAccessTests` and `FileTypeTests` pass. Core: 373 passed.
4. **The storage controller in Ternary.Data.Api, for the app's explorer:**
   - `api/{interface}/storage/...`: the drives (the catalog's storages), a folder's contents in
     pages, new folder, rename, move, delete and restore, details and history;
   - beside the `files` routes it has (content with ranges, upload sessions, tags and links);
   - through the app's `IFileCatalog`, so the caller's grants and the folder rules apply;
   - tests in Ternary.Data (a test host's catalog), and through the proxy in Gears.

   *Built and committed 2026-11-25* (Ternary.Data.Core 2851492, Ternary.Data.Api b85118f, Ternary.Data 6e73dc5, Gears; the full suite, Scale aside: 109 passed, 4 skipped):
   - **Ternary.Data.Core:** `IFileCatalog.Allows(FileChange)` (true by default) says whether the
     catalog's rules would allow a change without making it. `FileCatalog` checks its rules.
   - **Ternary.Data.Api:** `api/{interface}/storage/…` on the same catalog as the `files`
     routes, in the Gears routes' shapes (`StorageRequests.cs`):
     - `drives`: the storages, the database's own (id "") first. `readOnly` is the caller's: a
       drive where they can't make a folder at the top (a read-only storage, or a Viewer);
     - `list`, `folders`, `items/{key}/name`, `move`, `delete`, `items/{key}` and
       `items/{key}/history`;
     - each item's `can` comes from `Allows`.
   - **Gears:** `ApiCall` counts `storage` with `files` (no model operation), so the proxy
     leaves it to the catalog's rules.
   - **Not done:** a model can still be named Files or Storage, which these routes would then
     shadow. That gap is older than this step.
   - **Tests:**
     - Ternary.Data: `Allows` in the read-only storage test (SQLite catalog suite: 37 passed).
       Ternary.Data has no tests of its own for the API's routes.
     - Gears: `ApiCallTests` gains `storage`, and `FileExplorerAppTests` (Integration, through
       the proxy) covers:
       - the drives, read-only for the Editor only where the storage is, and everywhere for a
         Viewer;
       - what each caller sees and may do by the grants and the role;
       - a folder, a move into it, a rename, details and history;
       - refusals: Finance moving HR's file, a folder in the read-only storage, and a hidden file
         not found;
       - the share's own folder, and deleting.
     - `FileCategoryAppTests`, `AppStorageTests` and `ApiKeysTests` pass, and the packages are
       repacked. Core: 375 passed.
5. **The Studio:** the Files page becomes the File Explorer across every drive.
   - **The info panel's tabs:** Details, Metadata (the file type's fields), Tags, Linked records
     (each opens its record) and History.
   - **The context menu:** Open, Download, Rename, Move to…, New folder, Tags…, Set file type…,
     Link to record…, Delete and Restore. Purge is for Builders.
   - Uploads classify as the drive or folder rules say, or ask (S6b step 5).
   - Database Storage stays the usage page.

   *Built and committed 2026-11-25* (Gears and the Studio, with step 4):
   - **The Studio uses Gears UI 0.13.0** (`TFileExplorer`).
   - **`explorerProvider.ts`:** the explorer's provider over Gears' explorer routes: drives (App
     files as `database`, S3 as `bucket`), pages, new folders, renames, moves, deleting, uploads
     into the folder open (in parts for large files, cancelable between parts) and download
     addresses. An item's kind is its file type, else its MIME type as people read it.
   - **File Storage › Files** (`FileExplorerPanel.vue`) has two tabs, Browse and Lists:
     - **Browse** is the explorer for the top bar's environment, and starts again from the top
       when the environment changes. A file opens in a new tab;
     - **Lists** is the old Files panel (data sources' files, orphaned, missing, and deleted
       files to restore or purge).
   - **The info panel** (`ExplorerInfo.vue`), for one file:
     - **Details:** size, drive, path, type, status, who added it and when, when it changed, and
       the storage's metadata;
     - **Metadata:** the file type and its fields, with Set file type… (the file type dialog);
     - **Tags:** edited and saved;
     - **Linked:** the records it's linked to, Unlink, and Link to record… (a model, a record's
       id, and what it's linked as);
     - **History:** newest first.

     For a folder it has Details and History, and for several items, how many and their size.
   - **The context menu** adds Set file type…, Tags… and Link to record…, which open the info
     panel's tab, beside the explorer's own.
   - **The server:**
     - uploads take `folder` (one request: `?folder=`; in parts: at the start), and the catalog
       checks that it's in the same storage;
     - the explorer's details include a file's links (`ExplorerLink`).
   - **Not done here:** Ask on the explorer's uploads (S6b step 5's dialog). Uploads arrive
     Unclassified unless a folder rule types them. Opening a linked record's page waits for
     records to have pages to open.
   - **Tests:**
     - `FileExplorerTests` gains an upload straight into a folder and a file's links in its
       details. It passes, as does `StorageFilesTests`;
     - the Studio type-checks;
     - a browser test of the page comes in step 7, because the Studio's Playwright tests run
       against the dev server and fixed data, not a Gears server.
6. **The app's Files page:** a built-in page the Builder switches on in the Navigation Builder
   and limits as pages are (S6a step 3). It's the same explorer, with a provider over the app's
   storage controller (step 4) through the proxy. *Built and committed with step 7:*
   - **The setting:** `AppNavigation.Files` (`AppFilesPage`: `Title`, default "Files"; `Icon`,
     default "folders"; null is off), in `.gears/navigation.json`, so it promotes with the menu.
     The page is named `$files` (`AppBuilderRules.FilesPage`) in the menu, the hidden pages and
     the groups' limits. No page can have that name, because page names start with a letter or
     digit. `Validate` knows it only while it's on, and checks the title (1 to 80 characters) and
     the icon (a Tabler name). Saving with it off takes `$files` out of the menu, the hidden pages
     and the limits, and its sub-pages move up.
   - **The runtime:** `RuntimeDto.Files` (title, icon, and `api`: `api/{interface}`) is set only
     when the page is on and `CanOpen(navigation, "$files", role, groups)` allows it. Builders and
     up always get it.
   - **Ternary.Data.Api:** the app's uploads take `folder` (`?folder=` in one request, and
     `UploadStartRequest.Folder` for uploads in parts).
   - **The Studio:**
     - `appStorage` in `api.ts` calls the app's `storage/…` and `files` routes through the proxy
       (`appRequest` now sends a Blob or a form as it is, and takes a signal; `appAddress`).
       Uploads go in one request up to 16 MB, else in parts;
     - `appExplorerProvider` (in `explorerProvider.ts`) wraps those calls for the explorer;
     - `AppFilesPage.vue` is the explorer, with no info panel. While the app isn't running it shows
       a message instead;
     - `AppView` adds the page to the menu, after the pages until the menu places it, and shows it
       for `/app/{env}/$files`, or first when the menu puts it first;
     - the Navigation Builder has a Files page switch. The page's row has a Built in badge, and
       its inspector has the title and icon fields in place of Open in the Page Builder.
   - **Rules:** the page's group limit decides who gets the page. What they see and may change in
     it is the catalog's rules for them (their role and the categories' grants), as on any route.
   - **Tests:**
     - `AppBuilderRulesTests` covers the name, the limit, and the title and icon checks;
     - `FileExplorerAppTests` covers uploads into a folder (one request, and in parts), the
       runtime giving the page to Finance only, and turning it off. It passes, as do
       `AppBuilderTests` and `GroupsExitTests`;
     - Core passes (376), and the Studio type-checks.
7. **The exit test:**
   - the routes on a Path storage and App files: folders, rename, move, the grants and
     visibility in two environments;
   - a Playwright run of the Studio's explorer (`web/studio/e2e`): tree, list, rename, move by
     drag, upload, and the info panel.

   *Built and committed (2026-11-26):* the server Integration suite passed (110 passed, 4 skipped, 37
   minutes), as did Core (376) and Pipelines (230). S7 is complete.
   - **`FileExplorerExitTests`** runs in Development and Testing. Each has its own Finance
     group (Alice in one, Bob in the other), its own HR grant (see and change), and its own folder
     for the Share storage. In each environment, through both the Studio's explorer routes and the
     app's (through the proxy):
     - folders on the share and in App files;
     - uploads into a folder, through Gears and through the app;
     - a move and a rename that reach the share's folders on disk;
     - both routes list the same items.

     For the HR review, only that environment's Finance and Builders see it (404 for the other
     Editor, by either route). Finance may rename it but not move or delete it, and each item's
     `can` says so. A Builder deletes it. The memo is anyone's to move. Each share holds only its
     own files. The project is named "Drives": a longer name made a migration's path too long for
     `git show` on Windows.
   - **`e2e/explorer.spec.ts`** runs the Studio over an in-memory fake Gears server (the routes'
     shapes, kept as the test changes them):
     - the Studio's Files page: the list, the tree, a locked file's menu, the info panel
       (details, file type and fields, Link to record…, history), F2 rename, a move by drag,
       Tags… from the menu, an upload into the open folder, and the read-only share;
     - the app's Files page (step 6): its title in the menu, a new folder and an upload into it
       over the app's routes, and the message while the app isn't running.

     All three tests pass (`npx playwright test e2e/explorer.spec.ts`).

**Left for later:**
- copy, and moving between drives (S8: Move file);
- Run workflow… in the context menu (S8);
- the Retention tab and Place hold (S9);
- full-text search, versions and thumbnails (decision 13.12).

### S6: Groups, Categories and classifying (drafted 2026-11-24)

**Decided by the user, 2026-11-24 (all as recommended):**
- **Groups are per environment, in Gears:** each environment has its own groups and memberships,
  kept in the Gears database and managed with its members. SSO maps an identity provider's groups
  onto them later (Phase 9). The proxy tells the app a caller's groups, as it tells it their role.
- **Categories are in `.gears/file-categories.json`:** committed and promoted like `storage.json`.
  It holds each category, its file types (by model), and its default policy. Unclassified is
  built in.
- **Grants are per environment,** to groups and roles: who may see, add, change metadata, move,
  delete and manage holds in a category. They're kept in the Gears database and given to the app
  with its environment.
- **Split in two:** S6a is User Groups, and S6b is the rest. Each has its own steps and exit
  test.

**What's there:** members have a role per project (`ProjectMember`; per-environment members were
decided on 2026-11-01 but aren't built). The proxy sends the app `X-Gears-User` and
`X-Gears-Role`, which `GearsHost` turns into claims. The Navigation Builder's page access offers
"everyone", with groups disabled until the security screens.

**S6a: User Groups**, in five steps, each with a review:
1. **Groups in Gears:**
   - `GearsGroup` (project, environment, name, description) and `GearsGroupMember` (group,
     user);
   - a service and routes: list, add, rename and delete groups, and add and remove members.
     Owners manage them, as they do members;
   - the Studio's Members page gains **Groups** for the selected environment;
   - deleting a member takes them out of their groups.

   *Built and committed 2026-11-24* (Gears):
   - **The records:** `GearsGroup` (`gears_groups`: project, environment, name, description) and
     `GearsGroupMember` (`gears_group_members`: group and user, unique). The Gears database makes
     the tables.
   - **`Projects/GroupService.cs`:**
     - list, add, update (rename, description), delete, and add and remove members;
     - `GroupsOf(project, environment, user)`, for step 2;
     - a name has 1 to 50 letters, digits, spaces, dashes and underscores, and is unique in its
       environment, case aside;
     - only the project's members can be in its groups;
     - Owners manage groups; anyone on the project sees them.
   - **The routes:** `/api/projects/{id}/environments/{kind}/groups`, with `{groupId}` and
     `{groupId}/members/{userId}`.
   - **Cleaning up:** removing a member takes them out of the project's groups in every
     environment, and deleting a project deletes its groups.
   - **The Studio:** the Members page shows a **Groups** card (`GroupsPanel.vue`) for the
     environment in the top bar. Owners make, rename and delete groups there, and add and remove
     members.
   - **Tests:** `GroupTests` (server):
     - Finance in Development and in Production apart;
     - a duplicate name, a bad name and an unknown environment refused;
     - members only from the project;
     - Viewers see, Editors can't change;
     - rename, take out, delete;
     - a member leaving the project leaves its groups.

     Core: 354 passed; Pipelines: 226.
   - **Found on the way:** Core's query schema test (step 5's) hadn't been updated for Files.
     Fixed and committed on its own (`3b42b5c`).
2. **Groups reach the app:**
   - the proxy adds `X-Gears-Groups`: the caller's groups in that environment;
   - `GearsHost` makes them group claims, for the app's own code too;
   - the page runtime knows them, as `{{ user.groups }}`.

   *Built and committed 2026-11-24* (Gears):
   - **The proxy** (`HostingEndpoints`) sends `X-Gears-Groups`: the caller's groups in that
     environment (`GroupService.GroupsOf`), each name URL-encoded (a name may hold any letter),
     separated by commas. A user key has its maker's groups, a service key none. A caller's own
     `X-Gears-Groups` is dropped, like `X-Gears-User` and `X-Gears-Role`.
   - **The template's `GearsHost`** makes each a `groups` claim (`GearsHost.GroupClaim`), so the
     app's code can ask `User.HasClaim(GearsHost.GroupClaim, "Finance")`. Projects get it when the
     model is saved (Gears owns the file).
   - **The page runtime:** the runtime endpoint returns the caller's `groups` for the environment,
     and expressions read `{{ user.groups }}`.
   - **Added:** the expression function `includes(list, value)` (text matched case aside), so a
     page can ask `{{ includes(user.groups, 'Finance') }}`. It's in the Studio's reader, the
     server's `Expressions` and the save-time checker, with shared cases.
   - **Tests:** `GroupClaimsTests` (Integration), with a real app and a controller of its own that
     reads its claims:
     - two groups, one named `Équipe Nord`, arrive as claims;
     - a caller in none has none, and a forged header is dropped;
     - the runtime's groups per environment;
     - out of a group, out of its claims at once.

     Not covered by a test: an Api Key's groups (keys reach only the models' routes).
3. **Pages limited to groups:** the Navigation Builder's access gets "these groups". The server
   doesn't serve such a page to anyone else, and leaves it out of their menu. Builders always see
   every page.

   *Built and committed 2026-11-24* (Gears):
   - **The rule:** `AppBuilderRules.CanOpen(navigation, page, role, groups)`. Builders and up
     always may. Anyone else may when the page isn't in the menu's `access`, or they're in one of
     its groups. Groups match by name, case aside, in each environment by its own groups, so
     `.gears/navigation.json` promotes as it is. The page's name matches case aside too.
   - **Checked on save:** a limited page names at least one group, and each is a group's name
     (`GroupService.IsName`).
   - **Enforced:**
     - the runtime leaves such pages out, so they're neither in the menu nor open;
     - `page-data` refuses their data items as if there were no such page (404);
     - the Page Builder's page list (`/pages`, any environment) leaves them out, and
       `/pages/{name}` refuses them, for anyone below Builder;
     - the environment's navigation is read by `AppBuilderService.NavigationAsync`, at Development's
       head or the environment's applied commit.
   - **The Studio:**
     - the Navigation Builder's "Who can open it" offers **Only some groups**, with a multi-select
       of every environment's groups by name. A name no environment has stays listed, marked;
     - the app says "There's no page X for you here" when its address names a page that isn't
       served, instead of quietly opening the first page.
   - **Modules' data items** are read by the module's name, so a module on a limited page read its
     data for anyone who could use the app. Decided 2026-11-24 to limit them too: see 3b.
   - **Tests:**
     - `PageAccessTests` (Integration): Finance in two environments, with the editor only in
       Development's. The runtime, the page lists, the page by name and its data are served to the
       editor and a Builder, not to a Viewer (by any case). After a promotion, Production's own
       Finance decides. Removing the limit opens the page.
     - `AppBuilderRulesTests` (Core): the rule and the save checks.

     Core: 355 passed.

   **3b, modules on limited pages.** *Built and committed 2026-11-24* (Gears):
   - **The rule:** `AppBuilderRules.CanUseModule(navigation, pages, module, role, groups)`. Builders
     and up always may. Anyone else may when a page they may open places the module, or no page
     does (a module on no page stays as open as before).
   - **Enforced:**
     - `page-data` refuses a module's data items as if there were no such module (404). Naming an
       open page beside the module doesn't help;
     - the runtime leaves such modules out, like their pages.
   - **Tests:** `PageAccessTests` gains a module placed only on Ledger and one on no page;
     `AppBuilderRulesTests` gains the rule (Core: 356 passed).
4. **Model access per group** (Gears-Plan's security screens): the Model Builder gives a group
   Create, Read, Update and Delete on a model. The proxy enforces them on the app's API, beside
   the roles.

   Decided 2026-11-24 (the user, all as recommended):
   - **Kept in `.gears/model-access.json`:** model → group name → operations. It promotes with the
     commit, and groups match by name in each environment, as `navigation.json`'s access does. The
     app's generated code doesn't change.
   - **Grants narrow roles:** a model with no grants works as now. With grants, someone below
     Builder needs a group granting the operation, and their role must still allow it (a Viewer
     never writes). Builders and up, and service keys, aren't limited; a user key has its maker's
     groups.
   - **Every read:** `page-data` needs Read too, for a model's data items and for saved queries
     and joins that read the model. Editable tables' saves already go through the proxy.

   *Built and committed 2026-11-25* (Gears):
   - **The file and rule** are in `ApiBuilder/ModelAccess.cs`:
     - each grant is Create, Read, Update and Delete for a group, on a model;
     - `ModelAccess.Allows` needs every operation of a call (an upsert is Create and Update);
     - model names match as routes do (case and '-' or '_' aside), groups by name, case aside;
     - groups that grant nothing, and models left with no group, aren't kept;
     - a save checks the models exist and the names are groups' names (`GroupService.IsName`);
     - a model save moves a renamed model's grants with it (`ModelAccess.Rename`, beside
       `ApiSettings.Rename`), so a rename doesn't open a limited model.
   - **`ModelAccessService`:** `GET`/`PUT /api/projects/{id}/model-access` (Viewer reads, Builder
     saves; a commit without a build, Development marked applied as the API Builder's is).
     `InAsync` reads Development's latest save or another environment's applied commit, cached by
     stamp or commit. `EnsureAsync` refuses with 403 "Your groups don't allow … on … in …".
   - **Enforced:**
     - **the proxy**, beside the roles, for the Studio's sign-in and user keys (the maker's role
       and groups). A relation's records need Read on its target (`ApiAccess.ModelsOfAsync`);
     - **`page-data`**: a data item's model, or a saved query's source and joins, once its query
       is built;
     - **`page-data/choices`**: the model and the one its key points to;
     - **the Studio's `query/run`** (Viewer and up): the source and its joins.
   - **Not limited:** related records' display names in page data (a relation key's name column),
     and External Data Sources' file loads (Builder only).
   - **The Studio:** the Model Builder's model actions get **Access**, a dialog of the model's
     groups, each with Create, Read, Update and Delete. It offers every environment's groups by
     name, marks a name no environment has, and saves on its own, like the API Builder. An unsaved
     model says to save it first.
   - **Tests:**
     - `ModelAccessTests` (Integration): Finance may create and read notes. Inside Finance, an
       Editor creates and reads but can't change or delete, and a Viewer reads but can't write.
       An Editor in no group can't reach notes but can write memos, and a Builder deletes. Keys
       follow their maker, or aren't limited (a service key). Page data and queries, joins too,
       need Read. Leaving the group takes effect at once, and removing the grants opens the model.
     - `ModelAccessTests` (Core): the rule, the file and renames. Core: 359 passed; Pipelines:
       230; the full suite (Scale aside): 98 passed, 4 skipped.
5. **The exit test:** groups made in two environments with different members; a page and a model
   limited to a group, refused for everyone else and allowed for its members, through the proxy.

   *Built and committed 2026-11-25* (Gears): `GroupsExitTests`, on SQLite. The full suite (Scale
   aside): 99 passed, 4 skipped. **S6a is complete.**
   - **Set up:** Finance in Development has Alice, and Testing's Finance has Bob (both Editors).
     The menu limits Ledger to Finance, and Finance may create and read entries; memos aren't
     limited. Testing is promoted to the same commit, and both apps run.
   - **In each environment, by its own Finance:**
     - **the proxy:** the member creates and reads entries but can't delete; the other Editor
       can't read or create them but writes memos; a Builder reads them;
     - **user keys:** a key follows its maker's groups in the key's environment;
     - **the runtime:** Ledger is there for the member and the Builder only;
     - **pages' data:** Ledger is no page for the other Editor (404), and on Home the entries
       still need Read (403).
   - Each environment's database has only its own entries.

**S6b: Categories, permissions and classifying** (drafted 2026-11-25)

**What's there:**
- **The catalog:** `IFileRules.Check(FileChange)` runs before every change. The only rule is
  `FileRules.ReadOnly`. `FileChange` names the action, the storage, the target and the caller's
  id, but not the file type a file is getting (an upload's, or a new classification's).
- **Reads aren't checked:** `ListAsync`, `GetFileAsync`, a record's links and the Files query
  source return every file. Only `OpenAsync` passes through `Check` (as `Read`).
- **Two ways in:**
  - the Studio's and pages' file routes (`FileEndpoints`, through `EnvironmentCatalogs` in
    Gears): Viewers read, Editors write, Builders purge;
  - the app's own `files` routes (`DynamicController`, through the template's `GearsStorage`),
    which check no roles. The proxy already sends the caller's role and groups.
- **File types** are models (`DbFileTypeAttribute`); Unclassified is a file with no `FileType`.

**The permissions** (decision 2), and what each one covers:

| Permission | Catalog actions |
|---|---|
| See | listing, getting, links, the Files query source, reading content (`Read`) |
| Add | `Upload`, and classifying a file into the category |
| Change | `ChangeDetails` (tags, metadata, file type), `Rename`, `Replace`, `Link`, `Unlink` |
| Move | `Move` |
| Delete | `Delete`, `Restore` (`Purge` stays Builder only) |
| Manage holds | kept in the file, enforced from S9 |

Classifying a file from one category to another needs Change in the old one and Add in the new.
Folders have no category, so folder actions follow the drive (roles), as today.

**Steps** (proposed):
1. **Ternary.Data groundwork:**
   - `FileChange` gains `FileType`: the type the file is getting (an upload's or the new
     classification's), beside the target's current type;
   - `IFileRules` gains `Visible(storage)`: the file types the caller may see, or all. The catalog
     filters `ListAsync`, `GetFileAsync`, links and the query source with it, in the query so pages
     stay full. It defaults to all, so existing rules don't change;
   - tests in the shared catalog suites (SQLite, LiteDB, PostgreSQL).

   *Built and committed 2026-11-25* (Ternary.Data.Core 7ed9c92, Ternary.Data d400116):
   - **`FileChange`** gains `FileType`, the type the file has once the change is made (an
     upload's, in one request or in parts, or a classification's new one; otherwise the target's),
     and `FormerType`, the target's type as it was when the change was made.
   - **`IFileRules.Visible(storage)`** returns a `FileVisibility`: file types by name, and whether
     Unclassified files are seen. It defaults to every file, so `ReadOnly` and other rules don't
     change, and `FileRules.All` sees what every rule sees.
   - **The catalog** leaves unseen files out of `ListAsync` (filtered in the query, so pages stay
     full), `GetFileAsync`, links of a file or a record, and events. Every other call treats them
     as not found. The event outbox still reads every file.
   - **Names match exactly, case included,** because the filter runs in the database. Gears passes
     the file type models' names, which is what files store.
   - **Tests:** `Rules_HideFilesByType_AndSeeTheTypeAFileIsGetting` in `FileCatalogTestsBase`.
     It covers lists in pages of one, gets, reads, writes, links and events, another storage,
     visibility without Unclassified, two rules together, and the types each change reports.
     The catalog suite passes on SQLite and LiteDB (36 each, net9.0 and net10.0), and on
     PostgreSQL and MongoDB (Testcontainers, net10.0).
2. **Categories:**
   - `.gears/file-categories.json`: each category's name, description and file types (by model),
     with a file type in at most one. Unclassified is built in and can't be listed;
   - checked on save (names, the models are file types, none twice), and renamed models follow;
   - the Studio: a **File Categories** page under Schema, beside the file type models.

   Decided 2026-11-25 (the user):
   - **Data Sources' files get a system file type,** Data source file (`DataSourceFile`, no
     fields), in the reserved Data Sources category (as recommended).
   - **The category is picked in the Model Builder:** a file type model can't be saved without
     one.

   *Built and committed 2026-11-25* (Gears; the full suite, Scale aside: 100 passed, 4 skipped):
   - **The file** (`Files/FileCategories.cs`): `.gears/file-categories.json` holds the project's
     categories (name, description) and each one's file types.
     - A file type's category is on its model in the document (`RecordModel.FileCategory`), as a
       property's Converters are. A model save writes it into the file, so a renamed model moves and
       a removed one goes.
     - The categories page edits only the names and descriptions.
     - Names have 1 to 50 letters, digits, spaces, dashes and underscores, are unique case aside, and
       can't be a reserved category's name.
   - **The reserved categories** are built in and never listed in the file: Unclassified holds
     files with no type, and Data Sources holds `DataSourceFile`. A model can't be in a reserved
     category, nor be a file type named as a system type.
   - **The model save** (`ModelService`) refuses a file type with no category, or with a category
     the project doesn't have. A changed category is a safe change.
   - **`FileCategoryService`:** `GET`/`PUT /api/projects/{id}/file-categories` (Viewer reads,
     Builder saves).
     - A save commits without a build, and Development stays applied.
     - A renamed category (`originalName`) keeps its file types, and one that still holds file types
       can't be removed.
     - A project with no repository gets one, so its categories can come before its first file type.
     - The state lists file type models in no category (`unplaced`).
   - **Data source files:** new ones get `DataSourceFile` (`ProjectFiles.Upload`, from their
     `gears.dataSource` metadata). Existing ones are given it once per environment while the server
     runs, before the app starts (`Prepare`) and when Gears opens the catalog. Classifying refuses
     to change a data source file's type, and refuses to give the system type to any other file.
   - **The Studio:**
     - **Schema › File Categories** (`FileCategoriesPanel.vue`): the categories with their file
       types, a warning for file types in no category, and the reserved categories, which can't be
       edited;
     - the Model Builder's file type settings get **File Category**;
     - the Files page and the type dialog show the system type as "Data source file", read-only.
   - **The glossary's** File Category entry names the reserved categories and the system type.
     User Group is marked built.
   - **Tests:**
     - `FileCategoriesTests` (Core): categories of types, names, models' categories, the file
       (Core: 364 passed).
     - `FileCategoryTests` (Integration): the reserved categories, and a file type refused without a
       category. Also bad, reserved and repeated names, and Editors refused. Models choose their
       category, a held category can't be removed, and a rename keeps its file types. Then a
       renamed model, the reserved category and system names refused, and data source files
       typed and locked.
     - `FileTypeTests`, `FileQueryTests`, `MetadataExitTests` and `OrganizeNodeTests` now save a
       category first. `FileQueryTests` expects the data source's CSV to be a Data source file.
       The test helper `SaveModelAsync` reads the head commit when a document names none.
3. **Grants per environment:**
   - `GearsFileGrant` in the Gears database: project, environment, category, a group or a role,
     and the six permissions;
   - routes, and the categories page's **Access** for the top bar's environment (Owners give
     grants, as they manage groups).

   Decided 2026-11-25 (the user, both as recommended):
   - **Kept only in the Project Database:** a `gears_file_grants` table beside the vault's, in each
     environment. Gears reads and writes it there and the app reads the same table, so there's no
     copy in the Gears database (this replaces "kept in the Gears database"). Editing an
     environment's grants needs its database, as the vault does.
   - **Grants name a group or a role** below Builder (Viewer, Editor).

   *Built and committed 2026-11-25* (Gears; the full suite, Scale aside: 101 passed, 4 skipped):
   - **The record:** `FileGrant` (`gears_file_grants`) beside `VaultSecret`, in the vault's record
     interface, so the vault's store makes the table in each environment's Project Database. Each
     grant holds the category, the grantee (a group's or role's name), the kind (`Group` or `Role`),
     and See, Add, Change, Move, Delete and ManageHolds. The app's own copy of the record comes in
     step 4.
   - **`FileGrantService`** (`Files/FileGrants.cs`), through `ProjectVault.Use`, which is now
     internal:
     - it lists the environment's categories at its commit (Development's head, another
       environment's applied one): the reserved ones, then the project's, each with its grants;
     - grants for a category the environment doesn't have are kept, shown as `known: false`, and
       do nothing;
     - a save replaces one category's grants. Roles must be Viewer or Editor (any case), groups
       need a group's name, nobody is given a category twice, grants that allow nothing are
       dropped, and none left means roles alone;
     - a category renamed on the categories page moves Development's grants. Another
       environment's keep the old name once promoted, and show as not known there;
     - recreating a database keeps its grants (`DatabaseService`, beside the vault's secrets).
   - **The routes:** `GET /api/projects/{id}/environments/{kind}/file-grants` (Viewer) and
     `PUT …/file-grants/{category}` (Owner, as groups are managed). Before an environment has a
     database, the list says so (`available: false`).
   - **The Studio:** Schema › File Categories gets **Access in {environment}**, for the top bar's
     environment. It shows each category's grants in short and opens `FileGrantsDialog.vue`:
     - a row per group or role, with See, Add, Change, Move, Delete and Holds;
     - a group or role is added from a list ("Every Viewer", "Every Editor", the environment's
       groups), and a name the environment has no group for is marked;
     - Owners edit it, and anyone else views it.
   - **Tests:** `FileGrantTests` (Integration):
     - the lists, and Testing unavailable before its database;
     - Owners only;
     - bad roles, names and duplicates, and unknown categories refused;
     - role names normalized and empty grants dropped;
     - a reserved category's grants;
     - a rename followed in Development;
     - Testing's own grants after a promotion;
     - a recreate keeping grants;
     - clearing them.

     `DatabaseTests` and `VaultTests` still pass; Core: 364 passed.
4. **Enforced:**
   - a `CategoryRules : IFileRules` in Gears Core, built for a caller from their role, groups and
     the environment's grants;
   - Gears' file routes and pages' Files queries use it through `EnvironmentCatalogs`;
   - the app's catalog (`GearsStorage`, per request) uses it with the caller's access, as decided
     in question 1 below.

   **Split in two** (2026-11-25), as Build-Plan step 4 was: **4a**, the rule and Gears' own file
   routes; **4b**, the app's catalog (its own copy of the grant record, read from its Project
   Database, with the caller's role and groups from the proxy), and the Files source that pages'
   queries read.

   Decided 2026-11-25 (the user, both as recommended):
   - **The app reads the categories from its Project Database too:** Gears writes each
     environment's file type → category map there (`gears_file_categories`, beside the grants).
     It writes Development's when the categories are saved, and every environment's at its
     commit when its app starts (so model saves and promotions, which restart it). The app is
     never out of step, and a rename can't open a category in the app until its next build.
   - **Joins to Files get a join condition:** Ternary.Data.Query gains a condition on a join's
     ON clause (every dialect, and LiteDB's in-memory joins). A hidden file then just isn't
     joined: the record stays, without its file columns. So 4b is the app's catalog, and **4c**
     is the Files source and joins in pages' queries, on that Ternary.Data groundwork.

   **4a.** *Built and committed 2026-11-25* (Gears; the full suite, Scale aside: 102 passed, 4 skipped):
   - **The rule** (`Files/CategoryRules.cs`, an `IFileRules`):
     - a file's category comes from its type (`FileCategories.CategoryOf`);
     - a category with no grants works by the caller's role. With grants, the caller needs one,
       to their role or one of their groups (case aside), and their role caps it: a Viewer only
       sees, an Editor may do everything granted;
     - each catalog action maps to a permission as in the table above. A classification needs
       Change in the old category and Add in the new one. Below Builder, nobody purges;
     - folders have no category: Viewers change none, Editors any;
     - `Visible` is every file when every category is seen, else the types of the seen
       categories, and Unclassified when it's seen;
     - `CategoryRules.For` gives no rules (`FileRules.None`) for a Builder and up, or for no
       caller (automation, service keys). It takes grant views, not the vault's record, so the
       app can use it with its own copy in 4b.
   - **`FileCaller`** (role and groups). `FileGrantService.RulesAsync` builds a caller's rules
     from the environment's categories (`CategoriesFileAsync`, at its commit) and grants. Before
     the environment has a database there are no grants, so roles decide.
   - **Gears' file routes** (`FileEndpoints`) work out each caller (`At`: the role from project
     access, the groups from `GroupService.GroupsOf` in that environment) and pass it on:
     - `EnvironmentCatalogs`: `OpenAsync`, the new `RecordsAsync`, and every method the routes
       call, so uploads, content, named files, deletes, restores, tags, links and a record's
       files all go through the caller's rules. Without a caller (nodes, scans, the outbox)
       nothing changes;
     - the Files page's list, totals and tags (`ProjectFiles`) leave out what the caller can't
       see (`VisibleAsync`);
     - file types: reading a type finds the file through the caller's rules, and classifying is
       checked first (`FileTypes.Check`), before the type's record is touched.
   - **Tests:**
     - `CategoryRulesTests` (Core): grants narrowing roles and roles capping grants;
       classifying across categories; visibility (Core: 367 passed).
     - `FileCategoryAccessTests` (Integration), with HR granted to Finance (see, add, change)
       and every Viewer (see), and Legal with no grants:
       - lists and totals per caller;
       - an Editor outside Finance can't get HR's file, its type, or delete it, and can't
         classify into HR, but tags Legal's;
       - Finance reads, tags and classifies into HR, but can't delete;
       - a Viewer reads HR's file and a Builder deletes it;
       - with the grants cleared, roles decide again.
     - `FileTypeTests`, `PageFileTests`, `StorageExitTests` and the file tests nearby pass.

   **4b.** *Built and committed 2026-11-25* (Gears; the full suite, Scale aside: 103 passed, 4 skipped):
   - **The map in the Project Database:** `FileCategoryRow` (`gears_file_categories`: a
     category and its file types, one per line) beside the grants, in the vault's record
     interface. `FileGrantService.WriteCategoriesAsync` writes an environment's at a commit,
     and only when it changed:
     - Development's when the categories are saved (`FileCategoryService`, after the rename
       moves the grants);
     - every environment's at the app's commit when its app starts (`AppHostManager`, beside
       the vault's and the file store's tables). Model saves and promotions restart the app.
   - **The app** (the template, which Gears owns):
     - `GearsVault.cs` gains its own copies of the records, `GearsFileGrant` and
       `GearsFileCategory`;
     - `GearsStorage.Open` adds the caller's rules (`CallerRules`): their role and groups as
       `GearsHost` makes them from the proxy's headers, with the categories and grants read from
       the Project Database on each request, through `CategoryRules.For` (Ternary.Gears.Core);
     - no rules for code with no request, a service key (its role is "Service"), or a Builder
       and up;
     - the startup adds `IHttpContextAccessor`.
   - **Tests:** `FileCategoryAppTests` (Integration), through the proxy, with HR granted to
     Finance (see, change):
     - Finance reads HR's file, but can't delete it (403);
     - an Editor outside Finance gets 404 for it, its info and its delete, but reads Unclassified
       files;
     - the owner isn't limited;
     - a category renamed in the Studio without a build is followed by the app at once;
     - with the grants cleared, roles decide.

     `AppStorageTests` still passes, and the packages are repacked to the scratchpad feed.

   **4c.** *Built and committed 2026-11-25* (Ternary.Data 61cc13a, Gears; the full suite, Scale aside: 104 passed, 4 skipped):
   - **Ternary.Data.Query:** `QueryJoin.Where` is a join's own condition on the joined rows.
     - It names only the join's own fields, bare or `{Join}.{Field}`, and anything else is
       refused. Only matching rows are joined, so a left join keeps a row whose matches all fail.
     - It's written only when set, so saved queries' JSON doesn't change.
     - SQL puts it in the join's `ON … AND (…)`, its values parameters beside the filter's (one
       parameter list, a `FROM` for the command and one for the display). MongoDB adds a second
       `$match` in the `$lookup`. In memory (LiteDB), the joined records are filtered first.
     - Tests in `JoinTests`: four dialects, own fields only, MongoDB, and in memory, left and
       inner (Query.Tests: 81 passed).
   - **Gears:**
     - `Querying/FileQueryLimits.Apply` narrows a query to the file types the caller sees. Files
       as the main source get a filter on `FileType` (in the types seen, or empty when Unclassified
       is seen). A join to Files gets the same condition in its `Where`;
     - `QueryService.TranslateAsync`/`RunAsync` take a `check` that runs once the joins are
       worked out, so a join along a relation (which names no source until then) is checked too;
     - `page-data` (saved queries and models on the Project Database) and the Studio's
       `query/run` use it, for both the files (`PageEndpoints.LimitFiles`) and model access
       (`MayRead`);
     - **Found on the way:** S6a step 4's model access missed a join along a relation, because it
       read the joins' sources before they were filled in. It's now checked after.
   - **Known:** a record's Files join goes through `FileLink`. A hidden file's link is still
     joined, so the record gets a row without a file: the file isn't shown, but a row says the
     record has one. Avoiding that would take nested joins in Ternary.Data.Query.
   - **Tests:**
     - `FileQueryLimitsTests` (Core): nothing for every file, the filter and the join's
       condition, and nothing seen (Core: 370 passed);
     - `FileCategoryQueryTests` (Integration), with HR granted to Finance:
       - Files as the main source, per caller;
       - projects joined to their files: the review isn't joined for the editor, and 3003 stays;
       - Builders see every file;
       - a model limited to Finance is refused through a join along a relation;
       - a page's saved query on Files counts per caller.
     - `FileQueryTests`, `QueryJoinTests`, `QueryJoinsExitTests`, `PageDataTests` and
       `ModelAccessTests` pass.
5. **Classify on file components:**
   - the File and Files inputs, the record's Files tab and the upload area get **Classify**:
     Fixed (a file type), Ask (a list of allowed types), or None;
   - Ask opens a step that picks the type, limited to categories the person may add to, and fills
     in its fields with the page form renderer. Several files get one answer (decision 11);
   - Fixed fills in the type's field defaults.

   *Built and committed 2026-11-25* (Gears; the full suite, Scale aside: 105 passed, 4 skipped):
   - **The server:**
     - `GET …/files/types` lists the file types the caller may give what they add
       (`FileTypes.AddableAsync`): the environment's file type models whose category lets them
       add, each with its category and fields (lists and files aside). A Viewer gets none;
     - an upload can carry its type. In one request it's `?fileType=&values=` (the fields as
       JSON); in parts, `fileType` at the start and `values` at the finish (`UploadView` says the
       type). The type and fields are checked first (`FileTypes.CheckAsync`: a file type of the
       project, not a system one, its values fitting), so a wrong one keeps nothing;
     - the catalog then uploads with the type, so the caller's Add is checked for its category,
       and the fields are filled in (`FileTypes.FillAsync`).
   - **The components:** File input and Record files get **Classify** (None, Fixed, Ask), **File
     type** (Fixed's) and **File types offered** (Ask's, by name; empty offers every one the
     person may add).
   - **The runtime:**
     - Fixed uploads with its type and its fields' defaults (`fieldDefaults`, from the model's
       defaults);
     - Ask opens `FileClassifyDialog.vue`: a type from those offered that the person may add, and
       its fields. Required fields (not nullable, no default) must be filled, and the files dropped
       together get one answer;
     - cancelling uploads nothing, and the addable types are read once per page.
   - **Different from the plan:**
     - Ask's form is the dialog's own field inputs (as the file type dialog's), not the page form
       renderer;
     - there's no separate upload area component yet, so the two file components are what
       classify;
     - folder rules for scans and uploads with no type are step 6.
   - **Tests:** `FileClassifyTests` (Integration):
     - what each caller may add (Finance both, an Editor Legal's only, a Viewer none), with the
       fields;
     - a typed upload with its fields;
     - refused or wrong uploads keep nothing (another category, a value that doesn't fit, a
       system type, a Viewer);
     - in parts, the type at the start and the fields at the finish, checked.

     The file and page builder tests pass, and the kitchen sink's `catalog.json` is regenerated.
     Core: 370 passed.
   - **Found by the full suite:** the finish route took its body as a bound parameter, so a finish
     with no body (every untyped upload in parts) no longer matched the route, a 404. It now
     reads the optional body itself.
6. **Folder rules** (decision 12): `storage.json`'s `rules` become a path (a prefix or a glob) and
   a file type, first match wins. They apply to uploads and scanned files that arrive with no type.
   They're edited on the Storages page.

   *Built and committed 2026-11-25* (Ternary.Data.Core 9709537, Ternary.Data 1b83b6e, Gears; the full suite, Scale aside: 106 passed, 4 skipped):
   - **Ternary.Data:** `IFileTypeRules`, the catalog's `TypeRules` (init-only, none by
     default). A file that arrives with no type gets the type for its storage and path:
     - uploads, in one request or in parts, at the path they'll have (the folder's path and the
       name);
     - new files a scan records.

     A type given is kept. The type is then checked by the `IFileRules` like a given one (the
     caller's Add in its category). Test: `TypeRules_TypeWhatArrivesWithoutOne_AndTheRulesCheckIt`
     in `FileCatalogTestsBase` (SQLite and LiteDB).
   - **Gears:** `Files/FolderRules.cs`.
     - A storage's `rules` in `storage.json` are a path and a file type each, in order, the first
       match winning.
     - A folder (`/Invoices`) holds everything under it. A pattern matches the whole path: `*`
       is any name or part of one, `**` any folders, `?` one character. Case is ignored.
     - Saving a storage checks them: at most 50, each with a path, and naming one of the
       project's file types (not a system one). They're normalized (a leading `/`), and an empty
       list clears them.
     - They're given to every catalog: Gears' (`EnvironmentCatalogs`), the Worker's
       (`GearsStorages`, for scans) and the app's (the template's `GearsStorage`).
   - **The Studio:** the Storages page's storage dialog gets **Folder rules**: rows of a path and
     a file type (from the file type models), ordered, with Add, Move up and Remove.
   - **Tests:**
     - `FolderRulesTests` (Core): folders and patterns, the first match per storage, the checks
       (Core: 373 passed);
     - `FolderRuleTests` (Integration):
       - a rule naming no file type is refused, and the saved rules are normalized;
       - Gears uploads to the storage: a `.txt` is a Memo, a type given is kept, and anything
         else is Unclassified;
       - a Worker scan finds `/Invoices/2026/march.pdf` as an Invoice, and other files stay
         Unclassified;
     - `StorageScanTests` and `StorageTests` pass, and the packages are repacked.
7. **The exit test:** two categories with grants in two environments; uploads, classifying,
   listing, reading, moving and deleting through Gears' routes, pages and the app's API; Ask and
   Fixed through pages; a folder rule in a scan.

   *Built and committed 2026-11-25* (Gears): `FileCategoriesExitTests`, on SQLite with a Path
   storage. The full suite (Scale aside): 107 passed, 4 skipped. **S6b is complete, and with it S6.**
   - **Set up:** HR (Review) and Legal (Contract) in Development and Testing.
     - Development: HR is Finance's (Alice) to see, add and change; Legal is every Editor's to
       see and add, not to delete.
     - Testing: its own Finance (Bob) sees HR only; Legal has no grants.
     - The Share storage's `/Reviews` holds Reviews.
   - **Development:**
     - Gears' routes, with uploads typed as Fixed and Ask send them: Alice adds a Review and
       Carol a Contract with its fields, but Carol can't add a Review;
     - lists per caller: Carol gets 404 for the review and 403 for deleting her own lease (no
       Delete);
     - Alice classifies the review into Legal, and then nobody below Builder can take it out
       (no Change in Legal), so the owner moves it back;
     - a page's saved query counts per caller;
     - the app's API agrees (200 for Alice, 404 and 403 for Carol);
     - a Worker scan types `/Reviews/annual.pdf` as a Review, which Alice sees and Carol doesn't.
   - **Testing:**
     - Bob sees HR's file but can't add one, while Alice (Finance only in Development) doesn't
       see it, by the routes, the app or the page;
     - Carol deletes a Contract there (no grants, so the role decides);
     - the owner sees every file.
   - **Not covered:** moving. Gears' file routes and the app's API have no move, so only
     automation moves files, and it isn't limited.

**Decided by the user, 2026-11-25:**
- **The app reads the grants from its Project Database:** Gears copies each environment's grants
  there when they change (as it does the vault), and the app works out the caller's access from
  their role and groups (question 1, not the proxy header).
- **Grants narrow roles,** as model access does (question 2, as recommended).
- **Every file type has a category** (question 3): a save refuses a file type left out. Reserved
  categories hold the system's own types: Unclassified, Data Sources, and others as needed. They
  can't be removed or renamed, but they can be given grants. Step 2 takes stock of which system
  file types there are.
- **Builders and up, service keys and automation aren't limited** (question 4, as recommended);
  a user key has its maker's role and groups.

**Questions as asked** (my recommendation first):
1. **How the app learns a caller's file access:** the proxy sends `X-Gears-File-Access`, the
   caller's permissions per category worked out by Gears (no copy to keep in step, a change takes
   effect at once); or Gears copies the grants into each environment's Project Database, as the
   vault is, and the app works them out.
2. **What a grant means:** like model access, grants narrow roles (a category with no grants
   works by roles alone; with grants, someone below Builder needs a grant to their role or a
   group, and their role still caps it, so a Viewer never adds); or grants add to roles.
3. **A file type in no category:** works by roles alone, like a category with no grants; or every
   file type must be in a category (a save refuses one left out).
4. **Who isn't limited:** Builders and up, service keys, and automation (pipelines, workflows and
   nodes run as the system), as for model access; or automation runs as the person or key that
   started it.

### S5: Metadata and links, in steps (drafted 2026-11-24)

What's there to build on:
- **The catalog's `FileLink`:** `LinkAsync`, `UnlinkAsync`, `LinksOfFileAsync` and
  `LinksOfRecordAsync` (S1), and the `Attached` and `Orphaned` statuses, which nothing sets yet.
- **File properties:** one file each (`PropertyModel.File`, `[DataType(DataType.Upload)]`, a
  JSON value with the file's id). The Form tab sets their storage (S3).
- **Model kinds:** Shape (no table), External Data Source models, and Embedded.
- **Records are written** by the app's REST API, the Studio's data pages, and Gears' models in
  pipelines and workflows. They're read by the Query Builder, which has joins (Query-Joins-Plan).

**Decided by the user, 2026-11-24 (all as recommended):**
- **Links are written in Ternary.Data, on every save.** As a data source saves or deletes a
  record, it writes and removes the links for its File properties, in the same database, so
  every writer is covered: the app, the Studio, the Worker, workflows, and a developer's own code.
- **A file type is a model with its own table,** keyed by the file's catalog id. Forms,
  validation, Converters and the Query Builder (with joins) work as for any model, and the file's
  `FileType` names it.
- **Links for many files.** A File property stays one file. A record's other files are links
  without a property (Link to record, and the record's Files component). There's no Files
  property.

Six steps, each with a review:
1. **Links from File properties, in Ternary.Data.**
   - On save (EF providers: before `SaveChanges`; LiteDB: its own save path), every record with
     File properties is compared with what it was. A file it now names is linked (record type,
     key, property), and one it no longer names is unlinked. A deleted record unlinks all of its.
   - **The statuses:** a file with a link is Attached, and one whose last link went is
     Orphaned, as the Database Storage page already shows them.
   - **Tests:** on every provider: insert, change, clear and delete, in batches too, and
     records whose File value doesn't name a file in the catalog.

   *Built 2026-11-24* (Ternary.Data Core and LiteDb):
   - **`FileLinks`** (`FileStorage/Catalog/FileLinks.cs`):
     - A record's File properties are its strings marked `[DataType(DataType.Upload)]`. A value
       names a file as JSON with an `id`, or by the id alone.
     - It works out what changed, and applies it through `FileCatalog.LinkAsync` and
       `UnlinkAsync`, which set Attached and Orphaned and write the `linked` and `unlinked`
       events.
     - The link is the record's class name, its id, and the property.
     - A value that names no file in the catalog is saved and links nothing. A failed link is
       logged, and never fails the save.
   - **EF providers** (SQLite, PostgreSQL, MySQL, SQL Server, MongoDB): `EFCoreDataSource`
     collects the changes before each `SaveChanges`, and applies them after.
     - A changed or deleted record is compared with its row as it is in the database
       (`GetDatabaseValues`), because an updated record is often detached: an API's copy, or a
       stub deleted by id.
     - A new record is linked once it has its key.
   - **LiteDB:** each insert, update, upsert and delete reads the stored record first, then links
     after the write. LiteDB's shared connection mode lets the file store open the same file.
   - **The file store** is the one in the data source's own database, opened on the data
     source's own settings. The factory gives it as `IFileLinking.LinksFileStore`, so a Database
     Data Source never links in the Project Database.
   - **Tests:** `FileProperties_LinkTheirFiles_AsRecordsAreSaved_ChangedAndDeleted` in the
     catalog suite, with a test model, `Claim`, that has two File properties. It covers:
     - an insert, by JSON and by id;
     - a change and a clear (Orphaned);
     - a detached update;
     - a batch of two records naming one file;
     - a delete by id and by record;
     - values that name no file.

     It passes on all six providers (34 in the catalog suite; 33 and 1 skipped on LiteDB and
     MongoDB). The providers' whole suites pass too; MongoDB's large-file memory test failed once
     under load, then passed on its own. Gears' Pipelines tests pass (222). The Gears server
     suite passed before the commit (88 passed, 3 skipped, 29 minutes).
   - **Committed 2026-11-24** (Ternary.Data.Core d3f838f, Ternary.Data.LiteDb 2b53a84, Ternary.Data 54769ff,
     and Gears).
2. **File types.**
   - **A File type model kind** in the Model Builder: a table, keyed by the file's id, with no
     routes of its own. A file type has a name and fields, and uses the Form tab.
   - **Unclassified** is the system file type, with no fields; it can't be removed.
   - **The catalog:** `FileRecord.FileType` names the model, and setting a type writes or
     moves the file's type record.
   - **The server:** set a file's type and fill in its fields (the Studio's Files page, for
     now; the File Explorer comes in S7).

   *Built 2026-11-24* (Gears, and Ternary.Data Core and LiteDb):
   - **Ternary.Data:**
     - **`[DbFileType]`** marks a record class as a file type.
     - **Its records are keyed by their files' ids,** so a key doesn't mean the record exists.
       EF's `Write` handles them as it does external records: an insert adds, an update updates,
       and an upsert looks first. LiteDB keeps a new one's key.
     - **Unclassified** is `DbFileTypeAttribute.Unclassified`: a file with no `FileType`.
     - **Changed from the plan:** it isn't a model. "It can't be removed" holds because there's
       nothing to remove.
   - **The Model Builder:**
     - `RecordModel.FileType` is read from and merged to the class's `[DbFileType]`; the code is
       the model's truth.
     - A **File type** switch for Project Database models.
   - **`Files/FileTypes.cs`:**
     - `GetAsync` gives a file's type and its record's fields.
     - `SetAsync` writes or changes the record in the type's table, keyed by the file. It removes
       the one in the file's old type, and names the type in the catalog
       (`SetFileTypeAsync`). Unclassified takes the type off.
     - It goes through the server's compiled models (`NodeHost` and `GearsModels`).
     - Routes: `GET` and `PUT …/files/{id}/type`. Viewers read; Editors and up classify
       (decision 10).
     - The files list returns each file's `fileType`.
   - **The Studio's Files page:**
     - each row shows its type, and a **Type** button opens `FileTypeModal`;
     - the modal picks Unclassified or a file type, and fills in its fields with an input per
       property type (text, number, yes/no, date, date and time, time).
   - **Found and fixed:** `GearsModels.Fetch` didn't return null for a missing record on EF
     providers. They throw `RecordNotFoundException`, and it caught only `KeyNotFoundException`.
   - **Tests:**
     - **Ternary.Data:** `FileTypeRecords_AreInsertedUnderTheirFilesKeys_AndUpdated`, with a
       test `Contract` file type: insert, update, upsert and delete under files' keys, passing on
       all six providers.
     - **Core:** `ModelMapperTests` (the marker round-trips, comes off, and compiles); 354
       passed.
     - **Server:** `FileTypeTests`:
       - a Contract file type, set with its fields;
       - the files list names it;
       - its fields changed;
       - refusals for no such type, a value that doesn't fit, a Viewer, and an unknown file;
       - Unclassified again, then classified again with empty fields.
     - Pipelines: 222 passed.
   - **Committed 2026-11-24** (Ternary.Data.Core c7ec20f, Ternary.Data.LiteDb 8afc804, Ternary.Data 9df6eb5,
     and Gears edacf1c), after the full server Integration suite passed (89 passed, 3 skipped, 30 minutes).
3. **The Organize nodes:** Set file type (with field values), Set metadata, Set tags, Link to
   record, Unlink, and **Match files**, which links files to records by a rule
   (`PRJ-{Number}_*.pdf` to Project.Number).

   *Built 2026-11-24* (Gears):
   - **Six nodes in a Files category** (`Pipelines/Standard/OrganizeNodes.cs`, Kind Core). Each
     has a **File** setting: the value holding the file's id. It's `file.id` from a File trigger
     by default, falling back to `record.id` from Record files.
     - **Set file type** (File type, Fields as `{{ }}` assignments). It goes through
       `FileTypes.ApplyAsync`, now shared by the server's service and the node, and writes
       `fileType` into the item.
     - **Set metadata** (key and value pairs; an empty value removes the key). It refuses
       Gears' own `gears.` and `source.` keys.
     - **Set tags** (Tags, and Change: Add, Remove or Replace). It writes `tags` into the item.
     - **Link to record** and **Unlink** (Model, Record as `{{ }}`, As). A link checks that the
       record is there when the models can be reached.
     - **Match files** (Name pattern, Model, As). `{Property}` takes a value from the name (`*`
       and `?` as in names, case aside), and the file is linked to every record that has those
       values. A file that doesn't fit, or names no record, leaves by **No match**. The matched
       ids go into the item's `matched`.
     - An Execute step changes nothing.
   - **They run** in the Worker (`GearsModels` and `IGearsStorages`) and in workflows on the
     server.
   - **Tests:**
     - `OrganizeNodeTests` (server, a workflow):
       - projects read from a CSV;
       - a file given a Contract type with its Counterparty from `{{ file.name }}`, plus
         metadata and tags (one from an expression);
       - Match files linking it to Project 1042 (Attached), and No match for another name;
       - Unlink (Orphaned), then Link to record (Attached);
       - refusals for a record that isn't there and a `source.` key.
     - Pipelines: Match files' patterns, and the standard-node list; 226 passed.
   - **Committed 2026-11-24** (Gears), after the full server Integration suite passed (90 passed, 3
     skipped, 30 minutes).
4. **The record's Files component:** a page component on a record that shows its files, by
   property and by link. It can upload and link a file, open it and unlink it. It comes with the
   app's REST API route for a record's files.

   *Built 2026-11-24* (Gears and Ternary.Data.Api):
   - **The server** (`EnvironmentCatalogs`):
     - `GET …/files/linked?model&record`: a record's files, with what each is linked as.
       Deleted files aren't listed. Anyone on the project.
     - `POST …/files/{id}/links` (model, record, property) and `DELETE …/files/{id}/links`.
       Editors and up; a link that isn't there is 404.
   - **The app's REST API** (`DynamicController`): the same as `GET files/linked/{recordType}/{recordKey}`,
     `POST files/{key}/links` (`FileLinkRequest`) and `DELETE files/{key}/links`.
   - **The Record files component** (`recordFiles`, in Forms):
     - **Its settings:** Model, Record (`{{ }}`, the record's id), Title, Link as, Storage, Add
       files and Unlink.
     - **What it does:** it lists the record's files, each opening its file. Add uploads to its
       storage and links the file as Link as; when Link as is set, only files linked so are shown.
     - **What it can unlink:** only plain links (none, or Link as). A File property's file comes
       off by changing the property.
     - **Its events, method and state:** events Add and Unlink; the method Refresh; state `files`
       and `count`.
     - **On the Page Builder's canvas** it shows sample rows, with nothing to add or unlink.
     - `RecordFilesView.vue`; the kitchen sink's catalog and the density and canvas screenshot
       baselines were updated for it (52 Playwright tests pass).
   - **Tests:**
     - `RecordFilesTests` (server): links as Drawing and plain, listed with what they're
       linked as, a deleted file left out, unlinked (Orphaned), and refusals.
     - `AppStorageTests` now covers the app's routes.
     - Core: 354 passed.
   - **Committed 2026-11-24** (Ternary.Data.Api af70c37, Ternary.Data 425b68f, and Gears). The full server
     suite gave 89 passed, plus two failures: the page builder test's list of component types (now with
     recordFiles), and a review test that passed when run again (load). Both passed on their own.
5. **Files in the Query Builder:** the catalog as a read-only **Files** model, with joins to
   file types (by id) and to linked records (through `FileLink`): "Contracts expiring this
   quarter".

   **Decided by the user, 2026-11-24 (as recommended): map the catalog into the models.** The
   catalog's tables are in the file store's data source, and the Query Builder joins only within
   one data source. So the project's models' data source also maps the catalog's `FileRecord` and
   `FileLink` tables: read-only, in the same database. The Query Builder's SQL joins then work as
   they are. MongoDB and LiteDB join in memory, as they do now.

   *Built 2026-11-24* (Gears and Ternary.Data Core):
   - **No EF mapping was needed.** A query's sources only describe tables, and the query runs on
     the Project Database's connection, where the catalog's tables are. So the catalog is mapped
     as query sources (`QuerySchema`):
     - **Files**: `FileRecord` in the `storage` schema on PostgreSQL and SQL Server, with Id,
       FileName, MimeType, Size, FileType, Storage, Path, Hash, UploadedAt, UploadedBy and
       DeletedAt. Read-only, as a query is.
     - **A file type's File** (one): its record's file, on Id = Id.
     - **Every model's Files** (many): through `FileLink`, as a many-to-many's join table, on the
       record's id and the file's id.
     - **Files' joins:** one for each file type, named for it.
     - A name a model already uses is left to it, and datasets don't get Files (`Build`'s new
       `catalog` switch).
     - `QueryService` expands relationship joins from the schema it built, so the catalog's
       joins expand like the models' own.
   - **Changed from the decision:** `FileLink.RecordKey` is text, and a record's `Id` isn't
     always stored as text. It's bytes on SQLite and an ObjectId on MongoDB, so SQL can't compare
     the two. Ternary.Data's `FileLink` gains **`RecordId`**: the record's key as a `Key` when it
     is one, stored as ids are, and set by `LinkAsync`. Queries join on it. Links made before it
     aren't joined until they're made again.
   - **Tests:**
     - `FileQueryTests` (server, SQLite): the schema offers Files and its joins; Contract with its
       File's name and type; each project's files, with one that has none kept; Files with its
       Contract's fields, the data source's CSV among them.
     - `QueryJoinTests` now expect Files among a model's relations.
     - The catalog suite checks `RecordId` (set for a model's record, null for a key that isn't a
       Key), and passes on all six providers.
   - **Not yet tested:** Files queries on PostgreSQL, SQL Server, MySQL, MongoDB and LiteDB. The
     exit test (step 6) runs one on PostgreSQL.
   - **Committed 2026-11-24** (Ternary.Data.Core 845f0cf, Ternary.Data 7bbacf3, and Gears), after the full
     server Integration suite passed with step 6 (94 passed, 4 skipped, 31 minutes).
6. **The exit test:** a File property's files are Attached and Orphaned by every route; a
   Contract file type is set and filled in; Match files links scans to Projects; a page shows a
   Project's files; and a query finds expiring Contracts with their Projects.

   *Built 2026-11-24* (Gears, and Ternary.Data LiteDb, Query and Core tests): `MetadataExitTests`, on SQLite, LiteDB and PostgreSQL (`GEARS_TEST_PGSQL`; run on
   a throwaway container on 55434, removed after).
   - **What it does:**
     - projects are read from a CSV;
     - a File property set by a workflow's Import makes its file Attached, and cleared, Orphaned;
     - two Contracts are given their Counterparty and Expires;
     - Match files (`PRJ-{Number}_*`) links three files to their projects;
     - each project's files are what the Record files component reads;
     - a query (ProjectRecord › Files › Contract, Expires before 2027) finds
       `1042|Acme|PRJ-1042_lease.pdf`.
   - **Its routes:** the File property is written through the server's models (a workflow). The
     app's API and the Worker save through the same Ternary.Data path (step 1's tests, on every
     provider).
   - **Bugs found on LiteDB, both there before S5, and fixed in Ternary.Data:**
     - **A streamed upload to App files failed** (500). LiteDB's file store read the request body
       synchronously, which ASP.NET refuses. `LiteDbFileStore.WriteContentAsync` now spools
       content that can't seek to a temporary file first. The catalog suite's
       `Upload_ReadsARequestsBody_Asynchronously` (a body that refuses synchronous reads) passes
       on all six providers.
     - **A Date property was kept as a document,** because LiteDB has no `DateOnly`, so it
       couldn't be filtered or sorted. The LiteDB mapper now keeps `DateOnly` as its midnight
       (local, as LiteDB reads dates back) and `TimeOnly` as ticks. Documents already kept still
       read. The in-memory query compares a date and time with a date by its date
       (`QuerySummarizer.Compare`).
   - **Also:** `DatabaseDataSourceTests` now expects Files among the Project Database's query
     sources.
   - **Tests:**
     - `MetadataExitTests`: 3 passed.
     - Ternary.Data: Query 74, LiteDB 149 (21 skipped), and the catalog suite on all six
       providers.
     - Gears' LiteDB query tests pass.
   - **Committed 2026-11-24** (Ternary.Data.LiteDb e796b56, Ternary.Data 7bbacf3, and Gears), after the
     full server Integration suite passed (94 passed, 4 skipped, 31 minutes). **S5 is complete.**

### S4: Scans, in steps (drafted 2026-11-24)

What's there to build on:
- **S1:** `StorageChanges.WalkAsync` and `Compare` (against `KnownEntry`s). The catalog's
  `ExternalId`, `Path`, `ETag`, `ExternalModifiedAt`, `LastSeenAt`, `StorageStatus.Missing`, and
  the `FileEvent` table, written by every catalog change.
- **S3:** `.gears/storage.json` with `scan` kept as written; each environment's location in the
  Vault; `EnvironmentCatalogs` on the server and `GearsStorage` in the app.
- **Automation:**
  - pipelines run in the Worker, and workflows on the server;
  - the Schedule trigger fires both from the server;
  - `AutomationEvents` starts workflows from File arrived (Studio and data source uploads only)
    and Record changed;
  - the Worker never calls the server: the server reads the environment's database (runs,
    heartbeats) and sends the Worker commands.

**Decided by the user, 2026-11-24 (all as recommended):**
- **The Index is a pipeline in the Worker.** It sends one item per changed file, so a first scan
  can be resumed and each file retried. A Path storage must be reachable from the Worker's
  machine.
- **`FileEvent` rows are the outbox for File events.** The server reads them, and the Worker
  still never calls the server.
- **Read properties covers everything listed:**
  - a hash;
  - EXIF (MetadataExtractor, Apache-2.0);
  - PDF information (PdfPig, Apache-2.0);
  - Office core properties, read from the file's zip.
- **The schedule lives in the Index pipeline's Schedule trigger,** and `storage.json` keeps only
  the scan filters.

Five steps, each with a review:
1. **The scan in Ternary.Data.**
   - **`IFileCatalog`** gains:
     - `KnownAsync(storage)`: the catalog's entries for a storage, as `KnownEntry`s;
     - `RecordAsync(storage, change)`, which applies one change:
       - **Added** makes the record, with `ExternalId`, `Path`, size, ETag, times and
         `LastSeenAt`, its folders, and the `found` event;
       - **Changed** updates them, with the `changed outside` event;
       - **Removed** marks it Missing, with the `missing` event;
       - a Missing entry that's seen again comes back, with `returned`.
   - **A scan's state per storage** (a `StorageScan` record): when it started and finished, its
     counts, and a change feed's token (unused until S10).
   - **Safety:** Removed is only worked out after a whole walk. A walk that fails part way marks
     nothing Missing.
   - **Reads of a Missing file** answer "missing" (410), not a storage error.
   - **Tests:** the catalog contract on every provider, against a temp folder and the in-memory
     storage.

   *Built 2026-11-24* (Ternary.Data Core and Api, and Gears):
   - **`ScanAsync`** walks the whole storage and compares it with the catalog.
     - **It records the folders itself**, on one thread and in walk order, so a file's folder is
       always there before the file. Pipeline items can then be recorded in any order.
     - **It returns only the files' changes,** for `RecordAsync`.
     - **Missing records are left out of the comparison,** so a file that comes back shows as
       Added. `RecordAsync` matches it by storage and `ExternalId` and brings it back.
     - **A scan of one folder** (`ScanOptions.Folder`, with or without subfolders) leaves the
       rest of the storage alone.
     - **The Database can't be scanned:** that's `StorageNotSupportedException`.
   - **`RecordAsync`** is safe to repeat: a retried item adds no second event. Its events:
     - `found` for a new file;
     - `modified` for changed content;
     - `missing` for a gone file;
     - `returned` for a Missing file that's back.
   - **`ScanOptions.Include`** filters only new and changed entries, and a folder it leaves out
     leaves out its contents. A file the catalog has is marked Missing when it's gone, whatever the
     filter says.
   - **Source metadata:**
     - it's `source.*` (`FileCatalog.SourcePrefix`): the storage's properties, such as Path's
       `hidden`, plus `ScanDetails.Source`;
     - each record replaces it, and people's own keys are kept;
     - `ScanDetails` also carries a hash (used where the storage has none) and a MIME type.
   - **`StorageScan`:** one row per storage, with its counts, `Error`, `LastFinishedAt`, and a
     change feed's `Token`. `ScanStateAsync` reads it. A walk that fails part way keeps why and
     marks nothing Missing.
   - **Reading a Missing file** is still tried, in case it's back. If it's still gone, that's
     `FileMissingException`, which is 410:
     - in Ternary.Data.Api;
     - in Gears, as the new `GearsError.Gone`.
   - **Changed from the plan:** `LastSeenAt` moves only when a record changes. Touching every row
     on every scan would be 100k writes an hour for a large share. `StorageScan.LastFinishedAt` is
     "seen as of".
   - **Tests:** seven scan tests in `FileCatalogTestsBase`, plus `StorageScan` in the upgrade
     test:
     - things found outside Gears, folders first;
     - changes, Missing, and coming back;
     - source metadata;
     - filters;
     - one folder;
     - a walk that fails part way, through a storage that fails on one folder;
     - the Database refused.

     The suite passes on every provider (net10.0; SQLite on net9.0 too):

     | Provider | Passed | Skipped |
     |---|---|---|
     | SQLite | 30 | 0 |
     | PostgreSQL | 30 | 0 |
     | MySQL | 30 | 0 |
     | SQL Server | 30 | 0 |
     | LiteDB | 29 | 1 (the relational upgrade test) |
     | MongoDB | 29 | 1 (the relational upgrade test) |
   - **Committed 2026-11-24** (Ternary.Data.Core b94991a, Ternary.Data.Api ca47768, Ternary.Data
     f904950, and Gears), after the full server Integration suite passed (84 passed, 3 skipped,
     28 minutes).
2. **The nodes:** a Storage category.
   - **Scan storage** (storage, folder, subfolders). It walks the storage, compares the walk with
     the catalog, and sends on an item per change: `file` (storage, id, path, name, size, times,
     ETag) and `change`. It honours the storage's `scan` filters: folders, name patterns, skip
     hidden and temporary files.
   - **Read properties** (which to read). It writes `source.*` metadata into the item, and the
     catalog keeps it apart from the Builder's:
     - a hash, when the storage has none;
     - EXIF for images;
     - PDF document information;
     - Office document properties.
   - **Record files:** applies each item's change to the catalog (step 1), with its `source.*`.
   - They run in pipelines (the Worker) and workflows (the server).
   - **Tests:** unit tests on each node, and a pipeline run on a temp folder.

   *Built 2026-11-24* (Gears and Ternary.Data Core):
   - **Three nodes, in a Storage category** (`Pipelines/Standard/StorageNodes.cs`, Kind Core):
     - **Scan storage** (Storage, Folder as a path, Subfolders, Use the storage's filters). It
       sends each file's change out of a **Files** output. The item it was given leaves by
       Success, with the counts in its `scan` and its message.
     - **Read properties** (Hash, EXIF, PDF, Office, Largest file in MB, 200 by default). It reads
       the content once, to a temporary file when there's something to parse. It writes the
       item's `source` (`exif.model`, `pdf.title`, `office.creator`…) and `hash`. A gone file goes
       on untouched; a file whose properties can't be read goes on with its hash, and the message
       says why.
     - **Record files** (no settings). It applies the change through `RecordAsync`, with the
       item's `source` and `hash`, by `pipeline:{name}`, and writes the item's `record` (id, name,
       path, missing).
   - **The item's state** (`StorageItems`): `storage`, `change` (added, changed, removed), and
     `file`: the storage entry, with its id, path, name, size, times, ETag, hash and the storage's
     properties.
   - **The scan filters** (`Files/StorageScanFilters.cs`): `storage.json`'s `scan`, read as:
     - `folders`, with the folders on the way to them taken in, but not their files;
     - `include` name patterns, for files only;
     - `exclude` name patterns, for files and folders;
     - `skipHidden` and `skipTemporary`, both on by default. Temporary covers `~$*`, `*.tmp`,
       partial downloads, `Thumbs.db`, `.DS_Store` and the like.
     Step 4's form writes them.
   - **Properties** (`Files/FileProperties.cs`):
     - EXIF with MetadataExtractor 2.9.3: camera, when it was taken, exposure, lens, size and GPS;
     - PDF information with PdfPig 0.1.16: title, author, subject, keywords, creator, producer,
       dates, pages, version, and whether it's encrypted;
     - Office core and app properties from the zip, with each part capped at 1 MB and no DTDs;
     - values cut at 1,000 characters.
   - **Where the catalog comes from** (`IGearsStorages`):
     - **The Worker:** `DefinedStorages`. Its build now copies `.gears/storage.json` beside it
       (the template's targets, and the generated Worker's). Each location comes from its Vault,
       and the kinds from its integrations.
     - **The server:** `EnvironmentCatalogs`, for workflows and Execute step. A dry run opens
       nothing for writing.
     - A storage that isn't there, or has no location, fails the item and says why.
   - **Execute step:** Scan storage uses Ternary.Data's new `ScanOptions.Preview`, which compares
     without recording anything (no folders, events or scan state), and sends on the first 20
     changes. Record files records nothing.
   - **The Studio:** a `storage` pick (`SettingPicks.Storage`), with Development's storages in
     the inspector, connected ones first.
   - **Tests** (`StorageNodeTests`, 5):
     - the filters;
     - the property reader, on a generated EXIF JPEG, a PdfPig-made PDF and a `.docx` zip;
     - an index pipeline on a temp folder and SQLite, through `DefinedStorages`: new files with
       their `source.*`, then a change (people's metadata kept) and a removal, then nothing;
     - Execute step;
     - missing storages and locations, and one folder's scan.

     Ternary.Data adds `Scan_Preview_FindsWhatAScanWould_AndRecordsNothing` (SQLite and LiteDB
     run).
   - **Unit runs:**
     - Core: 353 passed;
     - Pipelines: 221 passed. The standard-node list test gained the three new nodes.
     - Server: 31 passed, against a repacked feed; its Worker builds take the new template.
   - **Committed 2026-11-24** (Ternary.Data.Core f31742c, Ternary.Data 3ced4d1, and Gears), after the full
     server Integration suite passed (84 passed, 3 skipped, 28 minutes).
3. **File events:** File arrived, File changed and File missing.
   - **The catalog's `FileEvent` rows are the outbox.** The server reads each running
     environment's new events, and starts the workflows whose triggers match. So uploads, app
     uploads and scans in the Worker all raise events the same way.
   - **File arrived** gains Storage and Folder filters, beside its name and data source. **File
     changed** and **File missing** are new, with the same filters.
   - **Tests:** server tests for each trigger, by each route.

   **Decided by the user, 2026-11-24 (all as recommended):**
   - **A Pending flag** on the catalog's events: no cursor, and no clock to agree on.
   - **Every upload goes through the outbox**, the Studio's and data sources' too. The server reads
     at once after its own.
   - **File changed is for content changes:** replaced, or modified outside Gears. Renames, moves,
     tags and metadata don't start it.

   *Built 2026-11-24* (Gears and Ternary.Data Core):
   - **Ternary.Data:**
     - `FileEvent.Pending` (indexed, nullable) is `true` for a file's uploaded, found, returned,
       replaced, modified and missing events, written by the catalog's `Raise`. Folders' events
       aren't pending. Older rows are null, so they're never raised.
     - `IFileCatalog.PendingEventsAsync(max)` gives the oldest first, each with its file as it is
       now (null once purged). `MarkRaisedAsync(ids)` clears them.
   - **The outbox** (`Automation/FileEventOutbox.cs`):
     - It drains every environment's catalog: Development, and every built one. It uses
       `EnvironmentCatalogs.Records`, which opens no storage, and takes 100 events at a time.
     - Each event goes to `AutomationEvents.FileEventAsync`, and then it's marked raised: at least
       once.
     - One drain runs at a time. The server's `FileEventService` drains every 5 seconds, and at
       once when an upload `Nudge`s it.
   - **Uploads:**
     - The Studio's upload endpoints (in one request, or in parts) nudge the outbox, instead of
       raising File arrived themselves.
     - A data source's upload now goes through the catalog (`ProjectFiles.Upload` with `arrives`),
       so it writes its event. Moving older files into the file store doesn't.
     - The app's API and the Worker's scans are picked up at the next drain.
   - **The triggers** (`TriggerNodes.cs`) share `FileEventSettings`:
     - File name, Data source, Storage (App files for the Project Database's own), and Folder
       (with the folders in it);
     - **File arrived** (uploaded, found, returned), and the new **File changed** (replaced,
       modified) and **File missing** (missing).
     - Their item's `file` has id, name, size, storage, path, dataSource, `event` (the catalog's
       action), `by` (a user's email, or `pipeline:{name}`), and at. `uploadedBy` is kept, the same
       as `by`.
   - **Tests:**
     - **Ternary.Data:** `Outbox_HoldsAFilesArrivalsChangesAndMissing_UntilTheyreRaised`.
     - **Server** (`EventTriggerTests`): an upload through the Studio and one for a data source
       start File arrived with `storage = App files`. Then a scan workflow on the server, on a
       temp Path storage, starts:
       - File arrived, filtered to `/Inbox`, by `pipeline:index`;
       - File changed, when the content changes;
       - File missing (`*.pdf`), when it's deleted.

       Each starts once; nothing that doesn't match starts. A unit test covers the matching and
       the actions' kinds.
     - Ternary.Data passes on SQLite and LiteDB; the event trigger tests pass (7).
   - **Fixed after the first full run** (4 failed: a recreate couldn't delete a SQLite
     database). The outbox's reads every 5 seconds kept the file open through SQLite's pooled
     connections. Now:
     - it skips a project whose lock is taken (`BuildQueue.IsBusy`: a build, a recreate, a commit);
     - it lets go of a SQLite file after each drain (`SqlitePools.Release`).
   - **Committed 2026-11-24** (Ternary.Data.Core 6ed2c30, Ternary.Data 7a4c63a, and Gears), after the full
     server Integration suite passed (87 passed, 3 skipped, 28 minutes).
4. **The Index pipeline and the Studio.**
   - **Adding a connected storage** writes `.gears/pipelines/index-<name>.json`:
     - Schedule (hourly) and Manual triggers;
     - Scan storage, then Read properties, then Record files.
     The Builder can change it like any pipeline. Removing the storage leaves it, and the Studio
     says so.
   - **The Storages page** shows each environment's last scan and its counts, and has **Scan
     now**. The storage's form gains the scan filters.
   - **The Database Storage page** shows Missing, and filters by it.

   *Built 2026-11-24* (Gears):
   - **Adding a connected storage** writes `.gears/pipelines/index-{name}.json`
     (`Files/IndexPipelines.cs`, name in lower case) in the same commit, and puts it in the
     System group (`AutomationGroups.AddToSystem`). The commit message lists it.
     - Its nodes: `hourly` (Schedule, every hour), `scan-now` (Manual), `scan`, `read` and
       `record`.
     - A managed storage gets none. A storage added again keeps an Index pipeline that's still
       there.
     - Removing the storage leaves it, and the Studio's confirmation says so.
     - Like any pipeline, it reaches an environment's Worker with a build.
   - **Scans on the Storages page** (`Files/StorageScans.cs`):
     - `GET …/environments/{kind}/storages/scans` gives each connected storage its pipeline (its
       Index pipeline by name, otherwise any pipeline with a Scan storage node for it and a Manual
       trigger), its last scan (started, finished, `lastFinishedAt`, the counts, the error), or
       why it can't be read here.
     - The page's **Last scan** column shows it: running, when it finished with seen, new,
       changed and gone, or the failure.
     - **Scan now** (`POST …/storages/{name}/scan`, Builders) starts the pipeline at its Manual
       trigger in the environment's running Worker, and records the run ("Scan now").
   - **The scan filters** are in the storage form, for connected storages only: Only these
     folders, Only files named, Leave out, and Leave out hidden and temporary files. They're
     checked on save (`StorageScanFilters.Read`), and a change gets a commit line ("Share's scan
     filters").
   - **The Files page** has a **Missing** tab, with a note, and marks Missing files in its rows.
   - **Tests:**
     - `StorageScanTests` (server):
       - the Index pipeline added with the storage, checking clean, in System;
       - none for a managed storage;
       - filters kept, and bad ones refused;
       - scans unavailable without a location;
       - a scan (in a workflow) showing its counts with the filters applied;
       - Scan now refused for a Viewer, failing without a running Worker, and Conflict for a
         storage with no Index pipeline;
       - the pipeline kept after the storage is removed.
     - A unit test checks the template's pipeline and its hourly schedule. Pipelines: 222
       passed.
   - **Committed 2026-11-24** (Gears), after the full server Integration suite passed with it (87 passed,
     3 skipped, 28 minutes).
5. **The exit test:** connected Path and S3 storages.
   - Files are added, changed and removed outside Gears.
   - The Index pipeline finds them: new records with `source.*`, changes, and Missing.
   - A file that comes back is no longer Missing.
   - A workflow on each of the three triggers starts once per event.

   *Built 2026-11-24* (Gears): `ScanExitTests`, on SQLite.
   - **The setup:** a connected, read-only Path storage on a temp folder, and a connected S3
     storage on a RustFS bucket, each with its Index pipeline. Workflows on File arrived (one for
     each storage, the bucket's filtered to `/reports`), File changed and File missing.
   - **First scan:** PDFs and text files are put there outside Gears. The Worker is started
     (built with both Index pipelines), and **Scan now** runs each pipeline to the end. They're
     recorded with their paths and `source.pdf.title` and `source.pdf.author`. The Storages
     page's scans count 2 new in each, and File arrived starts 2 and 1 runs.
   - **Changes:** a file in each storage is changed, and one in each is removed. The next scans
     record the new sizes and mark the removed ones Missing. File changed and File missing start
     2 runs each.
   - **Coming back:** the removed PDF is put back in the folder. After the next scan it's no
     longer Missing, and it arrives again.
   - **Once each:** after the outbox has had time, every workflow has started exactly once per
     event (3, 1, 2, 2).
   - **For it,** the files API now returns each file's `source` (its `source.*` metadata,
     without the prefix) and `path`, read-only; a later File Explorer can show them.
   - Passed in 1 minute 49 seconds.
   - **Committed 2026-11-24** (Gears), after the full server Integration suite passed (88 passed, 3
     skipped, 30 minutes). **S4 is complete.**

### S3: Connected storage in Gears, in steps (drafted 2026-11-23)

What's there to build on:
- **S2:**
  - `IntegrationRegistry` makes an `IStorageProvider` from a storage kind, its settings and a
    credential;
  - `PathStorageCapability` is built in, and S3's capability is shipped;
  - credentials are Vault secrets of a shape;
  - the Studio has a Credential picker and an Option picker (the S3 bucket list).
- **S1:** `FileCatalog` runs over any storage provider, with upload sessions, ranges and the rules
  hook (`FileRules.ReadOnly`).
- **Today's files:**
  - **The Studio:** the Database Storage page and `ProjectFiles` take whole uploads of up to
    100 MB as `byte[]`.
  - **The app:** File properties upload through `DynamicController`'s `files` routes
    (Ternary.Data.Api) to the provider's own file store, also whole.
- **Database Data Sources** are the pattern for per-environment settings. `.gears/datasources.json`
  names a Vault secret, and each environment's value for it is set in its own Vault.
- **The app's API project** references Ternary.Data.Api and its own generated vault, but not
  Ternary.Gears.Core. Node projects and the integration SDK need Core.

Four steps, each with a review:
1. **`.gears/storage.json` and storages on the server.**
   - **`StorageDefinitions`** (Core) reads and writes `.gears/storage.json`. Each storage has:
     - its name and kind (`Path`, `s3`, or an integration's storage kind);
     - managed or connected, and read-only;
     - its upload limit;
     - its credential's name;
     - `scan` and `rules`, kept as written. S4 uses the scan settings and S6 the rules.
   - **Each environment's location:** one Vault secret per storage, `Storage.<name>`. It holds the
     kind's settings as JSON with `"$storage"`, as a credential holds its fields with `"$shape"`.
     For example, Path's root folder, or S3's bucket and prefix.
   - **`ProjectStorages`** (server):
     - lists the storages, with each environment's location set or not;
     - saves a definition, and an environment's location, checked against the kind's settings;
     - **Test** opens the provider and lists its top level on the server (a Path storage must
       be reachable from the server);
     - **Create**, for a managed storage, makes the folder or bucket.
   - **The endpoints:** `…/storages`, plus `…/environments/{env}/storages/{name}`, `/location`,
     `/test` and `/create`.
   - **Promotion:** `storage.json` promotes with the rest of `.gears/`. A location is a Vault
     secret: its name and description promote, and its value is set in each environment.
   - **Tests:** Core unit tests for the file and validation; server tests for the endpoints on
     Path, including a refused location and a read-only storage.

   *Built 2026-11-23, awaiting review* (Gears, uncommitted):
   - **The SDK:**
     - `IStorageCapability.CanCreate` and `CreateLocationAsync`, as default members, so
       existing kinds still compile. Path makes its folder (full paths only), and S3 makes its
       bucket.
     - `StorageKindInfo.Creatable`.
     - `IntegrationRegistry.TestStorageAsync`, which lists the top 100 entries and reports a
       failure as a message, and `CreateLocationAsync`.
     - The Worker's `test-storage` and `create-storage` commands. The template's `GearsWorker.cs`
       now passes any command `IntegrationCommands.Handles` to it, so later commands need no
       template change.
   - **`StorageDefinitions`** (`Files/`):
     - `StorageDefinition` and `StorageFile`;
     - `Problems`: the name is 1–50 letters, digits, dashes and underscores, starting with a
       letter; the kind must be known; a kind that signs in needs a credential; a managed storage
       can't be read-only; the upload limit is at least 1 MB;
     - `Describe`, for commit messages;
     - the location's Vault value (`Storage.{name}`, `"$storage"`), and `CheckLocation`, which
       checks the kind's fields (unknown, required, type and choice) and fills in the defaults.
   - **`ProjectStorages`** and `StorageEndpoints`, as listed above. A save commits to Development
     without a build, and Development stays applied.
   - *Changed while building:* a storage's **name and kind can't change** once it's added,
     because its files will be recorded under its name. Removing a storage leaves its
     locations in the Vaults.
   - **Tests:**
     - `StorageDefinitionsTests` (Core, 6 tests) covers the checks, the file, commit lines,
       locations, and Path's Test and Create through the registry and the Worker's commands.
     - Server `StorageTests` covers the endpoints on Path in a temp folder: add, refusals and
       roles, the location, then Test, Create and Test again; connected and read-only; Testing
       without it; and remove.
     - Core passes (360), apart from the known `WorkspacePackagesTests` failure while
       `GEARS_PACKAGE_FEED` is set. Server `CredentialTests` and `VaultTests` pass.
   - **Not covered:** S3's Create runs only in S3 step 4, the exit test on RustFS. A project's
     own kind through the Worker is covered by the commands' unit test, not end to end.
2. **The Studio's Storage pages.**
   - **A Storage section:**
     - "App files" (today's Database Storage page) is the first drive;
     - then each storage, with its kind, managed or connected, read-only, and whether this
       environment's location is set.
   - **Add a storage:**
     - pick a kind from Gears' own and the integrations' storage kinds;
     - the kind's location form (the bucket through the Option picker, which also gives that
       picker its first real use);
     - a credential of the kind's shapes;
     - managed or connected, read-only, and the upload limit;
     - Test, and Create for a managed storage.
   - **A storage's page** shows its definition, and each environment's location with Test.
     Files come in S7's explorer: until then it says so.
   - **Checks:** the type check, and a Playwright check on my own server (a Path storage added
     and tested, an S3 one shown with its bucket picker).

   *Built 2026-11-23, awaiting review* (Gears, uncommitted):
   - **The page:** File Storage › **Storages** (`StoragesPanel.vue`), first in its group, for
     the environment in the top bar.
     - "App files" comes first, linking to Files and Usage.
     - Then each storage: managed or connected, read-only, its credential and upload limit, its
       kind (with its integration, or a warning when the environment doesn't know it), and
       whether its location is set here, with a warning that counts the ones that aren't.
     - Test is on the row once the location is set.
   - **`StorageModal.vue`:** the definition, in Development only (other environments say they
     get storages by promotion).
     - Pick the kind, then the name; neither can change once saved.
     - Managed or connected, and read-only only when connected.
     - The upload limit.
     - A credential of the kind's shape from the vault, with **New**, which opens the
       credential form.
     - Adding a storage opens its location next.
   - **`StorageLocationModal.vue`:** the kind's settings for this environment.
     - Switches, choices and numbers.
     - The **Option picker** for a bucket, reading with the storage's credential. It now takes
       an environment; Development stays the default for node settings.
     - Save, **Save and test**, and **Save and create** (only for a managed storage of a kind
       that can make its locations).
   - *Changed:* there's no separate page for each storage. The list is per environment, as the
     Vault is, and the location form is opened from the row.
   - **Checks:**
     - The type check passes.
     - A Playwright check on my own server (port 5185, a throwaway data folder) passed:
       - the empty page with App files;
       - a managed Path storage added (read-only disabled while it's managed), its location
         opening next, Save and create making the folder, Save and test reaching it, and Test
         on the row;
       - an S3 storage added as connected and read-only, its credential picked from the
         vault's S3 credentials, and its location form offering the bucket picker but not
         Create.
     - Step 1 was committed after the full server Integration suite passed (50 passed, 3
       skipped, 20 minutes).
   - **Not covered:** the bucket picker listing real buckets. The check's S3 address doesn't
     answer; RustFS comes in step 4.
3. **Files go to storages.** *Split 2026-11-23 into 3a and 3b, each with a review* (decision
   4 below).

   Found when starting it: pages' File inputs don't use the app's API. They upload and
   download through the Gears server (`ProjectFiles`, the `…/files` endpoints), which opens the
   Project Database's file store directly, as page data goes through the server. The app's own
   REST API (`DynamicController`'s `files` routes) is a second path to the same store.
   - **3a, the server:**
     - `ProjectFiles` moves onto the `FileCatalog`, with the environment's storages: the
       definitions at its commit, opened from its Vault through the server's registry (Gears'
       own and shipped kinds). Read-only storages refuse writes.
     - Uploads stream (no `byte[]`), with **upload sessions** (start, send a part, what's
       received, finish, cancel) for large files. Downloads go through the catalog with ranges,
       from whichever storage holds the file.
     - **A File property's storage** is set on its Form tab (`model-forms.json`), and the
       largest size can go past 100 MB with one.
     - The page runtime's File inputs upload to their property's storage, in parts when large.
     - The Files page shows each file's storage.
   - *3a built 2026-11-23, awaiting review* (Gears, uncommitted):
     - **`EnvironmentCatalogs`** (Core `Files/`) opens each environment's `FileCatalog`:
       - App files;
       - each storage in `storage.json` at its commit, from its Vault location through the
         server's registry;
       - `FileRules.ReadOnly` for read-only ones.

       A storage the server can't open is listed with why: no location yet, or a project's
       own kind, which "runs in the app".
     - **The `…/files` endpoints** go through it:
       - streamed uploads with `?storage=`, the request limit being the storage's (or App
         files' 100 MB);
       - **upload sessions** (`POST /uploads`, `PUT /uploads/{id}?offset=`, `GET`,
         `POST …/finish`, `DELETE`);
       - `/content` with a `Range` header (206 and `Content-Range`);
       - delete, restore, tags and purge, which reaches the storage's content.
     - Catalog errors become Gears errors: a refusal is 403 or 409, a missing file 404, the
       rest 400.
     - **`StoredFileInfo.Storage`**, so the Files page says "in Archive".
     - **A File property's storage:**
       - `PropertyForm.Storage` (`model-forms.json`); the Model Builder's Form tab picks it from
         Development's storages;
       - its largest size goes past 100 MB only with a storage;
       - the fileInput component's `storage` prop, set by forms Gears makes (`ModelForms`,
         `formFields.ts`);
       - the page runtime uploads to it;
       - `fileProblem` limits App files to 100 MB and a storage only to the property's size.
     - **`api.uploadFile`** sends files up to 16 MB in one request and larger ones in 8 MB
       parts (or the storage's minimum), cancelling the session when a part fails.
     - **App files take 100 MB a file by either route.** A larger upload in parts to App files
       is refused, and says to keep the file in a storage.
     - *Fixed along the way:* a database recreate rewrote App files' records with their old
       content's `ExternalId`, so the catalog couldn't read them back. It's now cleared. A
       storage's file keeps its record across a recreate (with a new id, as App files get),
       and its content stays where it is.
     - **Tests:**
       - Core: `ModelMapperTests` covers the storage name and size rules, and
         `ModelFormsTests` the fileInput's `storage`. The kitchen sink catalog fixture was
         regenerated. Core passes (360), apart from the known feed-only failure.
       - Server `StorageFilesTests` on Path folders:
         - one-request uploads to a storage, with whole and ranged downloads;
         - uploads in parts, to a storage and to App files: resends skipped, a gap refused,
           finishing early refused, a cancel;
         - refusals: over the storage's or App files' limit, read-only (403), no location, an
           unknown storage, a viewer;
         - tags, delete, restore and purge reaching the folder;
         - a recreate keeping both kinds of file.
       - `FileStorageTests`, `StorageTests` and `PageFileTests` still pass.
     - **UI check** on my own server: the Form tab's Storage picker lists Archive; a 20 MB file
       on the Files page went as three 8 MB parts and a finish, and is listed whole; a
       storage's file shows "in Archive".
     - **Not covered:** a page's File input uploading to its storage in the browser. The
       runtime passes the property's storage to `api.uploadFile`, which the Files page check
       exercised, but no page was driven.
   - *3a committed 2026-11-23* (Gears 3fd66cb), after the full server Integration suite passed (51
     passed, 3 skipped).
   - *3b committed 2026-11-23* (Ternary.Data.Api 55bf35e, Ternary.Data 90c6497, and Gears), after
     the full server Integration suite passed (52 passed, 3 skipped):
     - **Ternary.Data.Api:**
       - `DynamicController`'s `files` routes go through an `IFileCatalog`: the one the app
         registers, or else `FileCatalog.For` the interface's provider, so apps without Gears
         behave as before;
       - uploads stream and take `?storage=`;
       - downloads answer a `Range` header with 206;
       - delete is delete then purge, the content going from its storage;
       - the upload-session routes (`files/uploads…`, with `UploadStartRequest`);
       - `FileRuleException` answers as its refusal (403/409), `StorageNotSupportedException`
         as 501, and `FileStorageException` as 400;
       - the README and CLAUDE.md are updated.
     - **The app** (template, Gears owns both files):
       - **`GearsStorage.cs`** registers `IFileCatalog` for each request (so a changed
         location is used at once), with `IGearsSecrets` and `IIntegrationCredentials` over the
         app's vault. It reads `gears/storage.json`, opens each storage from its
         `Storage.{name}` location through `IntegrationRegistry`, applies `FileRules.ReadOnly`,
         and logs any storage it leaves out. The Database side is `GearsVaultProvider`'s file
         store: the same project database.
       - **The API folder's `Directory.Build.targets`** (`ApiProject.WriteTargets`, written at
         creation and on every refresh) references `Ternary.Gears.Core`, the S3 package and each
         node project with `[assembly: GearsIntegration]`. Each integration's assembly is named in
         the app's `AssemblyMetadata("GearsIntegration", …)`, which `GearsStorage` loads. It
         copies `.gears/storage.json` into the build.
       - *Found while building:* Core brings Roslyn 5.9 while EF Core Design asks for 5.0's
         Workspaces (NU1107). The targets lift `Microsoft.CodeAnalysis.CSharp.Workspaces` to
         5.9.0, as Ternary.Data itself does. Keep the two in step.
     - **Gears prepares the file store before it starts an app** (`ProjectFiles.Prepare`, as
       the vault does), since the app doesn't change tables. An older store gets the S1
       catalog's tables (`FileEvent` was missing).
     - **Tests:** server `AppStorageTests` runs a real app. Through its REST API (via the
       proxy) it:
       - uploads to a Path storage in one request and in parts;
       - downloads whole and in a range, and reads the info;
       - uses App files as before;
       - is refused by a read-only storage (403) and an unknown one (400);
       - and the Studio lists the app's upload with its storage.

       Core passes, apart from the known feed-only failure.
     - **Not done:**
       - the API documentation (OpenAPI) doesn't list the upload-session routes or `storage`
         yet;
       - an API client uploading for a File property names the storage itself (the app's
         routes don't know the property);
       - a project's own storage kind in the app isn't exercised end to end; S3 step 4 uses
         the shipped S3.
   - **3b, as drafted:**
     - The API project references Ternary.Gears.Core, the shipped integrations, and the node
       projects that have integrations (deferred from S2 step 3a).
     - A generated `GearsStorage.cs` gives the app the same catalog.
     - Ternary.Data.Api's `files` routes go through the catalog when the app registers one,
       with the same upload-session routes and ranged downloads, for every kind, the project's
       own included.

   As first drafted:
   - **The app's API project** references Ternary.Gears.Core and the shipped integrations, as the
     Worker does. It also references the project's node projects that have integrations: the
     part deferred from S2 step 3a.
   - **A generated `GearsStorage.cs`** in the app:
     - a `FileCatalog` on the Project Database, with the Database ("App files") and each storage
       in `storage.json`;
     - each storage opened from its location and credential in the app's vault, through
       `IntegrationRegistry`;
     - read-only storages refuse writes (`FileRules.ReadOnly`).
   - **A File property's storage:** a `storage` setting on the Form tab (`model-forms.json`, beside
     Accept and the largest size). Without one, it's App files. The largest size can then be the
     storage's upload limit, not 100 MB.
   - **Streamed routes in Ternary.Data.Api** for File properties:
     - upload sessions (start, send a part, what's received, finish, cancel);
     - downloads with ranges;
     - info.
     
     Today's whole-file `files` routes stay, for older clients. *Ternary.Data.Api has the user's
     work in progress, so I'll check its state before changing it.*
   - **The Studio's App files** stream too: `ProjectFiles` stops taking `byte[]`.
   - **Tests:**
     - the generated file's unit tests;
     - a Ternary.Data.Api test of the session routes;
     - a server test that a File property set to a Path storage writes there.
4. **The exit test.** *Built 2026-11-23, passing, awaiting review* (`StorageExitTests`, on
   RustFS or `TERNARY_S3`; about a minute). In one run:
   - an S3 credential, then a managed S3 storage (bucket and prefix) in Development: Test fails
     before the bucket exists, Create makes it, and Test then reaches it;
   - an Order model whose File property `Scan` has the storage on its Form tab (500 MB);
   - **through the server**, as a page's File input sends it: a 12 MB file in parts of S3's
     5 MB minimum (the session reports it), in the bucket under `orders/`, recorded with its
     storage, and read back in a range;
   - **through the app's own REST API**: a 6 MB file in parts, read back whole, in the bucket;
   - a read-only connected storage on another bucket refusing a write by both routes (403),
     with nothing written there.

   **S3 is complete with step 4.**

   As drafted: a project with an S3 storage on RustFS:
   - its location and credential set in Development through the API, then Test and Create;
   - a File property set to that storage, uploaded in parts through the app's routes;
   - the file read back with a range, found in the bucket, and recorded in the catalog;
   - a read-only connected storage refusing a write.

Decided for S3 (the user, 2026-11-23):
1. **Each environment's location is one Vault secret per storage** (`Storage.<name>`, JSON with
   `"$storage"`), not blocks in `storage.json`. So no path or bucket name is committed, and
   Testing can differ without a commit.
2. **The app references Ternary.Gears.Core,** as the Worker and node projects do. A slim package
   wouldn't help any app that references a node project, since those need Core anyway.
3. **A File property's storage is chosen on its Form tab** (`model-forms.json`), beside its other
   file settings. Without one, it's App files.
4. **Files reach storages by both paths, the server's first** (decided when step 3 started). The
   server's file endpoints, which pages use, move onto the catalog for Gears' own and the
   shipped kinds (3a). The app's REST API gets the same catalog for every kind (3b). A
   project's own storage kind works through the app's API only, until pages need it.

### S2: the integration SDK and S3, in steps (drafted 2026-11-23)

What's there to build on:
- **Node types** are classes with `[NodeType]`, derived from `Node<TSettings>`. They're
  discovered by attribute in assemblies (`NodeTypeRegistry`), and their constructors take
  services from DI.
- **A node project** (`gears-node`) references all of `Ternary.Gears.Core`.
  `IGearsNodeServices` lets a package register services in the Worker.
- **Nodes reach the Vault** only as `IGearsSecrets.Reveal(name)`: one encrypted value per name,
  per environment. The app reads the same table.
- **The node catalog** (`NodeCatalogs`) describes what a project's Worker has, at a commit.

Three steps, each with a review:
1. **The SDK's core** (`Ternary.Gears.Integrations`). *Built 2026-11-23, awaiting review*
   (Gears, uncommitted), in `src/Ternary.Gears.Core/Integrations`:
   - `GearsIntegrationAttribute`;
   - credential shapes (`CredentialShapeAttribute`, `CredentialFieldAttribute`, the built-in API
     key, Basic and Bearer shapes) and `CredentialJson` (`"$shape"`);
   - `IIntegrationCredentials`/`VaultCredentials`, registered in `NodeHost` beside the secrets;
   - `ICredentialAuthentication<T>`, `ICredentialTest<T>` and `BuiltInAuthentication`;
   - `IntegrationHttp`: sign-in on each try, retries, a rate limit and safe logging;
   - `IStorageCapability` with `StorageCapability<TSettings[, TCredentials]>`, and the built-in
     `PathStorageCapability`;
   - `IIntegrationOptions`;
   - `IntegrationRegistry`, which finds and describes integrations and makes storages from a
     location and a credential;
   - the test kit (`MemorySecrets`, `FakeHttpHandler`, `IntegrationTestKit`);
   - in `Nodes.cs`: `SettingPicks.Credential` and `Option`, `PicksAttribute.Source`, and
     `NodeTypeDescriptor.Integration`.

   **Tests:** 16 in `IntegrationSdkTests`, over a sample integration in the test project. Core's
   350 and the pipelines' 218 tests still pass. The server tests weren't run: the user's server
   was running from `Ternary.Gears.Server/bin`, and building over it fails.

   **What the plan said:**
   - **`[assembly: GearsIntegration]`:** name, icon, docs address and version.
   - **The credentials shape:** a class whose properties are its fields, with `[CredentialField]`
     (secret, label, help). Its kind is API key, Basic, Bearer or Custom; the OAuth 2 kinds come
     in S10.
   - **Authentication:** `IIntegrationAuthentication<TCredentials>` attaches credentials to a
     request, and tests them.
   - **Reading credentials:** `IIntegrationCredentials` reads a credential from the Vault into its
     shape.
   - **The HTTP pipeline:** authentication, retries (with `Retry-After`), a rate limit, and logging
     per run, for integrations that make REST calls themselves.
   - **Capabilities:** `IStorageCapability` makes an `IStorageProvider` from a storage's settings
     and its credential.
   - **Options:** `IIntegrationOptions` (pick lists) for settings.
   - **Discovery:** `IntegrationRegistry` reads the descriptor and finds its nodes, capabilities
     and options in an assembly.
   - **The test kit:** an in-memory Vault and a fake HTTP handler.
   - **Tests:** a sample integration within the tests.
2. **The S3 integration** (`Ternary.Gears.Integrations.S3`, shipped with Gears). *Built
   2026-11-23, awaiting review* (Gears and Ternary.Data, uncommitted).
   **What was built:**
   - **In Ternary.Data:**
     - `IStorageUploads.MinimumPartSize`, and `StartUploadAsync` now takes the whole length;
     - `UploadSession.MinimumPartSize`, with the catalog refusing a small part early when it
       knows the part's length;
     - the contract sizes its parts by the minimum, and accepts a storage that ends an upload on
       a wrong hash.
   - **The S3 integration project:**
     - `S3Credentials`, with a service address and path-style addressing for services that
       aren't AWS;
     - `S3Clients`, which only sends checksums a request requires, for compatibility;
     - `S3StorageCapability` (bucket, prefix, make the bucket);
     - `S3BucketOptions`, `S3CredentialTest`, and the `S3: Create bucket` node.
   - **`S3StorageProvider`:**
     - folders are prefixes, with `name/` marker objects;
     - writes are one request, or 8 MB parts;
     - moves and copies are S3's own (over 5 GB, in 512 MB parts);
     - uploads in parts go to `.gears-uploads/{guid}` and are copied into place after the hash
       and target checks.
   - **Tests:** 75 pass on a throwaway container. Two seek tests skip, because S3 streams don't
     seek. *Changed while building:* the tests run on **RustFS 1.0.6**
     (`rustfs/rustfs:1.0.6`, Apache-2.0), not MinIO. MinIO's images are no longer published on
     Docker Hub or quay.io. RustFS enforces signatures, as MinIO did, so a wrong secret is
     refused. `TERNARY_S3` (`address|key|secret`) points the tests at another service.

   **What the plan said:**
   - its credentials (access key and secret, region, endpoint, path-style addressing);
   - `S3StorageProvider` covering listing, get, ranged reads, writes, folders as prefixes,
     moves and copies done by S3 itself, deletes, and multipart uploads;
   - its nodes: Create bucket, and Presign later (decision 13: downloads go through the app);
   - **Tests:** the storage contract on a throwaway MinIO container.
3. **Gears hosts integrations.** *Split 2026-11-23 into 3a, 3b and 3c, each with a review.* Two
   things set the split. The Worker gets the Vault key but has no way to read the Vault, which
   the app reads through a data source generated into its own project. And a shipped integration
   (S3) has to run on the server, for workflows and Test, and in the Worker, for pipelines, so it
   becomes a package the Worker references too.
   - **3a, the back end:**
     - a Worker vault (`GearsVault.cs` in the Worker template), giving `IGearsSecrets` and
       `IIntegrationCredentials`;
     - integrations in `gears-work describe` and the node catalog (with `NodeTypeInfo.Integration`);
     - the shipped integrations on the server (`NodeHost`) and as a package the Worker template
       references;
     - endpoints for credentials (the shapes known, save a credential's fields keeping blank
       secrets, read it without its secrets, Test) and options;
     - `gears nodes new --integration`.
     - The app referencing node projects waits for S3 (Connected storage in Gears), the first
       thing in the app to use one.
   - *3a built and committed 2026-11-23* (full server suite: 80 passed, 3 skipped):
     - **The Worker's vault:** `StoredSecrets` (Core) and the template's `GearsVault.cs`, with
       `GearsVault.Data.cs` written by both Worker paths (`WorkerProject`, `GeneratedWorker`).
       It registers `IGearsSecrets` and `IIntegrationCredentials`.
     - **Describing integrations:** `IntegrationCatalog` (`IntegrationInfo`,
       `CredentialShapeInfo` with `Testable`, `StorageKindInfo`) goes into `describe`. The
       catalog keeps `NodeCatalog.Integrations`, and node types carry
       `NodeTypeInfo.Integration`.
     - **Shipping S3:** `ShippedIntegrations`, which the server fills at startup with S3, so
       `NodeHost.Standard` and `NodeCatalogs.Standard` include its nodes. The Worker template
       references the `Ternary.Gears.Integrations.S3` package at Core's version (`AddPackages`
       adds the version), and `pack-local.ps1` packs it.
     - **Credential tests:** the registry finds `ICredentialTest<T>` (`HasTest`, `TestAsync`).
       The Worker's `test-credential` and `options` commands are `IntegrationCommands`.
     - **The server's `ProjectIntegrations`:**
       - `Known` lists the built-ins, the shipped integrations and the project's from its
         catalog;
       - `Save` validates against the shape, keeping blank secrets;
       - `Read` returns the fields without the secrets;
       - `TestAsync` and `OptionsAsync` run on the server for shipped shapes, and through the
         Worker command for a project's own.
     - **The endpoints:** `GET …/integrations`, `POST …/integrations/options/{source}`, and
       `GET|PUT …/vault/{name}/credential` with `POST …/credential/test`.
     - **`gears nodes new --integration`:** the template's `Integration/` folder holds
       `GearsIntegration.cs`, `Authentication/ServiceCredentials.cs` (shape, sign-in, test),
       `Functions/ServiceClient.cs` and `Nodes/GetResourceNode.cs`.
     - **Tests:**
       - the SDK tests now cover credential tests, the Worker's commands, the describe and
         catalog round trip, and `StoredSecrets`;
       - `WorkerProjectTests` checks the vault files and the S3 reference;
       - `IntegrationTemplateTests` builds the integration template;
       - server `CredentialTests` covers the endpoints;
       - two tests now list the shipped S3 node beside the project's own.
   - **3b, the Studio:**
     - the Vault's Add credential, with the shape's form and Test;
     - the palette grouped by integration;
     - the inspector's Credential and Option pickers.
   - *3b built and committed 2026-11-23:*
     - **The Vault listing** gives each credential's shape key (`VaultSecretInfo.Shape`, read
       from its decrypted JSON; never a value).
     - **`CredentialModal.vue`:**
       - the shape picker covers Gears' own shapes and each integration's;
       - the shape's form has masked secrets ("Saved. Leave it empty to keep it"), choices,
         numbers and switches;
       - Save, or Save and test (only for a shape with a test);
       - once saved it becomes Edit.
     - **The Vault page:** Add credential, a shape badge on each credential, Test on the row for
       a shape with a test, and Edit opening the shape's form.
     - **The inspector:**
       - the Credential picker lists Development's credentials of the setting's shapes;
       - `OptionPicker.vue` reads an options source with the node's settings, keeping the value
         it has.
     - **The palette** shows a node's integration, as it shows its package.
     - *Changed:* the palette marks each node's integration instead of grouping by it. A node
       type's category already gives it a heading ("S3").
     - **Checks:**
       - the type check passes;
       - a Playwright check on my own server (port 5185, a throwaway data folder) passed: an S3
         credential added through its form, Save and test reporting the unreachable address,
         the badge and Test on the row, Edit keeping the secret, and the S3 node's Credential
         picker offering it;
       - server `CredentialTests` checks the listing's shapes; `VaultTests` passes.
     - **Not covered:** the Option picker isn't exercised. No shipped node has an option
       setting yet; the S3 storage's bucket picker arrives with S3 (Connected storage in
       Gears).
   - **3c, the exit test:** *built 2026-11-23, passing, awaiting review* (`IntegrationsExitTests`,
     on RustFS, or `TERNARY_S3`). In one run:
     - an S3 credential is saved through the API, tested on the server (it signs in), and its
       buckets are offered to the picker;
     - `gears nodes new --integration` makes the project's own integration, and a pipeline uses
       the shipped S3 node; both are pushed;
     - the Worker's catalog describes both integrations, and the environment lists them (S3
       shipped, the project's own not);
     - the pipeline runs in the Worker, which reads the credential from the vault and makes the
       bucket;
     - the project's own credential is saved as its shape and tested through the Worker
       (`test-credential`), which reports its service unreachable.

     **S2 is complete with 3c.**

   As first planned:
   - `gears nodes new --integration`;
   - the app's project references node projects as the Worker's does;
   - integrations are described in the node catalog, so the palette groups their nodes by
     integration;
   - **Settings › Credentials:** the shape's form, with Test.
   - **Tests:** one exit test, a project with the S3 integration whose Worker lists a MinIO
     bucket.

Decided for S2 (the user, 2026-11-23):
1. **The SDK is inside `Ternary.Gears.Core`,** namespace `Ternary.Gears.Integrations`, not a
   package of its own. A node project already references Core.
2. **A credential is one Vault secret** holding its fields as encrypted JSON, marked with its
   shape (`"$shape"`). It's saved and rotated as a unit, and the Studio draws the shape's form.
3. **A storage states its minimum part size** (`IStorageUploads.MinimumPartSize`: S3 5 MB, the
   others none). The catalog's session reports it, and refuses a smaller part unless it's the
   last.

### S1: Ternary.Data groundwork, in steps

Three steps, each with a review. Tests follow the test tiers: unit tests on every change;
SQLite and LiteDB on files; PostgreSQL, SQL Server, MySQL and MongoDB on throwaway containers
(never the user's own), removed afterwards.

1. **The storage provider, with the Database provider behind it.** *Built 2026-11-23, awaiting
   review* (Ternary.Data, uncommitted; see the notes after this list).
   - `IStorageProvider`, `StorageEntry`, `StorageCapabilities`, and the paging cursor.
   - `DatabaseStorageProvider`: today's chunk store (`EFCoreChunkedFileStorage`, and the LiteDB and
     MongoDB stores) behind the interface. *Changed while building:* it's a flat store of content
     ids with no folders. A Database file's name and folder are the catalog's
     (`FileRecord`/`FolderRecord`), so the provider listing them would be the catalog reading
     itself.
   - **Streaming:** writing from a stream without copying it into memory first (today's
     `StreamToByteArray` goes), and reads with a byte range.
   - `IFileStore`'s methods and `FileStoreExtensions` stay, and are rebuilt on the provider.
   - The out-of-date remark on `EFCoreFileStore` is fixed.
   - **Tests:** every provider's file store passes the same provider contract suite, with large
     files (a few hundred MB) checked for flat memory.
   **What step 1 built:**
   - **Types:** `IStorageProvider`, `StorageEntry`, `StorageCapabilities`, `ByteRange`,
     `StorageHash`, `StoragePage`, `StorageWriteOptions`, and the change-feed records. A missing
     capability throws `StorageNotSupportedException`.
   - **`IFileContentStore`**, exposed as `IFileStore.Content`, a default interface member that all
     six providers' file stores override. It writes, finds, lists, opens and deletes content
     without a `FileRecord`.
   - **`ChunkReadStream`** reads `ChunksPerSave` chunks per query, checking each chunk's place and
     length, and seeks within a range. `StorageStreams` provides the range, the SHA-256 check
     (it throws as the last bytes are read) and a stream that owns its store.
     `Sha256ReadStream` hashes content for LiteDB, which now keeps a `_sha256` in each file's
     metadata.
   - **Compatibility:** `IFileStore`'s methods are unchanged, and `Download` still buffers the
     whole file. The unused abstract `FileStore` base is `[Obsolete]`, and its
     `StreamToByteArray` is gone. The out-of-date remark on `EFCoreFileStore` and the "SQLite
     file store" summaries on the other providers are fixed.
   - **Tests:**
     - `StorageProviderTestsBase` is the contract that Path will run too.
     - `DatabaseStorageTestsBase` adds the Database checks: old uploads read through the
       provider, tamper and missing-chunk detection, windows, 40 random ranges, and no catalog
       writes.
     - Results: 57 pass on SQLite, SQL Server (LocalDB), PostgreSQL, MySQL and MongoDB
       (throwaway containers). LiteDB has 54, with 3 chunk-only tests skipped.
     - The 256 MB flat-memory test (Performance; under 96 MB above the baseline) passes on
       SQLite, LiteDB and PostgreSQL.
     - The full SQLite and LiteDB suites pass on net9.0 and net10.0.
2. **The catalog.** *Built 2026-11-23, awaiting review* (Ternary.Data, uncommitted).
   **What was built:**
   - **The records:**
     - files and folders gain `Storage`, `ExternalId`, `Path` and `LastSeenAt`;
     - files also gain `ETag`, `Hash` (`sha256:…`), `ExternalModifiedAt` and `FileType`;
     - `StorageStatus.Missing`;
     - the `FileLink` and `FileEvent` tables, which `UpdateTables` adds to an older store, as it
       does the columns.
   - **`FileCatalog`** covers the whole list below. Folder moves in a storage with folders read
     their contents' new ids back from the storage. Rename, move and purge use the rules hook
     (`IFileRules`, `FileRuleException` 403/409, `FileRules.ReadOnly`). Attached and Orphaned are
     kept in step with the links.
   - **Fixed along the way in Ternary.Data.LiteDb:**
     - index names over 32 characters are shortened with a hash;
     - the LINQ `Take` maps to LiteDB's `Limit` (natively it never worked);
     - empty strings come back as null (`EmptyStringToNull`), so links are matched in memory.
   - **Tests:**
     - `FileCatalogTestsBase` runs on all six providers, against the Database and an in-memory
       storage with folders (`MemoryStorageProvider`, ids as paths). That storage passes the
       storage contract.
     - 17 catalog tests pass on SQLite, SQL Server, PostgreSQL and MySQL. MongoDB and LiteDB skip
       only the upgrade test, which drops relational columns.
   - **What the plan said and what was built:**
     - The `IFileCatalog` members are as listed.
     - Moving between storages is S8's, as planned.
     - Database folders allow duplicate names, as today's Database Storage does.
   - `FileRecord` and `FolderRecord` gain `Storage`, `ExternalId`, `Path`, `ETag`, `Hash`,
     `ExternalModifiedAt`, `LastSeenAt` and `FileType`. `StorageStatus` gains `Missing`.
   - New `FileLink` and `FileEvent` tables, in the `storage` schema.
   - `IFileCatalog` over a storage provider:
     - list a folder, paged;
     - get, upload, download;
     - rename and move, keeping the id (within a storage here; across storages in S8);
     - delete, restore and purge;
     - tags, metadata and file type;
     - link, unlink and the links of a record;
     - events.
   - **The rules hook:** `IFileRules` checks each change before it's made. Here it does read-only
     storages, and S6 and S9 add categories and holds. A refused change throws a typed exception
     the APIs can turn into 403 or 409.
   - **Upgrading:** existing project databases gain the columns and tables through the storage
     schema update. Old records read with an empty `Storage`, meaning the Database.
3. **Upload sessions and the Path provider.** *Built 2026-11-23, awaiting review* (Ternary.Data,
   uncommitted).
   **What was built:**
   - **Uploads in parts:**
     - `IStorageUploads` in the Database and Path providers (`Multipart`);
     - catalog `UploadSession` records with sliding expiry, plus `ExpireUploadsAsync` for a job to
       call;
     - `StorageItem.Pending`;
     - on EF stores, parts top up the last chunk;
     - LiteDB keeps 1 MB part documents and moves them into its file storage on finish.
   - **`PathStorageProvider`:** everything in the list below, including links and junctions
     refused and case-only renames.
   - **`StorageChanges`:** `WalkAsync`, and `Compare` against `KnownEntry`s (by ETag, else size
     and time to the second).
   - **The storage contract** gained folder and upload-in-parts sections.
   - **Tests:**
     - 64 Path tests in the SQLite project, including a junction, because symbolic links need a
       privilege here. UNC runs when `TERNARY_UNC` is set; I didn't have a share to run it on.
     - 7 catalog session tests on every provider, against the Database and a temp folder.
     - The full suites pass on SQLite, LiteDB, PostgreSQL, MySQL, MongoDB and SQL Server
       (net10.0, with SQLite, LiteDB and PostgreSQL also on net9.0).
   - **Upload sessions:** start (name, folder, length, hash if known), send a chunk at an offset,
     ask what's been received (to resume), finish (the hash checked), cancel. Sessions that are
     left unfinished expire.
     - The Database provider keeps a session's chunks as chunk rows marked pending.
     - The Path provider writes to a temporary file beside the target, then renames it.
   - **`PathStorageProvider`:**
     - list, get, read with ranges, write, folders, delete, move and copy;
     - path safety: no escaping the root, through `..`, links or junctions;
     - names that Windows or Linux refuse;
     - case-insensitive file systems.
   - **A change helper for walking providers:** it compares a listing with the catalog by size,
     modified time and ETag. S4's Scan node uses it for Path and S3.
   - **Tests:** the provider contract suite on Path (a temp folder; a UNC path when
     `TERNARY_UNC` is set). Upload sessions on Database and Path: resuming after a dropped
     chunk, a wrong hash, an expired session.

## Open questions (my recommendation first)

**All answered on 2026-11-23** (see Decisions 1–13). They're kept below for the record.

1. **Managed and connected:** are the definitions above right? In particular, is a connected
   storage writable unless the Builder marks it read-only, which is how Database Data Sources
   work?
2. **Custom metadata as File types,** that is, models in the Model Builder, with at most one per
   file. Or do you want several metadata sets per file? Or a separate metadata designer?
3. **Who sees what in API storages:**
   - (a) a service credential, with Gears' own roles per storage and folder (recommended first);
   - or (b) each person's own connected account, so they see what the system lets them see.
   - (b) means personal credentials and no shared catalog view, so I'd leave it for later.
4. **Permissions inside the app:** roles per storage, or also per folder? (I recommend per
   storage first, with read and write separate.)
5. **Downloads:** always through the app, so they're checked and audited (recommended), or
   presigned S3 links for large files as an option per storage?
6. **Moving keeps the catalog id,** so links and metadata follow the file. Should a move off a
   connected storage leave a shortcut behind, or nothing?
7. **Scans:** hourly by default, with change feeds where the system has them. Is Watch folder
   (Worker only) worth having in S3, or later?
8. **Records Management scope for S7:** retention by file type, holds, declared records,
   disposition reviews and certificates. Should native protection (S3 Object Lock, SharePoint
   labels) come later?
9. **File services through their own SDKs** in `Ternary.Data.Storage.*` packages, instead of
   Phase 7's generic REST file connector. Agreed?
10. **SVAR:** adopt it behind `TFileExplorer` after a spike, with our own info panel? Or build
    our own from the start?
11. **The Studio:** should the Database Storage page become the File Explorer as well, for
    Builders, across all storages?
12. **Out of scope for now:** full-text search of file contents, versions in the explorer, and
    preview generation (thumbnails). Agreed?
13. **Glossary:** the proposed terms are Connected Storage (managed or connected), Drive, File
    Catalog, File Type, File Category, File Link, Integration (and its parts), Scan, Hold,
    Retention Rule and Disposition. They'd replace the "External File Storage" and "API File
    Storage" entries. Should I add them once you've decided?
14. **A file with no file type** has no category. Should it fall back to its drive's
    permissions (recommended), or go to a default category per drive?
15. **Groups and roles for categories:**
    - What's a "group": a named set of the app's members, managed in the Studio per environment
      (recommended)? Or groups from an identity provider later, with SSO in Phase 9?
    - Are the "roles" the existing project roles, or new custom roles?
16. **Can one file type be in several categories,** or exactly one? I recommend exactly one, so
    a file's permissions have one answer.
17. **Integrations and the existing node projects and packages:** should an integration be a
    node project with more in it (one mechanism, one folder), or a kind of its own beside them?
    I recommend one mechanism: a node project that also declares `[assembly: GearsIntegration]`.
18. **Who may see Unclassified files:** by default, everyone who may see the drive, with only
    Editors and up able to classify them (recommended)? Or no one but Builders until they're
    classified?
19. **Ask at upload, for several files:** one answer for the whole batch by default, with "one
    at a time" as an option (recommended)? Or always one at a time?
20. **Folder rules** (a folder's files get a file type): are they set per storage in
    `.gears/storage.json` (recommended), or only through the Intake workflow?
