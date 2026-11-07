// The Gears server API. Errors arrive as problem details with an `error` code.
import type { ThemeBase, ThemeContainer, ThemeDensity, ThemeFont, ThemeNav, ThemeRadius } from '@ternarytech-io/gears-ui'


export type SeatKind = 'None' | 'Editor' | 'Builder'
export type ProjectRole = 'Viewer' | 'Editor' | 'Builder' | 'Developer' | 'Owner'
export const projectRoles: ProjectRole[] = ['Viewer', 'Editor', 'Builder', 'Developer', 'Owner']
export type Provider = 'PgSql' | 'MsSql' | 'MySql' | 'MongoDb' | 'LiteDb' | 'SqlLite'

export interface User {
  id: string
  email: string
  name: string
  isAdmin: boolean
  disabled: boolean
  mustChangePassword: boolean
  hasPassword: boolean
  externalLogins: string[]
  seat: SeatKind
}

export interface Project {
  id: string
  name: string
  slug: string
  description: string | null
  rootNamespace: string
  provider: Provider
  role: ProjectRole
  created: string
}

export interface Member { userId: string; email: string; name: string; role: ProjectRole }
export interface DirectoryUser { id: string; email: string; name: string }
export interface ProviderInfo { provider: Provider; navigations: boolean; references: boolean; migrations: boolean; isDefault: boolean }
export interface Token { id: string; name: string; prefix: string; created: string; expires: string | null; lastUsed: string | null }
export interface Device { deviceCode: string; userCode: string; verificationUri: string; verificationUriComplete: string | null; expiresIn: number; interval: number }
export interface Poll { status: 'Pending' | 'SlowDown' | 'Expired' | 'Denied' | 'Approved'; user: User | null }

export interface License {
  state: 'Missing' | 'Invalid' | 'Valid' | 'Warning' | 'Expired'
  readOnly: boolean
  growthBlocked: boolean
  edition: string | null
  organization: string | null
  limits: { maxProjects: number; maxSeats: number; maxViewers: number } | null
  usage: { projects: number; builderSeats: number; editorSeats: number; viewers: number; seats: number }
  offline: boolean
  expires: string | null
  lastCheckIn: string | null
  error: string | null
  mode: 'Platform' | 'Dev'
  instanceName: string | null
  instanceId: string | null
}

// The model designer's document (see ModelDocument.cs). OriginalName marks renames; null = new.
export type PropertyType = 'String' | 'Int' | 'Long' | 'Decimal' | 'Double' | 'Bool' | 'DateTime' | 'Date' | 'Time' | 'Guid'
export const propertyTypes: PropertyType[] = ['String', 'Int', 'Long', 'Decimal', 'Double', 'Bool', 'DateTime', 'Date', 'Time', 'Guid']
export const formats = ['Number', 'Currency', 'Decimal', 'Percent', 'FloatingPoint', 'String', 'Bool', 'Date'] as const
/** What a long text holds: plain text, Markdown (a rich text editor), code or JSON (a code editor). */
export type TextFormat = 'Plain' | 'Markdown' | 'Code' | 'Json'

export interface PropertyModel {
  /** For a file data source's model: the column it reads, by position (`[DbColumn(n)]`), so renaming it keeps the column. */
  column?: number | null
  name: string
  originalName: string | null
  type: PropertyType
  /** A list of values of `type`, stored with the record. */
  array: boolean
  /** Long text, and what it holds; null for short text and other types. */
  textFormat: TextFormat | null
  /** Where it's listed among the model's properties and relations; null lists it last. */
  position: number | null
  nullable: boolean
  required: boolean
  maxLength: number | null
  precision: number | null
  scale: number | null
  default: string | null
  label: string | null
  description: string | null
  format: string | null
  indexed: boolean
  unique: boolean
  storedName: string | null
}
export type InverseKind = 'ToMany' | 'ToOne' | 'SingleSided'
export interface RelationModel {
  name: string
  originalName: string | null
  kind: 'HasOne' | 'HasMany'
  target: string
  inverseProperty: string | null
  inverseRelation: InverseKind | null
  storeAsCollection: boolean
  /** Where it's listed among the model's properties and relations; null lists it last. */
  position: number | null
}
export interface RecordModel {
  name: string
  originalName: string | null
  description: string | null
  storedName: string | null
  /** The record interface it implemented when read; read-only (projects from before categories were removed can have several). */
  interface?: string | null
  /** The external data source it reads from (External Data Sources); null or absent for the Project Database. */
  source?: string | null
  /** For a workbook data source's model: the sheet it reads. */
  sheet?: string | null
  properties: PropertyModel[]
  relations: RelationModel[]
}
/** A project's models; every one implements the project's base interface (`IOnlineShop`), which the server sets. */
/** A list of values properties choose from (Schema > Datasets): a record with Order and Value in the code. */
export interface DatasetModel {
  name: string
  originalName: string | null
  description: string | null
  valueType: PropertyType
  multiple: boolean
  allowNew: boolean
  promoteValues: boolean
  /** How its values are kept in order: as dragged (None), or sorted by the data or display value. */
  sort: DatasetSort
  /** Its values in order; saved with the model and written to the database then. */
  values: DatasetValue[]
}
export type DatasetSort = 'None' | 'ValueAscending' | 'ValueDescending' | 'DisplayAscending' | 'DisplayDescending'
/**
 * A dataset value: its data value as text, and its display value (null or empty for the data
 * value). `originalValue` is the data value when read (null when new), so a change is a rename.
 */
export interface DatasetValue { value: string; display: string | null; originalValue: string | null }
export interface ModelDocument {
  baseCommit: string | null; interface: string | null; models: RecordModel[]; datasets: DatasetModel[]
  /** External data sources: a CSV file has one model among `models` (its `source`), a workbook one per sheet. */
  dataSources: DataSourceModel[]
}
export type DataSourceKind = 'Csv' | 'Xlsx'
/** An external data source: a file the app reads as data, kept with the schema (`.gears/datasources.json`). */
export interface DataSourceModel {
  name: string
  /** Its name when read; null when new. */
  originalName: string | null
  description: string | null
  kind: DataSourceKind
  csv: CsvSettings | null
  /** The file it was made from; each environment uploads its own. */
  fileName: string | null
  /** A CSV file's columns when it was made, in order. */
  columns: string[]
  xlsx?: XlsxSettings | null
  /** A workbook's sheets when it was made, with their columns: each model reads one (its `sheet`). */
  sheets?: DataSourceSheet[]
}
/** How a workbook is read, as the Spreadsheet provider reads it. */
export interface XlsxSettings {
  /** The 1-based header row of sheets without an Excel Table (a table uses its own). */
  headerRow: number
}
export interface DataSourceSheet { name: string; columns: string[] }
/** A workbook's sheet as its data source reads it: a blank header is its column's letter; `rows` as Excel shows them. */
export interface XlsxSheetPreview { name: string; columns: string[]; rows: string[][]; rowCount: number; table: string | null }
export interface XlsxPreview { sheets: XlsxSheetPreview[]; error: string | null }
/** The Csv library's `CsvOptions`, one field each, minus `SkipRow` and `Comparer` (Gears keeps their defaults). */
export interface CsvSettings {
  rowsToSkip: number
  /** One character; empty detects it from the header row. */
  separator: string
  trimData: boolean
  headerMode: 'HeaderPresent' | 'HeaderAbsent'
  validateColumnCount: boolean
  returnEmptyForMissingColumn: boolean
  /** Groups of names for one column, such as Qty and Quantity. */
  aliases: string[][]
  allowNewLineInEnclosedFieldValues: boolean
  allowBackSlashToEscapeQuote: boolean
  allowSingleQuoteToEncloseFieldValues: boolean
  allowEnclosedFieldValues: boolean
  autoRenameHeaders: boolean
  /** The new line multiline values are read with; empty is the server's. */
  newLine: '' | '\r\n' | '\n'
}
/** A CSV file's columns and first rows, as its data source reads them; `error` when it can't be read so. */
export interface CsvPreview { columns: string[]; rows: string[][]; error: string | null }
/** A file's status flags, as the server writes them: "None", or e.g. "Orphaned, Deleted". */
export type FileStatus = string

/** A file in an environment's Project Database file store (without its content). */
export interface StoredFile {
  id: string
  fileName: string
  mimeType: string
  size: number
  status: FileStatus
  uploadedAt: string | null
  /** A Gears user's name, or the id the uploader gave. */
  uploadedBy: string | null
  deletedAt: string | null
  deletedBy: string | null
  tags: string[]
  /** The external data source it's the file of, when it's one. */
  dataSource: string | null
  /** Gears' own metadata (keys starting `gears.`), read-only. */
  system: Record<string, string>
}

/** A secret in an environment's vault, as the Studio lists it: never its value. */
export interface VaultSecret {
  name: string
  description: string | null
  /** Whether it has a value; promotion adds names without one. */
  hasValue: boolean
  updatedAt: string | null
  updatedBy: string | null
}

/** An environment's vault. `available` is false before its database exists. */
export interface VaultListing { available: boolean; message: string | null; secrets: VaultSecret[] }

// ---- Page Builder ----
// The component types (ComponentCatalog on the server) and pages as saved in .gears/pages/.
export type ComponentPlacement = 'Content' | 'Frame' | 'Page'
export type SlotLayout = 'Grid' | 'Stack'
export type PropertyKind = 'Text' | 'Markdown' | 'Number' | 'Boolean' | 'Choice' | 'Size' | 'Color' | 'Icon' | 'Buttons'
export type JsonValue = string | number | boolean | null | JsonValue[] | { [key: string]: JsonValue }
export interface PropertyOption { value: string; label: string; hint: string | null }
export interface PropertyDefinition {
  key: string; label: string; section: string; kind: PropertyKind; default: JsonValue | null
  options: PropertyOption[] | null; units: string[] | null; min: number | null; max: number | null
  maxLength: number | null; bindable: boolean; help: string | null
}
export interface EventDefinition { name: string; label: string; description: string; source: string | null }
export interface MethodParameter { name: string; label: string; kind: PropertyKind; required: boolean }
export interface MethodDefinition { name: string; label: string; description: string; parameters: MethodParameter[] }
export interface SlotDefinition { name: string; label: string; layout: SlotLayout }
export interface ComponentType {
  type: string; label: string; icon: string; group: string; description: string; placement: ComponentPlacement
  namePrefix: string; width: number; height: number
  properties: PropertyDefinition[]; events: EventDefinition[]; methods: MethodDefinition[]; slots: SlotDefinition[]
}
export interface ComponentCatalog { columns: number; rowHeight: number; groups: string[]; sections: string[]; actions: string[]; types: ComponentType[] }
export interface GridLayout { x: number; y: number; w: number; h: number }
export interface ComponentEventHandler {
  id: string; event: string; source?: string | null; action: string
  target?: string | null; method?: string | null; params?: Record<string, JsonValue>
}
export interface PageComponent {
  id: string; type: string; name: string; layout?: GridLayout | null
  props?: Record<string, JsonValue>; slots?: Record<string, PageComponent[]>; events?: ComponentEventHandler[]
}
export interface PageDocument {
  version?: number; name: string; props?: Record<string, JsonValue>
  components?: PageComponent[]; frames?: PageComponent[]; events?: ComponentEventHandler[]
}
export interface FooterButton { id: string; label: string; variant: 'solid' | 'outline' | 'ghost'; color: string }
export interface PageIssue { page: string; path: string; message: string }
export interface PageSet { commit: string | null; pages: PageDocument[]; issues: PageIssue[] }

/** Files and bytes for one kind of file, or one month (`yyyy-MM`). */
export interface FileTotal { label: string; files: number; bytes: number }

/** How much an environment's file store holds. `available` is false before its database exists. */
export interface FileStorageTotals {
  available: boolean
  message: string | null
  files: number
  bytes: number
  dataSourceFiles: number
  dataSourceBytes: number
  orphanedFiles: number
  orphanedBytes: number
  deletedFiles: number
  deletedBytes: number
  byType: FileTotal[]
  byMonth: FileTotal[]
  largest: StoredFile[]
}

/** Whether a file's status has `flag` ("Attached", "Orphaned" or "Deleted"). */
export const hasFileStatus = (file: StoredFile, flag: 'Attached' | 'Orphaned' | 'Deleted') =>
  file.status.split(',').map(s => s.trim()).includes(flag)

/** An environment's file for a data source, in its Project Database file store; `id` is the file's there. */
export interface DataSourceFile { source: string; fileName: string; size: number; uploadedAt: string; id: string }
export interface DataSourceLoadProperty { name: string; type: PropertyType; column: number; required: boolean }
export interface DataSourceLoadProblem { line: number; column: number; property: string; value: string; message: string }
/** A builder's own load of one of a data source's models (a workbook's sheet) into memory on the Gears server. */
export interface DataSourceLoad {
  source: string; model: string; sheet: string | null; fileName: string; fileUploadedAt: string; fileChanged: boolean; take: number | null; rows: number
  complete: boolean; milliseconds: number; bytes: number; loadedAt: string; csv: CsvSettings | null; xlsx: XlsxSettings | null; properties: DataSourceLoadProperty[]
  problemCount: number; problems: DataSourceLoadProblem[]
}
export interface DataSourceLoadRows { columns: string[]; rows: unknown[][]; total: number }
export interface ProjectModel { document: ModelDocument; provider: Provider; navigations: boolean; references: boolean; migrations: boolean; canEdit: boolean }
export interface ModelIssue { path: string; message: string }
export interface ModelChange { risk: 'Safe' | 'Risky' | 'Destructive'; target: string; description: string }
export interface SaveResult { issues: ModelIssue[]; changes: ModelChange[]; needsConfirmation: boolean }
export type BuildStatus = 'Queued' | 'Running' | 'Succeeded' | 'Warning' | 'Failed'
export interface BuildRun { id: string; title: string; status: BuildStatus; commit: string | null; started: string | null; finished: string | null; log: string | null }
export interface Commit { commit: string; author: string; date: string; subject: string }
/** An environment's slug, as addresses name it: `development`, `staging`. */
export type EnvironmentSlug = string
/** A project's environment: up to five, in promote order, Development (order 0) first. */
export interface EnvironmentInfo {
  slug: EnvironmentSlug; name: string; description: string | null; order: number
  configured: boolean; isDefault: boolean; connectionString: string | null; appliedCommit: string | null; appliedAt: string | null
}
export type AppStatus = 'Stopped' | 'Starting' | 'Running' | 'Failed'
/** An environment's app; `address` is the proxy's base path (`/apps/{project}/{environment}/`). */
export interface AppInfo { kind: EnvironmentSlug; status: AppStatus; commit: string | null; started: string | null; message: string | null; wanted: boolean; address: string }
export interface AppLogLine { id: number; time: string; error: boolean; text: string }
export interface MigrationStep { category: string; operation: string; succeeded: boolean; changed: boolean; pending: string[] | null; script: string | null }
export interface PromotionPlan {
  target: EnvironmentSlug
  source: EnvironmentSlug
  commit: string | null
  current: string | null
  commits: Commit[]
  migrations: MigrationStep[] | null
  configured: boolean
  upToDate: boolean
  changesDatabase: boolean
}

// Queries (see Ternary.Data.Query): a neutral query the server translates for the provider.
export type FieldType = 'Key' | 'Text' | 'Integer' | 'Decimal' | 'Double' | 'Boolean' | 'DateTime' | 'Date' | 'Time' | 'Guid'
export type FilterOperator = 'Equals' | 'NotEquals' | 'Contains' | 'NotContains' | 'StartsWith' | 'EndsWith' | 'GreaterThan'
  | 'GreaterThanOrEqual' | 'LessThan' | 'LessThanOrEqual' | 'Between' | 'In' | 'NotIn' | 'IsEmpty' | 'IsNotEmpty'
export interface FilterCondition { kind: 'condition'; field: string; operator: FilterOperator; value?: string | null; values?: string[] | null }
export interface FilterGroup { kind: 'group'; logic: 'And' | 'Or'; children: (FilterGroup | FilterCondition)[] }
export type DateBucket = 'Year' | 'Month' | 'Day'
export type AggregateFunction = 'Count' | 'Sum' | 'Average' | 'Minimum' | 'Maximum'
/** A field to group by; dates by year, month or day. */
export interface QueryGroup { field: string; bucket?: DateBucket | null }
/** A total; `field` null counts rows, `name` null gets "Count" or "Sum of Total". */
export interface QueryAggregate { function: AggregateFunction; field?: string | null; name?: string | null }
export interface QueryModel {
  source: string
  columns: string[]
  /** With groups or aggregates the query summarizes: a row per group, its columns the groups then the totals. */
  groupBy?: QueryGroup[]
  aggregates?: QueryAggregate[]
  filter: FilterGroup | null
  sort: { field: string; descending: boolean }[]
  skip: number
  take: number | null
}
export interface QueryField { name: string; type: FieldType; nullable: boolean; operators: FilterOperator[] }
export interface QuerySource { name: string; fields: QueryField[] }
export interface QuerySchema { provider: Provider; dialect: string; language: string; canWrite: boolean; sources: QuerySource[] }
export interface Translation { dialect: string; text: string; language: string; warnings: string[]; columns: { name: string; type: FieldType }[] }
export interface QueryResult {
  columns: { name: string; type: FieldType | null }[]
  rows: unknown[][]
  total: number | null
  affected: number | null
  truncated: boolean
  milliseconds: number
}

export interface SavedQueryInput { name: string; shared: boolean; mode: 'Builder' | 'Editor'; definition: string }
export interface SavedQuery extends SavedQueryInput { id: string; ownerName: string; mine: boolean; canEdit: boolean; updated: string }

// The view builder's views and pages (see ViewDefinition.cs), stored in .gears/views/{name}.json.
export interface QuerySort { field: string; descending: boolean }
export interface ViewColumn { field: string; label?: string | null }
export interface ViewField { field: string; label?: string | null; readOnly?: boolean }
export interface ViewSection { title?: string | null; columns: number; fields: ViewField[] }
export interface RelatedList { relation: string; view: string }
export interface PageItem { view: string; master?: string | null; link?: string | null }
interface ViewBase { name: string; title?: string | null }
export interface TableView extends ViewBase {
  kind: 'table'; model: string; columns: ViewColumn[]; sort: QuerySort[]; filter: FilterGroup | null; pageSize: number
  form: string | null; detail: string | null; allowCreate: boolean; allowEdit: boolean; allowDelete: boolean
}
export interface FormView extends ViewBase { kind: 'form'; model: string; sections: ViewSection[] }
export interface DetailView extends ViewBase { kind: 'detail'; model: string; sections: ViewSection[]; related: RelatedList[]; form: string | null }
export interface PageView extends ViewBase { kind: 'page'; icon?: string | null; order: number; items: PageItem[] }
export type ModelViewDefinition = TableView | FormView | DetailView
export type ViewDefinition = ModelViewDefinition | PageView
export interface ViewIssue { view: string; path: string; message: string }
export interface ViewSet { commit: string | null; views: ViewDefinition[]; issues: ViewIssue[] }

// The App Builder's settings (see AppBuilderEndpoints.cs), in git beside the pages: whether the
// project has an Application, its theme (look and layout), logo and menu.
export interface AppTheme {
  accent?: string | null; font?: ThemeFont | null; base?: ThemeBase | null; radius?: ThemeRadius | null; density?: ThemeDensity | null
  nav?: ThemeNav | null; navFoldable?: boolean | null; navSticky?: boolean | null; navFloating?: boolean | null; container?: ThemeContainer | null
}
export interface AppMenuItem { name: string; children: AppMenuItem[] }
export interface AppNavigation { menu: AppMenuItem[]; hidden: string[]; access: Record<string, string[]> }
/** `logo`: whether there is one, fetched from `logoUrl`. */
export interface AppBuilderSettings { commit: string | null; hasApplication: boolean; theme: AppTheme; navigation: AppNavigation; logo: boolean }

// What the app runtime renders for an environment (see ViewEndpoints.cs).
export interface RuntimeRelation { name: string; kind: 'HasOne' | 'HasMany'; target: string; inverseProperty: string | null; foreignKey: string | null; inverseKey: string | null }
export interface RuntimeModel { name: string; route: string; display: string; properties: PropertyModel[]; relations: RuntimeRelation[]
  /** When it's a dataset: whether properties hold several of its values, and whether users can add values. */
  dataset?: { multiple: boolean; allowNew: boolean; sort: DatasetSort } | null }
export interface Runtime {
  environment: EnvironmentSlug; commit: string | null; role: ProjectRole; app: AppInfo; builder: AppBuilderSettings | null
  models: RuntimeModel[]; views: ViewDefinition[]; issues: ViewIssue[]; pages?: PageDocument[] | null
}
/** A record as the app's API returns it: camelCase properties, plus id. */
export type AppRecord = Record<string, unknown> & { id: string }
export interface RecordQuery { filter: FilterGroup | null; sort: QuerySort[]; skip: number; take: number }

/** A failed API call: the problem's title and error code. */
export class ApiError extends Error {
  constructor(public status: number, public code: string, message: string, public body?: any) {
    super(message)
  }
}

/** Called when a response means the session is gone or setup is needed; the router installs it. */
export const hooks = { onAuthError: (_e: ApiError) => {} }

// A file (Blob) is sent as the body itself, with its type; anything else as JSON.
async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const file = body instanceof Blob ? body : null
  const response = await fetch(`/api${path}`, {
    method,
    credentials: 'same-origin',
    headers: body === undefined ? {} : { 'Content-Type': file ? file.type || 'application/octet-stream' : 'application/json' },
    body: body === undefined ? undefined : file ?? JSON.stringify(body)
  })
  if (response.status === 204) return undefined as T
  const text = await response.text()
  const data = text ? JSON.parse(text) : undefined
  if (!response.ok) {
    const error = new ApiError(response.status, data?.error ?? 'error', data?.title ?? `Request failed (${response.status}).`, data)
    if (['unauthorized', 'setup_required', 'password_change_required'].includes(error.code)) hooks.onAuthError(error)
    throw error
  }
  return data as T
}

/**
 * A call to an environment's app through the Gears proxy (/apps/{project}/{environment}/…). Its
 * errors are Gears problems (no access, not running) or the app's own `{ detail }`.
 */
async function appRequest<T>(projectId: string, environment: EnvironmentSlug, path: string, method = 'GET', body?: unknown): Promise<T> {
  const response = await fetch(`/apps/${projectId}/${environment.toLowerCase()}/${path}`, {
    method,
    credentials: 'same-origin',
    headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body)
  })
  if (response.status === 204) return undefined as T
  const text = await response.text()
  let data: any
  try { data = text ? JSON.parse(text) : undefined } catch { data = undefined }
  if (!response.ok) {
    const message = response.status === 405 && path.endsWith('/query')
      ? "This app's Ternary.Data is older than the app runtime. A Builder can update it with Update database on the Environment Overview page."
      : data?.title ?? data?.detail ?? `The app answered ${response.status}.`
    const error = new ApiError(response.status, data?.error ?? 'error', message, data)
    if (['unauthorized', 'password_change_required'].includes(error.code)) hooks.onAuthError(error)
    throw error
  }
  return data as T
}

/** The records of one model in an environment's app. */
export const appData = {
  query: (projectId: string, environment: EnvironmentSlug, route: string, query: RecordQuery) =>
    appRequest<{ items: AppRecord[]; total: number }>(projectId, environment, `${route}/query`, 'POST', query),
  fetch: (projectId: string, environment: EnvironmentSlug, route: string, id: string) =>
    appRequest<AppRecord>(projectId, environment, `${route}/${id}`),
  fetchMany: (projectId: string, environment: EnvironmentSlug, route: string, ids: string[]) =>
    ids.length ? appRequest<AppRecord[]>(projectId, environment, `${route}?${ids.map(i => `id=${encodeURIComponent(i)}`).join('&')}`) : Promise.resolve([]),
  insert: (projectId: string, environment: EnvironmentSlug, route: string, record: Record<string, unknown>) =>
    appRequest<AppRecord>(projectId, environment, route, 'POST', record),
  update: (projectId: string, environment: EnvironmentSlug, route: string, id: string, record: Record<string, unknown>) =>
    appRequest<AppRecord>(projectId, environment, `${route}/${id}`, 'PUT', record),
  remove: (projectId: string, environment: EnvironmentSlug, route: string, id: string) =>
    appRequest<void>(projectId, environment, `${route}/${id}`, 'DELETE'),
  /** The records a has-many relation holds, such as a multi-select's values. */
  related: (projectId: string, environment: EnvironmentSlug, route: string, id: string, relation: string) =>
    appRequest<AppRecord[]>(projectId, environment, `${route}/${id}/${relation}`),
  /** The records a has-many relation holds, for several records at once, by key. */
  relatedOfMany: (projectId: string, environment: EnvironmentSlug, route: string, relation: string, ids: string[]) =>
    ids.length ? appRequest<Record<string, AppRecord[]>>(projectId, environment, `${route}/related/${relation}`, 'POST', ids) : Promise.resolve({}),
  /** Replaces the records a has-many relation holds (a many-to-many's join rows). */
  setRelated: (projectId: string, environment: EnvironmentSlug, route: string, id: string, relation: string, ids: string[]) =>
    appRequest<AppRecord[]>(projectId, environment, `${route}/${id}/${relation}`, 'PUT', ids)
}

/** A builder's load of a data source's file. */
const loadPath = (id: string, kind: EnvironmentSlug, source: string) =>
  `/projects/${id}/environments/${kind}/data-source-loads/${encodeURIComponent(source)}`

export const api = {
  setupState: () => request<{ complete: boolean; mode: 'Platform' | 'Dev' }>('GET', '/setup'),
  startActivation: (setupCode: string, instanceName: string) => request<Device>('POST', '/setup/activate', { setupCode, instanceName }),
  completeActivation: (setupCode: string, deviceCode: string) => request<Poll>('POST', '/setup/activate/complete', { setupCode, deviceCode }),
  offlineSetup: (body: { setupCode: string; license: string; instanceName: string; email: string; name: string; password: string }) =>
    request<User>('POST', '/setup/offline', body),

  login: (email: string, password: string) => request<User>('POST', '/auth/login', { email, password }),
  startTernarySignIn: () => request<Device>('POST', '/auth/ternary/start'),
  completeTernarySignIn: (deviceCode: string) => request<Poll>('POST', '/auth/ternary/complete', { deviceCode }),
  logout: () => request<void>('POST', '/auth/logout'),
  me: () => request<User>('GET', '/auth/me'),
  changePassword: (currentPassword: string | null, newPassword: string) => request<void>('POST', '/auth/password', { currentPassword, newPassword }),
  updateMe: (name: string) => request<User>('PATCH', '/auth/me', { name }),

  users: () => request<User[]>('GET', '/users'),
  directory: () => request<DirectoryUser[]>('GET', '/users/directory'),
  createUser: (body: { email: string; name: string; password: string | null; isAdmin: boolean }) => request<User>('POST', '/users', body),
  updateUser: (id: string, body: { name?: string; isAdmin?: boolean; disabled?: boolean }) => request<User>('PATCH', `/users/${id}`, body),
  resetPassword: (id: string) => request<{ temporaryPassword: string }>('POST', `/users/${id}/reset-password`),

  tokens: () => request<Token[]>('GET', '/tokens'),
  createToken: (name: string, expiresInDays: number | null) => request<{ token: string; record: Token }>('POST', '/tokens', { name, expiresInDays }),
  revokeToken: (id: string) => request<void>('DELETE', `/tokens/${id}`),

  projects: () => request<Project[]>('GET', '/projects'),
  providers: () => request<ProviderInfo[]>('GET', '/projects/providers'),
  project: (id: string) => request<Project>('GET', `/projects/${id}`),
  createProject: (body: { name: string; description: string | null; provider: Provider; connectionString: string | null }) => request<Project>('POST', '/projects', body),
  updateProject: (id: string, body: { name?: string; description?: string }) => request<Project>('PATCH', `/projects/${id}`, body),
  deleteProject: (id: string) => request<void>('DELETE', `/projects/${id}`),
  members: (id: string) => request<Member[]>('GET', `/projects/${id}/members`),
  setMember: (id: string, userId: string, role: ProjectRole) => request<Member>('PUT', `/projects/${id}/members/${userId}`, { role }),
  removeMember: (id: string, userId: string) => request<void>('DELETE', `/projects/${id}/members/${userId}`),

  model: (id: string) => request<ProjectModel>('GET', `/projects/${id}/model`),
  previewModel: (id: string, document: ModelDocument) => request<SaveResult>('POST', `/projects/${id}/model/preview`, document),
  saveModel: (id: string, document: ModelDocument, confirmed: boolean, message: string | null) =>
    request<{ run: BuildRun | null; changes: ModelChange[] }>('PUT', `/projects/${id}/model`, { document, confirmed, message }),
  builds: (id: string) => request<BuildRun[]>('GET', `/projects/${id}/builds`),
  build: (id: string, runId: string) => request<BuildRun>('GET', `/projects/${id}/builds/${runId}`),
  commits: (id: string) => request<Commit[]>('GET', `/projects/${id}/commits`),
  environments: (id: string) => request<EnvironmentInfo[]>('GET', `/projects/${id}/environments`),
  environment: (id: string, kind: EnvironmentSlug) => request<EnvironmentInfo>('GET', `/projects/${id}/environments/${kind}`),
  createEnvironment: (id: string, name: string, description: string | null) =>
    request<EnvironmentInfo>('POST', `/projects/${id}/environments`, { name, description }),
  setConnection: (id: string, kind: EnvironmentSlug, connectionString: string | null) =>
    request<EnvironmentInfo>('PUT', `/projects/${id}/environments/${kind}`, { connectionString }),
  promotion: (id: string, kind: EnvironmentSlug) => request<PromotionPlan>('GET', `/projects/${id}/environments/${kind}/promotion`),
  previewPromotion: (id: string, kind: EnvironmentSlug) => request<{ run: BuildRun }>('POST', `/projects/${id}/environments/${kind}/promotion/preview`),
  promote: (id: string, kind: EnvironmentSlug, commit: string, confirmed: boolean) =>
    request<{ run: BuildRun }>('POST', `/projects/${id}/environments/${kind}/promotion`, { commit, confirmed }),
  /** Reads `text` (a CSV file, or its start when `truncated`) as a data source with `csv` would. */
  previewCsv: (id: string, text: string, truncated: boolean, csv: CsvSettings) =>
    request<CsvPreview>('POST', `/projects/${id}/data-sources/preview`, { text, truncated, csv }),
  /** Reads a workbook's sheets as a data source with `xlsx` would. */
  previewXlsx: (id: string, file: File, xlsx: XlsxSettings) =>
    request<XlsxPreview>('POST', `/projects/${id}/data-sources/preview-xlsx?headerRow=${xlsx.headerRow}`, file),
  /** An environment's files: the deleted ones (kept until they're purged) with `deleted`. */
  files: (id: string, kind: EnvironmentSlug, deleted = false) =>
    request<StoredFile[]>('GET', `/projects/${id}/environments/${kind}/files${deleted ? '?deleted=true' : ''}`),
  fileTotals: (id: string, kind: EnvironmentSlug) =>
    request<FileStorageTotals>('GET', `/projects/${id}/environments/${kind}/files/totals`),
  fileTags: (id: string, kind: EnvironmentSlug) =>
    request<string[]>('GET', `/projects/${id}/environments/${kind}/files/tags`),
  uploadFile: (id: string, kind: EnvironmentSlug, file: File, tags: string[]) =>
    request<StoredFile>('POST', `/projects/${id}/environments/${kind}/files?fileName=${encodeURIComponent(file.name)}${tags.length ? `&tags=${encodeURIComponent(tags.join(','))}` : ''}`, file),
  /** Where a file's content downloads from (a link, so the browser saves it). */
  fileContentUrl: (id: string, kind: EnvironmentSlug, file: string) =>
    `/api/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}/content`,
  /** Deletes a file: hidden, and kept until it's purged. */
  deleteFile: (id: string, kind: EnvironmentSlug, file: string) =>
    request<StoredFile>('DELETE', `/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}`),
  restoreFile: (id: string, kind: EnvironmentSlug, file: string) =>
    request<StoredFile>('POST', `/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}/restore`),
  /** Removes a deleted file for good. */
  purgeFile: (id: string, kind: EnvironmentSlug, file: string) =>
    request<void>('POST', `/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}/purge`),
  setFileTags: (id: string, kind: EnvironmentSlug, file: string, tags: string[]) =>
    request<StoredFile>('PUT', `/projects/${id}/environments/${kind}/files/${encodeURIComponent(file)}/tags`, { tags }),
  /** An environment's vault: the secrets' names, never their values. */
  vault: (id: string, kind: EnvironmentSlug) =>
    request<VaultListing>('GET', `/projects/${id}/environments/${kind}/vault`),
  /** Adds or changes a secret: `value` undefined keeps its value, an empty one clears it. Builders and up. */
  setSecret: (id: string, kind: EnvironmentSlug, name: string, description: string | null, value?: string) =>
    request<VaultSecret>('PUT', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}`, { description, value: value ?? null }),
  /** A secret's value. Builders and up. */
  revealSecret: (id: string, kind: EnvironmentSlug, name: string) =>
    request<{ name: string; value: string | null }>('GET', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}/value`),
  deleteSecret: (id: string, kind: EnvironmentSlug, name: string) =>
    request<void>('DELETE', `/projects/${id}/environments/${kind}/vault/${encodeURIComponent(name)}`),
  componentCatalog: () => request<ComponentCatalog>('GET', '/page-builder/components'),
  pages: (id: string, environment?: EnvironmentSlug) =>
    request<PageSet>('GET', `/projects/${id}/pages${environment ? `?environment=${environment}` : ''}`),
  page: (id: string, name: string) =>
    request<{ commit: string; page: PageDocument }>('GET', `/projects/${id}/pages/${encodeURIComponent(name)}`),
  // A new page without originalName; otherwise that one, renamed when page.name differs.
  savePage: (id: string, page: PageDocument, originalName?: string) =>
    request<PageSet>('PUT', `/projects/${id}/pages/${encodeURIComponent(originalName ?? page.name)}`, { page, originalName: originalName ?? null }),
  deletePage: (id: string, name: string) =>
    request<PageSet>('DELETE', `/projects/${id}/pages/${encodeURIComponent(name)}`),
  dataSourceFiles: (id: string, kind: EnvironmentSlug) =>
    request<DataSourceFile[]>('GET', `/projects/${id}/environments/${kind}/data-source-files`),
  /** Uploads a data source's file straight into an environment's file store; the file it replaces is deleted (kept until it's purged). `run` is always null now. */
  uploadDataSourceFile: (id: string, kind: EnvironmentSlug, source: string, file: File) =>
    request<{ file: DataSourceFile; run: BuildRun | null }>('PUT',
      `/projects/${id}/environments/${kind}/data-source-files/${encodeURIComponent(source)}?fileName=${encodeURIComponent(file.name)}`, file),
  dataSourceLoads: (id: string, kind: EnvironmentSlug) =>
    request<DataSourceLoad[]>('GET', `/projects/${id}/environments/${kind}/data-source-loads`),
  /** Loads the environment's file for `source` into memory, typed by its `models` (the draft's, saved or not); `take` rows (of each sheet), or all. */
  loadDataSource: (id: string, kind: EnvironmentSlug, source: DataSourceModel, models: RecordModel[], take: number | null) =>
    request<DataSourceLoad[]>('POST', `/projects/${id}/environments/${kind}/data-source-loads`, { source, models, take }),
  dataSourceLoadRows: (id: string, kind: EnvironmentSlug, source: string, model: string, skip: number, take: number) =>
    request<DataSourceLoadRows>('GET', `${loadPath(id, kind, source)}/rows?model=${encodeURIComponent(model)}&skip=${skip}&take=${take}`),
  /** A model's load as a query source: the model and its fields. */
  dataSourceSchema: (id: string, kind: EnvironmentSlug, source: string, model: string) =>
    request<QuerySource>('GET', `${loadPath(id, kind, source)}/schema?model=${encodeURIComponent(model)}`),
  /** Runs a builder query on the caller's load of `source`'s model (the query's source), in memory. */
  queryDataSource: (id: string, kind: EnvironmentSlug, source: string, query: QueryModel) =>
    request<QueryResult>('POST', `${loadPath(id, kind, source)}/query?model=${encodeURIComponent(query.source)}`, query),
  unloadDataSource: (id: string, kind: EnvironmentSlug, source: string) =>
    request<void>('DELETE', `/projects/${id}/environments/${kind}/data-source-loads/${encodeURIComponent(source)}`),
  recreateDatabase: (id: string, kind: EnvironmentSlug) =>
    request<{ run: BuildRun }>('POST', `/projects/${id}/environments/${kind}/database/recreate`, { confirmed: true }),
  updateDevelopment: (id: string) => request<{ run: BuildRun }>('POST', `/projects/${id}/environments/development/update`),
  app: (id: string, kind: EnvironmentSlug) => request<AppInfo>('GET', `/projects/${id}/environments/${kind}/app`),
  startApp: (id: string, kind: EnvironmentSlug) => request<{ run: BuildRun }>('POST', `/projects/${id}/environments/${kind}/app/start`),
  stopApp: (id: string, kind: EnvironmentSlug) => request<AppInfo>('POST', `/projects/${id}/environments/${kind}/app/stop`),
  appLogs: (id: string, kind: EnvironmentSlug, after: number) =>
    request<{ lines: AppLogLine[] }>('GET', `/projects/${id}/environments/${kind}/app/logs?after=${after}`),

  querySchema: (id: string, environment: EnvironmentSlug) => request<QuerySchema>('GET', `/projects/${id}/query/schema?environment=${environment}`),
  translateQuery: (id: string, environment: EnvironmentSlug, query: QueryModel) =>
    request<Translation>('POST', `/projects/${id}/query/translate?environment=${environment}`, query),
  runQuery: (id: string, environment: EnvironmentSlug, query: QueryModel) =>
    request<{ query: Translation; result: QueryResult }>('POST', `/projects/${id}/query/run?environment=${environment}`, query),
  rawQuery: (id: string, environment: EnvironmentSlug, text: string, allowWrites: boolean) =>
    request<QueryResult>('POST', `/projects/${id}/query/raw`, { text, allowWrites, environment }),
  views: (id: string) => request<ViewSet>('GET', `/projects/${id}/views`),
  saveView: (id: string, view: ViewDefinition, originalName: string | null) =>
    request<ViewSet>('PUT', `/projects/${id}/views/${encodeURIComponent(originalName ?? view.name)}`, { view, originalName }),
  deleteView: (id: string, name: string) => request<ViewSet>('DELETE', `/projects/${id}/views/${encodeURIComponent(name)}`),

  appBuilder: (id: string) => request<AppBuilderSettings>('GET', `/projects/${id}/app-builder`),
  setApplication: (id: string, hasApplication: boolean) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/application`, { hasApplication }),
  saveTheme: (id: string, theme: AppTheme) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/theme`, theme),
  saveNavigation: (id: string, navigation: AppNavigation) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/navigation`, navigation),
  saveLogo: (id: string, image: Blob) => request<AppBuilderSettings>('PUT', `/projects/${id}/app-builder/logo`, image),
  removeLogo: (id: string) => request<AppBuilderSettings>('DELETE', `/projects/${id}/app-builder/logo`),
  /** The logo's address: Development's, or another environment's; `version` (the commit) refreshes it. */
  logoUrl: (id: string, version?: string | null, environment?: EnvironmentSlug) =>
    `/api/projects/${id}/app-builder/logo?${new URLSearchParams({ ...(environment ? { environment } : {}), ...(version ? { v: version } : {}) })}`,
  addDefaultViews: (id: string, model: string) => request<ViewSet>('POST', `/projects/${id}/views/defaults`, { model }),
  runtime: (id: string, kind: EnvironmentSlug) => request<Runtime>('GET', `/projects/${id}/environments/${kind}/runtime`),
  code: (id: string) => request<{ path: string; content: string }[]>('GET', `/projects/${id}/code`),
  savedQueries: (id: string) => request<SavedQuery[]>('GET', `/projects/${id}/queries`),
  createQuery: (id: string, query: SavedQueryInput) => request<SavedQuery>('POST', `/projects/${id}/queries`, query),
  updateQuery: (id: string, queryId: string, query: SavedQueryInput) => request<SavedQuery>('PUT', `/projects/${id}/queries/${queryId}`, query),
  deleteQuery: (id: string, queryId: string) => request<void>('DELETE', `/projects/${id}/queries/${queryId}`),

  license: () => request<License>('GET', '/license'),
  refreshLicense: () => request<License>('POST', '/license/refresh'),
  uploadLicense: (license: string) => request<License>('POST', '/license/file', { license })
}

/** Polls a device sign-in until it's approved, fails, or `cancelled()` says stop. */
export async function pollDevice(device: Device, poll: () => Promise<Poll>, cancelled: () => boolean): Promise<Poll> {
  let interval = Math.max(device.interval, 1)
  for (;;) {
    if (cancelled()) return { status: 'Expired', user: null }
    const result = await poll()
    if (result.status === 'Approved' || result.status === 'Expired' || result.status === 'Denied') return result
    if (result.status === 'SlowDown') interval += 5
    await new Promise(resolve => setTimeout(resolve, interval * 1000))
  }
}

export function formatDate(value: string | null): string {
  // Dates without a zone (the server's UTC timestamps) are UTC; git's carry an offset such as -05:00.
  return value ? new Date(/(Z|[+-]\d\d:?\d\d)$/i.test(value) ? value : value + 'Z').toLocaleString() : '—'
}

/** The message of a failed call, or `fallback` for anything that isn't an API error. */
export function errorText(error: unknown, fallback: string): string {
  return error instanceof ApiError ? error.message : fallback
}

/** The badge color of a build status. */
export const buildColor = {
  Queued: 'neutral', Running: 'primary', Succeeded: 'success', Warning: 'warning', Failed: 'error'
} as const satisfies Record<BuildStatus, string>
