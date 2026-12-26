# Terms Glossary

# General

## Gears

Gears is an application builder designed to be both low-code friendly and code-first friendly. It is comprised of foundational components from the Ternary libraries, like Gears.Data, Gears.Code.

### Instance

A Gears Instance is the customer’s Gear implementation, ranging from the Gears Studio, Projects, Configuration, and databases, encompassing the entire solution.

### Studio

The front-end application used to build projects, views, etc.

### Project

Represents a project inside of the Gears implementation, editable from studio, produces an application.

#### Dataset

A list of values that a model's properties choose from, such as Priority (Low, Medium, High). Defined under Schema > Datasets: a Text or Number value, select one or multi-select, whether app users may add new values, and whether promoting copies its values to the next environment. Each value has a **Data Value** (stored, of the dataset's type), a **Display Value** (text people see, even for numbers; unique, like the data value) and an **Order** (its place in the list, renumbered when values move); a dataset can instead keep its values sorted by either value, up or down. Each dataset becomes a class with `Order`, `Value` and `DisplayValue`, and its values live in the Project Database. A property of the **Dataset** kind links to it (a has one, or a many-to-many for multi-select). Later a dataset can be backed by a saved query instead.

## Application

Represents a front-end UI for a project, It will not be a required feature for every project, some projects will be entirely data driven.

### API

A project’s back-end API to search data from the primary database as well as other data sources.

Gears builds and runs a project’s API for each of its environments (Development, Testing and Production); the Studio starts and stops it. An Application, when a project has one, works through its API.

### Owned

A qualifying term to designate that a item is owned by the project, not an integration with another system.

# Data

## Database (Generic)

Representing a database source, generic. Gears has an operation database for storing configuration where as the constructed apps have a separate database.

### Gears Database

The per customer database that contains user information, licensing, app configuration

### App Database

Representing specifically the constructed application’s primary database, would also known as the **Project Database**.

### Project Database (Preferred)

Synonymous with **App Database**, **Project Database** is the preferred terminology.

### External Database

Projects can have external databases but those will more prominently be called a **Database** **Data Source**.

### Owned Database

A supplemental database to the project database that the project owns, can create, build migrations, and perform all functionality that the can be done on the Project database.

## Data Source

Representing an external (to the project) source of data. This could be a file, another database, or an API.

### File Data Source

A file data source would be any file that contains data to be used inside of the project, ie. `csv`, `xlsx`, and other that will eventually be supported.

### API Data Source

An external API that provides access to another set of data.

### Database Data Source

An external database connection to another database. Besides the providers a Project Database can use, it can connect to DuckDB, Snowflake and Azure Cosmos DB, which are only for Database Data Sources.

### Read-Only Data Source

A qualifier for external data sources indicating there should be no modification of data, which will exclude functionality for CRUD operations.

### Embedded Model

A model for part of a document database's documents (MongoDB, LiteDB, Azure Cosmos DB), such as an order's address or its lines: saved inside the documents of the model that embeds it, not in a collection of its own, so it has no key and is read and written with that model's records. Gears reads one from each nested object it finds when it samples a collection.

# File Storage

Gears stores and retrieves files in its own Database File Storage and in **Connected Storage**: shares and paths, S3-compatible buckets, and file services. One **File Catalog** tracks them all. Planned 2026-11-23 in `resources/File-Storage-Plan.md`, except Database File Storage, which is built. The terms below replace the earlier "External File Storage" and "API File Storage" entries.

### Database File Storage

Each project database provider has a file storage component, designed for smaller files and quick access. The files' content is kept in the environment's Project Database as chunks. It's the **App files** drive in the File Explorer.

### Connected Storage

A storage outside the Project Database that the environment uses for files:
- a **path**, meaning a local folder or a UNC share reachable from the server (and from the Worker, for pipelines);
- an **S3-compatible** bucket;
- a **file service** through its connector: SharePoint, OneDrive, Google Drive, Dropbox or Box.

It's listed in `.gears/storage.json`. Each environment's location and credential are in its Vault. A connected storage is one of two kinds:
- **Managed:** the app owns it. Gears creates the folder, bucket or library, and only Gears and the app write to it, so the catalog is always current.
- **Connected:** it's managed elsewhere, and other systems and people write to it too. The catalog mirrors it through **Scans**.

Either kind is writable unless the Builder marks it **read-only**, as with a Read-Only Data Source.

### Drive

A storage as the File Explorer shows it: a top-level folder holding that storage's folder tree. A file moved to another drive lives in that drive's tree, and nothing is left behind.

### File Catalog

The records Gears keeps about every file in every storage, in the environment's Project Database (the `storage` schema). For each file it holds:
- its name, size, type, path and hash;
- the storage's own metadata;
- its tags, file type, links and history.

A file's **catalog id** is its identity: it stays the same when the file is renamed or moved, even to another drive, so its links and metadata follow it. Holds and permissions are enforced in the catalog, so every route (the app, the API, nodes, code) obeys them. A file a Scan no longer finds is marked **Missing**.

### Scan

A pipeline that reads a connected storage into the File Catalog. It lists what's new or changed (through the system's change feed where it has one), records it, and marks files that are gone as Missing. It also raises the File arrived, File changed and File missing triggers. An **Index** pipeline is made from a template when a connected storage is added, and it runs hourly by default.

### File Type

A model in the **Model Builder** whose records describe files, such as Contract (Counterparty, Signed on, Expires) or Invoice (Vendor, Number, Amount). Each record is keyed by the file's catalog id, and its form is the file's metadata form. A file has exactly one file type:
- **Unclassified** until it's classified. Unclassified is a system file type with no fields.
- Everyone who may see a drive sees its Unclassified files, and Editors and up may classify them.

A file type is set in one of these ways:
- by a file component's **Classify** setting: Fixed (pre-assigned), Ask (a form during the upload; several files share one answer) or None;
- by a storage's **folder rule** in `.gears/storage.json`;
- by a node;
- by a person in the File Explorer.

### File Category

A group of file types, such as HR (Employment Contract, Review, Timesheet). A file type is in exactly one category, and a file's category comes from its type. Access to files is given by category to **User Groups** and roles: see, add, change metadata, move, delete and manage holds. A category can also hold a default retention rule. The reserved categories hold the system's own file types: **Unclassified** holds the Unclassified file type, and **Data Sources** holds the **Data source file** type, which Gears gives every External Data Source's file. A file type model chooses its category in the Model Builder; the categories themselves are made under Schema › File Categories. Not to confuse with **Category (removed)**, the earlier group of models.

### File Link

A link from a file to a project record, such as a drawing to Project 1042. One file can link to several records, and one record to several files. File and Files properties write links as records are saved, which marks files **Attached**, or **Orphaned** when no link is left. A link can also be made without a property:
- in the File Explorer;
- by the Link to record and Match files nodes;
- through the API.

### File Explorer

The app page for browsing every drive a person may see: a folder tree, a file list, and an info panel with Details, Metadata, Tags, Linked records, History and Retention. The Builder switches it on and gives it roles; it isn't a page in the Page Builder. It's `TFileExplorer` in Gears UI, which the Studio's file storage page uses too.

## Records Management

### Retention Rule

How long a file type's files are kept and what happens next, such as "keep 7 years after Signed on (or a linked record's Closed on), then review" or "then dispose". It's set per file type, or as a category's default.

### Hold

A lock on files that stops them from being changed, moved or disposed of by anyone or any node, such as a legal hold. It's placed on files, a folder, a file type or a query. A **declared record** is locked the same way, permanently. On connected storage, Gears can't stop a change made outside it: the next Scan finds it and flags it.

### Disposition

The end of a file's retention: the files that are due go to a **disposition review** (an Automation Review), and the approved ones are disposed of, meaning deleted or purged. Each disposal writes a **disposal certificate** (what, when, under which rule, approved by whom), which is kept after the file is gone.

## File Properties

A model's property of the **File** kind holds one file kept in the environment's File Storage: its value is the file's id, name, size and type, as JSON. One of the **Files** kind holds several: a list of those values, kept on the record as an Array is. A form edits either with a File input (several files with **Several files** on), and a table shows the files' names, each linked to its download. Files aren't filtered or sorted on.

# Search

Planned in `resources/Search-Plan.md` (2026-12-23); the database search and its UI (SR1, SR2) and the search pipeline (SR3) are built.

## Database search

A search run as the Project Database's queries (or an External Data Source's), with no search engine: every project has it. A search is a form, built and then run: a model (or Files), criteria on its properties with the comparisons that suit each one's type, and plain text matched against its text fields. Files are also found by tag, by a metadata property (`Metadata.source.pdf.author`) and by the records they're linked to. It has no ranking, typo tolerance or facet counts. Who may search a model is model access's **Search** operation, which follows Read unless it's turned off; files follow their File Categories' grants.

## Search component

A page component: the search form on one model (or Files, or any the reader may search), with its results below it, or a table's through the table's **Set criteria** (`{{ search1.filter }}`). A result's Select event can open its record.

## Search settings

`.gears/search.json`: the models whose search differs from the default (searchable, over every text field, titled by the field that names their records). A model can be left out, or given its own fields, facets and title.

## Search engine

A connected OpenSearch (SR4) or Elasticsearch (planned, SR6) server, as a connector, named by the search pipeline's Index for search node. Its **search indexes** are what Gears keeps in it for one environment: `{prefix}-{project}-{environment}-records` and `-files`. Once they're built, it answers the environment's searches; the **Search card** on the Environment page shows them and rebuilds them.

## Search pipeline

The pipeline that keeps an environment's search indexes up to date, in the project's Worker, made from the **Set up search** template: its Search changes trigger fires when records or files changed (the records' changes are queued, the files' are the catalog's events), and each night it rebuilds the indexes and switches to them. Not the same as a storage's **Index pipeline**, which scans a storage into the catalog.

# Studio Terms

## Schema

When referring to a database, or data model, the term schema will represent the collection of models together inside of a project. Where schema is needed to describe a functional database feature, “database schema” will be used to add clarity.

### Model

A model, or entity represents a collection of data in a single class. Specifically, one model will become a C# class. Models will be built inside of the **Model Builder**

### Shape / Model

A model that only describes a structure, with no table or migrations: what data must become, such as a target system's records or a file to export. It's built in the **Model Builder** like any model, pulled in from an external connection or a file, or designed. Pipelines map their data onto it (see Automation). Planned 2026-11-17.

### Base Interface

The C# interface every model in a project implements, named from the project: “Online Shop” becomes `IOnlineShop`, “Helpdesk” becomes `IHelpdesk`. It gives the project one database context, and the segment of the API’s routes (`api/online-shop/…`).

### Category (removed)

Formerly a named group of models within a schema, each with its own interface. Removed 2026-11-01: a project’s schema is one list of models sharing the project’s **Base Interface**.

### Model Builder

The user interface for building models. In the Studio's menu it's **Models**, under **Schema Builder** (renamed 2026-11-11).

### Join (query)

Another model brought into a Query Builder query, on its Join tab. A join either follows a **relationship** the schema has (Order › Customer; from the other side, Customer › its orders; a dataset; a many-to-many through its join table) or **matches fields** that are equal (Invoice.CustomerNumber = Account.Number). It keeps **only matching rows**, or **keeps rows without a match**. Its fields are named by the join (`Customer.Name`). A join to the "many" side gives a row per match. A Database Data Source's models join within their own database (Query-Joins-Plan).

## Application

see: Terms Glossary

### App Builder

In the studio context, the App Builder will be used to describe a feature of building out a front-end UI for the project. It brings together the **Theme Designer**, the **Navigation Builder**, the **Page Builder** and the **Module Builder**. It only shows when the project’s **Has Application** setting is on. External Data Sources are a data feature, not part of the App Builder.

### Theme Designer

Used for customizing the theme of an application, such as color scheme, logo, navigation orientation, and compactness of the layout

### Navigation Builder

A tool for ordering and configuring pages, configuring security on pages, ect

### Pages

Pages are a configurable element for Applications. They have have child pages. They can be configured in the Page Builder

### Page Builder

Lays out a page from modules and loose components, on a grid (similar to Retool). It replaced the View builder, which was removed on 2026-11-07.

### Component

A building block of a page or a module: a table, data grid, chart, stat card, form, detail and more later. Each has its own settings, and one that shows data is given a saved query. A component can sit on a page directly (a "loose" component) or inside a module.

- **Table component**: records with search, sorting and paging; it can open a form or detail.
- **Editable table component**: a table whose cells are changed in place, with selectable rows, bulk actions, search and pages.
- **Data grid component**: labels and their values in a grid that reflows (Tabler's datagrid), for one record's details or a summary.
- **Chart component**: a line, area, bar, column, pie or donut chart of a query's totals.
- **Stat card component**: one number (a count, sum or average), with a label and a trend.
- **Form component**: creates or edits a record.
- **Detail component**: one record, read-only, with lists of its related records.

On a page, a component can follow the row selected in a table above it (master-detail).

### Canvas

The centre of the Page Builder: the page's main area, drawn with the app's own components. Components go one under another; **Columns** put them side by side. Its toolbar shows the page on a **desktop**, a **tablet** or a **phone** (each column's width for that device), and in a **density** to preview, without changing the theme.

### Columns

A component that puts others side by side: its columns, each holding components one under another. Each column has a width on a desktop, a tablet (the desktop's unless set) and a phone (the full width unless set): twelfths, **its content** (as wide as what's in it) or **the rest** (what's left of the row). Ready-made sets: halves, thirds, quarters, two thirds and one third, sidebar and content. Pages made before Columns were converted: components side by side became Columns.

### Inspector

The Page Builder's right-hand panel: the properties of the selected component, or of the page when nothing is selected.

### Frame

A component that belongs to the page rather than sitting on the grid: the **Side Panel**, **Modal Panel** and **Split Panel**. Each holds its own components.

- **Side Panel**: slides in from the right or left (Retool's drawer frame). Its components stack in one column.
- **Modal Panel**: opens in the middle of the page over an overlay (Retool's modal frame). Its components stack in one column.
- **Split Panel**: a fixed panel beside the main canvas, on the right or left, its components one under another (and Columns), with an optional resize handle (Retool's split pane frame).

### Containers

Components that hold other components. Each lays them out on its own 12-column **grid** (free placement, for dashboards; on a phone they go one under another), or in a **stack** (one after another, in a column or a row, with how they're spread and lined up, a gap, and wrapping). Their **Height** is **Fit content** (they grow with what's in them) or **Fixed** (what's in them scrolls).

- **Container**: a card with an optional header (a title) and footer (buttons), and a border.
- **Collapsible container**: a container whose header folds its body away and opens it again; Collapsed sets how it starts.
- **Stepped container**: steps, each holding its own components, with the steps across the top and Previous and Next below.

### Data item

A named piece of data on a page: what data the page works with, not how it's shown. It has one of three kinds:

- **Model item**: a model's rows (of the Project Database or an External Data Source), with the has-one relations each row includes (`row.Client`).
- **Record item**: one record of a model, found by its Record id (usually the page's address value, `{{ page.params.id }}`), read as `{{ order.record.Total }}` with `order.found`. A form edits a Record item.
- **Query item**: a shared saved query's rows.

An item has no filters, sort or transformer: each component reading it (a table, chart, card, list view) has its own, and reads its own page, sort or totals from it. It can refresh every so many seconds, and has load, error and (a Record item) notFound events. Named like a component (`openTickets`), unique on the page.

### Child item

A data item read through a Record item's relation, made when the relation is chosen as one of its related items: a has-one is a Record item (an order's Customer), a has-many a Model item (an order's Lines). It reads nothing while its parent has no record, and can have children of its own. A row added through a child Model item (an Editable table) belongs to the parent: it gets the parent's key.

### Container filter

A filter on a container, on a model: every component inside the container that reads a Model item of that model adds it to its own filters. How several components share one condition, such as a dashboard's date range. Its value can be fixed, a component's or an expression's.

### Page variable

A named value kept while a page is open (text, number, yes/no, list or object), set by event handlers and read by expressions.

### Expression

`{{ }}` in a bindable property, a handler's Only when or its values, reading the page's state: `{{ ticketsTable.selectedRow.Status }}`, `Save {{ nameInput.value }}`. A small language Gears evaluates itself, not JavaScript: names and their values, text, numbers, lists, arithmetic, comparisons, `&&`, `||`, `??`, `!`, `? :` and a few functions (`format`, `date`, `count`, `sum`, `join`, `lower`, `upper`, `round`). It reads components' values, data items, variables, `page`, `user` and `app`. Scripts (JavaScript) run separately, in a sandbox.

### Event / Method

What a component can report and what it can be told to do. A side panel reports `show` and `hide` (events), and can be told to `show`, `hide` or `toggle` (methods). Event handlers connect one component's events to actions, such as another component's methods (Page Builder phase 2).

### Event handler

What runs when a component (or the page, or a data item) reports an event: one action, such as Control component, Refresh data, Go to or Show notification. An event's handlers run in order. A handler can be turned off, run **only when** a value is set, **debounce** (wait for quiet, then run once), and have handlers of its own that run after its action: **Then**, and **If it fails** for actions that can fail (a save, a refresh; Confirm's Cancel).

### Toast

A notification kept on a page under a name, among its frames, so several handlers show the same one (`savedToast.show()`). **Show notification** is the action that shows a one-off notification with its own text. Both have a look (Neutral, Success, Warning, Error, or Custom: an icon and a color), stay 3, 5 or 10 seconds or until closed, and show where the page's **Notifications** setting puts them.

### Module Builder

Builds modules out of components.

### Module

A reusable collection of components, usually several, designed to be placed on many pages so the same thing isn't built over and over (for example, a customer summary: stat cards, a chart and a table). Changing a module changes it on every page it's on. It has its own data items and variables, and takes **inputs** from the page it's on (a customer's Id): variables the page sets on each **Module component** that places it. Its **data inputs** are Record or Model items the page gives it (a Record of Customer): the Module component maps each to one of the page's items, which the module reads as its own. The names inside it are its own; the page reads them through the Module component (`customerSummary1.ordersTable`).

(Earlier, "module" meant one table, form or detail view; those are now components.)

### Footer

The Application's footer: one strip under every page, built in the Page Builder (its **Footer** entry) and saved as `.gears/footer.json`. The Theme Designer turns it on and colors it (Layout tab); a page can turn it off (its **Show the footer** property). It holds components only, such as text, pictures, links and containers for them, with no data, variables or event handlers. It isn't a page, so it has no address, no place in the menu, and no access rules of its own.

# Members and Security

### Role

What a member may do in an environment. The roles are predefined: Viewer, Editor, Builder and up. A member's role can differ between environments. A model's grants and a File Category's can name Viewer or Editor as well as groups: that role exactly, not those above it.

### User Group

A named set of users on the server (Administration › Authentication › Groups), filled by hand or by an identity provider's group mapping. Projects give groups roles, and a member's role is the highest of their own and their groups'. Pages, models, saved queries and file categories are limited to groups by name; each environment can map a name to other groups, and a name it doesn't map is the group of the same name. It's distinct from a role: roles are fixed by Gears, while groups are defined by the organization, possibly outside Gears. Built per environment in File-Storage-Plan S6a (2026-11-24); moved to the server in Authentication plan AU12 (2026-12-19).

# Automation

Planned 2026-11-17 (`resources/Automation-Plan.md`); not built yet.

## Pipeline

A bulk, ETL-style automation: a trigger starts a long-running process over a large amount of data, queued and batched, run by the project's worker host. It usually follows five **stages**: Extract & Analyze, Organize, Transform & Map, Correction & Validation, and Import to Target.

## Workflow

An n8n-style automation: a trigger runs a few steps for one request or record, at once, on the Gears server. Not to be confused with a page's event handlers.

### Group (automation)

A folder in the side list of pipelines or of workflows, for organizing and classifying them. Groups are one level deep, and each item is in one group or in none (listed as **Ungrouped**).
- **Where they're kept:** `.gears/groups.json`, committed as soon as they change; they need no build.
- **System:** every project has a **System** group first, for Gears' own pre-built pipelines and workflows. It can't be renamed or removed, and nothing is moved into or out of it.
- **Not to confuse with:** a pipeline's **stages**, or the canvas's **Group** of nodes.

### Node type / Node

A **node type** is what a step can do: built in, written by a developer in C#, brought by a connector, or described by a **node template**. A **node** is a node type placed on a pipeline's or workflow's canvas, with its settings. (The Migrator's runner and step.)

A developer writes node types in a **node project** in the project's `nodes/` folder (from the `gears-connector` template, with `gears nodes new` in a clone; `gears connectors new` makes a [connector](#connector)), and sends it with `gears push`. The **Worker** is the host that runs a project's pipelines: `src/{Project}.Worker` in its code, whose files Gears keeps current, referencing the node projects. A **node package** (`.nupkg`) is a node project packed to share; one kept in `.gears/nodes` is referenced as a package (Project-Build-Plan decisions 4, 5 and 12).

### Source record

A pipeline's data as extracted, stored as a model in the Project Database and never changed afterwards.

### State

A pipeline work item's in-transit data, as JSON, passed from node to node. Only each node's changes are stored, so the item can go back to any point.

### Gate

A pipeline node where items wait for a person to review, correct or approve them.

### Credential

A named, typed entry in an environment's **Vault** for signing in to another system (an API key, a password, an OAuth 2 connection). A **service** credential belongs to the environment and is preferred; a **personal** credential is a person's own connected account, for when a system requires one. An OAuth 2 sign-in credential is connected once with **Connect**: Gears keeps its token with it in the Vault, and only the server refreshes it.

### Node template

A JSON description of a REST service (its sign-in, operations, paging and limits) that a generic node runs, so a connector to a well-known system needs no code.

### Connector

Everything Gears needs to work with one outside system, such as Google Drive or Microsoft 365, packaged as a .NET project that declares `[assembly: GearsConnector]`. It can provide any mix of these parts:
- **Authentication:** a credentials shape (the fields, kept in the Vault) and the functions that sign in, attach, refresh and test.
- **Functions:** the client holding every call to the system. Everything else calls it.
- **Capabilities:** generic interfaces Gears knows how to use. **Storage** makes it a connected storage and a drive. A **database connection** (planned) resolves a Database Data Source's connection on one of Gears' providers.
- **Nodes:** its node types, listed under its name in the palette.
- **Options:** pick lists for settings, such as choosing a site or a folder.

A generic layer underneath (`Gears.Connectors`) gives every connector the same discovery, credential kinds, OAuth, and HTTP handling (retries, rate limits, paging). A connector comes from one of three places:
- **Shipped** with Gears, such as S3 (`Gears.Connectors.S3`).
- **Installed** from a NuGet feed (planned).
- **The project's own,** in `nodes/` or as a node package.

The `gears-connector` template starts one. Planned as "integrations" on 2026-11-23 (File-Storage-Plan decisions 5 and 9), and renamed connectors on 2026-12-14 (Connectors-Plan). It supersedes the Automation plan's connector package.

### Configuration export and import

A project's configuration (such as its saved queries) exported as JSON and imported into another system. Planned for the next phase; saved queries are promoted to the next environment as part of it.