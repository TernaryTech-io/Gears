# A footer, and a menu color, for Applications: a plan (2026-11-22; steps 1–4 built)

Two App Builder additions:
- **An Application footer.** One footer for every page; a page can turn it off. It's built in the
  Page Builder like a page.
- **A menu color.** The navigation's background, chosen in the Theme Designer.

## What it looks like

- **Theme Designer, Layout tab: Footer.**
  - A switch turns it on.
  - When it's on, there's a background color and a text color (decision 1).
  - Saved in `.gears/theme.json` as `footer`, `footerColor` and `footerText`.
- **Theme Designer, Look tab: Menu color.**
  - A background and a text color, each the theme's own or a color of your choosing.
  - Saved as `navColor` and `navText`.
- **The preview** shows both: the sample application's menu in its color, and a sample footer.
- **Page Builder:**
  - While the footer is on, the page list has a **Footer** entry above the pages, marked as the
    footer. It opens on the canvas like a page.
  - It holds components only: no data, variables or event handlers (decision 4).
  - It has none of a page's own settings: no title, address, icon, parameters or frames.
  - It's saved to `.gears/footer.json`, a page document that isn't a page. A file of its own,
    rather than a reserved page name, means no page named "Footer" ever clashes with it.
- **A page's properties** get **Show the footer** (on by default). Turning it off hides the footer
  on that page. While the footer is off it does nothing; the property's help says so.
- **Navigation Builder:** the footer isn't in the list. It has no place in the menu, no address and
  no access rules: whoever can open a page sees its footer.
- **The app:** the footer shows below the page's content, across the content's width (beside a left
  menu, under a top one).

## Where things change

- **gears.ui (a release; you publish it):**
  - `TAppLayout` gets a `footer` slot.
  - `ThemeSettings` gets `navColor`, `navText`, `footerColor` and `footerText`, which
    `TAppLayout` applies.
  - The preview site shows both.
- **Gears Core:**
  - `AppTheme` gets `Footer`, `FooterColor`, `FooterText`, `NavColor` and `NavText`, each color
    checked as `#rrggbb`.
  - New: `FooterRules` (or the footer in `PageService`), to read, save and validate
    `.gears/footer.json` with the page rules but without the page-only parts.
  - Its links are checked against the pages when it's saved, like a page's. A page renamed or
    deleted later leaves them as they are, also like a page's (nothing renames links yet).
- **Studio:**
  - Theme Designer and `appTheme.ts`.
  - The Page Builder's list and workspace (a third kind, beside page and module).
  - The page's Show the footer property.
  - `AppView` renders the footer through `BuiltPage`.

## Steps (a review after each)

1. **gears.ui:** the footer slot and the colors, in the preview site. Released as 0.11.0; until it's
   published, the Studio pins the commit.
   - **Built (2026-11-22):**
     - `TAppLayout` has a `footer` slot. It's Tabler's footer at the page's foot, within the
       content's width.
     - The theme's `navColor`, `navText`, `footerColor` and `footerText` set Tabler's navbar and
       footer variables. The selected page sits on a tint of the text color, and ghost buttons in
       the menu take the text color.
     - Cards, menus, buttons and fields inside the footer keep the page's colors.
     - The preview site's App layout example has pickers for the four colors and a footer switch.
2. **The theme:** the settings, their checks, the Theme Designer and its preview, and the menu color
   in the app.
   - **Built (2026-11-22):**
     - `AppTheme` has `NavColor`, `NavText`, `Footer`, `FooterColor` and `FooterText`.
       `AppBuilderRules.Normalize` saves an empty color as unset and lowercases the rest;
       `Validate` takes only `#rrggbb`.
     - The Theme Designer has `ThemeColorField`: a swatch that opens the browser's color picker
       (as the accent's custom color does), the color as text, and a button back to the theme's
       own. Gears UI's `TColorPicker` is a plugin component that needs Coloris, which the Studio
       doesn't load.
     - The menu's colors are on the Look tab; the Footer switch and its colors are on the Layout
       tab. The preview shows a sample footer while the footer is on.
     - The app's menu takes the colors through `TAppLayout`.
     - The Studio pinned `github:TernaryTech-io/Gears.UI#5d50632` until gears.ui 0.11.0 was
       published; it takes `^0.11.0` from npm since step 4.
3. **The footer document:** saving and validating it (components only), page renames, and
   the endpoints.
   - **Built (2026-11-22):**
     - `FooterRules` validates the footer as a page, then refuses anything a footer doesn't
       hold: a page's own properties (only `padding` is the footer's), data items, variables,
       address values, frames, event handlers, and component types outside `FooterRules.Types`.
       Those types are columns, containers (plain, collapsible, tabbed), text, text block,
       image, circular image, icon, HTML, iframe, divider and link. A Link can be shown as a
       button, so the footer needs no Button.
     - `PageService.FooterAsync`, `FooterAtAsync`, `SaveFooterAsync` and `DeleteFooterAsync`.
       Saving checks the footer's links against the pages, and its iframes against the
       project's sites.
     - Endpoints: `GET`, `PUT` and `DELETE` on `/api/projects/{id}/footer` (read by a Viewer,
       saved by a Builder). The runtime has `footer` at the environment's commit, and it's
       promoted with the pages.
     - The page has a **Show the footer** property (`footer`, on by default).
4. **The Page Builder and the app:** the Footer entry, Show the footer, and the footer in the app.
   Tests, and a browser check.
   - **Built (2026-11-22):**
     - The component catalog has `footer` (`FooterCatalog`: its types and page properties), so the
       Studio needn't repeat `FooterRules`.
     - The Page Builder's list has **Footer (under every page)** first while the theme turns it on.
       In the address it's `?page=@footer` (no page can be named that). The builder works on it as
       a third kind, `footer`:
       - the Components tab offers only the footer's types, and there's no Modules tab;
       - the inspector shows the footer's own properties (Padding) without a name, Events or Data;
       - saving and deleting go to `/footer`;
       - Open in app opens the app's first page.
     - The app draws the footer in `TAppLayout`'s footer slot with `BuiltPage`, while the theme
       has one and one is built, unless the page's Show the footer is off.
     - Browser check (17 checks): the entry only while the theme has a footer; the footer's
       components only; saving; Show the footer on a page; the footer under one page in its
       colors at the window's bottom and not under a page that turns it off; and the Navigation
       Builder without it.

## Decisions (2026-11-22)

1. **Text color is chosen as well.** The footer and the menu each have a background and a text
   color. Each is the theme's own, or a color of your choosing (`footerColor`/`footerText`,
   `navColor`/`navText`).
2. **One color for light and dark mode.** "The theme's own" still follows the mode.
3. **On a short page, the footer sits at the window's bottom.** On a long one, it follows the
   content. It isn't fixed over the content.
4. **The footer holds components only.** No data items, variables or event handlers, so its
   palette leaves out the components that need data (tables, charts, forms, bound cards) and
   frames. It has text, links, images, buttons that go to a page, and the like. A link's "go to"
   is a property, not a handler, so it stays. Saving refuses anything else.
