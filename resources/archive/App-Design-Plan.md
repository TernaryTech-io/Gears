# App design and canvas: a plan to rethink (draft, 2026-11-14)

A brainstorm, not decided. It looks at why density and sizing break today, then sets out
what an app builder needs so that every component scales with the theme without gaps,
clipping or stray scroll bars, and so the canvas shows what the app will show. What's
built so far is evidence, not a constraint.

## Why the current approach breaks

Four causes, all structural. Fixing components one at a time won't remove them.

### 1. Density only reaches some of Tabler's classes

Density is a block of overrides in `gears.ui/src/styles/gears.css` for `.card`, `.table`,
`.btn`, `.form-control` and `.form-select`, and **only their default sizes** (`:not(.btn-sm,
.form-control-sm, …)`). Anything else stays the same:

- **Small controls:** the search, filter and sort fields of List view, Grid view and tables
  are `size="sm"`, so they're excluded.
- **Components with their own CSS:** list rows, grid cards and their gaps
  (`{ small: '0.5rem', large: '1.5rem' }` in `PageListView.vue`), container bodies and steps.
  There are 112 hard-coded px or rem sizes and paddings across `components/pages` and
  `components/runtime`.
- **What's left:** only the parts built from Tabler's classes change. That's why a List view's
  header grows and its rows don't.

### 2. Heights are fixed pixels; content isn't

The canvas is 12 columns and **8 px rows** (`ComponentCatalog.RowHeight`). A component's
height is `h × 8 px`, chosen by whoever dragged it. Density then changes the size of
what's *inside* that box, never the box itself:

- comfortable to spacious: the content outgrows the box, and you get scroll bars or clipping;
- spacious to compact: you get dead space;
- the box around it (a collapsible container) keeps its rows while the table inside grows.
  That's your second pair of screenshots.

"Expand content to fit" (on forms, containers and now modules) patches this one component
at a time.

### 3. Two renderers

The Page Builder canvas (`components/pages`: `ComponentView`, `BuilderContainer`,
`BuilderListView`, `BuilderModuleView`; about 1,000 lines of rendering in a builder of about
11,000) and the app (`components/runtime/page`: `PageItem` and friends; about 2,500 lines) are
separate render paths. They share some views (`PresentationView`, `InputView`, `TableView`)
but not the containers, the list and grid views or the layout. Every difference between
them is a place where the canvas shows something the app won't.

### 4. Size is the builder's job, not the component's

A table with 3 rows and one with 300 get the same box, because the box is set by dragging.
Most components know their natural height (a text input, a button, a form, a list of n
rows). Only a few need one given (a chart, a map, an iframe, a PDF).

## What we want

1. **What you see is what you get.** One renderer. The canvas *is* the app, drawn in a
   design mode that adds overlays (selection, handles, drop targets) and takes clicks.
2. **Density is a token set, not overrides.** One small scale of variables, and every
   component reads them; no component has a size of its own. Changing density changes
   variables at the root, and everything follows. Three densities are three sets of values,
   and custom ones could follow.
3. **Content decides height; the layout decides width.** By default a component is as
   tall as its content ("hug"). Components that need a height say how: **fill** (take the
   cell's height) or **fixed** (an aspect ratio or a height in tokens). Containers grow
   with what's in them unless they're set to a fixed height, and then they scroll on purpose.
4. **Responsive by construction.** Each layout has phone, tablet and desktop widths, and a
   sensible default for each (stacking on a phone).
5. **Tested at every density.** A "kitchen sink" page with every component, screenshotted at
   3 densities × 3 widths × light and dark on each change (Playwright visual regression), so a
   component that doesn't scale fails a test instead of reaching a user.

## Density as tokens

A first cut. The values are placeholders to tune.

| Token | Compact | Comfortable | Spacious | Used by |
|---|---|---|---|---|
| `--g-space-1…6` (4-step spacing scale) | 0.75× | 1× | 1.35× | padding, gaps, margins |
| `--g-control-height` | 2rem | 2.375rem | 2.875rem | inputs, selects, buttons, search |
| `--g-row-height` (table, list) | 2rem | 2.5rem | 3.25rem | table rows, list rows |
| `--g-gap` (layout) | 0.625rem | 1rem | 1.5rem | between components, card grids |
| `--g-font-size` | unchanged by density (an open question) | | | text |
| `--g-radius` | from the theme | | | everything |

**Rules:**
- Component CSS uses tokens only, and a lint rule rejects px or rem literals in it.
- "Small" and "large" are steps on the same scale (`--g-control-height-sm`), not exits from it.
- The **canvas row unit** comes from the scale too, so a layout set in rows grows and shrinks
  with density instead of fighting it.

**Tabler:**
- **(a) Quick win:** remap Tabler's root variables per density (spacers, control padding, line
  heights, the `-sm` sizes) instead of overriding a handful of classes. That's cheap and covers
  most Tabler-built parts at once.
- **(b) Later:** the app's components get their own token-based CSS, and Tabler stays for the
  Studio's chrome. Do (a) first, and (b) where (a) runs out.

## The canvas: layout options

| | Model | Density and responsive | Freedom | Effort |
|---|---|---|---|---|
| **A. Today** | Absolute grid: 12 columns, fixed 8 px rows, x/y/w/h per component | Poor: boxes don't follow content | Drag anywhere | — |
| **B. Elastic grid** | The same grid, but rows are a density token, `h` is a *minimum*, and every row grows with its tallest content, pushing what's below down | Good for hug components; fill ones need care | Drag anywhere | Small |
| **C. Rows and columns** | A page is a stack of **sections**; a section has **columns** (spans of 12 or 24); components stack inside a column, each as tall as its content | Very good: it's how responsive CSS works | Structured: no free overlap | Large, with a migration of existing pages |
| **D. Hybrid** | C for the page, with a **free-form panel** (B inside) for dashboards that want tile layouts | Very good, B where you choose it | Both | Large |

**Recommendation: D, reached through B.** B fixes most of what you showed with the least
change, and C/D is where it ends up. Low-code builders that stay on absolute grids spend
their lives on the problems above, while row-and-column layouts get density and
responsiveness from CSS itself.

**12 or 24 columns?** Heights are what hurt today; the column count matters less.
- **12:** halves, thirds, quarters and sixths. Simple to drag, and what people expect.
- **24:** adds eighths, twelfths and finer offsets (a 5/24 sidebar). It's twice as fiddly
  to drag, though it could snap to 12 unless you hold a key.

Either way, a column should also be able to be **auto** (as wide as its content) or **fill**
(the rest), which covers most "I need 1/24" cases. Leaning: **12, plus auto and fill.**

**Breakpoints:** phone below 768 px, tablet 768–1199 px, desktop 1200 px and up. Each
column has a span per breakpoint, defaulting to full width on a phone. The canvas has a
device-width switch and a density switch, both instant.

## Each component's sizing contract

Every component declares how it sizes, and the builder offers only what fits:

| Contract | Components |
|---|---|
| **Hug** (content height) | text, text block, link, every input, button, button group, split button, form, stat and trend cards, list view, grid view, tables (auto height), divider, icon, circular image |
| **Fill or fixed** (needs a height: an aspect ratio, a token height, or the cell's) | every chart, image, image grid, PDF viewer, iframe, HTML, code editor, rich text editor, a table set to a fixed height (scrolling inside) |
| **Container** (grows with children unless fixed) | container, collapsible, tabbed, stepped, module, form body, split panel (fills the screen's height), side and modal panels (their content scrolls) |

The catalog has 68 component types today. The contract goes in the catalog (`ComponentType`),
so the builder, the app and the tests all read it from one place.

## Is Vue the right choice?

**The problems above aren't Vue's.** Density, fixed heights and two renderers would break
the same way in React or Svelte. The question is whether another stack makes the rebuild
much easier.

| Option | For | Against |
|---|---|---|
| **Stay on Vue 3** | ~25,000 lines of Studio, ~6,300 of gears-ui and the app runtime are Vue; ECharts, TanStack Table/Virtual, VueUse and Vue Flow all work; the team knows it | A smaller ecosystem for builder-specific parts (canvas, drag and drop) |
| **React** | The largest builder ecosystem (Puck, Craft.js, dnd-kit, react-grid-layout, AG Grid); most low-code tools use it; more developers know it if apps are ever exported as code | A rewrite of the Studio, gears-ui and the runtime: months, with nothing new for users meanwhile |
| **Web components (Lit)** | Framework-free: generated apps or single components embeddable anywhere | Weak for complex interactive components; we'd still want a framework inside |
| **Svelte** | Small and fast | The smallest ecosystem; a rewrite too |

**Recommendation: stay on Vue.** Spend the effort on the token system, one renderer and the
layout model. Revisit this only if apps are to be **exported as source code** that
developers own and extend, since then the generated stack matters to them.

That raises the bigger question: does a Gears app stay **pages Gears' runtime interprets**,
as now, or become **generated code**? The runtime is easier to keep consistent and to
change; generated code is easier to customise and host anywhere. This plan assumes the
runtime.

## Phases

**Phase 1: done (2026-11-14).**
- **Tokens:** Gears UI's `gears.css` sets the scale per density and sets Tabler's variables from it.
  That covers inputs, selects and buttons at every size, table cells, cards, list groups and the
  app's menu. It adds `t-` spacing classes on the scale.
- **Studio:** tables' row heights, list and grid rows, toolbars, container headers, bodies and
  footers, steps, tabs, gaps and the media views read the tokens. The builder's container and list
  view now use the app's spacing.
- **Harness:** the kitchen sink (`/kitchen-sink`), `e2e/density.spec.ts` (30 tests),
  `npm run check:sizes` and `CatalogFixtureTests`.
- **Left for phases 3 and 4:**
  - Containers and stat cards still cut off their content at comfortable and spacious, because
    heights are rows of 8 px. A test lists them and is marked as expected to fail until then.
  - The canvas's 4 px gutter.

**Phase 2: done (2026-11-14).**
- **One set of components:** the canvas draws pages with the app's own (`runtime/page`: `PageItem`,
  `PageContainer`, `PageForm`, `PageListView`, `PageModule`). `ComponentView`, `BuilderContainer`,
  `BuilderListView` and `BuilderModuleView` are gone.
- **The design host** (`pages/designHost.ts`) stands in for the page runtime on the canvas:
  - it reads the builder's page as it opens, runs no handlers, and reads Development's rows,
    read-only;
  - a container's steps, tabs, and Previous and Next choose the step being edited, and a
    collapsible container's header sets whether it starts folded.
- **Surfaces in place of the app's grid:** where a component holds others, the design context
  (`runtime/page/design.ts`) puts the builder's surfaces in place of the app's grid and stack. A
  List view's first row is its template, and the rows after it follow, faded.
- **Overlays:** `BuilderItem` keeps the selection outline, name and resize edges. What's inside
  takes no clicks, except the surfaces and the parts marked `data-design-live`.
- **Frames:** the page sheet, split panels and side or modal panels use the app's padding and gaps.
  A panel's components stack as in the app: full width, at their own height.
- **Tests:**
  - `?builder=1` puts the kitchen sink on the canvas.
  - `e2e/canvas.spec.ts` checks that each component takes the same columns on the canvas as in
    the app, at each density.
  - It checks selecting, steps, folding and dragging, and compares canvas screenshots.
- **Left for phase 4:**
  - Heights still differ where content outgrows its rows: the app grows the row and the canvas
    doesn't. A test lists them and is marked as expected to fail until then.
  - Buttons at comfortable and spacious, sliders, radio groups, list boxes and checkbox trees
    already don't fit their default rows.

**Phase 3: done (2026-11-14).** It also did most of phase 4: on the canvas
too, a component's rows are a least height and grow with its content.
- **Contracts:** each type in the catalog has a `sizing` (`ComponentCatalog.SizingOf`):
  - **Hug:** text, inputs, buttons, links, stat and trend cards.
  - **Fixed:** charts, pictures, the image grid, the PDF viewer, iframes, HTML, text areas, code
    and rich text editors, list boxes, dividers and icons.
  - **Container:** the containers, forms, modules, List and Grid views, and tables.
  `PageItem` draws each by its contract: its place is the height of a Fixed one, and the least
  height of the others.
- **Height:** a Container's Height is Fit content (the default: it grows with what it holds,
  pushing what's below down) or Fixed (it scrolls inside its place).
  - It replaces "Expand content to fit" on components. Panels keep theirs.
  - Tables' Height now defaults to Fit content too.
- **Page format 2:** pages and modules are upgraded as they're read and as they're saved
  (`PageRules.Upgrade`). Expand content to fit off becomes Height Fixed; on is dropped, since Fit
  content is now the default. Model-generated forms no longer set it.
- **The canvas's grid is the app's:** a CSS grid of 8 px rows that grow with their content
  (`GridSurface`). Dragging and resizing map the pointer through the rows as drawn
  (`dragging.ts`, `rowAt`). A List view's canvas shows the same first page as the app (at most
  100 rows).
- **Dropping into containers:** the grid's box takes the drops and fills the container's body, so
  the whole container is a drop area. In a container that fits its content, a drop below its
  components goes just after them, or to the top of an empty one.
- **Tests:**
  - On the canvas, each component now takes the same columns and the same height as in the app,
    at every density.
  - No component scrolls or cuts off its content.
  - `PageSizingTests` covers the contracts and the upgrade.
  - The browser tests run four at a time, after warming the dev server up (`e2e/warm-up.ts`).
- **Left for phase 4:**
  - Rows are still 8 px at every density, and the 4 px gutter is fixed. Both go on the density's
    scale.
  - A folded collapsible container keeps its rows on the canvas; in the app, the rows below move
    up.

**Phase 4: done (2026-11-14).**
- **Rows and gutter on the density's scale:** `--page-row` (in `pages/look.css`) is 8 px when
  comfortable, 6 compact and about 11 spacious. `--page-gutter`, the space around each
  component, is the scale's smallest step: 3, 4 and about 5 px.
  - The app's grid and stacks, a component's place (`PageItem`), and the canvas's grid, items and
    dragging all read them.
  - A layout set in rows grows and shrinks with the density, and comfortable is as before, to the
    pixel.
  - The catalog's `rowHeight` (8) is the comfortable row.
- **The spacing check:** no fixed spacing remains in what the app draws, the canvas's gutter
  included.
- **Not done:** a collapsible container that starts folded keeps its rows on the canvas, while in
  the app the rows below move up. Moving them on the canvas would put components somewhere other
  than where they're stored while they're being dragged.

**Phase 5: built (2026-11-14).** Layout C: rows and columns.
- **The page is a stack:** components one under another. So are a split panel's body and a
  module. The new **Columns** component puts components side by side: its columns, each a stack,
  each with its width on a desktop, a tablet and a phone.
  - Widths are twelfths, `auto` (its content) or `fill` (the rest).
  - A tablet takes the desktop's width unless set; a phone takes the full width unless set.
  - The inspector edits them, with ready-made sets (halves, thirds, quarters, 8+4, 3+9, …).
- **Containers keep their choice:** a grid (free placement, which is layout D's free-form panel)
  or a stack. On a phone a grid's components go one under another.
- **Devices by the page's width:** breakpoints are container queries on the page (`page`):
  - a phone is below 768 px, a tablet 768 to 1199, a desktop 1200 and up;
  - so the canvas's device switch (desktop, tablet, phone) shows the page as each device will,
    without changing the window;
  - Tabler's 16 px field text on a phone follows the page's width too.
  - On a phone every stacked component takes the whole width.
- **Density preview:** the canvas's toolbar previews a density without changing the theme.
- **Page format 3** (`PageRules.Restack`): pages, split panels and modules laid out on grids are
  converted as they're read and saved.
  - Components whose rows overlap form a band.
  - A band of one stays, at its width.
  - A band of several becomes Columns: those sharing columns go in the same column, one under
    another, and a gap between becomes an empty column.
  - Empty rows between bands are gone.
- **Fixed on the way:** the app's page shrank to 192 px on a phone once it measured its width
  (a query container takes none from its content); it now takes the full width.
- **Tests:**
  - `PageColumnsTests` covers the columns' check and the conversion.
  - The kitchen sink is now a stack of Columns.
  - The canvas matches the app, to the pixel, at each density on a desktop, and on a tablet and
    a phone.
  - Dragging into another column is tested, and nothing scrolls sideways at any width.

**Phase 6: built (2026-11-15), waiting for review.** Every component in the kitchen sink was
measured at each density: its fields, buttons, groups, tabs, pagers and containers' headers and
footers. Inputs, buttons and containers already followed the scale. Fixed:
- **Pagers** (tables, List and Grid views) were 30 px at every density. Now each button is
  square, as high as a control of its size: 28, 32 and 36 px, like the small buttons beside it.
- **The segmented control** was 36 px at every density. It's now as high as a field (32, 40 and
  46 px), so they line up.
- **Tabs** (a tabbed container's) were 38 px at every density. Their padding is now on the scale.
- **The Link component** used the class `page-link`, which is Tabler's pager button, and took its
  padding and border. It's now `page-link-view`.
- **Left as they are:**
  - Charts: their spacing is sized around their labels and legend, which are text and don't
    change with density. Their height does change, with the row unit.
  - A step's marker (24 px): it holds a number, which is text.
  - An advanced table's heading row is taller than a plain table's: it holds the column filter
    buttons.
- **Tests:** the density checks now cover the button group, the segmented control, tabs and
  pager buttons. The segmented control must be as high as a field, and a pager button as high as
  a small button.
- Gears UI 0.8.0 carries the pager, tab and segmented control rules; the Studio needs it
  published.

1. **Tokens and a harness.** Define the token scale and remap Tabler's variables to it (the
   quick win). Build the kitchen-sink page and the visual-regression tests at 3 densities ×
   3 widths × 2 themes. Fix the obvious misses (small controls, list and grid rows, gaps).
   *This alone fixes most of the screenshots.*
2. **One renderer.** The canvas renders the app's components in a design mode; the builder's
   separate views go. Selection, handles and drop targets become overlays.
3. **Sizing contracts.** Add hug, fill, fixed and container to the catalog; components follow
   theirs; "Expand content to fit" becomes the container default and goes away as a setting.
4. **Layout: B.** Density-scaled row units, `h` as a minimum, rows that grow.
5. **Layout: C/D.** Sections and columns, breakpoints, the device switch, and a migration of
   existing pages (sorted by row, overlapping components grouped into columns).
6. **Components by family**, each through the harness: inputs and buttons; containers; data
   (table, list, grid); charts and media.

Rollbacks, versions and the rest of the platform are unaffected. Phases 1–3 change how pages
look, not how they're stored; 4 and 5 change the page format, with a migration.

## Decisions (2026-11-14)

1. **Layout:** the elastic grid (B) first, then rows and columns (C). Free-form panels (D)
   only if dashboards turn out to need them.
2. **Columns:** 12, with auto and fill.
3. **Text and density:** density leaves text sizes alone at first. If that looks wrong, text
   steps slightly per density.
4. **App delivery:** the interpreted runtime, on Vue. Exported code projects aren't ruled
   out for later, so the page format stays a clean description, not Vue-specific.
5. **Tabler in apps:** keep it. It isn't the cause, but it's only half-variable:
   - **Follows variables:** inputs and selects read `--tblr-btn-input-*` at the root,
     including the `-sm` and `-lg` sizes, and cards read `--tblr-card-*`.
   - **Compiled literals:** buttons set their own padding on `.btn` and `.btn-sm`, table cells
     are `padding: 0.75rem`, and every spacing utility (`p-3`, `gap-2`, `mb-3`) is a fixed rem
     with `!important`.
   - **So:** the density layer sets the variables where Tabler has them and overrides the few
     literal rules (buttons, table cells) from the tokens. App components don't use spacing
     utilities; they use the tokens, and the lint rule enforces that.
6. **Existing pages:** migrate them automatically. What's built so far is for testing.
