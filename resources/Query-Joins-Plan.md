# Joins in the Query Builder: a plan (2026-11-22; steps 1–5 built)

The Query Builder reads one model. This plan adds joins: first along the relationships the schema
already has, then by matching fields where no relationship exists, so a query can read
`Order.Total` beside `Customer.Name`, or match `Invoice.CustomerNumber` to `Account.Number`.

## What there is today

- **The query model** (`Ternary.Data.Query.QueryModel`) has one `Source`, with Columns, Filter,
  Group By, Aggregates, Sort, Skip and Take. Fields are named as the schema names them, not as
  they're stored.
- **Translators** write it for PostgreSQL, SQL Server, MySQL and SQLite (SQL), MongoDB (a `find`
  command) and LiteDB (its SQL-like language; grouping is done in memory by `QuerySummarizer`).
- **Relationships** live in the model (`RelationModel`): has one (`Order.CustomerId`), has many
  (a single-sided one keeps `OrderId` on the target), many-to-many through a join table, and
  embedded models in document databases. A dataset property is a relationship too.
  `QuerySchema.Build` already lists the foreign keys each model holds.
- **The Studio's Query Builder** has a Join tab, empty for now, beside Filter, Group By, Total and
  Sort.
- **Saved queries** made in the builder feed pages' components (tables, charts) through data items.

## Decisions (the user, 2026-11-22)

1. **Two join kinds:** **Only matching rows** (an inner join) and **Keep rows without a match**
   (a left join). No right or full joins.
2. **Any join is allowed, to the "many" side too.** Customer › Orders gives one row per order;
   the Join tab says the rows multiply and points to Group By and Total.
3. **Where the database can't join, LiteDB joins in memory,** with a row limit. Joins across two
   data sources (the Project Database and an External Data Source) come later.
4. **A manual join matches equal field pairs:** one or more pairs, each of compatible types
   (key with key, text with text, numbers with numbers, dates with dates). No ignore-case, trim or
   range matches.

## The design

### The query model

- **`QueryModel.Joins`**, a list of `QueryJoin`, each with:
  - **`Name`**: what its fields are called by, unique in the query (`Customer`, `Orders`). By
    default the relationship's or the model's name.
  - **`Source`**: the model it brings in.
  - **`From`**: what it attaches to: empty for the main model, or an earlier join's name, so
    joins chain (Order › Customer › Region).
  - **`Kind`**: `Inner` or `Left`.
  - **`Relation`**: for a join along a relationship, the relationship's name on `From`'s model (or
    the inverse's, for the other direction). The match is worked out from it when the query runs,
    so it follows renames.
  - **`On`**: for a manual join, the field pairs: a field of `From` and a field of `Source`.
- **Joined fields are named `{Join}.{Field}`** (`Customer.Name`) in Columns, Filter, Group By,
  Aggregates and Sort. A name without a dot is the main model's, so every saved query keeps
  working.
- **Result columns** are named the same way (`Customer.Name`). With no Columns chosen, a joined
  query returns the main model's fields and then each join's, in join order.
- **`QuerySource`** gains nothing; the translator is given every source the query names
  (`Translate(query, sources, dialect)`), and the old one-source call stays.
- **Errors** (`QueryException`) for: a join name used twice, a `From` that isn't an earlier join,
  an unknown relationship, a pair of incompatible types, and a field of a join that doesn't exist.

### Joins along relationships

From a model, the Join tab offers each relationship in both directions:

| Relationship | From Order | From the other side |
|---|---|---|
| Has one (`Order.Customer`) | Order › Customer: one | Customer › Orders: many |
| Single-sided has many (`Order.Lines`, `OrderId` on the line) | Order › Lines: many | Line › Order: one |
| Many-to-many (`Ticket.Tags`, a join table) | Ticket › Tags: many | Tag › Tickets: many |
| Dataset property (`Ticket.Priority`) | Ticket › Priority: one (or many, multi-select) | — |

- **A many-to-many** joins through its join table, which the query never names.
- **Embedded models** (MongoDB, LiteDB) aren't joins: they're already in the record. Their fields
  stay out of the builder for now, as today.
- **External Data Sources' relationships** (their foreign keys, found by Check again) join within
  that source's database.

### Manual joins

- **"Match fields…"** in the Join tab's Add menu: choose the model, then pair fields. The field
  lists only offer fields whose type fits the other side.
- **A model can be joined more than once** (`Billing` and `Shipping`, both Address), each under its
  own name.

### Per database

- **SQL databases:** `INNER JOIN` / `LEFT JOIN … ON …`, each join's table aliased by its name.
  Grouping, totals, sorting and paging work over the joined rows as today.
- **MongoDB:** a joined query becomes an aggregation: `$lookup` per join, then `$unwind`
  (`preserveNullAndEmptyArrays` for Keep rows without a match), then the filter, grouping, sort
  and paging stages. A query without joins stays a `find`.
- **LiteDB:** the main model's matching rows are read, each join's rows are read and matched in
  memory (`MemoryQuery` grows the joins), and grouping and sorting follow as they do today. A
  query that would read more rows than the limit stops with a message.
- **Filters on joined fields** go where the database can use them: in SQL, in the `WHERE` (a left
  join's conditions on the joined side stay in the `WHERE`, so they behave as the builder shows
  them: "Customer.Region is North" drops rows without a customer).

### The Studio

- **The Join tab** lists the query's joins, each a card: its name, the model, Only matching rows or
  Keep rows without a match, and its match (the relationship, or the field pairs).
  - **Add join** opens a menu: **Related** (the relationships of the main model and of each join,
    marked one or many) and **Match fields…**.
  - **A join to the many side** shows a note: "Each Order gives one row per Line. Use Group By or
    Total to count or sum them."
  - Removing a join that other tabs use asks first, and removes those conditions, groups and
    totals with it.
- **Field pickers** in Filter, Group By, Total, Sort and the columns list group fields by source:
  the main model's first, then each join's under its name.
- **The tab's badge** counts the joins.

### Pages and the API

- **Saved queries with joins** feed tables and charts like any other. Like every saved query,
  they're read-only on pages: an Editable table or a form needs a model, not a saved query.
- **Data items made from a model** (not a saved query) don't join; a page that needs joined data
  uses a saved query.
- **The API Builder's model calls** don't change.

## Steps (a review after each)

1. **The query model and SQL.** `QueryJoin` in Ternary.Data.Query, joined field names, validation
   and the SQL translator (all four dialects), with tests per dialect. Manual joins and joins along
   has one and single-sided has many.
   - **Built (2026-11-22):** `QueryJoin`, `JoinMatch`, `JoinKind` and `QueryValues.CanMatch`;
     `Translate(query, sources, dialect)`. The translators read only `On`: a join with a
     `Relation` and no pairs is refused, so Gears fills them in (step 2). MongoDB, LiteDB,
     `LinqTranslator` and `MemoryQuery` refuse joins until step 4. Tests:
     `Ternary.Data.Query.Tests/JoinTests.cs`, and a run on a real SQLite database
     (`SqliteSpecificTests.JoinedQueries_RunOnSqlite`).
2. **Relationships in Gears.** `QuerySchema` describes each model's relationships (both
   directions, many-to-many through the join table, datasets); `QueryService` resolves a join's
   `Relation` into its match and passes every source to the translator; Database Data Sources join
   within their database. Integration tests on SQLite and PostgreSQL.
   - **Built (2026-11-22):** `QueryRelations` (`Of` for the Project Database, `OfDatabase` for a
     Database Data Source, `Expand` before translating) and `QuerySchema.Datasets`. The schema
     route gives each source its `relations` and lists the `datasets` to join.
   - **Relation names:** a relation's own name (`Customer`, `Lines`); its other side, when the
     target doesn't list it, `{Model}.{Relation}` (`Order.Customer` from Customer).
   - **Join tables come from the EF model snapshot** (`JoinTables`), not from naming rules: EF
     named Order.Tags' column `Order1Id`, since the Tag dataset has an `Order` property. A
     many-to-many saved but not built has no table there yet, so it isn't offered. A model
     joined to itself through a many-to-many isn't offered (its two columns can't be told apart).
   - **A many-to-many is two joins:** a hidden one to the join table (`{Join}~`), then the
     target. Without chosen columns, the join table's are left out.
   - **A join whose relation is gone** keeps the fields it was saved with, if it has them;
     otherwise it says to choose what it joins again.
   - **Not joined:** one-to-ones (EF picks the key's side), lists stored with the record, and
     embedded models.
   - Tests: `QueryRelationsTests` (Core) and `QueryJoinTests` (Server, Integration: SQLite, and
     PostgreSQL when `GEARS_TEST_PGSQL` is set).
3. **The Studio's Join tab** and the grouped field pickers; joined queries saved and run. A browser
   check.
   - **Built (2026-11-22):** `JoinEditor.vue` on the Join tab. **Add join** lists the main
     model's relationships and each join's (one or many per row), then **Match fields…**. A new
     join keeps rows without a match, so adding one never hides rows; it can be switched to only
     matching rows.
   - **A relationship join** says what it matches (`Order.CustomerId = Customer.Id`, or "through
     OrderTag"), and notes when its rows multiply. It keeps its matched fields with it, for when
     the relationship is renamed.
   - **A matched join:** the model (datasets included), what it's joined to (the main model or an
     earlier join), and pairs of fields, the joined side offering only fields of a fitting type.
     Pairs still to choose are left out of the query and the saved definition.
   - **Names** are committed when the field is left or Enter is pressed; renaming carries through
     to the columns, conditions, groups, totals, sorts and joins made from it. **Removing** a join
     removes the joins made from it and what names their fields, asking first when anything does.
   - **The other steps** list joined fields under their join (and the main model's under its name).
   - Joins aren't offered on files queried in memory, nor on MongoDB and LiteDB (step 4).
4. **MongoDB and LiteDB:** the aggregation for MongoDB, the in-memory joins for LiteDB with their
   row limit.
   - **Built (2026-11-22):** MongoDB as an `aggregate` (`$lookup` and `$unwind` per join, the
     filter first when it names only the main model's fields, columns aliased `c0`…). LiteDB
     through `TranslatedQuery.Joined`: Gears' runner reads each collection whole, at most
     `QueryRunner.MaxJoinedRecords` (50,000, the open question's guess) each, and
     `MemoryQuery` joins, filters, sorts, pages and totals. Numbers match by value (7 = 7.0); an
     empty value never matches, as in SQL. The Studio offers joins on both.
   - **MongoDB projects have no relationships** (Gears doesn't allow them there), so their joins
     match fields; a MongoDB Database Data Source joins along its foreign keys.
   - **On LiteDB,** a has one joins by the key property Gears generates (`CustomerId`, which pages
     set); a single-sided has many by `OrderId` on the lines, which LiteDB doesn't keep in step
     with the order's list by itself.
   - Tests: `JoinTests` (Ternary.Data.Query: the MongoDB pipeline, the LiteDB reads, joins in
     memory), `QueryTests` (Gears Core: LiteDB on a real file, and MongoDB when
     `GEARS_TEST_MONGODB` is set) and `QueryJoinTests.LiteDb_joins_along_a_relationship_in_memory`
     (a LiteDB project).
5. **Pages:** joined saved queries in tables and charts, joined columns read-only. The exit test:
   a project with Orders, Customers and an unrelated price list, queried through a relationship
   and a manual join on each provider, and shown on a page.
   - **Built (2026-11-22):** the Page Builder's schema gives a joined saved query its `fields`
     (its translation's columns, the joined ones named by their join), so tables, charts, cards
     and the page check know them; the Studio's `fieldsFor` takes them. Saved queries were
     already read-only on pages (Editable tables and forms refuse them), so nothing changed there.
   - **The page check now checks a saved query's table columns** against its fields when they're
     known (a joined query's own, or its model's); before, a saved query's columns weren't checked.
   - **The exit test** (`QueryJoinsExitTests`): orders, customers (along the relationship) and a
     price list (matched by the customer's tier, a left join), in a shared saved query; the page
     saves with the joined columns and refuses one that isn't there; a table reads the rows, a
     chart the totals per customer. On SQLite, LiteDB and PostgreSQL (`GEARS_TEST_PGSQL`).
   - **Not on a MongoDB project:** a project whose own database is MongoDB doesn't build (its
     database step calls relational migrations: "Relational-specific methods can only be used
     when the context is using a relational database provider"), before and apart from joins.
     MongoDB's joins run on a real server in `QueryTests.MongoDb_joins_with_lookups`.

## Open questions

- **The LiteDB row limit:** 50,000 records read per collection (built in step 4); a collection with
  more says so. Raise it if real projects need it.
- **Column names on pages:** `Customer.Name` as the column's key, and "Customer Name" as its
  default heading?
- **Later:** joins across two data sources (in memory), and suggesting a relationship when the
  same manual join is saved more than once.
