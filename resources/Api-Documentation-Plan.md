# API documentation: a plan (draft, 2026-11-15)

A **Documentation** option under the API Builder. It shows the requests and responses an
environment's API offers to Api Keys, from an OpenAPI spec that Gears builds and keeps. It works
like Swagger UI, but it only shows the API: there's nothing to call it with. The page is built
with Gears UI. When the Builder turns it on, it's public at `/docs/{environment}/{stub}`, so it can
be shared.

## What there is today

- **The API Builder** (`ApiBuilderService`, `ApiSettings`) keeps `.gears/api.json` in
  Development: each model's Include and Create, Read, Update and Delete. A save commits without a
  build, and environments get it when promoted.
- **Api Keys** reach `/{environment}/api/{interface}/{model}` (`HostingEndpoints.cs`). A key
  belongs to one project and one environment.
- **The routes** are Ternary.Data.Api's `DynamicController`. `ApiCall` classifies each one, and
  `ApiAccess` enforces the settings. On each model:

  | Request | Response |
  |---|---|
  | `GET {model}?skip&take`, `GET {model}?id=…` | a list of records |
  | `GET {model}/{key}` | one record |
  | `POST {model}/query` | `{ items, total }` |
  | `POST {model}` | 201 with the record; or a list in, a list out |
  | `PUT {model}/{key}`, `PUT {model}` | the record or the records |
  | `POST {model}/upsert` | the record or the records |
  | `DELETE {model}/{key}`, `DELETE {model}?id=…` | 204 |
  | `GET {model}/{key}/{relation}`, `PUT {model}/{key}/{relation}`, `POST {model}/related/{relation}` | related records |
  | `files`, `files/{key}`, `files/{key}/info` | the file store |

  External models only get `GET {model}` and `POST {model}/query`. Errors are problem details
  (400, 401, 403, 404, 409).
- **The model** (`ModelDocument`): every model's properties (type, nullable, key, file), its
  relations and its datasets. External sources have their own models.
- **Nothing builds OpenAPI yet**, and Gears UI has no light way to show highlighted JSON
  (`TCodeEditor` loads Monaco, too heavy for a public page).

## What it builds

### The spec

OpenAPI 3.1, JSON, for one environment at one commit. It's built from that commit's model,
`.gears/api.json` and External Data Sources, and **covers only what Api Keys may do**:
- a model left out isn't in it;
- an operation turned off isn't in it;
- external models have only their reads.

- **`info`:**
  - the project's name;
  - the environment;
  - the release (`v12`, the Environments page's version) as `version`.

  The commit is kept beside the document, not in it, so a commit that doesn't change the API
  (a page's) gives the same document, hash and ETag.
- **`servers`:** `https://{Gears}/{environment}/api`.
- **`security`:** one `bearer` scheme, an Api Key (`gak_…`). Its description says that service
  keys act as the service, and user keys within their maker's role.
- **`tags`:** one per data source (the project's, each External Data Source's), and in each, one
  per model.
- **`paths`:** the routes above, per model and per operation allowed:
  - parameters (`key`, `skip`, `take`, `id`), with their limits;
  - request bodies;
  - responses, including the problem details for errors;
  - relations, for models that have them;
  - `files` routes, when a model has File properties.
- **`components.schemas`:**
  - **A model:** each property with its JSON type and format:
    - Text → `string`, Integer → `integer`, Decimal → `number`;
    - DateTime → `date-time`, Date → `date`, Time → `time`;
    - Guid → `uuid`, Key → `string` (24 hex digits);
    - File → the file value;
    - Boolean → `boolean`.
  - **Other model details:**
    - Nullable and required properties are marked.
    - Relations appear as their key properties (`CustomerId`).
    - Datasets' values appear as an `enum` where the list is fixed.
    - Descriptions come from the Model Builder, where a model or property has one.
  - **Shared:** `FilterGroup`, `FilterCondition`, `QuerySort`, `RecordQuery`, `RecordPage`, `FileValue`, `Problem`.
- **`examples`:** made from the types (a name, a number, today's date), never from real rows,
  since the page can be public.

**The builder:** a library of Gears Core (`ApiDocs/OpenApiBuilder.cs`) with no web dependencies.
It takes the model, the API settings, the data sources, and the route rules.
- **Route rules:** `RuntimeEndpoints.cs` and the Studio's `apiAddress.ts` both work out
  `{interface}/{model}`. That logic moves into one Core helper, so the spec, the runtime and the
  Studio agree.
- **Library:** `Microsoft.OpenApi` (MIT, the .NET Foundation's) for the document model, writing
  JSON and YAML, and validating. Its license is checked before it's added.

### When it's built and where it's kept

- **The setting:** `.gears/api.json` gains `documentation: { enabled }`, set by the new toggle on
  the Api Endpoints page. It's saved and promoted with the rest of the API settings, so an
  environment's docs are on only once a promotion brings the setting.
- **When it's enabled, a spec is built and saved in the Gears database:** a new `GearsApiSpec`
  table holds the project, environment, commit, release, JSON, its hash, and when and why it was
  built. It's built:
  - on Development, when the API settings are saved, and when a model save or Update database
    applies a commit (the model is in the spec);
  - on another environment, when a promotion brings a commit there;
  - when it's missing (turned on, or from before this), the first time it's asked for.

  A spec whose hash hasn't changed isn't written again. Turning documentation off keeps the spec,
  but stops it being served publicly.
- **A build that fails** (a model the builder doesn't understand) is logged, and the save or
  promotion still succeeds: the docs keep the last spec they had.

### Gears' endpoints

| Endpoint | Who | What |
|---|---|---|
| `GET /api/projects/{id}/environments/{env}/api-docs` | members (Viewer) | the spec, whether or not it's public, and when it was built |
| `PUT /api/projects/{id}/api-builder/documentation` | Builders | turns documentation on or off (a commit, like the endpoints' save at `…/api-builder/endpoints`) |
| `GET /api/projects/{id}/environments/{env}/api-docs/openapi.json` (and `.yaml`) | members (Viewer) | the download, whether or not it's public |
| `GET /docs/{environment}/{stub}/openapi.json` (and `.yaml`) | anyone, when enabled | the saved spec, to download (`Content-Disposition`), cacheable by its hash |
| `GET /docs/{environment}/{stub}` | anyone, when enabled | the Studio's documentation page |

- **When it isn't enabled:** the public addresses answer 404, the same as for a project that
  doesn't exist, so they don't reveal one.
- **`{stub}` is the app's address name** (the Environments page's), the same one as in
  `/apps/{environment}/{stub}/`.
- **Route clashes:** `/docs/…` is matched before the API's short address `/{environment}/api/…`.
  An environment named `docs`, `apps` or `api` would clash, so those names are refused when an
  environment is added.

### The Studio

- **The Api Endpoints page:** a switch for **"Publish documentation"** (Builders), with the public
  address and a copy button once it's on, and when the spec was last built.
- **API Builder › Documentation**, a new section:
  - opens the documentation page for the environment selected in the top bar, in a new tab;
  - when it isn't enabled, it says so and points to the switch, and members can still open the
    page while signed in (from `api-docs`), with a "Not published" badge.
- **The documentation page** (`/docs/:environment/:stub`, Gears UI, light and dark, works on a
  phone):
  - **Header:**
    - the project's name and the environment;
    - the version (`v12`) and when it was built;
    - the API's address, with a copy button;
    - how to send a key;
    - **Download** (`openapi.json`, `openapi.yaml`).
  - **Left (`TNav`):** data sources, then their models, with a search box.
  - **Main:** per model, its endpoints as cards:
    - a method badge (GET, POST, PUT, DELETE, each a color) and the path;
    - the summary;
    - the parameters (a `TTable`);
    - the request body and each response, each with:
      - a schema table: property, type, required, description; nested types expand in place;
      - an example (a code block, with a copy button).
  - **Each model's schema** once at its top, with its properties.
  - **Links:** deep links to each endpoint (`#post-customer`), so they can be shared too.
  - Built with no sign-in needed. The route is open in the Studio's router: it neither asks
    people to sign in nor sends signed-in people elsewhere.
- **Gears UI additions** (published as a minor version):
  - `TCodeBlock`: JSON with light highlighting, wrapping, and a copy button; no editor.
  - `TMethodBadge`, or `TBadge` colors for the four methods, if the badge's colors already fit.

### Tests

- **Core:**
  - The spec from a model with every property type, a relation, a dataset, a File property and an
    external source.
  - It's valid OpenAPI 3.1, by Microsoft.OpenApi's reader.
  - It covers exactly the operations `api.json` allows.
  - Turning one off removes its path.
- **Server:**
  - Building on save, model save and promotion.
  - Public reads only when enabled (404 otherwise).
  - The download's headers.
  - A member's read when it isn't enabled.
  - Refusing the clashing environment names.
- **Studio:**
  - A Playwright test of the page with a fixed spec: nav, cards, schema tables and the download,
    with a screenshot at each density, light and dark.
  - The kitchen sink's checks for no sideways scroll at a phone's width.

## Steps (a review after each)

**Step 1: built (2026-11-15), waiting for review.**
- **The builder:** `ApiDocs/OpenApiBuilder.cs` builds an `OpenApiDocument` (Microsoft.OpenApi
  3.11.0, MIT) from `ApiDocsSource`: the project, the environment, its version, the commit, the
  model and `ApiSettings.Endpoints`.
  - **Output:** JSON or YAML (`ToJson`, `ToYaml`), OpenAPI 3.1. The server is the relative
    `/{environment}/api`, so the document works wherever it's served from.
  - **What's in it:** what a service key may do, per the API Builder:
    - a model left out, or with nothing allowed, isn't in it;
    - upsert needs Create and Update;
    - files and databases are only read;
    - a relation's records are listed only when the related model is readable.
  - **Schemas from the properties:** types and formats, nullable, required, length, pattern,
    email, URL, range, default, arrays and files.
    - Project records get a read-only `id` and `version` and a `timeStamp`, plus their has-one
      keys (`customerId`).
    - A file's records have none of those.
    - A database's records have its `id` text.
    - Embedded models get schemas of their own.
  - **Shared parts:** the query, filter and page, `FileValue`, `FileRecord`, and the six problems
    (400, 401, 403, 404, 409, 503), defined once and referenced.
  - **Examples** are made from the types (fixed values, so an unchanged API builds the same
    document). A property with a pattern gets none, and numbers stay within their range.
- **The route rule** is one function, `ApiBuilder/ApiRoutes.cs`: `api/{interface}/{model}`, an
  interface named by its words (`IOnlineShop` → `online-shop`, `ICRMDatabase` → `crm-database`).
  The app's runtime (`RuntimeEndpoints.cs`) uses it; the Studio's `apiAddress.ts` follows it.
- **Tests:** `OpenApiBuilderTests` checks:
  - the operations allowed, and left out;
  - the schemas;
  - that the JSON is read back by Microsoft.OpenApi with no errors and passes its default rules;
  - that the YAML parses;
  - that builds are the same each time;
  - the address rule.

**Step 2: built (2026-11-15), waiting for review.**
- **The setting:** `.gears/api.json` has `"documentation": { "enabled": true }` while it's
  published (`ApiSettingsFile.Documentation`). The file stays while it's on, even with every model
  at its defaults; an endpoints save keeps it.
  - **The switch:** `PUT /api/projects/{id}/api-builder/documentation` (`{ enabled }`, Builders).
  - **Its commit:** "API: publish the documentation", or "API: stop publishing the documentation".
    Development has it at once when it was at the head, like an endpoints save.
  - **The API Builder's state** (`GET …/api-builder`) has `documentation`.
- **Where it's kept:** `GearsApiSpec` (`gears_api_specs`), one per environment:
  - the commit and its release (`v12`; the commit's first characters before the first);
  - whether that commit publishes it;
  - the JSON, its SHA-256 hash, when it last changed, and why it was built (`applied` or
    `requested`);
  - **`Source`:** what it was built from (the commit, the release, the project's and environment's
    names, and `OpenApiBuilder.Revision`). It shows when the document is out of date without
    building it.

  A project's specs go with it when it's deleted.
- **`ApiDocsService`** (Core) builds from the commit's model, datasets, External Data Sources and
  `api.json`:
  - **When an environment moves to a commit** (`EnvironmentService.Applied`: a model save, Update
    database, an API or page save on Development, a promotion), it builds in the background. It
    builds only when that commit publishes the documentation, or it was built before.
  - **When it's read missing or out of date,** it's built then.
  - **No double builds:** a build per environment at a time. A document whose hash hasn't changed
    keeps when it was built.
  - **A build that fails** is logged. The last document stays, and the same commit isn't tried
    again.
- **Gears' endpoints** (`ApiDocsEndpoints.cs`):
  - **For members (Viewer):**
    - `GET …/environments/{env}/api-docs` gives `{ published, address, commit, release, builtAt,
      reason, hash, spec }`;
    - `…/api-docs/openapi.json` and `.yaml` download it, published or not.
  - **Public:** `GET /docs/{environment}/{stub}/openapi.json` and `.yaml`, for anyone, when
    published.
    - It answers 404 ("No API documentation is published here.") alike for:
      - not published;
      - no such app;
      - no such environment;
      - no commit.
    - `Access-Control-Allow-Origin: *`, so an OpenAPI tool in a browser can read it.
  - **Downloads:**
    - `Content-Disposition: attachment; filename={stub}-{environment}-openapi.json`;
    - the hash as the ETag (304 on `If-None-Match`), `Last-Modified`, `Cache-Control: no-cache`.
  - **YAML** is written from the kept JSON when it's asked for.
- **Reserved names:** an environment named `docs`, `apps` or `api` (in any case) is refused when
  it's added (`EnvironmentService.ReservedNames`).
- **Other changes:**
  - The Studio's dev server forwards `/docs/{environment}/{stub}/openapi.*` to Gears.
  - `api.ts` has `ApiDocs`, `setApiDocumentation` and `apiDocs`, for step 4.
  - The builder writes schema examples as OpenAPI 3.1's `examples` (`example` is deprecated).
- **Tests:**
  - **Server (`ApiDocsTests`):**
    - nothing before the first commit;
    - members read and download it while it isn't published, and others get 404;
    - only Builders publish;
    - the public JSON and YAML, with their headers and a 304;
    - the same 404 for Production with no commit, no such app and no such environment;
    - an endpoints save is built ahead, as `applied`, and the document drops the operation;
    - after it's unpublished, others get 404 again and members still read it;
    - the reserved names.
  - **Core (`ApiSettingsTests`):** the setting is kept through an endpoints save, and isn't
    written once it's off.

**Step 3: built and published (2026-11-15):** gears-ui 0.9.0 (`79177b7`).
- **`TCodeBlock`:** JSON or YAML to read and copy, with no editor (no Monaco).
  - **Input:** `code` (with `language`: `json`, `yaml` or `text`), or a `value` shown as JSON.
  - **Highlighting:** keys, strings, numbers, literals, punctuation and comments.
    - Colors are picked with `light-dark()`, each at least 5.9:1 on the block's surface in both
      themes.
    - Tokens are rendered as text, never as HTML.
    - Code over 200,000 characters is shown plain.
  - **Layout:**
    - lines wrap (or scroll sideways with `wrap` off), and `maxHeight` caps the height;
    - a `title` (or the `title` slot) gives a header with the copy button and `actions`; without
      one, the copy button sits in the corner.
  - **Tokenizer:** `codeTokens()` (`src/codeTokens.ts`) is exported. Its tokens join back into
    exactly the code; YAML block text (`|`, `>`) and quoted list items are text, not keys.
- **`TMethodBadge`:** an HTTP method on `TBadge`'s colors:
  - GET info, POST success, PUT warning, PATCH primary, DELETE error, others neutral;
  - monospaced and of one width, so paths beside a column of them line up.
- **`min-w-0`** is now defined in gears.css. Gears UI and the Studio used it in many places, but
  Bootstrap has no such class, so it did nothing; `TTopbar`'s breadcrumb pushed its buttons off a
  phone's screen.
- **The preview site** has Code block (Data) and Method badge (Elements) pages. Checked in light
  and dark, at 1280 and 390 px wide: no sideways scroll and no console errors.

**Step 4: built (2026-11-15), waiting for review.**
- **The documentation page** (`/docs/:environment/:stub`, `views/DocsView.vue`):
  - **Open route:** no setup check, no sign-in, and signed-in people aren't sent elsewhere.
  - **Where it reads from:** the public `openapi.json`. When that's 404 and the link names the
    project (`?project=`, as the Studio's links do), it reads the members' copy, with a "Not
    published" badge. Anyone else is told nothing is published there.
  - **Header:**
    - the API's name, the environment, the release and when it last changed;
    - JSON and YAML downloads, and the color mode.
  - **Using the API:** the address (copy) and how to send a key.
  - **Left:** a `TPanelList` per data source, with a search, rather than `TNav` (which marks links
    active by route, so a column of `#` links would all look active). The current model follows
    the scroll. On a phone, it's a search and a "Go to a model" menu above.
  - **Each model:**
    - its properties (`SchemaTable`: property, type, description; required, nullable and read
      only; nested properties open in place, and a schema that holds itself isn't opened again);
    - then its endpoints (`OperationCard`), which open in place.
  - **Each endpoint:**
    - its method badge, path and summary;
    - parameters;
    - the request body and the responses, each with an example (`TCodeBlock`). A body or
      response that's a documented model, a list of them or either links to the model's
      properties instead of repeating them;
    - the failures in a short table; problem details are described once, under Errors.
  - **Links:** `#create-product` opens and shows that endpoint.
  - **Density:** `?density=` sets it, for the tests.
  - **The reader** (`openApi.ts`) is plain OpenAPI 3.1:
    - references are followed;
    - Redoc's `x-tagGroups` groups the models; without it, there's one group.
- **The builder:**
  - writes `x-tagGroups`: the project's name, then each External Data Source's, by name;
  - leaves out empty tag descriptions;
  - writes a nullable File property as `oneOf [FileValue, null]` (`null` was lost);
  - `Revision` is 2, so documentation kept from before is built again.
- **The Studio:**
  - **API Builder › Documentation** (`ApiDocsPanel.vue`), for the environment in the top bar:
    - published or not, the release, when it changed, and how many models and endpoints;
    - the public address (copy) once it's published;
    - "Open documentation" (a new tab) and the downloads;
    - when it isn't published, a note pointing to the switch.
  - **Api Endpoints:** the "Publish documentation" switch (Builders), with a link to the section,
    and the selected environment's public address once it's published there.
- **Tests:**
  - `e2e/docs.spec.ts`:
    - the groups, a deep link, opening an endpoint and a nested property, the menu, the search
      and the downloads;
    - a member's view and the not-found state;
    - a phone's width with no sideways scroll;
    - screenshots at each density, light and dark, of the page and of an open endpoint.
  - **The fixture** (`e2e/fixtures/openapi.json`) is the shop that `OpenApiBuilderTests` builds.
    That test fails when the fixture is out of date (`GEARS_UPDATE_FIXTURES=1` writes it again).

1. **The spec builder** (Core) and its tests: `OpenApiBuilder`, and the shared route rules.
2. **Keeping it:** the setting in `api.json`, `GearsApiSpec`, building on save, model apply and
   promotion, Gears' endpoints, and the public JSON and YAML.
3. **Gears UI:** `TCodeBlock` (and the method badge), published.
4. **The Studio:** the switch on Api Endpoints, the Documentation section, and the documentation
   page; its tests.

## Decisions (2026-11-15)

1. **The address names the app by its stub:** `/docs/{environment}/{stub}`. It isn't easily
   guessed, and an Owner can change it.
2. **The switch is in `.gears/api.json`:** it's promoted with the API settings, so each
   environment's docs follow its own promotion.
3. **When it isn't published,** members can still see the docs while signed in.
4. **It shows what a service key may do:** the API Builder's Include and Create, Read, Update and
   Delete; not a user key's further limits by role.
5. **Downloads:** JSON and YAML, chosen on the page.
6. **Examples** are made from the property types only.
7. **Reserved environment names:** `docs`, `apps` and `api` are refused when an environment is
   added.
