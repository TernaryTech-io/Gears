# Project export and import: a plan (2026-11-27, decided)

A project's design can be taken out of Gears as one JSON document and brought into another
project, or another Gears, through a wizard that asks for what can't travel: secrets, the
database, storages' locations. A whole project exports from Administration; a piece of one (a
workflow with the models it uses, a page, the theme) exports from where it's built. The same
document is what a marketplace will offer later: a whole solution, or a part of one.

## What there is today

- **The design is in the repository's `.gears` folder**, all JSON but three kinds of file:
  - JSON: `model.json`, `model-forms.json`, `model-access.json`, `shapes.json`, `converters.json`,
    `datasets.json`, `datasources.json`, `storage.json`, `file-categories.json`, `api.json`,
    `application.json`, `theme.json`, `footer.json`, `navigation.json`, `groups.json` (automation
    groups), and the folders `pages/`, `modules/`, `views/`, `pipelines/`, `workflows/`;
  - binary: the logo (`assets/logo.*`), **page files** (`assets/pages/`: the pictures and PDFs
    Image, PDF and Image grid components use "from the page"), and **node packages**
    (`nodes/*.nupkg`).
- **Project-wide, in the Gears database:** saved queries, and the project's one setting there, the
  app's name in its address (the install's own). Scripts and their time limit are in `.gears`.
- **Per environment, in the Gears database:** environments and their database connections, User
  Groups and members, File Category grants, mail servers, Worker settings, schedules' state, and
  the Vault (credentials, storages' locations).
- **The code** in `src/` is mostly generated from the model (a save regenerates it); hand-written
  partial classes and node projects are not.
- **Content:** the database's records, File Storage's files, External Data Sources' uploaded files.
- **Administration** is the Users and License pages, outside the project menus; a new project is
  made on the New project page.

## Decisions (the user, 2026-11-27)

1. **One JSON document.** The only binary files in it are the logo and the page files, as base64.
   External Data Sources' files don't go: their definitions (shapes) do.
2. **A whole project's export has** the `.gears` files, the saved queries and the project's
   settings, and **what it needs, by name, never a secret's value**: each credential (its name and
   shape), each storage's kind and settings' names, mail servers, User Groups by name, and the
   database's provider.
3. **No hand-written code.** Node packages go by **id and version**, so the import can fetch them
   from a feed (a marketplace's, later) instead of carrying them.
4. **A piece's export offers what it depends on, ticked:** a workflow lists the models, file types,
   converters, modules, storages and credentials it uses; each can be unticked.
5. **On import, a wizard asks per clash** (something of the same name already there): Skip
   (the default), Replace, or Keep both (renamed). Nothing is written until it's confirmed, and
   it's written as one commit, so it can be undone like any save.
6. **The whole-project export and import live in Administration,** outside the project menus:
   pick a project to export, or make a new project by importing one. Pieces export and import from
   the Model Builder, the App Builder and Automations.
7. **NuGet feeds are configurable,** nuget.org by default, and more can be added. A pipeline's or
   workflow's JSON records the feed its node packages come from, so an import knows where to
   fetch them. This puts a node "marketplace" in the pipeline and workflow editor: later, the node
   menu can list a feed's node packages with an Install option.
8. **The database is resolved in the wizard:** pick an existing database connection (any
   provider) or make a new one. When the provider isn't the one the export was designed on, the
   wizard warns about what's specific to it (a view's SQL, a database's own types). The builder
   may have to adjust a premade solution anyway.
9. **A new project gets Development only.** The builder adjusts it, and promotes as they choose.
10. **No sample records.** Data comes with a later plan: AI in the Studio (a provider and key,
    prompts throughout, and a system prompt or skill that shows the model how to build in Gears).

## The document

```json
{
  "format": "gears-export/1",
  "kind": "project",                  // or "piece"
  "name": "Project Tracker",
  "exportedAt": "2026-11-27T10:00:00Z",
  "gearsVersion": "1.0.0",
  "provider": "PgSql",                 // the database it was designed on
  "contents": [ { "kind": "model", "name": "Project" }, { "kind": "workflow", "name": "intake-1" } ],
  "model": { "models": [ ... ], "datasets": [ ... ], "dataSources": [ ... ] },
  "files": { ".gears/pages/Projects.json": { ... }, ".gears/workflows/intake-1.json": { ... } },
  "assets": { ".gears/assets/logo.png": "base64…" },
  "savedQueries": [ { "id": "…", "name": "Open tickets", "definition": "…" } ],
  "needs": {
    "credentials": [ { "name": "Minio.Key", "shape": "s3" } ],
    "storages": [ { "name": "Minio", "kind": "S3", "settings": ["bucket", "prefix", "createBucket"] } ],
    "mailServers": true,
    "groups": [ "Finance" ],
    "nodePackages": [ { "id": "Acme.Gears.Nodes", "version": "1.2.0" } ]
  }
}
```

`files` holds each `.gears` file as JSON, not as text, so a document diffs and reads well. A piece
is the same document with the files it chose; the importer treats both alike.

## Steps (proposed)

1. **The document, in Core.** *Committed (bdcfdf4).* `Sharing/GearsExport.cs`,
   `ProjectExport` and `ProjectImport`:
   - **The model goes as the Model Builder's document** (`ModelService.ReadAsync` with shapes), not
     as `model.json`: that's generated code, tied to its provider (it names `Ternary.Data.PgSql`).
     So `model.json`, `datasets.json`, `datasources.json`, `shapes.json` and `model-forms.json`,
     which the document holds, aren't files in it; an import saves the document through the model's
     save, which builds it for the target's provider.
   - **No project settings:** the only one in the Gears database is the app's address name, which
     is the install's. The `settings` part is gone.
   - **Saved queries go with their ids,** since pages' data items name a query by id; an import
     gives them new ids and changes the pages' references (step 3).
   - `ProjectImport.Read` checks the format (written in it), each file's path (a `.gears` JSON
     file, none of the model's, no `..`), each asset (the logo or a page file, base64, within the
     page files' 10 MB). `ItemsOf` names each item (models, file types, shapes, datasets, data
     sources, pages, modules, views, pipelines, workflows, storages, converters, file categories,
     the singletons, the logo, page files, queries); `Plan` marks each New, Same or Clash (names
     case aside) and warns, on another provider, about views and schemas.
   - Tests: `ProjectExportTests` (Core, 22) and `ProjectExportServerTests` (a real project
     exported, read back, planned into itself as all Same and into a new PgSql project as all New).
2. **Dependencies.** *Committed (4f0721c).* `Sharing/ExportDependencies.cs`:
   - `Of` finds what chosen items use, all the way down, each with the first thing found using
     it: a page's (or module's, or the footer's) data items' models, data sources and saved
     queries, the modules it places, its components' models, storages and file types, the page
     files it shows, the automations its handlers run; a pipeline's or workflow's models, shapes,
     data sources, storages and pipelines its nodes pick, and a file type any setting names; a
     model's relations' targets, data source, file category and converters; a data source's
     models; a file category's file types; a storage's rules' file types; a query's model; the
     menu's pages. Links to other pages (Go to) aren't followed.
   - `Piece` makes an export of the chosen items only (a list file keeps only its chosen
     entries), with their needs; node packages go with any pipeline or workflow.
   - `ProjectExport.DependenciesAsync` and `ExportPieceAsync` do both for a project.
   - Tests: `ExportDependenciesTests` (Core, 5) and the server test, extended.
3. **The routes, and writing an import.** *Committed (205c322).*
   - **Routes** (`SharingEndpoints`): `GET /api/projects/{id}/export` (a download,
     Administrators); `POST …/export/dependencies` and `…/export/piece` (Builders);
     `POST …/import/plan` and `…/import` (Builders); `POST /api/imports/plan` and `/api/imports`
     for a new project (Administrators: its name, provider and Development's connection).
   - **One commit:** `ModelService.SaveAsync` takes a hook that writes more files under the
     project's lock before the save reads the working copy; the import writes its pages, modules,
     views, automations, singletons, list entries (merged into the project's file by name) and
     assets there, and the model save commits them with the model, built for the project's
     provider. A refused save (or one waiting for confirmation) resets the working copy and
     removes the saved queries it added.
   - **Each item** new is added, the same is left, a clash is left unless its answer is Replace.
     A replaced model keeps the project's table and the columns whose names match; anything else
     starts as new there. Saved queries are added (or replaced) by name, and pages', modules' and
     the footer's data items get their ids here; plans compare pages with those ids matched.
   - A model's interface is its project's (a save sets it), so it doesn't travel.
   - **Keep both isn't offered yet** (refused): renaming an item means renaming what refers to it
     in the import, which is step 3b.
   - Tests: the server test imports a project into one with a clashing page (Replace), checks the
     one commit, the model, the page's query id, the workflow, storage and logo, plans it again as
     all Same, and makes a new project from it.
3b. **Keep both.** *Built.* Decided 2026-11-27: a forced rename. Keep both asks for a new name
   (free in the project and in the import; refused otherwise), and `ExportRenames.Rename` renames
   the import's item and what refers to it in the import before it's planned and written, so it
   lands as new beside the project's: a model in relations, data items, components (model, file
   type, file types), node settings that pick it (and a file type a setting names), file
   categories, storages' rules, saved queries, the API's settings and model access; a dataset in
   relations; a data source in models, data items and nodes; a page (its file and name) in the
   menu, hidden pages, page access and Go to links; a module where pages place it; a pipeline or
   workflow where handlers run it (and Add to pipeline nodes); a storage in components and nodes;
   a converter in properties; a file category in file types; a page file where pages show it; a
   query by name. The one-of-a-kind items (the theme, the menu, the footer, the logo, the API's
   settings…) can only be skipped or replaced. The import window shows a name field (`Name 2` to
   start) when Keep both is chosen. Tests: `ExportRenamesTests` (Core), the server import test
   (both workflows kept, the import's renamed), `e2e/pieces.spec.ts`.
4. **Administration › Export and import.** *Committed (2cefef8).* `views/ExportImportView.vue`
   at `/export-import` (Administrators; in the Administration menu):
   - **Export:** pick a project, Download (a link to the export route: the Studio signs in by
     cookie).
   - **Import, a wizard:** the file (read in the browser, its kind, provider, date and Gears
     version shown); the project's name and Development's database (a provider, and a connection
     string for a server database; Gears keeps no list of connections to pick from, so "an
     existing one" is a connection string you have); a review of what it holds by kind, the
     provider's warnings and how many things it needs; then it's made and saved (not built), the
     run followed to the end, its log shown if it fails.
   - **What it needs, in Development:** each credential opens the Vault's credential form with
     its name and shape filled in (`CredentialModal` takes a suggestion now); each secret is a
     field and Save; each storage opens its location form; Make them makes the User Groups; Mail
     opens the project's Mail. What's set already is marked. Node packages are listed, to add by
     hand until step 6.
   - Tests: `e2e/export-import.spec.ts` (a fake server): the download link, the file, another
     provider's warning, the import's request, a secret saved and the groups made.
5. **Pieces in the Studio.** *Committed (dbe214f).* Two shared modals in
   `components/sharing/`:
   - `ExportPieceModal`: what the chosen items use, each ticked with what uses it (All to tick or
     untick them together), a name, and Download (the piece as `{name}.gears.json`).
   - `ImportPieceModal`: an export file, its plan item by item by kind (New, The same, or a clash
     with a choice: keep the project's, the default, or replace it; Keep both shows, disabled, for
     3b), its warnings and what it needs (set in each environment's Vault, Storages, Mail and
     Members), then Import N items: one commit, saved to Development for Build. A change that
     affects existing data is listed to confirm; a failed run shows its log.
   - **Where:** the Model Builder (under New from file: Import…, and Export… for the selected
     saved model, file type or shape); the App Builder's Navigation Builder (Import…, and
     Export… for the selected page); Pipelines and Workflows (Import in the list's actions, Export
     in the editor's, for the one open as saved). Each is off while there are unsaved changes;
     after an import, the builder reads the project again.
   - Tests: `e2e/pieces.spec.ts` (a fake server): a workflow's export with a dependency unticked
     (the request and the download's name), and an import with a clash answered Replace.
6. **NuGet feeds and node packages by id.** *Committed (a69c38f).* Decided 2026-11-27: one
   record per project (not in each automation), and Install by id in Automations now (browsing a
   feed comes later).
   - **Feeds** (`Sharing/PackageFeeds`, table `gears_package_feeds`): nuget.org until others are
     set; each a v3 feed's `index.json` (its package base address) or a folder of `.nupkg` files
     (as a local NuGet feed keeps them); a private one with a user name and a password or token
     (Basic auth), protected by the install's `ISecretProtector`, never sent back. Tried in
     order; the newest stable version when none is given. What's fetched is checked as a pushed
     package is (`NodePackageFile.Read`) and must be the id asked for.
   - **The record** (`Sharing/NodePackageSources`): `.gears/nodes/packages.json`, each package's
     id, version and feed (none for one pushed with the CLI). Exports name each package's feed
     from it (and don't carry the file); an import refuses files in `.gears/nodes`.
   - **Imports** fetch the packages the project hasn't (at that version) before the save, so one
     no feed has stops the import before anything's written; they're written in its one commit.
     A piece names only the packages its automations' nodes come from (by the node palette, when
     it knows them all).
   - **Routes:** `GET /api/package-feeds` (anyone signed in), `PUT` (Administrators);
     `POST /api/projects/{id}/node-packages` (Builders): one commit.
   - **Studio:** Administration › Package feeds (add, order, user name, password set or taken off);
     Add a node package… in the node palette (pipelines, Builders on Development): an id, a
     version or the newest, a feed or the first that has it; the palette reloads, and Read them
     lists its node types.
   - Tests: `PackageFeedsTests` (Core: feeds kept and protected, a folder feed, a v3 feed with
     Basic auth, the record, the newest version), the server test (feeds through the routes, a
     package added by id, an export naming its feed, a new project fetching it, a missing one
     stopping an import), `e2e/package-feeds.spec.ts`.
7. **Exit test.** *Committed (b19229c).* `ProjectExportExitTests` (generated data, not the
   project-tracker sample): a project with models (a relation, a file type in a category), a
   shared query and a page reading it, a Record files component on a storage with a folder rule,
   a page limited to a group, breadcrumbs, a theme and a logo, and two workflows (one listing the
   storage's files, one with a secret) is exported through the route (naming its secret, storage
   and group), planned as all New on SQLite, made into a new project and built; its secret,
   storage location and group are set in Development and the storage tests well; it has the
   design (the relation, the category, the menu's access and breadcrumbs, the theme, the logo);
   its page reads through its own copy of the query; a file uploaded to the new location's
   folder is typed by the imported rule and the workflow lists it; and planning the same export
   again finds everything the same.
