# Triggers that know their model: a plan (2026-11-29, decided)

Most triggers should start from a model, a shape or a file type. Then the builder sees what an item
holds, the steps after it can pick its fields, and test data can be generated for it.

## What there is today

- **Triggers say little about their items.**
  - The File triggers give a fixed example (`Sends`), which the node's Input pane can fill in.
  - Manual, Page action and Schedule say nothing.
  - Record changed picks a stored model, but its item (`model`, `change`, `ids`, `records`) isn't shown.
- **Starting values for a first step** are typed as JSON in the Input pane. They're kept only while the
  editor is open (PipelinesPanel's `samples`), so a reload loses them.
- **Explorer action** takes Files, Folders or Either. Its File types are a free-text list of names.
- **Pickers:** the `AnyModel` picker already lists Project Database models, External Data Source
  models and shapes. File types are models flagged `fileType`.
- **Schema Builder › Event Triggers** is a "planned" stub. The Record changed trigger covers it.

## Decisions (the user, 2026-11-29)

1. **Web hook, File arrived, File changed and File missing stay as they are.**
2. **Manual and Page action gain a model:** an optional picker, grouped as Models, External Data
   Sources, File Types and Shapes.
3. **Schedule gets no model.** Its runs send `scheduledFor`.
4. **Record changed** keeps its model picker and adds File Types. It shows its item's shape and can
   generate test data.
5. **Explorer action:**
   - Takes becomes Files or Folders; Either goes.
   - One optional File Type replaces the list. Picked: only files of that type, and the item's shape
     includes its fields. Empty: any file, and the generic file shape.
   - Its item's shape shows as soon as a choice is made.
6. **Test data is rule-based:** values come from each property's type, name and limits, so it's
   instant and needs no AI or database.
7. **Runs are checked against the model.** A Manual or Page action run whose values don't fit
   (a required value missing, a value of the wrong type) fails at the trigger, saying why. Record
   changed's records come from Gears' own writes, so they fit already. Explorer action's file type
   filters which files it's offered for.
8. **Test data is saved with the flow:** in the node's definition, committed with the pipeline or
   workflow. Real runs never use it.

## Proposed

- **A grouped model picker:** `SettingPicks.ItemModel`, for any model, file type or shape, grouped in
  the Studio. Record changed's setting stays `Model` (stored models), with file types added.
- **The item's shape** comes from the trigger and its model:
  - **Manual:** the record's values.
  - **Page action:** `{ rows: [record], …values }`, since a workflow gets the rows; a pipeline gets
    one item per row.
  - **Record changed:** `{ model, change, ids, records: [record] }`.
  - **Explorer action:** `{ file: { …the file trigger's fields, fields: {…the type's} } }`, or `folder`.

  The node window's "What it sends" lists these fields, and the expression pickers after it use them.
- **Test data:** a Core generator makes N records of a model.
  - Text follows its property's name (Name, Email, Phone, City, Description…) and max length.
  - Numbers fall within any limits; dates are recent.
  - A dataset's property takes one of its values. Booleans and GUIDs are as expected.
  - A has-one is left empty.
  - The same seed gives the same records, so a regenerate is a deliberate choice.
- **Saved test data:** `NodeDefinition.TestData` (JSON, optional). The Input pane reads and writes it
  in place of the in-memory samples, for every first step, trigger or not. It shows as a change to
  save, like settings.
- **The run check:** before a Manual or Page action run starts, its values (or each row) are checked
  against the model's definition. That's the project's model JSON, so it works on the server's
  workflow runner and in the Worker. A failure names the property and the problem.

## Revision: writing {{ }} in workflows (the user, 2026-11-29)

The user couldn't get a value from a Page action's rows into an Email node.

**What went wrong:**
- **Two triggers fed the node** (Manual and Page action). Execute step ran over both sources' items
  together. Manual's empty item gave the subject "This is a test message !".
- **The Body used `{{ values.rows[0].Name }}`.** Expressions read an item's values directly, so it's
  `{{ rows[0].Name }}`. The Input pane's JSON shows each item as `{ "values": { … } }`, which made
  the `values.` prefix look right.
- **The fields are plain text boxes:** no completion, no preview, no list of fields.

**Decisions:**

9. **Page action gets a setting:** "Once per row" (the default) or "Once for all rows".
   - Per row: each selected row starts its own run, and the item is the row (`{{ Name }}`).
   - For all rows: one run, and the item holds `rows` (`{{ rows[0].Name }}`). This is for a
     summary or a bulk action.
   - A pipeline already gets one item per row.
10. **Execute step runs over the source shown.** With several sources, the Input pane's source
    picker decides which items run, so what's on the left is what runs.
11. **The `{{ }}` fields in workflows get completion, a live preview and a field picker.**
    - Typing `{{` closes it and offers the input's names and the functions.
    - Under each field, its value on the first input item shows, or what's wrong.
    - An "Insert field" menu lists the input's fields.
    - The names come from what the node gets: the last execution of the steps before it, else
      the trigger's test data, else its model's shape.
12. **The Input and Output JSON show the values only:** what expressions read. The fields' results
    (Ok, Needs review) stay in the Table view.

## Found while building

- **Step 2:**
  - **No new picker was needed.** The existing `AnyModel` picker already lists file types (they're
    models flagged `fileType`), so Manual and Page action use it. Record changed's `Model` picker
    lists stored models, which include file types. The Explorer action's file type uses a new
    `FileType` picker, which lists file types only.
  - **File type records do raise Record changed.** The File Explorer's Set type and its fields
    write through the same model layer as workflow writes, so a file type's record being created
    or changed starts a run. Taking a file's type off deletes the old type's record, and that
    raises nothing.
  - **Older Explorer actions:** a saved `Either` reads as Files, and a list of several types reads
    as the first; the pipeline's checks warn about both. A list of one type reads as before,
    without a warning. Both settings stay readable but aren't offered (`[Browsable(false)]`).

## Steps

1. **Remove Schema Builder › Event Triggers.** Its entry, and its stub text.
2. **Model settings (Core).**
   - Manual and Page action get an optional `Model` (ItemModel).
   - Record changed's model may be a file type. To check while building: whether file type records
     changed through the File Explorer raise the event. If they don't, say so in the node's
     description, or make them.
   - Explorer action: Takes is Files or Folders, and an optional `FileType` replaces the list.
     Saved flows with `Either`, or with a list of types, are read as Files with the first type, and
     the canvas says so.
   - Pipelines tests for the settings and the reading of saved flows.
3. **Item shapes and the test data generator (Core + an endpoint).**
   - `POST /projects/{id}/automation/trigger-items` takes `{ type, settings, count }` and returns the
     shape (fields) and `count` generated items.
   - Pipelines tests for the generator: types, limits, datasets, the same seed. Server tests for the
     endpoint.
4. **Test data saved with the flow.**
   - `NodeDefinition.TestData`.
   - The Input pane reads and writes it, and Execute step and Run use it.
   - Server tests that it's saved and committed, and that real runs ignore it.
5. **Studio.**
   - The grouped picker.
   - "What it sends" from the shape.
   - Generate test data (how many, then generate; replacing asks first).
   - Explorer action's new settings.
   - Playwright tests.
6. **Execute step and the JSON view** (decisions 10 and 12): the source shown is what runs, and
   the JSON shows the values only. Playwright tests.
7. **Page action, once per row or for all rows** (decision 9). The setting, the page action's runs
   and the reply to the page, the test data's shape, and server tests.
8. **Completion, preview and field picker** (decision 11). The Page Builder's expression engine
   (`expressions.ts`, `completionAt`) is reused, with the node's input as the names. Playwright tests.
9. **The run check.**
   - Manual and Page action values against the model, on the server's runner and in the Worker.
   - Server tests: a missing required value, a wrong type, and rows that fit.
