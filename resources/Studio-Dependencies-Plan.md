# Studio dependencies plan

`npm install` in `src/Studio` prints seven deprecation warnings. They come from two packages:

| Source | Warnings | Used for |
|---|---|---|
| `exceljs` 4.4.0 | `inflight`, `lodash.isequal`, `rimraf`, `glob`, `fstream`, `uuid` | Gears UI's `.xlsx` file viewer. The Studio never imports it: it installs it as Gears UI's optional peer. |
| `@vue-flow/core` 1.48.2 | itself | The pipeline canvas: `PipelineCanvas.vue` and `PipelineNodeCard.vue`. It's now `@xyflow/vue`. |

`npm audit` also reports seven vulnerabilities, one critical. That one is Vite, and the fix is a patch
release, so it goes first.

**D0, D1 and D2 are done** (December 25, 2026): `npm audit` reports no vulnerabilities, and no
deprecated package is left. The table above is how it was before.

## Order

| Step | What | Size | Clears |
|---|---|---|---|
| D0 (done) | Patch Vite and DOMPurify | Small | The critical advisory |
| D1 (done) | Override ExcelJS's old dependencies | Small | Six warnings |
| D2 (done) | Move the pipeline canvas to `@xyflow/vue` 2 | Medium; the only step with code changes | The seventh warning |
| D3 | Decide on ExcelJS's future, in Gears UI | A decision | The need for D1 |

Each step is its own commit, so each can be reverted alone.

## D0: security patches

- `vite` 7.3.7 → 7.3.8. The advisory is remote code execution through a dev server that's exposed to
  the network. Until it's done, don't run `npm run dev` with `--host`.
- `dompurify` 3.4.15 → 3.5.2. Versions up to 3.4.18 have several sanitizer bypasses. This is a minor
  version, so check everything that shows sanitized HTML.
- Monaco has a DOMPurify of its own, and its newest release (0.58.0) still pins 3.4.17. Override it:
  `"monaco-editor": { "dompurify": "$dompurify" }`. Check the editor's hover text afterwards.

## D1: ExcelJS's dependencies

ExcelJS's last stable release was in October 2023, so there's no version to update to. Override what
it brings in, in `src/Studio/package.json`:

```json
"overrides": {
  "exceljs": {
    "archiver": "8.0.0",
    "fast-csv": "6.2.3",
    "unzipper": "0.12.5",
    "uuid": "11.1.1",
    "readdir-glob": { "minimatch": "11.0.27" }
  }
}
```

This removes all six warnings. The last entry is for `archiver` 8, which otherwise brings in a
`minimatch` with an advisory of its own.

- **Risk to the Studio: low.** ExcelJS's `browser` entry is a prebuilt file, `dist/exceljs.min.js`, with
  its dependencies already inside. Vite uses that one, so the overrides change what's installed and
  not what users run.
- **It doesn't patch the shipped file,** for the same reason. Any old code inside it stays until D3.
- **ExcelJS under Node is untested with these versions,** and they're major versions apart. Nothing in
  the Studio uses it there. Don't start without testing it.
- Overrides apply only in the project that has them. Gears UI's own install needs the same block.

## D2: the pipeline canvas

**Done 2026-12-25.** What differed from the plan below:

- No split into two components: `setupVueFlow()` provides the store from the canvas itself, and
  `viewport` is still on what it returns.
- `fitView`'s paddings are percentages that match v1's: 27%, 10%, 4.5% and 2.4%.
- v2 paints its own background in dark mode, so the canvas sets `--xy-background-color: transparent`.
- v2 shows a small "Vue Flow" link in the corner. `proOptions` can hide it; its makers ask for a
  subscription from those who do.
- The test is `e2e/pipeline-canvas.spec.ts`, and passed on both versions.

The plan as it was:

Replace `@vue-flow/core`, `@vue-flow/background` and `@vue-flow/controls` with `@xyflow/vue` 2.1.0. It
needs Vue 3.5.27 (the Studio has 3.5.44). Only two files use it, but v2 changes how state works.

**Where the work is**

1. **Nodes are controlled.** The canvas passes `:nodes` and `:edges` computed from the pipeline. In v2,
   one-way props mean the canvas applies every change itself; today `onNodesChange` handles only
   removals and selection, so dragging would stop moving nodes. Keep local `nodes` and `edges` refs
   bound with `v-model:nodes` and `v-model:edges`, and refresh them from the pipeline when it changes.
   The refresh must keep each node's `measured` size and mustn't undo a drag in progress.
2. **`useVueFlow(flowId)` is gone.** `useVueFlow()` takes no id and throws unless a provider is above it.
   `PipelineCanvas` calls it in the component that draws `<VueFlow>`, so split it: an outer component
   with `<VueFlowProvider>`, and the canvas inside. The outer one passes on the model, the events and
   the exposed methods (`add`, `removeNode`, `tidy`, `focus`, `nudge`, `startGroup`, `cancel`, `fit`,
   `fitAll`).
3. **`fitView` differs.** It takes node objects, not ids, and its padding is worked out differently.
   The four calls (padding 1.2, 0.25, 0.1 and 0.05) need setting again by eye.

**Renames**

| Now | v2 |
|---|---|
| Three packages, three stylesheets | `@xyflow/vue`, `@xyflow/vue/style.css` |
| `screenToFlowCoordinate` (3 calls) | `screenToFlowPosition` |
| `viewport` from `useVueFlow` | State moved to `useVueFlowStore()` |
| `@pane-ready` | `@init` |
| `NodeChange[]`, `EdgeChange[]` | `NodeChangeset`, `EdgeChangeset` (`getByType('remove')`) |
| `<Background pattern-color>` | `color` |

**Check by hand:** the `:deep(.vue-flow__…)` styles, since v2's own styles are in a CSS layer named
`xyflow` and its order against Tailwind's layers matters; and connecting nodes, since the default
connection mode is now strict.

**Tests first.** No e2e test opens the canvas. Before migrating, write one against the current version:
drag a node, drag a group with its nodes, connect two nodes, delete a node and an edge, drop a type
from the list, resize a group, zoom to fit, and open read-only. It must pass before and after.

## D3: ExcelJS's future

The viewer only reads cell values and number formats from `.xlsx` and `.xlsm` files, a small part of
ExcelJS. The code is in Gears UI (`src/lib/viewers.ts`), so any change is a Gears UI release.

- **Read sheets on the server.** The Gears server already reads workbooks through
  `Gears.Data.Spreadsheet` (ClosedXML). No library in the browser, but the viewer would need the server.
- **Switch to a maintained reader.** Candidates need checking for maintenance, licence and number formats.
- **Stay on ExcelJS with D1's overrides.** No work now, on a library without releases.

Recommended: do D1 now and look at a maintained reader the next time Gears UI's viewers change. The
viewer should keep working without a server, which rules against the first option.

## Done when

- `npm ci` prints no deprecation warnings.
- `npm audit` has nothing high or critical.
- `npm run build`, `npm run test:expressions` and `npm run test:density` pass.
- An `.xlsx` file opens in the File Explorer, and the canvas test passes.
