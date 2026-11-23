# Terms Glossary

# General

## Gears

Gears is an application builder designed to be both low-code friendly and code-first friendly. It is comprised of foundational components from the Ternary libraries, like Ternary.Data, Ternary.Code.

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

An external database connection to another database.

### Read-Only Data Source

A qualifier for external data sources indicating there should be no modification of data, which will exclude functionality for CRUD operations.

### Embedded Model

A model for part of a document database's documents (MongoDB, LiteDB), such as an order's address or its lines: saved inside the documents of the model that embeds it, not in a collection of its own, so it has no key and is read and written with that model's records. Gears reads one from each nested object it finds when it samples a collection.

# File Storage

Gears can store and retrieve files from it’s own file storage systems, external file storage systems, or APIs.

## Project File Storage

### Database File Storage

Each project database provider has a file storage component designed for smaller file storage and quick access. It can also store metadata about the file.

### External File Storage

Future implementations will include owned external file storage through s3 compatible APIs, direct folder & unc access.

## Integrated File Storage

### External File Storage

Future implementations will include external file storage through s3 compatible APIs, direct folder & unc access

### API File Storage

A harness for storing and retrieving files through another applications API.

## File Properties

A model's property of the **File** kind holds one file kept in the environment's File Storage: its value is the file's id, name, size and type, as JSON. One of the **Files** kind holds several: a list of those values, kept on the record as an Array is. A form edits either with a File input (several files with **Several files** on), and a table shows the files' names, each linked to its download. Files aren't filtered or sorted on.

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

A named piece of data assigned to a page, a container or a panel: a model (of the Project Database or an External Data Source) with its filters and default sort, or a saved query. Only the components under where it's assigned can use it, and each of them (a table, chart, card, list view, form) reads its own page, sort or totals from it. A module is made from a container with its data items. Named like a component (`openTickets`), and unique along the scopes above it.

### Page variable

A named value kept while a page is open (text, number, yes/no, list or object), set by event handlers and read by expressions. A container can have its own, seen only inside it, as its data items are.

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

A reusable collection of components, usually several, designed to be placed on many pages so the same thing isn't built over and over (for example, a customer summary: stat cards, a chart and a table). Changing a module changes it on every page it's on. It has its own data items and variables, and takes **inputs** from the page it's on (a customer's Id): variables the page sets on each **Module component** that places it. The names inside it are its own; the page reads them through the Module component (`customerSummary1.ordersTable`).

(Earlier, "module" meant one table, form or detail view; those are now components.)

### Footer

The Application's footer: one strip under every page, built in the Page Builder (its **Footer** entry) and saved as `.gears/footer.json`. The Theme Designer turns it on and colors it (Layout tab); a page can turn it off (its **Show the footer** property). It holds components only, such as text, pictures, links and containers for them, with no data, variables or event handlers. It isn't a page, so it has no address, no place in the menu, and no access rules of its own.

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

A developer writes node types in a **node project** in the project's `nodes/` folder (from the `gears-node` template, with `gears nodes new` in a clone), and sends it with `gears push`. The **Worker** is the host that runs a project's pipelines: `src/{Project}.Worker` in its code, whose files Gears keeps current, referencing the node projects. A **node package** (`.nupkg`) is a node project packed to share; one kept in `.gears/nodes` is referenced as a package (Project-Build-Plan decisions 4, 5 and 12).

### Source record

A pipeline's data as extracted, stored as a model in the Project Database and never changed afterwards.

### State

A pipeline work item's in-transit data, as JSON, passed from node to node. Only each node's changes are stored, so the item can go back to any point.

### Gate

A pipeline node where items wait for a person to review, correct or approve them.

### Credential

A named, typed entry in an environment's **Vault** for signing in to another system (an API key, a password, an OAuth 2 connection). A **service** credential belongs to the environment and is preferred; a **personal** credential is a person's own connected account, for when a system requires one.

### Node template

A JSON description of a REST service (its sign-in, operations, paging and limits) that a generic node runs, so a connector to a well-known system needs no code.

### Configuration export and import

A project's configuration (such as its saved queries) exported as JSON and imported into another system. Planned for the next phase; saved queries are promoted to the next environment as part of it.