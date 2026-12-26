# Gears UI on shadcn-vue (2026-12-19)

Gears UI is rebuilt with [shadcn-vue](https://www.shadcn-vue.com)
([repo](https://github.com/unovue/shadcn-vue)) as its base. This is a new structure, not today's
components restyled. Each current component is first checked against shadcn-vue: if shadcn-vue has a
1:1 component, that component is used. Otherwise a Gears component is built from shadcn-vue's parts,
and where neither fits, the decision is asked.

Gears.UI is done first, in its own repository (`web/Gears.UI`, branch `feature-shadcn-vue`), and
checked in its preview site. Studio moves over after that (U6).

The look and feel come first. Compatibility with today's `T*` components would be nice to have, but
it isn't a goal.

## Decisions

- **Theme:** shadcn-vue preset `a2RMCurg`: style Maia, base color Zinc, theme Blue, chart color Blue,
  Figtree for headings and body text, default radius. Earlier Gears colors are dropped.
- **Icons:** Tabler, not the preset's Hugeicons. Page documents, app navigation and connector
  attributes save Tabler icon names, and those keep working. shadcn-vue generates its components
  with Tabler icons (`--icon-library tabler`).
- **API:** shadcn-vue's components are exported as they are (Button, Card, CardHeader, Dialog, …), kept
  close to what the CLI writes so later shadcn-vue updates apply cleanly. Gears-only components sit
  beside them. The `T*` prefix and the Nuxt-style props (`label`, `icon`, `color`) are gone.
- **Package:** still `@ternarytech-io/gears-ui`, released as 1.0.0. Studio depends on `^0.18.0`,
  which doesn't match 1.x, so Studio keeps working on 0.18 until U6.
- **Layout block:** sidebar-07, a sidebar that collapses to icons, frames Studio and the preview site.

### Decided as a matter of course (say if not)

- **No global registration.** Components are imported where they're used, the way shadcn-vue does
  it. The `GearsUI` plugin that registered everything goes away.
- **Self-hosted.** A Gears server may have no internet access. Figtree comes from
  `@fontsource-variable/figtree` and the Tabler icons from the package, never from a CDN.
- **Two ways to show an icon.** shadcn-vue's components import icons from `@tabler/icons-vue`, which
  keeps only the icons used. An icon chosen by name at run time (from saved data, or a
  `nav` array) is shown by the Gears `Icon` component, which uses the Tabler webfont as today's
  `TIcon` does.
- **Tabler and Bootstrap leave completely** (`@tabler/core`, its JS, its classes). That covers
  Tabler's vector map and clipboard plugin too; see U4 and U1.
- **Dark mode** is the `.dark` class on `<html>`, set through `@vueuse/core`'s `useColorMode`.
  Gears' `useColorMode()` keeps its signature: light, dark or system, remembered.

## Structure

```
web/Gears.UI/
  components.json           shadcn-vue CLI settings (style, aliases, icon library)
  src/
    components/ui/          shadcn-vue components as the CLI writes them, one folder each
    components/gears/       Gears components built on them (Icon, AppShell, FileExplorer, …)
    composables/            useColorMode, useToast, useCommandPalette, …
    lib/utils.ts            cn()
    theme/                  ThemeSettings → CSS variables (for apps that Gears builds)
    styles/gears.css        Tailwind, the preset's tokens, Gears tokens, fonts, icon webfont
    index.ts                exports ui/ and gears/
  preview/                  the preview site, on sidebar-07 from U2 on
```

Any edit to a file in `components/ui/` beyond what the CLI writes is listed at the top of that file,
so a later `shadcn-vue add --overwrite` doesn't quietly drop it.

## How each step is checked

At the end of each step:
- `npm run typecheck` and `npm run build` pass.
- `npm run dev` starts, and every preview page loads in a browser without console errors. The build
  skips the dev server's dependency scan, so it doesn't catch everything (U0 found this).
- Every preview page is looked at in light and dark mode. The pages from U2 on are compared with the
  two reference screenshots (the preset card and sidebar-07).
- Each preview page says which old component it replaces ("Replaces `TModal`"). The preview's
  coverage list shows which old components are still missing.
- Studio still builds against 0.18. It shouldn't be affected; this is a guard.

## U0. Setup

**Done (2026-12-19).** What came out of it:
- The preset gave style `reka-maia`, Zinc, Blue, Figtree and radius 0.625rem, as in the reference.
  It ignores `--icon-library tabler`, so `components.json` was set to `tabler` by hand.
- The CLI writes a Google Fonts `@import` into the CSS whenever `components.json` names a font. The
  `font` key is left out, and Figtree comes from `@fontsource-variable/figtree` instead.
- **Aliases:** package `imports` (`#ui/*`) don't work. The CLI doesn't resolve them; it creates a
  literal `#ui/` folder. Used the fallback instead. `npm run ui:add` runs the CLI, rewrites `@/`
  imports to relative paths, and pins the `^` ranges the CLI writes. `npm run typecheck` fails if an
  `@/` import is left in `src/`. Only imports from one component to another use `@/`, because the
  components take `cn` from the `cn` package.
- **Tailwind in the app:** works. A throwaway Vite app installed the packed package and imported
  `styles.css`. Its Tailwind generated the library's classes (through `@source "../"` in
  `gears.css`) and its own, and Figtree was bundled.
- `shadcn-vue/tailwind.css` (the components' variants and utilities) is copied into
  `src/styles/shadcn-vue.css`, so apps don't install the 25 MB CLI. The CLI is a dev dependency.
- Vue, Vite, vue-router and TypeScript stay on Studio's versions, not the newer majors.
- Tabler icons moved to 3.60 (5,247 → 7,077 icons, none removed). `@tabler/icons-vue` and
  `@tabler/icons-webfont` are kept on the same version.
- Button, Card and Badge came in early, for the preview and the checks. The preview has a Foundations
  page (tokens, corners, type, and the preset's reference card) and tracks which 0.x components have
  a replacement.

1. Housekeeping in the Gears repo: `.gitignore` names `web/gears.ui/`, but the folder is
   `web/Gears.UI/` (Linux is case-sensitive), so git shows it as untracked. Fix the case.
2. On `feature-shadcn-vue`, remove `@tabler/core` and `@tabler/icons-webfont`'s CSS wiring, the
   `GearsUI` plugin and the old components. The old code stays in `main` to refer to; it's not
   carried along.
3. Add Tailwind v4 (`tailwindcss`, `@tailwindcss/vite`), then
   `npx shadcn-vue@latest init --preset a2RMCurg --icon-library tabler`. Confirm that the generated
   `components.json` and CSS say Maia, Zinc, Blue, Blue charts, Figtree and the default radius. If the
   preset code isn't accepted, set the same values by hand.
4. **Spike: aliases in a package that ships its source.** shadcn-vue writes `@/components/...`
   imports. In an app that consumes the package, `@` means that app's own `src`. Try package.json
   `imports` (`#ui/*`, `#lib/*`) with matching tsconfig `paths` and `components.json` aliases.
   Fallback: rewrite to relative imports after each `add`, in a small script.
5. **Spike: Tailwind in the consuming app.** The app runs Tailwind v4. `gears.css` carries
   `@source "../"`, so the app's Tailwind also generates the classes the library uses. Check it with a
   throwaway Vite app that installs the package the way Studio will.
6. A minimal preview site: the registry and the examples folders work as they do now, in a plain
   layout until U2.

## U1. Foundations and elements

**Done (2026-12-19).** What came out of it:
- **Q1–Q3 answered:** status colors added; app themes use shadcn-vue's lists; density is kept, with
  factors taken from shadcn-vue's own styles (below).
- **Status colors:** `--success`, `--warning` and `--info` at the steps `--destructive` uses (600 in
  light, 400 in dark): green, amber and sky. Badge and Alert have variants for them (a marked edit in
  their `components/ui` files).
- **App themes:** `npm run themes` takes the tokens from shadcn-vue's registry into
  `src/styles/themes.css`:
  - 9 bases: shadcn-vue's 7 (neutral, stone, zinc, mauve, olive, mist, taupe), so Mist stays as it
    is, and gray and slate from the registry's older color files, whose values match.
  - 18 accents: shadcn-vue's 17 theme colors and neutral (the base's own near-black). An accent also
    sets `secondary` and the chart colors; shadcn-vue's `chartColor` setting is ignored by its
    registry.
  - A custom #rrggbb accent gets the same ladder of shades at the same lightnesses.
  - 13 fonts (`fonts.css`, self-hosted), 4 corner sizes (shadcn-vue's "medium" is the same as
    default).
  - `normalizeTheme()` maps 0.x themes: azure → sky, fonts by kind (serif → Noto Serif, mono →
    JetBrains Mono, comic → Figtree), Tabler's corner sizes to the nearest.
- **Density:** shadcn-vue's Mira and Sera styles, measured against Maia: compact has padding about
  0.7×, heights 0.8× and text a size smaller; spacious has heights about 1.1× and horizontal padding
  1.25×. Density sets Tailwind's `--spacing` (0.2rem, 0.25rem, 0.28rem) and, for compact, the text
  sizes. Corners and colors stay Maia's.
- **A light scope in a dark page** works: the `dark:` variant and the dark tokens stop at a `.light`
  inside `.dark`.
- **Icons by name:** `Icon` draws from `@tabler/icons`' data: an outline file (about 270 KB gzipped)
  and a filled one (140 KB), each loaded the first time it's needed. That data has every name 0.x
  could have saved, old names included. The webfont is gone. Loading each icon from
  `@tabler/icons-vue` separately was tried first: 7,000 files and a 30-second longer build, for
  about the same first load.
- `useColorMode()` keeps 0.x's shape and storage key.
- Code is in JetBrains Mono (`--font-mono`).

**Foundations:**
- Tokens from the preset, in light and dark.
- **Status colors:** shadcn-vue has only `destructive`. Gears adds `success`, `warning` and `info`
  tokens, plus Badge and Alert variants for them. Builds, connectors and validation all need them.
  *(To confirm.)*
- Typography: headings and body in Figtree, and a monospace font for code.
- `Icon`: a Tabler icon by name, through the webfont.
- `useColorMode` and a color mode button (a DropdownMenu: light, dark, system).
- **Theming for apps that Gears builds:** `ThemeSettings` and the scope that applies it (today's
  `TThemeScope`) are rebuilt to set the shadcn-vue variables (`--primary`, `--radius`, the base
  grays, the font). The pickers are in U3, and the layout settings in U2.

**Elements:**

| Today | shadcn-vue | Notes |
| --- | --- | --- |
| TButton | Button | Loading state: Button + Spinner. Links: `as-child` with RouterLink. |
| TButtonGroup | Button Group | A tooltip on each button: Tooltip. |
| TBadge | Badge | Plus the status variants. |
| TMethodBadge | *Gears*, on Badge | One color per HTTP method, all one width. |
| TAvatar | Avatar | |
| TAlert | Alert | Status variants. Actions and dismissing added in the Gears way. |
| TCard | Card (Header, Title, Description, Action, Content, Footer) | The flush variant becomes CardContent with no padding. |
| TIcon | *Gears* `Icon` | See Decisions. |
| TTooltip | Tooltip | One TooltipProvider at the app's root. |
| TEmpty | Empty | |
| TSpinner, TSkeleton, TProgress | Spinner, Skeleton, Progress | |
| TSeparator | Separator | Separator has no label. A labelled line comes from Field's FieldSeparator or a small Gears component. |
| TCopyButton | *Gears*, Button + Clipboard API | Tabler's clipboard plugin goes. |
| (new) | Kbd, Item, Accordion, Collapsible, Toggle, Toggle Group, Scroll Area, Aspect Ratio, Hover Card, Typography | Taken as they come. |

## U2. Layout and navigation

**Done (2026-12-19).** What came out of it:
- **Q4–Q5 answered:** the sidebar follows the theme (light in light mode); apps' left navigation
  offers sidebar, floating and inset.
- **AppShell** is sidebar-07: brand or a `header` slot (the project switcher), `nav` as links or
  labeled groups, `footerNav`, a `footer` slot (the user menu), and a top bar with `topbar`
  (breadcrumbs) and `actions`. It folds to icons with Ctrl+B or the rail. The choice is kept in
  localStorage per `storage-key`, not shadcn-vue's single cookie. A folded group opens as a menu
  beside the sidebar, so its links stay in reach.
- **AppLayout** reads the theme's layout fields, which are new in `ThemeSettings`: `nav`,
  `navVariant` (Q5), `navFoldable`, `navSticky`, `navFloating`, `navColor`/`navText`,
  `footerColor`/`footerText`, `container`. `normalizeTheme()` checks them. On the left it's the
  Sidebar. Across the top it's NavigationMenu, with a link's children as a menu, the links that don't
  fit under More, and a sheet on a phone. Nav colors set the sidebar's tokens, and its hover and
  border are mixed from them. Boxed pins the sidebar to the box's edge.
- **Frames and pages:** a `fill` or `flush` Page asks its frame to fix its height. A Page in an
  AppLayout leaves the padding to the layout. A frame inside a ScaledFrame sizes itself by the frame.
  A frame inside another turns off its own Ctrl+B. That fixes the nested-shortcut problem the Studio's
  app preview would have had.
- **SectionLayout** is on Resizable: the panel resizes, hides, and is remembered by `storage-key`. On a
  phone it's a sheet. **PanelList** is kept as a Gears list, not Item: it's denser.
- **Tree** is on Reka UI's Tree, keeping 0.x's API: lazy `load`, the load's failure with Try again,
  "Empty", `draggable`/`droppable`, the `label` and `actions` slots, and `reload()`/`reveal()`. A
  click chooses and only the chevron opens, as in 0.x (Reka does both on a click).
- **Breadcrumbs** takes steps as data and folds a long middle into a menu. **CommandPalette** is on
  CommandDialog; keywords are searched through hidden text. `shared` (on by default) ties it to
  SearchButton and Ctrl+K; an example palette turns it off.
- Renamed types, because shadcn-vue has components with those names: `BreadcrumbItem` →
  `BreadcrumbStep`, `CommandGroup`/`CommandItem` → `CommandPaletteGroup`/`CommandPaletteItem`.
- Marked edits in `components/ui`:
  - SidebarProvider: `keyboard-shortcut`.
  - ResizablePanel: its ref didn't forward collapse() and expand().
  - CommandGroup: its heading's classes matched an attribute Reka's label doesn't have.
- Tabs' pill and card looks from 0.x aren't added: shadcn-vue's default and `line` variants are used.
- The preview site is on AppShell, with its own CommandPalette over the pages.
- Not done here: the trees with checkboxes or sorting (U3 and U5, as mapped).

**Layout:**

| Today | shadcn-vue | Notes |
| --- | --- | --- |
| TShell, TNav, TTopbar | Sidebar (block **sidebar-07**) | A Gears `AppShell` built the sidebar-07 way: SidebarProvider; Sidebar with `collapsible="icon"`; a header with SidebarTrigger and a Breadcrumb; SidebarInset; SidebarRail. It's driven by a `nav` array. The block's TeamSwitcher becomes the project and environment switcher, and its NavUser becomes the user menu. The folded state is remembered (`storage-key`), and Ctrl+B toggles it. |
| TColorModeButton | *Gears*, DropdownMenu | |
| TPage | *Gears* | A page header (title, description, actions) and a body. |
| TSectionLayout | Resizable, or a nested Sidebar | A side panel and a work area. |
| TSplitter | Resizable | Remembered sizes through `auto-save-id`. |
| TAuthLayout | *Gears*, from shadcn-vue's login blocks | |
| TAppLayout | Sidebar + Navigation Menu | For apps that Gears builds. Left navigation: Sidebar, with `variant` sidebar, floating or inset and `collapsible` icon or offcanvas. Top navigation: Navigation Menu, with the links that don't fit under More. |
| TScaledFrame | *Gears* (kept) | Nothing like it in shadcn-vue. |

**Navigation:**

| Today | shadcn-vue | Notes |
| --- | --- | --- |
| TTabs | Tabs | The pill and card looks are added in the Gears way. |
| TPagination | Pagination | |
| TSteps | Stepper | |
| TBreadcrumbs | Breadcrumb | The folded middle is BreadcrumbEllipsis with a DropdownMenu, as in shadcn-vue's example. |
| TCommandPalette, TSearchButton | Command (CommandDialog) + Kbd | `useCommandPalette` stays. |
| TPanelList | Item, or SidebarMenu | |
| TTree | *Gears*, on Reka UI's Tree | shadcn-vue has no tree, but Reka UI (underneath it) has one: keyboard, expanding and selection. Dropping onto items is added. |

At the end of U2, the preview site moves onto AppShell, which also checks it.

## U3. Forms and overlays

**Done (2026-12-19).** What came out of it:
- **Q6–Q9 answered:** masks on Maskito (IMask goes entirely); the color picker on Reka UI's color
  parts; one toast position; Gears' `useField` kept, so VeeValidate's Form isn't added.
- **FormField** is on Field: label, description, error, and a horizontal layout. It provides
  `useField()`, whose id and `aria-*` the Gears inputs take; other controls get them from the slot
  (`attrs`).
- **SelectMenu** is Select for a plain list and Combobox when it's searchable or multiple. It keeps
  0.x's options (label, value, description, icon, group, disabled), `clearable`, and server search
  (`filter="false"`). Its trigger is Gears' own button, because Reka's ComboboxTrigger forces the name
  "Show popup". **ChoiceGroup** is TRadioGroup's list, cards and tiles.
- **ListBox** (Reka Listbox), **CheckboxTree** (Tree and Checkbox, with the partly checked state),
  **InputTags** (Tags Input), **InputMask** (Maskito: `0`/`a`/`*` patterns, numbers, the unmasked
  model) and **Rating** and **RangeSlider** (Slider).
- **DatePicker** is on Calendar and Range Calendar: one date, several, or a range, with values as
  `YYYY-MM-DD`. **TimeInput** is Reka's Time Field with a list of steps. **ColorPicker** is Reka's
  area, sliders and swatches. **IconPicker** is a virtualized grid. **FileUpload** and
  **ImageUpload** are one drop area, with an optional upload and its progress.
- **Theme pickers:** ThemeAccentPicker (swatches plus any color), ThemeBasePicker, ThemeFontPicker,
  ThemeRadiusPicker, ThemeDensityPicker and ThemeLayoutPicker (navigation, its look, page width).
  **ThemePanel** lays them out as shadcn-vue's create panel, a tile for each setting, for Studio's
  Theme Designer.
- **Overlays:** Dialog, Alert Dialog, Sheet, Drawer, Popover and Menubar are used as shadcn-vue has
  them. **Dropdown**, **ContextMenuArea** and **SplitButton** draw menus from the same `DropdownItem`
  data (0.x's `ContextMenuItem` is folded into it). An off item with a `reason` stays hoverable for
  its tooltip.
- **useToast** keeps its shape on vue-sonner; a toast's `position` is gone (Q8). The Gears `Toaster`
  adds `onClick` and follows the page's `dark` class, and it's exported in place of shadcn-vue's.
- **Lightbox** is a Reka dialog around Carousel.
- Marked edits in `components/ui`:
  - Checkbox: it drew a check for the indeterminate state.
  - CarouselContent: its ref didn't reach the carousel.
- Not kept from 0.x: ContextMenu's `open(x, y)` from code (a "…" button uses Dropdown); TModal's
  `dismissible` (Alert Dialog, or `@interact-outside.prevent` and `@escape-key-down.prevent` on Dialog Content).

**Forms:**

| Today | shadcn-vue | Notes |
| --- | --- | --- |
| TFormField | Field (FieldLabel, FieldDescription, FieldError, FieldGroup, FieldSet) | |
| TInput, TTextarea | Input, Textarea | |
| TFieldGroup | Input Group | |
| TInputNumber | Number Field | |
| TSelect | Select, or Native Select | |
| TSelectMenu, TAdvancedSelect | Combobox | Tom Select goes. |
| TInputTags | Tags Input | New values allowed. |
| TCheckbox, TSwitch | Checkbox, Switch | |
| TRadioGroup | Radio Group | Cards and tiles: the "choice card" pattern (Field + RadioGroupItem). |
| TListBox | *Gears*, on Reka UI's Listbox | |
| TCheckboxTree | *Gears*, Tree + Checkbox | |
| TDatePicker | Date Picker, Calendar, Range Calendar | Vanilla Calendar Pro goes. |
| TTimeInput | *Gears*, on Reka UI's Time Field | IMask goes from this one. |
| TRangeSlider | Slider | noUiSlider goes. |
| TFileUpload, TImageUpload, TDropzone | *Gears*, one drop area | The Dropzone library goes. |
| TIconPicker | *Gears*, Popover + Command | The Tabler catalogue (`npm run icons`) stays. The list is virtualized. |
| TRating | *Gears* | |
| TInputMask | ? | See open questions. |
| TColorPicker | ? | See open questions. |
| Theme pickers (accent, font, radius, base, nav, density, container) | *Gears*, on Radio Group and Toggle Group | Modelled on the shadcn-vue create panel in the reference screenshot: a labelled tile for each setting, showing the current value and a swatch. The same panel suits Studio's Theme Designer. |
| (new) | Input OTP, Pin Input, Label, Form (VeeValidate) | |

**Overlays:**

| Today | shadcn-vue | Notes |
| --- | --- | --- |
| TModal | Dialog | A confirm becomes Alert Dialog. Sizes are classes. |
| TSlideover | Sheet | Drawer on small screens. |
| TDropdown | Dropdown Menu | |
| TContextMenu | Context Menu | Submenus, shortcuts. Why an item is off: a Tooltip on it. |
| TSplitButton | Button Group + Dropdown Menu | |
| TToaster, `useToast` | Sonner | `useToast` keeps its shape where Sonner allows it. See open questions. |
| TLightbox | *Gears*, Dialog + Carousel | |
| (new) | Popover, Hover Card, Drawer, Menubar | |

## U4. Data, tables and charts

| Today | shadcn-vue | Notes |
| --- | --- | --- |
| TTable | Table | |
| TAdvancedTable, TEditableTable | Data Table (TanStack Table v9) | One Gears `DataTable` with sorting, filters by column, selection with bulk actions, pages, column visibility and editing in place. It works client-side or `manual` (server-side). |
| TDataGrid, TDataGridItem | *Gears* | Labels and values that reflow. |
| TStatCard | *Gears*, on Card | With a trend and a sparkline. |
| TSparkline | *Gears* | A small SVG, as now. |
| TLogView | *Gears*, on Scroll Area | |
| TCodeBlock | Code Block (shadcn-vue, Oct 2026) | If it suits JSON and YAML. Otherwise `codeTokens()` is kept on the new styles. |
| TFileExplorer | *Gears*, rebuilt | From Tree, Table, Context Menu, Dialog and the U3 drop area. The largest single piece. |
| TChart | Chart (Unovis), or ECharts | See open questions. |
| TVectorMap | ? | Tabler's map goes with Tabler. See open questions. |

**Done (2026-12-19).** What came out of it:
- **Q10–Q11 answered:** ECharts is kept, colored from `--chart-1…5` then the status colors, with
  shadcn-vue's tooltip look; the map is `jsvectormap` directly. Both load the first time they're shown.
- **DataTable** is one table for TTable, TAdvancedTable and TEditableTable, on TanStack Table v9 and
  shadcn-vue's Table. Columns are `DataTableColumn` (0.x's `TableColumn` and `EditableTableColumn`
  are aliases of it). Sort, search, page, page size, selection, filters, and hidden columns (new)
  are each a `v-model`; `manual` hands them to the server. Shift picks a range of rows; edits are
  made in place and emitted as `edit`.
- **DataList** and **DataListItem** are 0.x's DataGrid under a clearer name (`DataGridItem` stays as
  a type alias). **StatCard**, **Sparkline** and **LogView** (on Scroll Area) are rebuilt as they were.
- **CodeView** is shadcn-vue's Code Block with Shiki, for JSON, YAML, SQL and the rest, so
  `codeTokens()` isn't kept.
- **Chart** keeps 0.x's types and series and redraws when the theme changes. **VectorMap** keeps
  values, selection, markers and lines, with its own legend.
- **FileExplorer** is rebuilt from Tree, Table, Resizable, ContextMenuArea, Dialog and Alert
  Dialog, on the same `ExplorerProvider`. Everything 0.x did is kept: the drives' tree, list and
  cards, keys, dragging, the upload, copy and move queue, Copy to… and Move to…, and `menu` and
  the `info` and `toolbar` slots.
- Fixed in U3's menus: an off item with a `reason` now tells screen readers it's off (Reka wrote
  over its `aria-disabled`).

## U5. Plugins and Studio pieces

| Today | Plan |
| --- | --- |
| TCodeEditor (Monaco) | Kept. Its light and dark themes take their colors from the tokens. |
| TRichEditor (HugeRTE) | Tiptap (Q12), its toolbar from shadcn-vue's parts. |
| TPdfViewer (pdf.js) | Kept. The toolbar is rebuilt with Button Group, Input and Select. |
| TFileViewer, TFileView | The libraries are kept (docx-preview, exceljs, markdown-it). The frame around them is rebuilt. |
| TSortable, TSortableTree | SortableJS is kept (Q13). |
| Studio examples (code section, query builder) | Rebuilt as preview pages on the new parts. They're the trial run for U6. |

Then Gears UI 1.0.0 is published.

**Done (2026-12-19).** What came out of it (1.0.0 isn't published yet: that waits for the user):
- **Q12–Q13 answered:** rich text on Tiptap; SortableJS kept.
- **RichEditor** is Tiptap, loaded the first time it's shown. `toolbar` takes HugeRTE's button
  names and the presets the Studio saves (`full`, `basic`, `minimal`), so saved pages keep their
  toolbars. The menubar is gone; `statusbar` is a word count. It edits in the page, not an iframe,
  so focus and blur are ordinary.
- **CodeEditor** (Monaco) and the viewers (**PdfViewer**, **FileView**, **FileViewer**) are in their
  own entry points, `@ternarytech-io/gears-ui/code-editor` and `@ternarytech-io/gears-ui/viewers`,
  with their libraries as optional peers (as 0.x's `plugins` entry did). Monaco's colors come from
  the tokens. Ctrl+Enter is bound to each editor, where 0.x's ran the last editor's `run` when a
  page had several.
- **Sortable**, **SortableTree** and **SortableHandle** are on SortableJS directly, no longer through
  Tabler's wrapper.
- **FormField** gives controls its label's id (`useField().labelledBy`), for controls a `<label for>`
  can't name, such as the rich editor.
- The **code section** and **query builder** pages run on the new parts against the mock API.
  What they taught for U6:
  - shadcn-vue's Field is `w-full`, so a FormField in a row of controls needs `w-auto` or a width.
  - CardHeader is a grid, so a header that's a row of controls gets `flex` classes.
  - DataTable with `manual` takes over the query results' paging.
  - vue-tsc misreads `//` in a static attribute value (`placeholder="https://…"`): bind it instead.

## U6. Studio

Studio (`web/studio`) moves from Gears UI 0.18 to 1.0, on a branch of the Gears repo. Then Gears UI
1.0.0 is published and Studio depends on `^1.0.0`.

### What the survey found (2026-12-20)

- **Size:** 186 `.vue` files, about 32,000 lines. The largest are ModelDesigner (1,568),
  PipelinesPanel (1,140), DataSourcesPanel (940), QueryPanel (704) and TableView (642).
- **0.x components:** about 2,300 tags. Mostly TButton (588), TFormField (262), TInput (209),
  TAlert (198), TSelect (169), TIcon (160), TBadge (109) and TCard (96). 60 other components are
  used a few times each. 16 files import 0.x components by path (`components/TChart.vue`, …),
  which 1.0 doesn't export. Types that changed: `Color` (gone), `CommandGroup` and `NavItem`
  (renamed in U2), `ContextMenuItem` (folded into `DropdownItem` in U3).
- **Bootstrap and Tabler classes:** the most used are `text-secondary` (689), `small` (661),
  `mb-0` (580), `d-flex` (368), `gap-*`, `align-items-center`, `flex-fill`, `text-truncate`,
  `fw-medium`, `row`/`col-*`, `card-*`, `list-group-*` and `datagrid-*`.
- **Tabler's variables:** 611 uses of `--tblr-*` in 104 files, mostly in the 125 `<style>` blocks
  (1,650 lines): `--tblr-border-color`, `--tblr-secondary`, `--tblr-primary`,
  `--tblr-border-radius`, `--tblr-bg-surface`. Also 126 uses of 0.x's density variables
  (`--t-space-*`, `--t-gap`, `--t-scale`).
- **Global registration:** `main.ts` installs the `GearsUI` plugin. Studio's tsconfig has no
  `strictTemplates`, so a `T*` tag that's no longer registered still passes the typecheck. Vue only
  warns at run time. That lets Studio switch to 1.0 in one step and move over area by area.
- **Saved pages:** `pages/look.ts` turns a page component's saved props into 0.x props. A button's
  color is primary, secondary, success, warning, danger, info or `#rrggbb`, and its variant is
  solid, outline or ghost. 1.0's Button has no color, so the look sets the tokens instead: a
  success button is the default variant with `--primary` set to `--success`.
- **Saved themes:** `.gears/theme.json` holds 0.x values (`accent: 'azure'`, `font: 'sans-serif'`,
  `radius: '1.5'`, `base: 'gray'`). The server checks them against Tabler's lists
  (`AppBuilderRules.Validate`), so it would refuse the new ones (`sky`, `figtree`, `default`).
- **Named colors** are Tabler's names in saved data: tag colors (`PageRules.TagColors`), Rating's
  color, pipeline groups. They stay as names, and Studio maps them onto the palette (azure → sky).
- **HTML components** copy the page's stylesheets into their shadow root, so people's HTML may use
  Tabler classes. The catalog's default HTML does (`card card-body`, `btn btn-primary`), and the
  CSS field's help points to `var(--tblr-primary)`. Q14: nothing of Tabler is kept there.
- **Studio's look today:** the compact density, and a sidebar that stays dark in light mode (Q4
  changed this: it follows the theme).
- **Tests:** the density spec measures Tabler's classes (`.form-control`, `.btn`, `.nav-tabs`, …),
  and 8 other specs find elements by 0.x classes (`.t-context-menu`, `aside.navbar-vertical`,
  `.t-breadcrumbs`, …). Their reference pictures are Windows' (`-win32.png`).
- **Packaging:** Studio installs 0.18 from npm. The Docker build copies only `web/studio`, so it
  can't build against a folder beside it. Q15: `file:../Gears.UI` until 1.0.0 is published.

### How it's done

- **Area by area.** U6.1 switches the package and the frame. Each later step converts one area of
  Studio completely: its components, classes, `<style>` blocks and tests. Areas not reached yet
  build but look broken. The branch isn't merged until U6.7.
- **No compatibility layer.** Studio isn't given `T*` wrappers. Each file is rewritten onto 1.0's
  components, imported where they're used.
- **A class codemod** (`web/studio/scripts/bootstrap-classes.mjs`, removed in U6.7) rewrites the
  plain cases in an area's files and lists the rest for rewriting by hand. Its table:
  - `d-flex` → `flex`, `flex-fill` → `flex-1`, `align-items-*` → `items-*`,
    `justify-content-*` → `justify-*`, `text-truncate` → `truncate`, `fw-medium` → `font-medium`,
    `text-secondary` → `text-muted-foreground`, `small` → `text-sm`, `text-danger` →
    `text-destructive`, `text-end` → `text-right`, `w-100` → `w-full`.
  - `mb-0` on a paragraph or heading is dropped: Tailwind's preflight has no margins there.
  - **Spacing changes size.** Bootstrap's steps 1–5 are 0.25, 0.5, 1, 1.5 and 3rem, and Tailwind's
    numbers are 0.25rem each. So `p-3` → `p-4`, `gap-3` → `gap-4`, `mb-4` → `mb-6`, `mt-5` →
    `mt-12`; steps 1 and 2 stay. The codemod applies this to every margin, padding and gap.
  - `row`/`col-*`, `card-*`, `list-group-*`, `table-*` and `datagrid-*` are rewritten by hand, onto
    `grid`, Card, Item or DataTable.
- **Tabler's variables** become the tokens: `--tblr-border-color` → `--border`,
  `--tblr-secondary` → `--muted-foreground`, `--tblr-primary` → `--primary`, `--tblr-bg-surface`
  → `--card`, `--tblr-bg-surface-secondary` → `--muted`, `--tblr-body-color` → `--foreground`,
  `--tblr-border-radius` → `--radius`. `--t-space-*` becomes `calc(var(--spacing) * n)`. Rules
  that reach into 0.x's markup (`.navbar-vertical`, `.t-shell`, …) are deleted.
- **Studio's density stays compact** (`data-density="compact"` on the frame).

### Steps

**U6.1. Switch and frame.**

**Done (2026-12-20).** What came out of it:
- **Package:** Studio depends on `file:../Gears.UI`. npm is set to `install-links` here, so it's a
  copy like a published package, not a link, and a Gears UI change needs `npm run gears-ui` in
  Studio to take effect (temporary, removed in U6.7).
- **Typecheck:** the survey's assumption was wrong. An unregistered `T*` tag passes, but an inline
  handler on one (`@update:model-value="v => …"`) has an untyped parameter, and no declaration of
  the tags fixes that in vue-tsc. `noImplicitAny` is off in Studio's tsconfig until U6.7, which
  turns it back on. 0.x's `TabItem` and `StepItem` are copied into `src/legacy.ts` until their
  files are rewritten.
- **The frame** is the preview's Studio example:
  - The sidebar's header is one switcher (sidebar-07's team switcher): the project with the
    environment under its name, and a menu with the environments, New environment, the projects,
    All projects and New project. It replaces ProjectSwitcher and EnvironmentSwitcher.
  - The foot has the user's menu, where Account moved, and Administration while a project is open.
    The project's own entry is now Dashboard.
  - The top bar has breadcrumbs (project, menu group, section; or Administration and the page),
    search, the page's actions and the color mode. StudioPage teleports its actions into the top
    bar (`#studio-page-actions`) and is otherwise a Page.
  - Pages use the frame's whole width, lined up on the left under the top bar's toggle (the user's
    choice, 2026-12-20, after U6.2). `narrow` pages cap their body at `max-w-3xl` but stay on the
    left, and StudioPage's `wide` is gone. Gears UI's Page keeps a description to that reading width.
  - Compact is set on `<html>` while the frame shows, so its dialogs and menus are compact too.
    Bare pages keep their own density. The body's text is `text-base`, 14px in compact, as
    Tabler's was. `small` → `text-sm` (12px in compact) in the codemod follows from that.
  - The bare pages (sign-in, setup, change password, device sign-in) are on AuthLayout.
- **Gears UI changes:** AppShell's `footerNav` is in the sidebar's footer, so it keeps its place
  when the navigation scrolls (its comment said it did; 0.x Studio relied on it). jsvectormap's
  modules are declared, so an app with `noImplicitAny` off type-checks.
- **Saved themes:** Studio's `AppTheme` is the saved form (plain strings), and `withDefaults()`
  runs it through `normalizeTheme()`. An app that never set its base keeps 0.x's gray, not zinc.
- **Toasts:** the per-toast `position` is gone (Q8). U6.2 sets the Toaster's from the page's
  Notifications property.
- **Fixed on the way:** Studio's pre-paint script read `vueuse-color-scheme`, not
  `gears-color-mode`, so a chosen dark mode flashed light on load.
- **Tests:** `sidebar.spec.ts` is rewritten for the frame (5 tests, by role and `data-sidebar`;
  `data-slot` is overwritten by `as-child` triggers). The shared warm-up opens the kitchen sink,
  which didn't settle until U6.2, so `playwright.u6.config.ts` ran specs without it until then.
- **Merged main (2026-12-20):** the branch was cut before the authentication work (AU1–AU12, PR #10)
  reached main, so main was merged in. Sign-in (identity providers, the second factor) and setup
  (now three steps, the first admin always with a password) were taken from main and rewritten on
  1.0. The frame has main's Sign-in page under Administration, and for people given only apps
  (AU11), just Apps: no switcher, no Administration. The merge added Studio pieces still on 0.x:
  four bare pages (RecoverView, SecondFactorSetupView, CliAuthorizeView, CliDeviceView), done
  first in U6.2, and the rest listed in U6.6.
- **Noticed:** a render error in the page during the same update keeps a menu from closing. The
  unconverted Settings page does that with the specs' fake data, so the switcher test uses another page.

- Studio depends on `file:../Gears.UI` (Q15), with Tailwind v4 (`tailwindcss`, `@tailwindcss/vite`) and
  `gears.css` imported in `main.ts`. The `GearsUI` plugin goes.
- 0.x's libraries leave `package.json`: hugerte, imask, nouislider, tom-select and
  vanilla-calendar-pro. Monaco and the viewers' libraries stay as 1.0's optional peers.
- Type imports and path imports move onto 1.0's names and entry points
  (`@ternarytech-io/gears-ui/code-editor`, `/viewers`), so the typecheck passes.
- `App.vue` on AppShell: the project's and Gears' menus, the footer with the user's menu, the
  sidebar folded while the Page Builder or a canvas is open (`v-model:open`), CommandPalette,
  Toaster and FileViewer. The EnvironmentSwitcher goes in the sidebar's header.
- The bare pages: sign-in, setup, change password and device sign-in, on AuthLayout.
- The codemod, run on these files.

**U6.2. The app runtime.** What people using the apps see.

**Done (2026-12-20).** What came out of it:
- **Bare pages:** RecoverView, SecondFactorSetupView, CliAuthorizeView and CliDeviceView are on 1.0,
  and so are the pieces they use (SecondFactorSetup, RecoveryCodes, QrCode), which U6.6 listed.
- **New Studio pieces:**
  - `EmptyState` and `SkeletonLines`, for empty and loading places.
  - `NumberInput`, a NumberField that takes null.
  - `toaster.ts`, the Toaster's place, which a page's Notifications property sets while the page is open.
  - In `components/pages/`:
    - `PageButton`, a Button with an icon, a label and a block width.
    - `PagePager`, Pagination at the page's size.
    - `PageTable`, shadcn-vue's Table with sorting, choosing rows with Shift, sticky headers and
      header slots. It's used in place of DataTable, which brings its own toolbar and footer.
- **look.ts:**
  - 1.0's Button has no color, so a solid button sets `--primary` and `--primary-foreground`, and
    an outline or ghost button takes the color as its text.
  - Tabler's named colors are Tailwind's 500s.
  - Dark mode's `--primary` is a shade for fills and too dark for text, so text in the primary
    color uses `--page-primary-text` (look.css), which lifts it in dark mode.
  - The toast places are 1.0's (top-left … bottom-right), and 0.x's start and end names map onto them.
- **Containers, forms and panels** draw a `.page-card` (a border, not a ring, so the density spec
  measures it).
  - Scoped CSS beats Tailwind's utilities (they're in `@layer utilities`), so "no padding" is a
    scoped `.flat` class, not `p-0`.
  - Panels sit at z-index 40/45, under Reka's popovers (50).
- **InputView** is rewritten onto 1.0's controls:
  - Masks use InputMask's `number` mode for number formats.
  - The rich editor keeps its preset toolbar but loses the menubar.
  - The segmented choice is Studio's own (`.page-segmented`).
  - Week numbers are gone, because 1.0's DatePicker has none (`weekNumbers` stays saved, unused).
- **TableView** is on PageTable. Its column chooser is a DropdownMenu, and the hand-made one and
  `vFloating` are gone.
- **PdfView** leaves narrow widths to 1.0's PdfViewer, which drops its zoom choice and buttons by itself.
- **AppView** is on ThemeScope and AppLayout:
  - The brand is the logo or the initials.
  - The environment, color mode and the user's menu are the actions.
  - The header is the trail or the environment and title (`.app-pretitle`, `h1`).
- **A variable codemod** (`web/studio/scripts/tabler-vars.mjs`, removed in U6.7) maps `--tblr-*`
  and `--t-*` onto the tokens. Shadows are written out, since `@theme inline` doesn't emit them.
- **Server:**
  - `AppBuilderRules` takes 1.0's accents (18), fonts (13), bases (9), corners and `NavVariant`
    beside 0.x's, and its messages list only 1.0's.
  - The HTML component's default and CSS help use the tokens.
  - New test: `Theme_takes_Gears_UI_1_0s_choices_beside_the_0_x_ones_saved_before_it`.
- **Tests:**
  - The density spec measures by `data-slot` and has its 18 Linux pictures. The Windows ones are
    deleted, apart from the canvas and docs pictures, which go with their specs (U6.3, U6.6).
  - `breadcrumbs.spec.ts` and `top-menu.spec.ts` are rewritten for AppLayout (NavigationMenu, the
    narrow menu in a Sheet). The breadcrumbs spec's fake runtime now sends AU11's `environments`.
  - The warm-up works again, so `playwright.u6.config.ts` is gone.
- **Noticed:**
  - The More menu's rows across the top are tall: that's Gears UI's Maia NavigationMenu.
  - The HTML component's default is cut off in its 12 rows (it scrolls), as 0.x's card was.
- First, the four bare pages the merge of main added (recovery, second-factor setup, and the CLI's
  sign-in in the browser and by device code), on AuthCard like the others.
- `look.ts` and `look.css` onto 1.0: buttons, groups, split buttons, links and toasts. Saved colors
  are kept through the tokens, and named colors are mapped onto the palette.
- `components/runtime/page/*` and the views it draws: InputView, TableView, charts, cards, media,
  PageListView, PageHero, the containers, HtmlView (its base in the tokens; Q14).
- AppView on ThemeScope and AppLayout. Saved themes go through `normalizeTheme()` when they're read.
- **Server:** `AppBuilderRules.Validate` accepts 1.0's accents, bases, fonts, corners and densities
  as well as 0.x's, since saved themes keep 0.x's until they're saved again. The theme's doc
  comments change with it, and the HTML component's default and help use the tokens (Q14). Server tests for both
  sets of values.
- The kitchen sink. The density spec measures by `data-slot` (shadcn-vue's markers) in place of
  Tabler's classes, and takes new reference pictures on Linux; the Windows ones are deleted (Q16).

**U6.3. Page Builder and Theme Designer.** `components/pages/*` that the runtime doesn't draw:
BuilderWorkspace, BuilderCanvas, BuilderInspector, PropertyField and its fields, HandlerEditor,
ExpressionInput, DataItemModal, the outline and modules tabs. ThemeDesigner on ThemePanel.
NavigationBuilder.

**Done (2026-12-20).** What came out of it:
- **A tag codemod** (`web/studio/scripts/t-tags.mjs`, removed in U6.7) rewrites the simple `T*`
  tags (TButton, TSelect, TFormField, TInput, TIcon, TTooltip, TAlert, TBadge, TTabs and more)
  and lists what it leaves for a person. It ran on U6.3's 42 files, followed by the class and
  variable codemods.
- **New Studio pieces:**
  - `Segmented`, one of a few choices on a muted track, as the app's segmented control draws
    (ToggleGroup underneath, for its keys).
  - `TabBar`, Tabs' line style.
  - `tabs.ts` has `TabItem`, which `legacy.ts` now re-exports.
- **Pulled forward**, because U6.3's editors use them:
  - SaveBuildGroup is a ButtonGroup, with Dialogs for the build's confirmation and log.
  - DraftNotice, and the export and import dialogs (`sharing/ExportPieceModal`, `ImportPieceModal`).
  - ProjectView's `#project-actions`, where the editors put their actions, is a flex row.
- **ThemeDesigner** is on ThemePanel:
  - The Look and Layout tabs are gone.
  - The logo, the top navigation's Sticky and Floating, and the footer stay outside the panel.
  - The preview is the AppLayout sample in a ScaledFrame, with a light and dark switch.
- **Fields:**
  - ThemeColorField is on ColorPicker.
  - PropertyField uses IconPicker directly.
  - The fx toggles are Toggles.
  - The device buttons are a Segmented.
- **The canvas:**
  - The toast preview is drawn like sonner's.
  - The canvas draws a theme with a fixed page width at 80rem, as the app shows it (see Gears UI).
- **Gears UI:**
  - **SelectMenu:**
    - Its model is typed by `multiple` (an `M` generic).
    - A bare `multiple` counts as true. A generic prop loses Vue's boolean casting, so it arrives as `''`.
    - `aria-label` and `aria-labelledby` name the combobox, not its root.
  - **AppLayout:** the fixed page width is `max-w-7xl`, as boxed is. `max-w-6xl` left 1104px,
    under the 1200px that Columns need for their desktop layout, so apps always showed the tablet
    layout. 0.x's `container-xl` reached 1320px.
- **Tests:**
  - The canvas spec's three pictures are Linux's; the Windows ones are deleted.
  - The density spec's desktop pictures are taken again for the wider page.
  - Most specs' fake servers answer `/api/apps`. Without it, Studio sent them to Apps (from AU11).
  - `e2e/select.ts` has `choose()` for a SelectMenu, in place of `selectOption`.
  - The runtime's selectors are 1.0's: `.app-header h1` and `[data-slot=stat-card]`.
  - Still failing, until their areas' steps:
    - templates and ai-chat-builders' Automations test (PipelinesPanel, U6.5).
    - ai-chat-builders' App Builder test, because the Ask AI panel is in `components/ai/*` (U6.6).
    - sharing (U6.6).

**U6.4. Data.** ModelDesigner, QueryPanel and QueryResults (the U5 trial page shows how),
DataSourcesPanel, DatabasePanel and its dialogs, ConvertersPanel, DatasetEditor, FilterGroupEditor,
JoinEditor, ModelImportDialog, SchemaCheckModal.

**Done (2026-12-20).** 21 files, with the forms and dialogs they use (the connection forms,
DataSourceLoadCard, DatabaseTablesModal, ModelAccessDialog, PropertyFormTab,
PropertyConversionsTab, SummaryEditor, CredentialModal). What came out of it:
- **The tag codemod** does more, so fewer tags are left for a person:
  - TModal, TCard, TTable, TSelectMenu, TTextarea, TCopyButton, TRadioGroup, TSectionLayout,
    TPanelList, TDataGrid, TSortable, TFileUpload, TInputTags, TSpinner, TSkeleton and TSeparator
    (LabeledSeparator when it has a label).
  - A TButton with `to` becomes a RouterLink inside it (`as-child`), and a TInput with an icon an
    InputGroup.
  - TAlert keeps its icon, and its actions and close button go in AlertAction.
- **The class codemod** remembers what it rewrote, in `scripts/bootstrap-classes.done`, and skips
  those files unless given `--force`. Run twice, it grew the spacing a second time (3 to 4, 4 to 6),
  which happened once here and was put back by hand. `--list` only lists what's left.
- **Mappings:**
  - TAdvancedSelect is `SelectMenu searchable`.
  - TSplitter is ResizablePanelGroup.
  - TSlideover is a Sheet.
  - A field with a unit after it (chars, MB) is an InputGroup.
  - A number field that can be empty is Studio's NumberInput.
- **New Studio piece:** `Steps`, the data source wizard's numbered steps, on Gears UI's Stepper.
- **QueryResults** is the U5 trial's.
- **Grids:**
  - Bootstrap's rows and columns are Tailwind's 12-column grid.
  - A width built at runtime (`col-sm-${span}`) can't be found by Tailwind. The connection forms
    take whole classes from `spanClass` in `connectionStrings.ts`.
- **Gears UI, SelectMenu:** searchable, an item whose value is `''` (such as the Converter's
  "Invariant" culture) stands in as a hidden value. Reka keeps `''` for "nothing chosen" and threw
  on it, so the list didn't open.
- **Tests:**
  - converters: the search is found by its placeholder.
  - data-source-connection: the fields are found by role. `getByLabel` with `exact` read the
    required asterisk in the label. Details and Connection string are buttons.
  - suggestions takes `font-mono`.
  - Still failing, until their areas' steps:
    - ai-chat (the Ask AI panel, U6.6) and ai-scaffold (U6.6).
    - export-import (ExportImportView, U6.6).
    - dashboard and explorer (U6.6).
    - trigger-models and pieces (workflows, U6.5).

**U6.5. Automation.** PipelinesPanel, `components/pipelines/*` (Vue Flow's canvas and nodes in the
tokens), SchedulesPanel.

**Done (2026-12-20).** 20 files. The tag codemod did most of them, then the class and variable
codemods. What came out of it:
- **By hand:**
  - The canvas's side rail is icon Buttons: secondary while their panel is open, with their
    tooltips to the left.
  - Held items, a run's history and the runs kept are Sheets.
  - The node dialog's own header (title, node id, Execute step, Remove) is its DialogHeader. The
    dialog has no padding of its own, so its three panes reach its edges.
  - Run and item status Badges take variants. The status helpers give `destructive` and
    `secondary` for 0.x's `error` and `neutral`.
  - Converter and source chips are Badges with a close button.
  - FlowExpressionInput's field and suggestion list are drawn as ExpressionInput's are (U6.3).
  - The tables (ItemPath, NodeModal's sent fields, ProfileTable, StepItems) are Gears UI's Table
    parts, compact. StepItems' header stays sticky because the table's own scroller is let go.
  - Long FormField hints are descriptions. A hint sits at the label's end, as in 0.x.
- **A bug fixed:** PipelinesPanel's Escape closed the node dialog unless the focus was inside
  `.modal`. That was 0.x's dialog. Now it's `[role=dialog]`, or a list or menu opened from it,
  which are put at the page's end. Before the fix, closing a select inside the node dialog with
  Escape closed the dialog too.
- **The canvas** was already in the tokens: the variable codemod did it. Selected nodes and active
  rows take the ring and accent colours, not the primary.
- **Tests:**
  - `e2e/select.ts` has `optionsOf()` and `groupsOf()`, which read a SelectMenu's options and group
    headings in place of a native select's `option` and `optgroup`.
  - templates, pieces and trigger-models use them and `choose()`.
  - The Output pane's Table and JSON are buttons, and a pipeline's heading is found by role.
  - ai-chat-builders' Automations test now gets past the workflow page and stops in the Ask AI
    panel (U6.6).

**U6.6. Project and administration.** ProjectView and the dashboard, EnvironmentsPanel and its
wizard, the API panels (docs, endpoints, keys) and DocsView, the files and storage panels
(FileExplorer), Vault, Mail, Groups, Tokens, History, Code, BuildLog and AppLog, sharing,
the AI views, and the remaining views: projects, new project, users, export and import, package
feeds, connectors, account, license. The authentication pieces from main: SignInSettingsView,
AppsView, SignInMethodsPanel, SessionsPanel, SecondFactorPanel and SecondFactorSetup, RecoveryCodes,
QrCode, ScimPanel, GroupMappingsPanel, GroupRolesPanel, ServerGroupsPanel and AppGrantsPanel.

**Done (2026-12-20).** 66 files. The tag, class and variable codemods did most of them, as before.
What came out of it:
- **A codemod bug fixed:** the tag codemod took a slot from anywhere inside a component, so a
  table's `#actions-cell` inside a card became the card's `#actions`. Now a slot name must end at
  a word boundary, and the slot must belong to the outer component itself, not one inside it.
  The files from earlier steps didn't hit this.
- **Renamed:**
  - TCodeBlock → CodeView, TLogView → LogView, TStatCard → StatCard, TChart → Chart,
    TMethodBadge → MethodBadge, TColorModeButton → ColorModeButton, TFileExplorer → FileExplorer.
  - TCodeEditor → CodeEditor, from `@ternarytech-io/gears-ui/code-editor`.
  - TFileViewer → FileViewer, from `/viewers`.
  - TSteps → Studio's own `Steps.vue` on Stepper. As in 0.x, only finished steps can be clicked
    to go back. The current and later steps aren't buttons.
- **`src/badge.ts`:** `badgeVariant()` maps 0.x's colour names (success, warning, error, info,
  neutral…) to Badge variants. It's used where a Badge's colour comes from data. Fixed colours
  name the variant directly.
- **By hand:**
  - The Ask AI panel is a Sheet. The AI turns dialog is a Dialog that scrolls inside.
  - Avatars are Avatar parts. The license and AI usage bars are Progress.
  - Status dots and icon squares are plain Tailwind.
  - FilesPanel pages through DataTable's own pager.
  - Links drawn as buttons are `Button as-child`.
  - The docs operation cards keep their look as plain Tailwind. Their tables are compact.
- **A bug from U6.1 fixed:** 19 FormFields on the sign-in pages (login, setup, recover, change
  password, CLI device, second factor setup) didn't pass their `attrs` to their Input. Their
  labels weren't tied to the fields, so `getByLabel` and screen readers missed them.
- **vue-tsc:** inside a FormField's slot, a `//` anywhere in an element's tag (such as a URL in a
  placeholder) loses the slot's `attrs` from scope. Those placeholders are script constants.
- **Found by looking at the pages:**
  - SectionLayout's work area had lost 0.x's padding, so every section with a side panel (Queries,
    Code, History, Environments, Documentation…) ran its cards to the edges. It's `p-4 gap-3`
    again, in Gears UI.
  - The Environments and History panels' lists were still 0.x's `t-panel-list` classes. History's
    first list is a PanelList. The runs and environments show a dot and a badge, so they keep
    their own markup, drawn as PanelList is (`src/panel-list.ts`).
  - Missed in U6.3: the Page Builder's menu items had no icon picker. ItemsField looked for a
    globally registered `TIconPicker`, which 1.0 doesn't have. It imports IconPicker now, and the
    `vFloatingPanels` directive it needed has gone, since 1.0's picker opens in a Popover.
  - Tailwind's reset takes away paragraph and list spacing, bullets and link colours. The App
    Builder's documentation has its own prose rules. Lists that want bullets say `list-disc`. Links
    inside text take Studio's new `link` utility (primary, lighter in dark mode).
  - Vault's code sample is a CodeView. Gears UI's highlighter knows C# now (`csharp`, `cs`).
  - Leftover 0.x class names in ShareView, BuildLog and AppDocsPanel point at 1.0's data-slots or
    Tailwind.
- **Gears UI:**
  - PanelList's parts have data-slots (`panel-list`, `panel-list-heading`, `panel-list-item`).
  - FileExplorer's have them too (`file-explorer-items`, `file-explorer-name`,
    `file-explorer-info`, `file-explorer-jobs`). The upload queue is a labelled region.
  - SectionLayout's work area is padded and has the `section-layout-work` data-slot.
  - CodeView highlights C#.
- **Tests:**
  - dashboard, docs, explorer, ai-scaffold, ai-settings, ai-chat-builders and export-import use
    1.0's roles and data-slots, `choose()`, and a SelectMenu's own text.
  - explorer: a blocked menu item's reason is a tooltip on hover now. Escape closes the tooltip,
    then the menu.
  - export-import mocked `/api/projects/{id}/environments/{env}/groups`, which AU12 replaced with
    `/api/groups`.
  - The docs pictures were taken again on Linux. The Windows ones are gone.

**U6.7. Finish.**
- No `T*` tag, Bootstrap or Tabler class, `--tblr-*` or `--t-*` variable is left. A check in
  `npm run typecheck` fails if one comes back, like Gears UI's `check-imports`. The codemod goes.
- All the e2e specs pass. `npm run check:sizes` is updated for 1.0's chunks.
- Gears UI 1.0.0 is published, and Studio depends on `^1.0.0`. The Docker image builds.
- CHANGELOG, and Gears-Roadmap §12.

**Partly done (2026-12-20).** Everything but the release:
- **`scripts/check-legacy.mjs`** runs first in `npm run typecheck` and `npm run build`. It fails on
  a `T*` tag, a Bootstrap or Tabler class (in `class`, the strings of `:class`, and `<style>`
  selectors), or a `--tblr-*` or `--t-*` variable. Words Studio uses as state beside a class of
  its own (`.stack-surface.row`, `picture-thumb empty`) pass. Its first run found seven scoped
  selectors still aimed at 0.x classes (`.btn`, `.nav`, `.d-flex`, `.fw-medium`, `.text-danger`),
  which point at 1.0's markup now.
- **Gone:** the three codemods and `bootstrap-classes.done`, and `src/legacy.ts` (`StepItem` is in
  `src/steps.ts`). `noImplicitAny` is on. It found only InputGroupInput's untyped model, which
  Gears UI now declares.
- **`check:sizes`** follows 1.0's density: it sets `--spacing`, so Tailwind's spacing classes
  scale with it. The check looks for fixed lengths in styles (not zero) and arbitrary values in
  classes (`p-[12px]`).
- **Gears UI** is at version 1.0.0, with a README that says it replaces 0.x. Not published.
- CHANGELOG and Roadmap §12 are written. All 129 e2e specs pass, and the build does.
- **Waiting for the user:** publishing 1.0.0 (npm isn't logged in here), then Studio on `^1.0.0`
  without `npm run gears-ui`, the Docker image build, and the pull requests for both branches.
- **Done (2026-12-21):** Gears UI 1.0.1 is on npm. Studio depends on `1.0.1` from the registry
  (pinned like its other dependencies), `npm run gears-ui` is gone, and the Docker image builds from
  a clean checkout. To try an unpublished Gears UI change in Studio, point it at `file:../Gears.UI`
  for a while, and don't commit that. Still waiting: the pull requests for both branches.

**Revisions after U6 (2026-12-20),** one at a time, from the user's review:
- **The sidebar in the compact density is Mira's.** The compact density scales `--spacing`, so its
  icons were 12.8px and its collapsed buttons 25.6px, off centre in the 3rem rail. Mira keeps
  Maia's spacing (16px icons, 32px buttons) and only makes the text 12px, the buttons shorter
  (`h-8`) and the gaps tighter. Gears UI's `gears.css` gives the sidebar `--spacing: 0.25rem`
  under compact, then Mira's heights, paddings and gaps. Its rules select on `data-sidebar`,
  which survives a menu button that is also a collapsible's trigger (its `data-slot` doesn't).
- **The Studio's font is Inter**, Mira's, for text and headings: Figtree is hard to read at 12px.
  Studio sets `--gears-font` on the root, and an app's ThemeScope sets its own over it.
- **Studio loads `fonts.css`.** It didn't, so an app theme's font other than Figtree fell back to
  the browser's sans-serif in the runtime and the Page Builder (missed in U6.2).
- **The API docs' density works.** DocsView still set 0.x's `data-t-density`. The leftover check
  now fails on a `data-t-*` attribute too.
- **An app's portaled pieces take its theme.** Dialogs, sheets, menus, selects, popovers and
  tooltips are portaled to `<body>`, outside the app's ThemeScope, so they took the Studio's
  accent, corners, density and font. ThemeScope now keeps a layer at the end of `<body>` with the
  same theme (`display: contents`, `data-slot="theme-scope-layer"`) and wraps its content in Reka
  UI's ConfigProvider with `teleportTo` that layer. The page's own ConfigProvider settings, if any,
  are kept. FileViewer's own Teleport uses it too. The app runtime has its own Toaster inside its
  ThemeScope, and the frame's is left out on that route. `e2e/app-theme-portals.spec.ts` checks an
  app's menu and notifications, and that the Studio's own menus are as before.
- **Tabs scrolled up and down.** shadcn's line tabs draw the underline just below the list
  (`after:bottom-[-5px]`). Studio's TabBar and the apps' TabStrip put `overflow-x-auto` on the
  list, and `auto` on one axis makes the other scroll, so the 2px underline gave every tab bar a
  vertical scrollbar where scrollbars show (Windows). That took width and made a horizontal one
  too. The tabs now sit in a scroller that reaches past the underline (`pb-1`, given back with
  `-mb-1`, so nothing moves), clips only sideways, and has no scrollbar: its edge fades
  (`scroll-fade-x`) when the tabs don't fit. Linux's overlay scrollbars hid this from the tests.
- **Account is three tabs**, in shadcn's default tabs (the muted track, the chosen tab raised)
  under a card of who you are (initials, name, seat, admin, email). **Account**: name, email
  (read-only), a picture (a disabled upload for now; pictures come later) and the password,
  changed in place (`PasswordForm`, which the Change password page uses too). **Access**: sign-in
  methods, second factor, access tokens and sessions. **Preferences**: Studio's light, dark or
  system, font and density (Gears UI's ThemePanel tiles, as the Theme Designer has them), kept in
  this browser (`src/preferences.ts`, localStorage; App.vue applies them; compact and Inter by
  default), and what the AI remembers about you, or a card saying AI is off. `?tab=` opens a tab;
  back from linking an identity provider (`?link=`) opens Access. The column is capped at 56rem,
  wide enough for the sessions table at the spacious density. `e2e/account.spec.ts` checks it.
- **The centered layout, and Studio's tabs.** StudioPage's `centered` puts the title and body in
  a column of at most 56rem in the middle of the page, with a `nav` slot for a secondary menu on
  the left and an `aside` slot for a side panel on the right, side by side once the page is 87rem
  wide (a container query) and stacked above and below the body when it isn't. It's the layout
  pages move to as they're laid out again, one at a time; Account is the first. TabBar's default is
  now Account's look (shadcn's default tabs: a muted track the page's width, the chosen tab
  raised); the pages that had tabs keep the underlined look with `variant="line"` until their turn.
- **What the AI remembers:** with no notes, "No notes yet." sat on the input; the card's content
  is spaced by its gap now, not by margins on the list.
- **Authentication** (was Users and Sign-in, two pages). One page, `/authentication`, in the
  centered layout with the default tabs: **Settings** (passwords, token lifetimes and identity
  providers: the Sign-in page, now `SignInSettingsPanel`, its cards headed as Account's are),
  **Users** (New user on the card, as New group is on Groups), **Groups** and **Log** (the
  sign-ins). `?tab=` opens a tab; `/users` and `/sign-in-settings` redirect to theirs.
  `e2e/authentication.spec.ts` checks it.
- **Settings** (was Package feeds, Connectors and AI, three pages). One page, `/settings`, in the
  centered layout with the default tabs, in that order; each page is now a panel
  (`PackageFeedsPanel`, `InstalledConnectorsPanel`, `AiSettingsPanel`) whose cards are headed as
  Account's are. `?tab=` opens a tab; the old addresses redirect to theirs, and Connectors' link
  to the feeds opens their tab. `e2e/settings.spec.ts` checks it.
- **Projects & Plan** (was Export and import, and License). One page, `/projects-and-plan`, in
  the centered layout with the default tabs: **Projects** (new: every project, its database, when
  it was made and each environment's version, the newest release's number and commit, from
  `GET /api/projects/versions`; Delete asks in an alert dialog first), **Export and import** (its
  cards spaced by their gap now) and **License** (its header a card: the instance and the
  license's state). Projects and Export and import are admins'; anyone else has License alone.
  `?tab=` opens a tab; `/export-import` and `/license` redirect to theirs.
  `e2e/projects-plan.spec.ts` and `ProjectVersionsTests` check it.
- **The dashboard**, in the centered layout. The app and the Workers stack; Versions and Recent
  changes share one card with a tab each (`DashboardActivity`): beside the tabs, how much is
  behind or the way to History or Releases, and the Versions tab counts what's behind. Ask AI
  (`DashboardAiChat`) is a round 52px button (the user's size; 64px at first) in the primary colour at the foot of the screen on the
  right, opening a sheet on the right: the field at its foot, and the thread starting there and
  moving up, on shadcn-vue's chat (Message Scroller, Message, Bubble), new in Gears UI 1.0.2. The
  AI's step icons are inline and 16px now (they were blocks, at 24px). `e2e/dashboard.spec.ts`
  checks it.
- **A storage's dialog** (File Storage › Storages) was taller than the window, with no way to
  scroll. It's wider (42rem) and has a tab for each part: Storage, Scans (off while the app
  manages it, since only a connected storage is scanned) and Folder rules, which counts its rules.
  It keeps one height across the tabs (at most 48rem, never taller than the window), and the tab's
  content scrolls between the tabs and the buttons. Every dialog gets a safety net in Gears UI
  1.0.3: DialogContent and AlertDialogContent stop 1rem short of the window's edges and scroll when
  their content is taller. `e2e/storage-modal.spec.ts` checks it.
- **File Categories** (File Storage), in the centered layout, with a tab for the categories and one
  for access (`?tab=access`). Categories holds the project's own, with Save and Build in the card's
  header and each category's file types under its name and description, then the reserved ones.
  Access lists each category's grants in the top bar's environment. A project section joins the
  centered layout with `centered: true` in `projectSections.ts` (the dashboard has it too).
  `e2e/file-categories.spec.ts` checks it.
- **The File Explorer in each density** (File Storage › Files, and an app's Files page). Its
  icons came out at 11–13px (the density scales `size-4`), and its details panel (`w-72`, 230px)
  cut off the Linked and History tabs, as it did in the other densities too. In Gears UI 1.0.4,
  in every density, the explorer's icons are at least 16px, and the details panel is wide enough
  for its five tabs: 20rem in compact, 24rem in comfortable and 25rem in spacious.
  `e2e/explorer.spec.ts` checks each density.

### How each step is checked

- `npm run typecheck` and `npm run build` pass in Studio.
- The step's area is used in a browser, in light and dark mode, against a running server, with no
  console errors and no "Failed to resolve component" warnings from that area.
- The e2e specs for that area pass. From U6.2 on, so does the density spec.
- Steps that change the server: the affected server test classes.

## Open questions

Each is asked when its step starts. A recommendation is given where there is one.

| # | Step | Question | Leaning |
| --- | --- | --- | --- |
| Q1 | U1 | Should status colors (success, warning, info) be added as tokens and variants? | **Answered:** yes |
| Q2 | U1 | **Theme options for built apps.** Today's accents are Tabler's 12 colors (blue, azure, indigo, …) or any hex. Should they become shadcn-vue's theme colors, with saved names mapped (azure → sky)? Base grays: shadcn-vue has neutral, gray, zinc, stone and slate; what happens to Mist? Fonts: today sans, serif, mono and comic; offer Figtree, Inter, Geist and a serif? | **Answered:** shadcn-vue's lists, plus gray and slate, and custom hex; Mist exists in shadcn-vue; comic dropped |
| Q3 | U1 | **Density** (compact, comfortable, spacious) isn't a shadcn-vue idea. Keep it as a Gears setting through spacing variables, or drop it? | **Answered:** keep, with spacing factors taken from shadcn-vue's Mira and Sera styles, not the whole style |
| Q4 | U2 | In light mode, should the sidebar stay dark, as today, or follow the theme, as shadcn-vue's does? | **Answered:** follow the theme |
| Q5 | U2 | TAppLayout's floating navigation becomes Sidebar's `floating` variant. Should `inset` be offered too? | **Answered:** yes |
| Q6 | U3 | **Input masks:** keep IMask, switch to Maskito, or drop TInputMask? | **Answered:** switch to Maskito |
| Q7 | U3 | **Color picker:** keep Coloris (restyled), or build one on Popover with a hue/saturation area and swatches? | **Answered:** build one on Reka UI's color parts |
| Q8 | U3 | **Toasts:** Sonner places all toasts in one position, but today each toast can choose its own. Is one position enough? | **Answered:** one position |
| Q9 | U3 | **Forms:** adopt VeeValidate (shadcn-vue's Form) or keep Gears' own `useField`? | **Answered:** keep `useField`; errors through Field |
| Q10 | U4 | **Charts:** move to Unovis (shadcn-vue's charts, in the theme's `--chart-1…5` colors) or keep ECharts, colored from the same tokens? Saved pages with charts may hold ECharts options. | **Answered:** keep ECharts, colored from `--chart-1…5` with shadcn-vue's tooltip and legend look (pages save ECharts options; Studio draws 15 chart types on it) |
| Q11 | U4 | **Vector map:** use `jsvectormap` directly (what Tabler wrapped), move it to ECharts' map, or drop it? | **Answered:** `jsvectormap` directly (nothing uses it today) |
| Q12 | U5 | **Rich text:** keep HugeRTE, or move to Tiptap, which suits shadcn-vue better? Saved HTML stays HTML either way. | **Answered:** Tiptap; the toolbar presets map across, the menubar goes, the status bar is a word count |
| Q13 | U5 | **Sortable lists:** keep SortableJS for Sortable and SortableTree, or move to native drag and drop? | **Answered:** keep SortableJS |
| Q14 | U6 | **HTML components:** people's HTML may use Tabler classes (`card`, `btn btn-primary`, as the catalog's default does) and Tabler's variables (`var(--tblr-primary)`, as its help says). Without Tabler, what keeps working? | **Answered:** nothing kept. Neither the variables nor the classes; the default HTML and the help use the tokens |
| Q15 | U6 | **Package during U6:** Studio needs 1.0 before it's published. Use `file:../Gears.UI` on the branch (the Docker image can't build until 1.0.0 is published, at the end), or publish `1.0.0-alpha.N` prereleases under the `next` tag? | **Answered:** `file:../Gears.UI` on the branch; nothing is published until 1.0.0 |
| Q16 | U6 | **Reference pictures:** the density spec's pictures are Windows'. Take the new ones on Linux only, or on both? | **Answered:** Linux now; the Windows pictures are deleted and retaken when the spec next runs there |
