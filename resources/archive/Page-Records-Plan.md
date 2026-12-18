# Page records, expression filters and query placeholders: a plan (2026-11-27, decided)

A page opened for one record (Projects › a project › the Project page, with `?id=7`) should load
that record and let everything on it read its fields: `{{ project.Name }}` in a title, its id in
the filters of the data items that list its tasks, its files. Saved queries should filter by who's
asking and by dates relative to today. And the expression fields should offer what can be read
(a form's values, a module's components), which today works but isn't shown.

## What there is today

- **Data items** read a model (or a saved query) as rows for components; their state for
  expressions is only `loading`, `error` and `total`: never a row's values.
- **A data item's filters** are a field, an operator, and a fixed value or another component's
  value (skipped while it's empty); in a module, an input. Not an expression, so
  `{{ page.params.id }}` can't filter the tasks of the project the page is for.
- **Forms** load a record by an id (`recordId`, which can be `{{ page.params.id }}`) and expose
  `values`, `record`, `dirty`, `valid` and `mode` (`{{ projectForm.record.Name }}`); **modules**
  expose their components by name (`{{ customer1.ordersTable.selectedRow }}`). Both work, but the
  expression field's suggestions don't list them, so they're found by guessing.
- **The `{{ }}` language** (expressions.ts and PageExpressions.cs) has names and members, text,
  numbers, lists, arithmetic, comparisons, `&&`, `||`, `??`, `!`, `? :` and a few functions
  (format, sum, join, contains, round); no dates. It runs in the page, on what the page has.
- **Saved queries** (the Query Builder) filter by fixed values only, worked out nowhere: the
  server reads them as saved.

## Decisions (the user, 2026-11-27)

1. **Both ways to read a record:** a one-record data item by its own name
   (`{{ project.record.Name }}`), and one of them marked as the page's record, read anywhere on
   the page, its modules and its footer as `{{ page.record.Name }}`.
2. **Dates are functions:** `today`, `now`, `addDays(today, -30)`, `addMonths(today, -3)`,
   `startOf(today, 'month')`, `formatDate(x, 'yyyy-MM-dd')`, like the language's other functions.
3. **The person is matched by a field the builder chooses** (an Owner filled by a form's default,
   say), by whichever of `{{ user.id }}`, `{{ user.name }}` or `{{ user.email }}` the data keeps.
   No built-in CreatedBy.
4. **An empty filter value skips the condition** by default, as component values already do; a
   filter can say Match nothing or Match empty values instead. `??` (already in the language)
   gives a fallback value.

## Proposed

1. **One record, as a data item.** A data item can load **one record** of a model: Record id is
   an expression (`{{ page.params.id }}`). Its state then has `record` (the row, by field, null
   while loading or when there's none) and `found`, and its name reads it: `{{ project.record.Name }}`.
   A page can mark one such item as **the page's record**, read as `{{ page.record.Name }}`, so a
   module or the footer reads it without knowing the item's name. Forms can be bound to it
   rather than loading the record again. Its events: load, not found (to go back, or say so).
2. **Expression filters.** A data item's filter value can be an expression
   (`{{ page.record.Id }}`, `{{ page.params.status }}`, `{{ customerPicker.value }}`), worked out
   in the page as a component's value is, with **When empty**: skip the condition (the default,
   as component values do), match nothing, or match empty values. Changing what it reads reloads
   the item. Related lists follow: the Tasks of `{{ page.record.Id }}`.
3. **Query placeholders, worked out on the server.** A saved query's filter value can name
   `{{ user.id }}`, `{{ user.name }}`, `{{ user.email }}`, `{{ user.groups }}`, and dates: `{{ today }}`, `{{ now }}`,
   `{{ addDays(today, -30) }}`, `{{ addMonths(today, -3) }}`, `{{ startOf(today, 'month') }}`.
   The server works them out at each read for the person reading (the browser never sends the
   user), the same in the Query Builder's preview and on pages. When empty: as filters above.
4. **Dates in the `{{ }}` language** everywhere (pages too): `today`, `now`, `addDays`,
   `addMonths`, `addYears`, `startOf` and `endOf` (day, week, month, year), `daysBetween`, and
   `formatDate`, in the page's time zone for pages and UTC for queries unless set.
5. **The expression field suggests what can be read:** a form's `values` and `record` (with its
   model's fields), a module's components and theirs, a one-record item's `record` fields, the
   page's record, `user` and the date functions, as the field is typed.

## Steps (proposed)

1. **Dates and the language.** *Committed (4cf5545).*
   - **Both evaluators** (the Studio's `dates.ts` in `expressions.ts`, the server's
     `ExpressionDates` in `Expressions.cs`, which workflows and pipelines use too) and the page
     checker (`PageExpressions`) have `addDays`, `addMonths`, `addYears`, `startOf`, `endOf`
     (day, week from Monday, month, year), `daysBetween` and `formatDate` (yyyy, yy, MMMM, MMM,
     MM, M, dd, d, HH, H, hh, h, mm, ss, tt, 'text'), and the names `today` and `now`.
   - **Dates are text:** a date alone is `YYYY-MM-DD` and keeps to the calendar (no zone; a month
     added keeps within the month: Jan 31 + 1 is Feb 28 or 29); a moment is ISO 8601 and comes
     back in UTC (`2026-11-27T15:30:00Z`; one without an offset is UTC). A date in gives a date
     out, a moment a moment; anything else gives null (formatDate: empty).
   - **Where a moment's day matters** (startOf, endOf, daysBetween, formatDate, today) it's the
     browser's zone in pages and UTC on the server, unless a call sets one
     (`ExpressionDates.InZone`, for step 4's queries read where their reader is).
   - **`today` and `now` give way** to anything the expression reads with that name (a component,
     a field), so pages and items that have one keep working.
   - The expression field suggests them (they're in FUNCTIONS and GLOBALS); the App docs list them.
   - Tests: 33 shared cases (ExpressionCases.json: both sides, 116 in all), the Studio's own
     (`npm run test:expressions`: today, now, a moment's local day), `ExpressionDatesTests` (the
     server's clock and zones, the checker).
2. **One-record data items, and the page's record.** *Committed (30b7471).*
   - **The item** (`DataItem.One`, `RecordId`, `RecordField`, `PageRecord`): a model's item loads
     one record, the one whose field (Id unless Found by names another, a code or slug) is its
     Record id's value (an expression, `{{ page.params.id }}`). Its state adds `record` (by field;
     null while it loads or when there's none) and `found`; its events add Not found. One of the
     page's own one-record items can be **the page's record**: `{{ page.record.Field }}` anywhere
     on the page, in its modules (their runtime asks the page) and in the app's footer (the page
     reports it up).
   - **Read:** the page works out the Record id and sends it as `$record` with the item's other
     filter values; the server adds "field equals it" to the item's filters and reads at most one
     row. No id (or an empty one) reads none: a condition nothing meets.
   - **Rules:** one record comes from a model, not a saved query; it needs a Record id, checked as
     expressions are; only a one-record item has one, or is the page's record; the page's record
     is one of the page's own items, and there's one. `page.x.y` is only checked as an address
     value for `page.params` (it refused `page.record.Status` before).
   - **The Page Builder:** a model's item has Loads: Rows or One record; One record has Record id
     (an expression), Found by (Id or a field that compares as equal), and The page's record (for
     the page's own items; marking one unmarks the others).
   - Forms aren't bound to it: a form's record id `{{ page.record.Id }}` loads it again, which
     is fine for now.
   - Tests: `PageRecordsTests` (Core: rules, the read's condition), `PageRecordsServerTests` (a
     CSV source's record by Email through the route, none without an id, a saved page's item read
     by name, its Record id checked), `e2e/page-records.spec.ts` (the app: the title from
     `page.record`, another address, Not found).
3. **Expression filters.** *Committed (c013718).*
   - **A data item's filter** takes a fixed value, a component's, or an expression's
     (`DataFilter.Expression`: `{{ page.record.Id }}`, `{{ page.params.status }}`). The page works
     it out where the item is (its container's, or the page's) and sends it as `$expr{n}`, n the
     filter's place; a list's value goes as a list (for In). It changes as what it reads does:
     the tasks of the project the page loaded follow it.
   - **When empty** (`WhenEmpty`), for a component's value and an expression's: Skip this filter
     (the default, as before), Show no rows, or Rows where it's empty.
   - **Rules:** an expression has `{{ }}` and is checked as expressions are where the item is; a
     filter takes a component's value or an expression's, not both; When empty only for those.
     The server also checks a one-record item's Found by field is in its model and compares as
     equal.
   - A component's own filter (a table's, a search) stays fixed or a component's.
   - Tests: `PageRecordsTests` (the conditions, When empty, the rules), the server test (a CSV
     source filtered by an expression's value, none given: all, or none with Show no rows),
     `e2e/page-records.spec.ts` (an orders table following the page's record).
4. **Query placeholders.** *Committed (09e1968).*
   - **`QueryPlaceholders.Resolve`** works out a query's filter values that hold `{{ }}` (and
     Between's and In's values) with the server's evaluator, for a `QueryReader`: the signed-in
     person's `user.id`, `user.name`, `user.email`, `user.groups` (in the environment), and the
     dates in their time zone (the Studio sends it, as IANA; UTC when there's none or it's not
     known). A list fills In; an empty value leaves its condition out (and a group left empty
     goes); one that doesn't read is refused, naming the field. The saved query isn't changed:
     it's worked out each time it's read.
   - **Where:** a page's data item reading a saved query (`PageDataService`, for the caller of the
     page-data route), and the Query Builder's run and translate (its preview's SQL shows the
     values). The browser never says who's reading: a value it sends changes nothing.
   - **The Query Builder:** an fx button beside a filter's value makes it a placeholder (a date's
     starts as `{{ today }}`, others as `{{ user.email }}`); a placeholder is shown as text, even on
     a date field.
   - A saved query is read only for a signed-in person when it has placeholders (pipelines don't
     read saved queries).
   - Tests: `QueryPlaceholdersTests` (Core: who, lists, empty values, dates in a zone, errors),
     the server test (a saved query `{{ user.email }}` on a CSV source read by two people, each
     their own row; a value a page sends changes nothing).
5. **Suggestions.** *Committed (764e0e1).* The expression field (`ExpressionInput`) offers,
   as `{{ }}` is typed: `page.record.` the page's record item's fields; a one-record item's
   `record.` its fields; a form's `values.` and `record.` (and a table's, list's or chart's
   selected row or point) the fields of the item it reads; a Module component's components (with
   `hidden`), then theirs, as deep as modules go (their items' fields too); and, as before,
   `user`, `today`, `now` and the functions, the date ones included. Test:
   `e2e/suggestions.spec.ts` (the Page Builder over a fake server: each of them).
6. **Exit test.** *Built (awaiting review).* `PageRecordsExitTests` (generated data, real
   builds, records made through the running app): a Projects page lists the projects (a row's
   click goes to the Project page with its id); the Project page loads Apollo by `$record` (the
   page's record, its title `{{ page.record.Name }}`), lists its tasks by the expression filter on
   `{{ page.record.Id }}` (Gemini's for Gemini's id; none without one, by Show no rows), and none
   for an id there isn't; a file linked to Apollo is its Record files'; the app's runtime has the
   page as saved; and the saved query "My recent tasks" (`{{ user.email }}`, due since
   `{{ addDays(today, -30) }}`) gives Alan his two and Grace none (hers is 60 days old).
