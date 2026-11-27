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

1. **Dates and the language.** *Built (awaiting review).*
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
2. **One-record data items** (PageDocument, PageRules, PageDataService reading one by id with the
   item's model access, the runtime's state and events, the Page Builder's data item editor), and
   the page's record.
3. **Expression filters** (DataFilter's expression and When empty, the runtime working them out
   and reloading, the filter editor's expression field).
4. **Query placeholders** (the query model's filter values with expressions, worked out in
   QueryRunner for the reader; the Query Builder's value field and preview).
5. **Suggestions** in the expression field for forms, modules, records, user and dates.
6. **Exit test:** a Projects page lists projects, a click opens the Project page (`?id=`), which
   loads the project, shows `{{ page.record.Name }}`, lists its Tasks by an expression filter,
   its files, and a saved query "My recent tasks" filtered by `{{ user.id }}` and the last 30 days.
