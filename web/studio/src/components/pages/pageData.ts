// Data components (tables, charts, cards, image grids), as the builder and the app share them
// (PageDataService.cs on the server). The page has data items: a Model item (a model's rows), a
// Record item (one record) or a Query item (a shared saved query's rows); a child item follows a
// relation of its parent Record item. A component's binding names an item, with rows per page and
// its own filters, sort and transformer. Pages of rows come from an environment's data: in the app,
// the saved page's item by name; on the builder's canvas, the unsaved item itself. The schema (what
// can be bound) is loaded once per Page Builder and provided to the inspector and the canvas; the
// data items are provided by the builder and by the app's page.
import { computed, inject, ref, type ComputedRef, type InjectionKey, type Ref } from 'vue'
import {
  api, kindOf, type DataBinding, type DataColumn, type DataFilter, type DataItem, type DataItemKind, type EnvironmentSlug, type FieldType,
  type ContainerFilter, type FilterCondition, type FilterGroup, type FilterOperator, type JsonValue, type PageComponent, type PageDataField, type PageDataRequest,
  type PageDataResult, type PageDataSchema, type QuerySort
} from '../../api'
import { transforms, type Transformer } from './transforms'

/** Rows per page a table offers; 0 is no pages. */
export const pageSizes = [10, 25, 50, 100, 250, 0]
/** The most rows one request returns (QueryRunner.MaxRows). */
export const maxRequestRows = 1000
/** The most filters a component has (PageRules.MaxFilters). */
export const maxFilters = 10
/** A filter's expression's value, asked of `valueOf` as $expr:{component}:{expression}: worked out where the component is. */
export const EXPR_VALUE = '$expr'
export const expressionKey = (component: string | null, expression: string) => `${EXPR_VALUE}:${component ?? ''}:${expression}`
/** The value a Record item's Record id is sent as (PageDataService.RecordValue). */
export const RECORD_VALUE = '$record'
/** The value a child item's parent's record is sent as (PageDataService.ParentValue). */
export const PARENT_VALUE = '$parent'

// ---- The data items a component can read ----

/**
 * What the builder or the app's page provides: the page's data items, and the saved page's name
 * (null on the builder's canvas, which sends the items themselves). The app's page also counts each
 * item's refreshes (`version`: its readers load again when it changes), is told when a component
 * starts and finishes reading items (`reading`), for their state and events, and works out what an
 * item's reads send (`itemValues`: a child's parent's record).
 */
export interface DataRoot {
  items: ComputedRef<DataItem[]>; page: ComputedRef<string | null>
  /** In a module placed on a page: the module's name (its items are read by it). */
  module?: ComputedRef<string | null>
  /** In a module placed on a page: where (its data inputs read as the page items the placing component gives them). */
  placement?: ComputedRef<{ page: string; component: string } | null>
  /** Runs a component's transformer on what it read (the app's sandbox, or the builder's). */
  transform?: Transformer
  version?: (id: string) => number
  reading?: (items: DataItem[], reader: string) => (error?: string) => void
  itemValues?: (item: DataItem) => Record<string, JsonValue>
}
const finished = () => undefined
export const dataScopeKey: InjectionKey<DataRoot> = Symbol('data-scope')
const noRoot: DataRoot = { items: computed(() => []), page: computed(() => null) }

/** A container's filter, with the container's name (its expression is worked out there). */
export interface SharedFilter { owner: string; filter: ContainerFilter }
/** The filters of the containers a component is in, outermost first. */
export const containerFiltersKey: InjectionKey<ComputedRef<SharedFilter[]>> = Symbol('container-filters')
const noFilters = computed<SharedFilter[]>(() => [])
/** A container's filters property, as a list (each naming its model and field). */
export function containerFiltersOf(value: JsonValue | undefined): ContainerFilter[] {
  return Array.isArray(value)
    ? value.flatMap(f => (f && typeof f === 'object' && !Array.isArray(f) && typeof f.model === 'string' && f.model && typeof f.field === 'string' && f.field
      ? [f as unknown as ContainerFilter] : []))
    : []
}

/** The page's data items, the saved page's name, and the component's name (the server checks it reads the item). */
export interface DataScope {
  items: ComputedRef<DataItem[]>; page: ComputedRef<string | null>; component: ComputedRef<string | null>
  module?: ComputedRef<string | null>
  placement?: ComputedRef<{ page: string; component: string } | null>
  transform?: Transformer
  /** How many times an item has been refreshed. */
  version: (id: string) => number
  /** Says a component started reading its bindings' items; call what it returns when it's done (with the error, if it failed). */
  reading: (bindings: BoundData[], reader: string) => (error?: string) => void
  /** What an item's reads send, worked out by the page. */
  itemValues: (item: DataItem) => Record<string, JsonValue>
  /** The filters of the containers it's in. */
  shared: ComputedRef<SharedFilter[]>
}
export function useDataScope(component?: () => PageComponent | null | undefined): DataScope {
  const root = inject(dataScopeKey, noRoot)
  const shared = inject(containerFiltersKey, noFilters)
  return {
    shared,
    items: root.items,
    page: root.page,
    module: root.module,
    placement: root.placement,
    transform: root.transform,
    component: computed(() => component?.()?.name ?? null),
    version: id => root.version?.(id) ?? 0,
    reading: (bindings, reader) => {
      const items = bindings.map(b => b.dataItem).filter((i): i is DataItem => !!i)
      return items.length && root.reading ? root.reading(items, reader) : finished
    },
    itemValues: item => root.itemValues?.(item) ?? {}
  }
}
const noScope: DataScope = {
  items: computed(() => []), page: computed(() => null), component: computed(() => null), version: () => 0, reading: () => finished, itemValues: () => ({}),
  shared: noFilters
}

/** A filter as it's saved, or null when it names no field. */
function filterIn(value: JsonValue | undefined): DataFilter | null {
  const f = value && typeof value === 'object' && !Array.isArray(value) ? value as unknown as DataFilter : null
  return f && typeof f.field === 'string' && f.field ? f : null
}

/** A component's binding read from its data property, with every setting filled in. */
export function ownBindingOf(value: JsonValue | undefined): DataBinding {
  const v = value && typeof value === 'object' && !Array.isArray(value) ? value as Record<string, JsonValue> : {}
  const sort = v.sort && typeof v.sort === 'object' && !Array.isArray(v.sort) ? v.sort as unknown as { field: string; descending?: boolean } : null
  return {
    item: typeof v.item === 'string' && v.item ? v.item : null,
    pageSize: typeof v.pageSize === 'number' && pageSizes.includes(v.pageSize) ? v.pageSize : 25,
    filters: Array.isArray(v.filters) ? v.filters.map(filterIn).filter((f): f is DataFilter => !!f) : [],
    sort: sort?.field ? { field: sort.field, descending: sort.descending === true } : null,
    transform: typeof v.transform === 'string' && v.transform.trim() ? v.transform : null
  }
}

/**
 * A component's binding with its data item: what the item reads (`source`, `model`, `query`), how
 * the server finds it (`read`), and what the page works out for its reads (`values`).
 */
export interface BoundData extends DataBinding {
  dataItem: DataItem | null
  kind: DataItemKind | null
  /** A child item's parent. */
  parent: DataItem | null
  /** The component reading it, by name. */
  component: string | null
  source: string | null; model: string | null; query: string | null
  read: { page: string; item: string; component: string | null; module?: string | null; placement?: { page: string; component: string } | null } | { definition: DataItem; parentDefinition?: DataItem | null } | null
  values: Record<string, JsonValue>
  /** How many times its item has been refreshed: its readers load again (keeping their page) when it changes. */
  version: number
  /** What runs its transformer. */
  transformer?: Transformer
  /** The filters of the containers it's in that are on its Model item's model: added to its own. */
  shared: SharedFilter[]
}

/** A component's binding and the data item it names, from `scope`. */
export function bindingOf(value: JsonValue | undefined, scope: DataScope = noScope): BoundData {
  const own = ownBindingOf(value)
  const item = own.item ? scope.items.value.find(i => i.name === own.item) ?? null : null
  const parent = item?.parent ? scope.items.value.find(i => i.id === item.parent) ?? null : null
  const page = scope.page.value
  const component = scope.component.value
  return {
    ...own, dataItem: item, kind: item ? kindOf(item) : null, parent, component,
    source: item?.source ?? null, model: item && kindOf(item) !== 'query' ? item.model : null, query: item && kindOf(item) === 'query' ? item.query || null : null,
    read: !item ? null : page
      ? { page, item: item.name, component, module: scope.module?.value ?? null, ...(item.input ? { placement: scope.placement?.value ?? null } : {}) }
      : { definition: item, parentDefinition: parent },
    values: item ? scope.itemValues(item) : {},
    version: item ? scope.version(item.id) : 0,
    shared: item && kindOf(item) === 'model' && item.model
      ? scope.shared.value.filter(s => s.filter.model === item.model && (s.filter.source ?? null) === (item.source ?? null))
      : [],
    ...(scope.transform ? { transformer: scope.transform } : {})
  }
}

/** Whether it reads something: its data item names a model or a query. */
export const isBound = (binding: BoundData) => !!(binding.model || binding.query)

/** What the server needs to find a binding's data item, and what the page worked out for it. */
export function readOf(binding: BoundData): Pick<PageDataRequest, 'page' | 'item' | 'component' | 'definition' | 'parentDefinition' | 'values' | 'module' | 'placement'> {
  const read = binding.read
  if (!read) return {}
  return 'definition' in read
    ? { definition: read.definition, ...(read.parentDefinition ? { parentDefinition: read.parentDefinition } : {}), values: binding.values }
    : { page: read.page, item: read.item, component: read.component, values: binding.values, ...(read.module ? { module: read.module } : {}), ...(read.placement ? { placement: read.placement } : {}) }
}

/** What a reload follows: the binding without what the page works out (which follows `filterKey`, waiting while it's typed). */
export const bindingKey = (binding: BoundData) => JSON.stringify({ ...binding, values: undefined, version: undefined, parent: undefined })
/** A filter and what the page works out for the item, as one key to wait on. */
export const filterKey = (filter: FilterGroup | null, binding: BoundData) => JSON.stringify([filter, binding.values])

/** What a module's data input takes, or a page item is, for giving one to the other: a Record of Customer, Customer rows. */
export const inputLabel = (item: DataItem) =>
  (kindOf(item) === 'record' ? `a Record of ${item.model ?? '?'}` : kindOf(item) === 'query' ? 'a saved query\'s rows' : `${item.model ?? '?'} rows`)
  + (item.source ? ` from ${item.source}` : '')

/** How the Page Builder names and shows each kind of data item. */
export const kindLabels: Record<DataItemKind, string> = { model: 'Model', record: 'Record', query: 'Query' }
export const kindIcons: Record<DataItemKind, string> = { model: 'database', record: 'file-text', query: 'list-search' }

/** Data items in order, each child under its parent, with how deep it is (a child whose parent is gone shows at the top). */
export function itemTree(items: DataItem[]): { item: DataItem; depth: number }[] {
  const ids = new Set(items.map(i => i.id))
  const out: { item: DataItem; depth: number }[] = []
  const seen = new Set<string>()
  const walk = (item: DataItem, depth: number) => {
    if (seen.has(item.id)) return
    seen.add(item.id)
    out.push({ item, depth })
    for (const child of items) if (child.parent === item.id) walk(child, depth + 1)
  }
  for (const item of items) if (!item.parent || !ids.has(item.parent)) walk(item, 0)
  // Children in a circle (which the rules refuse) still show.
  for (const item of items) walk(item, 0)
  return out
}

/** The kinds of data item a component takes: a form a Record item, the others a Model or Query item. */
export const kindsFor = (type: string): DataItemKind[] => (type === 'form' ? ['record'] : ['model', 'query'])

/** A name for a new data item, from what it reads: Ticket → tickets, then tickets2; a Record item's → ticket. */
export function itemNameFor(model: string | null, taken: Set<string>, kind?: DataItemKind | null): string {
  const base = model ? model[0]!.toLowerCase() + model.slice(1).replace(/[^A-Za-z0-9_]/g, '') : 'data'
  const plural = kind === 'record' || /s$/.test(base) || base === 'data' ? base : /y$/.test(base) && !/[aeiou]y$/.test(base) ? `${base.slice(0, -1)}ies` : `${base}s`
  for (let n = 1; ; n++) {
    const name = n === 1 && plural !== 'data' ? plural : `${plural}${n}`
    if (!taken.has(name.toLowerCase())) return name
  }
}

/** A table's columns setting, as a list. */
export function columnsOf(value: JsonValue | undefined): DataColumn[] {
  return Array.isArray(value)
    ? value.flatMap(c => (c && typeof c === 'object' && !Array.isArray(c) && typeof c.field === 'string' && c.field ? [c as unknown as DataColumn] : []))
    : []
}

/** A field's name as a heading: CreatedAt → Created at, customer_id → Customer id; a relation's key (`type` Key) by its relation: SupplierId → Supplier. */
export function labelOf(field: string, type?: FieldType | null) {
  if (type === 'Key' && field !== 'Id' && /[a-z0-9]Id$/.test(field)) field = field.slice(0, -2)
  const words = field.replace(/[_-]+/g, ' ').replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/([A-Z]+)([A-Z][a-z])/g, '$1 $2').trim()
  return words ? words[0]!.toUpperCase() + words.slice(1).toLowerCase() : field
}

/** A column as it's shown: its field, heading, type, whether its field is gone from the model, and its settings. */
export interface ShownColumn { field: string; label: string; type: FieldType | null; missing: boolean; settings: DataColumn }

/**
 * The columns shown, in order: the listed ones that aren't hidden (marked missing when their field
 * is gone), then every field not listed, apart from keys (Id and relations' keys).
 */
export function shownColumns(fields: { name: string; type: FieldType | null; included?: boolean }[], columns: DataColumn[]): ShownColumn[] {
  const byName = new Map(fields.map(f => [f.name, f]))
  const listed = new Set(columns.map(c => c.field))
  return [
    ...columns.filter(c => !c.hidden).map(c => ({
      field: c.field, label: c.label || labelOf(c.field, byName.get(c.field)?.type), type: byName.get(c.field)?.type ?? null, missing: !byName.has(c.field), settings: c
    })),
    // Keys and included relations' records only when they're chosen.
    ...fields.filter(f => !listed.has(f.name) && f.type !== 'Key' && !f.included)
      .map(f => ({ field: f.name, label: labelOf(f.name), type: f.type, missing: false, settings: { field: f.name } }))
  ]
}

/** Comparisons that take no value, two (Between), or a list. */
export const noValue = (operator: FilterOperator) => operator === 'IsEmpty' || operator === 'IsNotEmpty'
export const twoValues = (operator: FilterOperator) => operator === 'Between'
export const listValues = (operator: FilterOperator) => operator === 'In' || operator === 'NotIn'

export const operatorLabels: Record<FilterOperator, string> = {
  Equals: 'is', NotEquals: 'is not', Contains: 'contains', NotContains: "doesn't contain", StartsWith: 'starts with', EndsWith: 'ends with',
  GreaterThan: 'is greater than', GreaterThanOrEqual: 'is at least', LessThan: 'is less than', LessThanOrEqual: 'is at most', Between: 'is between',
  In: 'is one of', NotIn: 'is none of', IsEmpty: 'is empty', IsNotEmpty: 'is not empty'
}

/** A value as the server reads it (invariant text); null when it's empty. */
function asText(value: JsonValue | undefined): string | null {
  if (value === null || value === undefined) return null
  if (typeof value === 'string') return value.trim() ? value : null
  if (typeof value === 'number' || typeof value === 'boolean') return String(value)
  return null
}

/** A condition no row meets: the field empty and not (as the server's for a Record item with no id). */
const nothing = (field: string): FilterGroup => ({
  kind: 'group', logic: 'And',
  children: [{ kind: 'condition', field, operator: 'IsEmpty' }, { kind: 'condition', field, operator: 'IsNotEmpty' }]
})

/**
 * One filter as conditions: its fixed value (or values), or the value it takes from a component or
 * an expression. While that's empty, its When empty says: skip it (null), match no row, or match
 * rows whose field is empty.
 */
function conditionOf(filter: DataFilter, given: JsonValue | undefined, taking: boolean): FilterCondition | FilterGroup | null {
  const condition = { kind: 'condition' as const, field: filter.field, operator: filter.operator }
  if (noValue(filter.operator)) return condition
  if (taking) {
    const list = Array.isArray(given) ? given.map(asText).filter((v): v is string => v !== null) : null
    const one = list ? list[0] ?? null : asText(given)
    const empty = list ? !list.length || (twoValues(filter.operator) && list.length !== 2) : one === null
    if (empty)
      return filter.whenEmpty === 'None' ? nothing(filter.field) : filter.whenEmpty === 'Empty' ? { kind: 'condition', field: filter.field, operator: 'IsEmpty' } : null
    if (twoValues(filter.operator) || listValues(filter.operator)) return { ...condition, values: list ?? [one!] }
    return { ...condition, value: one! }
  }
  if (twoValues(filter.operator) || listValues(filter.operator)) {
    const values = (filter.values ?? []).filter(v => v !== '')
    return values.length ? { ...condition, values } : null
  }
  return { ...condition, value: filter.value ?? '' }
}

/**
 * The binding's filters as the server takes them, all of which hold; null for none. `valueOf`
 * reads a component's value by name, and an expression's where the component is (expressionKey).
 */
export function filterOf(binding: Pick<BoundData, 'filters' | 'component'> & { shared?: SharedFilter[] }, valueOf?: (name: string) => JsonValue | undefined): FilterGroup | null {
  // Its containers' filters (an expression worked out where its container is), then its own.
  const all = [...(binding.shared ?? []).map(s => ({ f: s.filter as DataFilter, at: s.owner })), ...binding.filters.map(f => ({ f, at: binding.component }))]
  const children = all.flatMap(({ f, at }) => {
    const taking = !!(f.component || f.expression)
    const given = !valueOf ? undefined : f.component ? valueOf(f.component) : f.expression ? valueOf(expressionKey(at, f.expression)) : undefined
    const c = conditionOf(f, given, taking)
    return c ? [c] : []
  })
  return children.length ? { kind: 'group', logic: 'And', children } : null
}

/** The order: a heading the user sorted by, else the component's sort (none: the model's natural order, or a query's own). */
export function sortOf(binding: BoundData, chosen: { field: string; descending: boolean } | null): QuerySort[] {
  if (chosen) return [chosen]
  return binding.sort ? [binding.sort] : []
}

/** What a binding reads for `request`, through its transformer when it has one. */
export async function readRows(projectId: string, environment: EnvironmentSlug, binding: BoundData, request: PageDataRequest): Promise<PageDataResult> {
  const result = await api.pageData(projectId, environment, request)
  return binding.transformer && transforms(binding.transform) ? binding.transformer({ name: binding.component ?? 'data', script: binding.transform! }, result) : result
}

/** A page of rows for a binding; `related` names the relation keys' records in those columns. */
export function loadPage(projectId: string, environment: EnvironmentSlug, binding: BoundData, filter: FilterGroup | null, sort: QuerySort[],
  skip: number, take: number, related: string[] = []): Promise<PageDataResult> {
  return readRows(projectId, environment, binding, {
    ...readOf(binding), filter, sort, skip, take: Math.min(take, maxRequestRows),
    ...(related.length ? { related } : {})
  })
}

/** Up to `limit` rows (the environment's result limit), in requests of at most 1,000. */
export async function loadUpTo(projectId: string, environment: EnvironmentSlug, binding: BoundData, filter: FilterGroup | null, sort: QuerySort[],
  limit: number, related: string[] = []): Promise<PageDataResult> {
  const first = await loadPage(projectId, environment, binding, filter, sort, 0, Math.min(limit, maxRequestRows), related)
  const rows = [...first.rows]
  const names: Record<string, Record<string, string | null>> = { ...(first.related ?? {}) }
  const total = first.total ?? rows.length
  while (rows.length < Math.min(limit, total)) {
    const next = await loadPage(projectId, environment, binding, filter, sort, rows.length, Math.min(limit - rows.length, maxRequestRows), related)
    if (!next.rows.length) break
    rows.push(...next.rows)
    for (const [column, keys] of Object.entries(next.related ?? {})) names[column] = { ...names[column], ...keys }
  }
  return { columns: first.columns, rows, total: first.total, related: names }
}

/** Rows as objects by column name. */
export function rowObjects(result: PageDataResult): Record<string, unknown>[] {
  return result.rows.map((row, index) => {
    const record: Record<string, unknown> = { __row: index }
    result.columns.forEach((c, i) => { record[c.name] = row[i] })
    return record
  })
}

// ---- The builder's schema ----

export interface PageDataContext {
  projectId: string
  schema: Ref<PageDataSchema | null>
  error: Ref<string>
  reload: () => Promise<void>
}
export const pageDataKey: InjectionKey<PageDataContext> = Symbol('page-data')

/** Loads what tables can be bound to, for the builder. */
export function createPageData(projectId: string): PageDataContext {
  const schema = ref<PageDataSchema | null>(null)
  const error = ref('')
  async function reload() {
    try {
      schema.value = await api.pageDataSchema(projectId)
      error.value = ''
    } catch (e) {
      error.value = e instanceof Error ? e.message : 'The data sources could not be loaded.'
    }
  }
  void reload()
  return { projectId, schema, error, reload }
}

const projectSchemas = new Map<string, Promise<PageDataSchema | null>>()
/** What data components can be bound to in a project, read once (null when it can't be): for record()'s completion outside the Page Builder. */
export function projectSchema(projectId: string): Promise<PageDataSchema | null> {
  if (!projectSchemas.has(projectId)) projectSchemas.set(projectId, api.pageDataSchema(projectId).catch(() => {
    projectSchemas.delete(projectId)
    return null
  }))
  return projectSchemas.get(projectId)!
}

export function usePageData(): PageDataContext | null {
  return inject(pageDataKey, null)
}

/**
 * Whether forms and Editable tables can save what a data item reads: a model of the Project
 * Database, or of a database on a read-write connection. Saved queries and files are read-only.
 */
export function savesTo(schema: PageDataSchema | null, item: Pick<BoundData, 'source' | 'query'>): boolean {
  if (item.query) return false
  if (!item.source) return true
  return !!schema?.sources.find(s => s.name === item.source)?.writable
}

/**
 * The fields a binding (or a data item) offers: its model's, or its query's columns (all its
 * model's when it names none); a joined query's are its own, the joined ones named by their join.
 */
export function fieldsFor(schema: PageDataSchema | null, binding: Pick<BoundData, 'source' | 'model' | 'query'>): PageDataField[] {
  if (!schema) return []
  if (binding.query) {
    const query = schema.queries.find(q => q.id === binding.query)
    if (!query) return []
    if (query.fields) return query.fields
    const fields = schema.sources.find(s => s.name === query.source)?.models.find(m => m.name === query.model)?.fields ?? []
    return query.columns.length ? query.columns.flatMap(c => fields.filter(f => f.name === c)) : fields
  }
  return schema.sources.find(s => s.name === binding.source)?.models.find(m => m.name === binding.model)?.fields ?? []
}
