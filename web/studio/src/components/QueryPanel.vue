<script setup lang="ts">
// The query builder: query an environment's database with the filter builder, or write the query
// in the provider's own language in the editor. The builder can also summarize: group the rows and
// total them (counts, sums, averages…). The builder's query can be copied, or opened in the
// editor. Saved queries (yours, and those shared with the project) are in the section's panel. The
// query sits above the results, with a handle between them to resize; the results can also fill
// the section. An external data source is queried in memory on the Gears server, against the
// builder's own load of the selected environment's file (loaded here, or on External Data Sources);
// there's no editor for it.
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import type { CodeCompletion, DropdownItem, PanelListItem, SelectItem, TabItem } from '@ternarytech-io/gears-ui'
import { TCodeEditor } from '@ternarytech-io/gears-ui/code-editor'
import TAdvancedSelect from '@ternarytech-io/gears-ui/components/TAdvancedSelect.vue'
import {
  api, errorText,
  type DataSourceLoad, type EnvironmentSlug, type FilterCondition, type FilterGroup, type ModelDocument, type ModelProfile, type QueryAggregate, type QueryField, type QueryGroup,
  type QueryJoin, type QueryModel, type QueryResult, type QuerySchema, type SavedQuery, type Translation
} from '../api'
import { completeFilter } from '../filters'
import { environmentName, session } from '../session'
import { projectDatabase, sourceIcon, sourceLabel, staleReasons } from '../dataSources'
import { currentDocument } from '../modelDraft'
import FilterGroupEditor from './FilterGroupEditor.vue'
import JoinEditor from './JoinEditor.vue'
import QueryResults from './QueryResults.vue'
import SummaryEditor from './SummaryEditor.vue'
import ProfileTable from './pipelines/ProfileTable.vue'

const props = defineProps<{ projectId: string }>()

// The data source queried: the Project Database, or an external one (as the Models draft has
// them): a file in memory against the builder's load of it, a database live, on the environment's
// connection, with its models as last saved.
const dataSource = ref(projectDatabase)
const document = ref<ModelDocument | null>(null)
onMounted(async () => { try { document.value = (await currentDocument(props.projectId)).current } catch { /* the select lists the Project Database */ } })
const external = computed(() => dataSource.value !== projectDatabase)
const dataSourceItems = computed(() => [
  { value: projectDatabase, label: 'Project Database', icon: 'database' },
  ...(document.value?.dataSources ?? [])
    .map(s => ({ value: s.name, label: s.name, description: sourceLabel(s), icon: sourceIcon(s) }))
])
const externalSource = computed(() => document.value?.dataSources.find(s => s.name === dataSource.value))
/** A Database Data Source: queried live, like the Project Database, rather than loaded. */
const live = computed(() => externalSource.value?.kind === 'Database')
/** An external file, queried in memory on a load. */
const inMemory = computed(() => external.value && !live.value)
/** The data source the query endpoints are asked to read: a database's name, or none for the Project Database. */
const onDatabase = computed(() => live.value ? dataSource.value : undefined)
/** The external data source's models: a CSV file's one, or a workbook's, a sheet each. Its load reads them all. */
const externalModels = computed(() => document.value?.models.filter(m => m.source === dataSource.value) ?? [])
/** The builder's load of the external data source's file, a model each, when there is one. */
const loads = ref<DataSourceLoad[]>([])
/** The load of the model queried. */
const load = computed(() => loads.value.find(l => l.model === sourceName.value) ?? loads.value[0] ?? null)
const stale = computed(() => load.value
  ? staleReasons(load.value, externalSource.value, externalModels.value.find(m => m.name === load.value!.model) ?? null, environmentName(environment.value))
  : [])
const loadFirst = ref(1000)
const loading = ref(false)

const modes = computed<TabItem[]>(() => [
  { label: 'Builder', value: 'builder', icon: 'filter' },
  ...(inMemory.value || schema.value?.canRaw === false ? [] : [{ label: 'Editor', value: 'editor', icon: 'code' }])
])
const mode = ref('builder')
// The environment selected in the top bar; saved queries open in it.
const environment = computed<EnvironmentSlug>(() => session.environment)

// ---- Profile (Analyze's, decision 38): the Project Database model's table, against a target ----
const profileOpen = ref(false)
const profileTarget = ref<string | null>(null)
const profiled = ref<ModelProfile | null>(null)
const profiling = ref(false)
const profileError = ref('')
/** The models and shapes a profile can compare with: any but the one profiled. */
const targetItems = computed(() => [{ label: 'None: the values only', value: '' },
  ...(document.value?.models ?? []).filter(m => !m.source && m.name !== sourceName.value)
    .map(m => ({ label: m.name, value: m.name, description: m.shape ? 'Shape' : 'Model' }))])
async function profileModel() {
  if (!sourceName.value) return
  profileOpen.value = true
  profiling.value = true
  try {
    profiled.value = await api.modelProfile(props.projectId, environment.value, sourceName.value, profileTarget.value || null)
    profileError.value = ''
  } catch (e) {
    profiled.value = null
    profileError.value = errorText(e, "The model couldn't be profiled.")
  } finally {
    profiling.value = false
  }
}
const schema = ref<QuerySchema | null>(null)
const sourceName = ref<string | undefined>()
const columns = ref<string[]>([])
const joins = ref<QueryJoin[]>([])
const filter = ref<FilterGroup>({ kind: 'group', logic: 'And', children: [] })
const sort = ref<{ field: string; descending: boolean }[]>([])
const groupBy = ref<QueryGroup[]>([])
const aggregates = ref<QueryAggregate[]>([])
const pageSize = ref(25)
const page = ref(1)
const translation = ref<Translation | null>(null)
const translateError = ref('')
const result = ref<QueryResult | null>(null)
const error = ref('')
const busy = ref(false)
const raw = ref('')
const allowWrites = ref(false)
const maximized = ref(false)

const source = computed(() => schema.value?.sources.find(s => s.name === sourceName.value))
const dialectNames: Record<string, string> = {
  PostgreSql: 'PostgreSQL', SqlServer: 'SQL Server', MySql: 'MySQL', Sqlite: 'SQLite', MongoDb: 'MongoDB', LiteDb: 'LiteDB',
  DuckDb: 'DuckDB', Snowflake: 'Snowflake', Cosmos: 'Azure Cosmos DB'
}
const dialect = computed(() => dialectNames[schema.value?.dialect ?? ''] ?? schema.value?.dialect ?? '')
const languageName = computed(() => schema.value?.language === 'json' ? 'JSON' : 'SQL')
const sourceItems = computed<SelectItem<string>[]>(() =>
  (schema.value?.sources ?? []).map(s => ({ label: s.name, value: s.name })))
/** A model or dataset the query can read or join, by name. */
const sourceNamed = (name: string) => schema.value?.sources.find(s => s.name === name) ?? schema.value?.datasets?.find(s => s.name === name)
/**
 * The query's fields: the main model's, then each join's, named by it (Customer.Name); with joins,
 * each listed under its model or join. A join keeping rows without a match can leave its fields empty.
 */
const allFields = computed<QueryField[]>(() => {
  const own = source.value?.fields ?? []
  if (!joins.value.length) return own
  return [
    ...own.map(f => ({ ...f, group: sourceName.value })),
    ...joins.value.flatMap(j => (sourceNamed(j.source)?.fields ?? [])
      .map(f => ({ ...f, name: `${j.name}.${f.name}`, nullable: f.nullable || j.kind === 'Left', group: j.name })))
  ]
})
const fieldNames = computed(() => allFields.value.map(f => f.name))
const fieldItems = computed(() => allFields.value.map(f => ({ label: f.name, value: f.name, group: f.group })))
/** Joins run on databases (LiteDB's in memory on the Gears server), not on a file queried in memory. */
const canJoin = computed(() => !inMemory.value)
// A summarizing query returns its groups and totals, and sorts by them.
const summarizes = computed(() => groupBy.value.length > 0 || aggregates.value.length > 0)

// The builder's steps, a tab each, with how many of each the query has.
type StepTab = 'filter' | 'join' | 'groups' | 'totals' | 'sort'
const stepTab = ref<StepTab>('filter')
const conditions = (group: FilterGroup): number => group.children.reduce((n, c) => n + (c.kind === 'group' ? conditions(c) : 1), 0)
const stepTabs = computed(() => {
  const count = (n: number) => n || undefined
  return [
    { label: 'Filter', value: 'filter', badge: count(conditions(filter.value)) },
    { label: 'Join', value: 'join', badge: count(joins.value.length) },
    { label: 'Group By', value: 'groups', badge: count(groupBy.value.length) },
    { label: 'Total', value: 'totals', badge: count(aggregates.value.length) },
    { label: 'Sort', value: 'sort', badge: count(sort.value.length) }
  ]
})
const outputNames = computed(() => [
  ...groupBy.value.map(g => g.field),
  ...aggregates.value.map(a => a.name || (a.field ? `${a.function} of ${a.field}` : 'Count'))
])
const sortItems = computed(() => summarizes.value ? outputNames.value : fieldNames.value)
const sortSelectItems = computed(() => summarizes.value ? outputNames.value : fieldItems.value)
// Sorting by a column the query no longer returns is dropped.
watch(sortItems, items => { sort.value = sort.value.filter(s => !s.field || items.includes(s.field)) })
const query = computed<QueryModel | null>(() => sourceName.value ? {
  source: sourceName.value,
  // Pairs still to choose are left out (the Join tab marks them).
  joins: joins.value.map(j => ({ ...j, on: j.on.filter(p => p.from && p.to) })),
  columns: summarizes.value ? [] : columns.value,
  groupBy: groupBy.value,
  aggregates: aggregates.value,
  // Conditions without their value yet are left out (the filter builder marks them).
  filter: completeFilter(filter.value),
  sort: sort.value.filter(s => s.field),
  skip: (page.value - 1) * pageSize.value,
  take: pageSize.value
} : null)

// Suggestions for the editor: the models and fields (by name; stored names can differ after renames).
const completions = computed<CodeCompletion[]>(() => [
  ...(schema.value?.sources ?? []).map(s => ({ label: s.name, kind: 'table' as const, detail: 'model' })),
  ...(source.value?.fields ?? []).map(f => ({ label: f.name, kind: 'field' as const, detail: f.type })),
  ...(schema.value?.language === 'sql'
    ? ['SELECT', 'FROM', 'WHERE', 'AND', 'OR', 'ORDER BY', 'GROUP BY', 'LIMIT', 'COUNT(*)'].map(k => ({ label: k, kind: 'keyword' as const }))
    : ['find', 'filter', 'projection', 'sort', 'limit', 'aggregate', 'pipeline', '$match', '$group'].map(k => ({ label: k, kind: 'keyword' as const })))
])

// Environments after Development are queried with the model at their applied commit. An external
// data source's model is its load's, so there's nothing to query until it's loaded.
async function loadSchema() {
  error.value = ''
  try {
    const previous = sourceName.value
    if (inMemory.value) {
      const name = dataSource.value
      loads.value = (await api.dataSourceLoads(props.projectId, environment.value)).filter(l => l.source === name)
      schema.value = loads.value.length
        ? {
            provider: 'Sqlite', dialect: 'Memory', language: 'sql', canWrite: false,
            sources: await Promise.all(loads.value.map(l => api.dataSourceSchema(props.projectId, environment.value, name, l.model)))
          }
        : null
    } else {
      loads.value = []
      schema.value = await api.querySchema(props.projectId, environment.value, onDatabase.value)
    }
    if (!schema.value) return
    sourceName.value = schema.value.sources.find(s => s.name === previous)?.name ?? schema.value.sources[0]?.name
  } catch (e) {
    schema.value = null
    error.value = errorText(e, 'The models could not be loaded.')
  }
}
onMounted(() => {
  loadSchema()
  loadSaved()
})
watch(environment, () => {
  allowWrites.value = false
  result.value = null
  loadSchema()
})
watch(dataSource, () => {
  if (opening) return
  mode.value = 'builder'
  result.value = null
  loadSchema()
})

/** Loads the external data source's file (the first rows, or all of them), typed by the draft's models. */
async function loadFile(all: boolean) {
  if (!externalSource.value || !externalModels.value.length) return
  loading.value = true
  error.value = ''
  try {
    await api.loadDataSource(props.projectId, environment.value, externalSource.value, externalModels.value, all ? null : Math.max(1, loadFirst.value || 1))
    result.value = null
    await loadSchema()
  } catch (e) {
    error.value = errorText(e, `${dataSource.value} couldn't be loaded.`)
  } finally {
    loading.value = false
  }
}

// A new model starts a new query (unless a saved query is being opened).
let opening = false
watch(sourceName, () => {
  if (opening) return
  joins.value = []
  columns.value = []
  filter.value = { kind: 'group', logic: 'And', children: [] }
  sort.value = []
  groupBy.value = []
  aggregates.value = []
  page.value = 1
  result.value = null
})

// The native query follows the builder as it changes; it's what Copy and the editor take.
let timer: ReturnType<typeof setTimeout> | undefined
watch(query, value => {
  clearTimeout(timer)
  // In memory there's no native query to show.
  if (!value || inMemory.value) {
    translation.value = null
    translateError.value = ''
    return
  }
  timer = setTimeout(async () => {
    try {
      translation.value = await api.translateQuery(props.projectId, environment.value, value, onDatabase.value)
      translateError.value = ''
    } catch (e) {
      // Nothing to copy or edit until the builder makes a query again (a condition without a value).
      translation.value = null
      translateError.value = errorText(e, 'The query could not be translated.')
    }
  }, 300)
}, { deep: true, immediate: true })

async function run() {
  if (!query.value) return
  error.value = ''
  busy.value = true
  try {
    if (inMemory.value) {
      result.value = await api.queryDataSource(props.projectId, environment.value, dataSource.value, query.value)
    } else {
      const response = await api.runQuery(props.projectId, environment.value, query.value, onDatabase.value)
      translation.value = response.query
      result.value = response.result
    }
  } catch (e) {
    error.value = errorText(e, 'The query failed.')
  } finally {
    busy.value = false
  }
}

async function runRaw() {
  error.value = ''
  busy.value = true
  try {
    result.value = await api.rawQuery(props.projectId, environment.value, raw.value, allowWrites.value && !external.value, onDatabase.value)
  } catch (e) {
    error.value = errorText(e, 'The query failed.')
  } finally {
    busy.value = false
  }
}

function setPage(value: number) {
  page.value = value
  run()
}

// ---- The builder's query in the editor ----
/** The editor's text when it last came from the builder. */
let fromBuilder = ''
function takeTranslation() {
  if (!translation.value) return
  raw.value = fromBuilder = translation.value.text
  result.value = null
}
/** Opens the editor with the builder's query in the provider's language. */
function editTranslation() {
  takeTranslation()
  mode.value = 'editor'
}
// Switching to the editor does the same, unless the editor holds a query of its own (typed there,
// or a saved editor query); that stays.
watch(mode, value => {
  if (value === 'editor' && (!raw.value.trim() || raw.value === fromBuilder)) takeTranslation()
})
// A translation that arrives later (the builder changed just before switching, or Run brought it)
// replaces the editor's text while that's still the builder's, untouched.
watch(translation, value => {
  if (value && mode.value === 'editor' && (!raw.value.trim() || raw.value === fromBuilder)) raw.value = fromBuilder = value.text
})

// ---- Saved queries ----
const saved = ref<SavedQuery[]>([])
const current = ref<SavedQuery | null>(null)
const queryName = ref('Untitled query')
const savedSearch = ref('')
const saving = ref(false)

const matching = computed(() => saved.value.filter(q => q.name.toLowerCase().includes(savedSearch.value.trim().toLowerCase())))
const listItem = (q: SavedQuery): PanelListItem => ({
  value: q.id, label: q.name, icon: q.mode === 'Editor' ? 'code' : 'filter',
  title: q.shared && !q.mine ? `By ${q.ownerName}` : undefined
})
const privateQueries = computed(() => matching.value.filter(q => !q.shared).map(listItem))
const sharedQueries = computed(() => matching.value.filter(q => q.shared).map(listItem))
// A query written by hand keeps only its text, so one on a database isn't saved: opened, it would run on the Project Database.
const canSave = computed(() => mode.value === 'builder' ? !!sourceName.value : !external.value && raw.value.trim().length > 0)

async function loadSaved() {
  try {
    saved.value = await api.savedQueries(props.projectId)
  } catch (e) {
    error.value = errorText(e, 'Saved queries could not be loaded.')
  }
}

/** Starts a new, unsaved query. */
function newQuery() {
  current.value = null
  queryName.value = 'Untitled query'
  raw.value = fromBuilder = ''
  joins.value = []
  columns.value = []
  filter.value = { kind: 'group', logic: 'And', children: [] }
  sort.value = []
  groupBy.value = []
  aggregates.value = []
  page.value = 1
  result.value = null
}

async function openQuery(id: string) {
  const q = saved.value.find(s => s.id === id)
  if (!q) return
  current.value = q
  queryName.value = q.name
  result.value = null
  page.value = 1
  if (q.mode === 'Editor') {
    mode.value = 'editor'
    raw.value = q.definition
    return
  }
  mode.value = 'builder'
  // The editor shows this query's SQL, not what was in it before.
  raw.value = fromBuilder = ''
  try {
    const definition = JSON.parse(q.definition) as Partial<QueryModel> & { dataSource?: string }
    opening = true
    if ((definition.dataSource ?? projectDatabase) !== dataSource.value) {
      dataSource.value = definition.dataSource ?? projectDatabase
      await loadSchema()
    }
    sourceName.value = definition.source
    joins.value = definition.joins ?? []
    columns.value = definition.columns ?? []
    filter.value = definition.filter ?? { kind: 'group', logic: 'And', children: [] }
    sort.value = definition.sort ?? []
    groupBy.value = definition.groupBy ?? []
    aggregates.value = definition.aggregates ?? []
    pageSize.value = definition.take ?? 25
    await nextTick()
  } catch {
    error.value = `${q.name} couldn't be read.`
  } finally {
    opening = false
  }
}

/** Saves the query: over the open one when it's yours to change, else as a new one. */
async function saveQuery(asNew = false, shared?: boolean) {
  if (!canSave.value) return
  saving.value = true
  error.value = ''
  const input = {
    name: queryName.value.trim() || 'Untitled query',
    shared: shared ?? current.value?.shared ?? false,
    mode: mode.value === 'editor' ? 'Editor' as const : 'Builder' as const,
    definition: mode.value === 'editor' ? raw.value : JSON.stringify({
      ...(external.value ? { dataSource: dataSource.value } : {}),
      source: sourceName.value, joins: query.value?.joins ?? [], columns: columns.value, groupBy: groupBy.value, aggregates: aggregates.value,
      // Conditions still without their value are left out, as when it runs here: a page runs what's saved.
      filter: completeFilter(filter.value), sort: sort.value.filter(s => s.field), take: pageSize.value
    })
  }
  try {
    current.value = current.value && current.value.canEdit && !asNew
      ? await api.updateQuery(props.projectId, current.value.id, input)
      : await api.createQuery(props.projectId, asNew && current.value ? { ...input, name: `${input.name} (copy)`, shared: false } : input)
    queryName.value = current.value.name
    await loadSaved()
  } catch (e) {
    error.value = errorText(e, 'The query could not be saved.')
  } finally {
    saving.value = false
  }
}

async function deleteQuery(q: SavedQuery) {
  if (!confirm(`Delete ${q.name}?`)) return
  try {
    await api.deleteQuery(props.projectId, q.id)
    if (current.value?.id === q.id) newQuery()
    await loadSaved()
  } catch (e) {
    error.value = errorText(e, 'The query could not be deleted.')
  }
}

const saveMenu = computed<DropdownItem[][]>(() => [[
  { label: 'Save as a copy', icon: 'copy-plus', disabled: !current.value || !canSave.value, onSelect: () => saveQuery(true) },
  {
    label: current.value?.shared ? 'Make it private' : 'Share with the project', icon: current.value?.shared ? 'lock' : 'users',
    disabled: !current.value?.canEdit, onSelect: () => saveQuery(false, !current.value?.shared)
  }
], [
  { label: 'Delete', icon: 'trash', color: 'error', disabled: !current.value?.canEdit, onSelect: () => current.value && deleteQuery(current.value) }
]])

// ---- Joins: their fields are named by them in every step ----
/** Each condition of a filter, nested ones too. */
function conditionsOf(group: FilterGroup): FilterCondition[] {
  return group.children.flatMap(c => c.kind === 'group' ? conditionsOf(c) : [c])
}
/** Renames a join, and every field the query names by it (Customer.Name to Client.Name). */
function renameJoin(from: string, to: string) {
  const prefix = `${from}.`
  const renamed = (field: string) => field.startsWith(prefix) ? `${to}.${field.slice(prefix.length)}` : field
  for (const j of joins.value) {
    if (j.name === from) j.name = to
    if (j.from === from) j.from = to
  }
  columns.value = columns.value.map(renamed)
  for (const c of conditionsOf(filter.value)) c.field = renamed(c.field)
  for (const g of groupBy.value) g.field = renamed(g.field)
  for (const a of aggregates.value) if (a.field) a.field = renamed(a.field)
  for (const s of sort.value) s.field = renamed(s.field)
}
/** Removes a join, the joins made from it, and what names their fields, asking first when something does. */
function removeJoin(index: number) {
  const gone = new Set<string>([joins.value[index].name])
  for (const j of joins.value.slice(index + 1)) if (j.from && gone.has(j.from)) gone.add(j.name)
  const theirs = (field: string | null | undefined) => !!field && field.includes('.') && gone.has(field.split('.')[0])
  const used = columns.value.some(theirs) || conditionsOf(filter.value).some(c => theirs(c.field))
    || groupBy.value.some(g => theirs(g.field)) || aggregates.value.some(a => theirs(a.field)) || sort.value.some(s => theirs(s.field))
  const names = [...gone].join(', ')
  if ((used || gone.size > 1) && !confirm(`Remove ${names}? The columns, conditions, groups, totals and sorts naming ${gone.size > 1 ? 'their' : 'its'} fields go too.`)) return
  joins.value = joins.value.filter(j => !gone.has(j.name))
  columns.value = columns.value.filter(c => !theirs(c))
  const prune = (group: FilterGroup) => {
    group.children = group.children.filter(c => c.kind === 'group' || !theirs(c.field))
    for (const c of group.children) if (c.kind === 'group') prune(c)
  }
  prune(filter.value)
  groupBy.value = groupBy.value.filter(g => !theirs(g.field))
  aggregates.value = aggregates.value.filter(a => !theirs(a.field))
  sort.value = sort.value.filter(s => !theirs(s.field))
}

function addSort() {
  const used = new Set(sort.value.map(s => s.field))
  const next = sortItems.value.find(f => f !== 'Id' && !used.has(f)) ?? sortItems.value.find(f => !used.has(f))
  sort.value.push({ field: next ?? '', descending: false })
}
</script>

<template>
  <TSectionLayout title="Query builder">
    <template #panel-header>
      <div class="d-flex flex-column gap-2 p-3 border-bottom">
        <div>
          <div class="small text-secondary mb-1">Data Source</div>
          <TAdvancedSelect v-model="dataSource" :items="dataSourceItems" size="sm" aria-label="Data source" />
        </div>
        <TButton block size="sm" color="neutral" icon="plus" label="New query" @click="newQuery" />
        <TInput v-model="savedSearch" icon="search" size="sm" placeholder="Search queries…" aria-label="Search queries" />
      </div>
    </template>
    <template #panel>
      <TPanelList :model-value="current?.id" heading="Private" :items="privateQueries" empty="Queries you save show here."
        @update:model-value="id => id && openQuery(id)" />
      <TPanelList :model-value="current?.id" heading="Shared" :items="sharedQueries" empty="Share a query to show it to the whole project."
        @update:model-value="id => id && openQuery(id)" />
    </template>

    <div class="d-flex flex-wrap align-items-center justify-content-between gap-3 flex-shrink-0">
      <div class="d-flex align-items-center gap-3" style="flex: 1 1 14rem; min-width: 0">
        <TTabs v-model="mode" :items="modes" variant="segmented" size="sm" class="flex-shrink-0" />
        <TInput v-model="queryName" size="sm" class="form-control-flush fw-medium" style="max-width: 18rem" aria-label="Query name" />
        <TBadge v-if="current?.shared" color="neutral" icon="users" label="Shared" />
      </div>
      <div class="d-flex align-items-center gap-2 small text-secondary text-nowrap flex-shrink-0">
        <!-- The query the builder makes, in the provider's language -->
        <template v-if="mode === 'builder' && !inMemory && schema?.sources.length">
          <TButton size="sm" color="neutral" variant="outline" icon="code" :disabled="!translation" :label="`Edit as ${languageName}`" class="flex-shrink-0" @click="editTranslation" />
          <TCopyButton size="sm" variant="outline" :text="translation?.text ?? ''" :disabled="!translation" label="Copy query" class="flex-shrink-0 me-2" />
        </template>
        <span v-if="!external" class="d-none d-xl-inline text-nowrap">{{ environmentName(environment) }} database<template v-if="schema"> · {{ dialect }}</template></span>
        <span v-else-if="live" class="d-none d-xl-inline text-nowrap">{{ environmentName(environment) }}'s {{ dataSource }} · live<template v-if="schema"> · {{ dialect }}</template></span>
        <span v-else-if="load" class="d-none d-xl-inline text-nowrap">{{ environmentName(environment) }}'s {{ load.fileName }} · in memory</span>
        <TFieldGroup size="sm">
          <TButton size="sm" color="neutral" icon="device-floppy" label="Save" :loading="saving" :disabled="!canSave" @click="saveQuery()" />
          <TDropdown :items="saveMenu" align="end">
            <TButton size="sm" color="neutral" icon="chevron-down" aria-label="More save options" />
          </TDropdown>
        </TFieldGroup>
      </div>
    </div>

    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0 flex-shrink-0" @close="error = ''" />
    <template v-if="inMemory">
      <TEmpty v-if="!load" icon="database-import" :title="`Load ${dataSource} to query it`" class="m-auto"
        :description="`Queries on ${dataSource} run in memory, on your own load of ${environmentName(environment)}'s file, typed by its ${externalModels.length > 1 ? 'models' : 'model'} as you have ${externalModels.length > 1 ? 'them' : 'it'} now.`">
        <div v-if="externalModels.length" class="d-flex flex-wrap justify-content-center align-items-center gap-2">
          <TInputNumber v-model="loadFirst" :min="1" :step="1000" size="sm" style="width: 9rem" aria-label="Rows to load" />
          <TButton icon="database-import" :label="`Load the first ${(loadFirst || 1).toLocaleString()} rows`" :loading="loading" @click="loadFile(false)" />
          <TButton color="neutral" variant="outline" label="Load every row" :disabled="loading" @click="loadFile(true)" />
        </div>
        <span v-else class="small text-secondary">{{ dataSource }} has no model yet. Build it in Models.</span>
      </TEmpty>
      <div v-else class="d-flex flex-wrap align-items-center gap-2 small flex-shrink-0">
        <TBadge color="neutral" icon="database" :label="`${load.rows.toLocaleString()} rows loaded`" />
        <span class="text-secondary">{{ load.complete ? `The whole ${load.sheet ? `sheet ${load.sheet}` : 'file'}.` : `The first ${load.take?.toLocaleString()} rows only: totals and counts cover just those.` }}</span>
        <TBadge v-if="stale.length" color="warning" icon="refresh-alert" label="Out of date" :title="stale.join(' ')" />
        <TButton size="xs" color="neutral" variant="ghost" icon="refresh" label="Reload" :loading="loading" @click="loadFile(load.take === null)" />
        <TButton size="xs" color="neutral" variant="ghost" icon="table" label="Manage" :to="{ path: `/projects/${projectId}/sources`, query: { data: dataSource } }" />
      </div>
    </template>
    <TAlert v-else-if="live && schema && !schema.sources.length" color="info" class="mb-0 flex-shrink-0" :title="`${dataSource} has no models yet`"
      description="Read its tables from External Data Sources (Tables), save them in Models, then query them here." />
    <TAlert v-else-if="schema && !schema.sources.length" color="info" class="mb-0 flex-shrink-0"
      :title="environment === 'development' ? 'No models yet' : `Nothing in ${environmentName(environment)} yet`"
      :description="environment === 'development' ? 'Design and save a model in Models, then query its data here.' : `Promote to ${environmentName(environment)} from the Environment's Overview, then query its data here.`" />

    <QueryResults v-if="schema?.sources.length && maximized" v-model:maximized="maximized" :result="result" :paged="mode === 'builder'"
      :page="page" :page-size="pageSize" @update:page="setPage" />
    <TSplitter v-else-if="schema?.sources.length" orientation="vertical" storage-key="gears-query" :default-size="45" :min-start="20" :min-end="15">
      <template #start>
        <!-- Builder: the query's parts across the top, then its steps in tabs -->
        <TCard v-if="mode === 'builder'" flush class="flex-fill mb-0 d-flex flex-column" style="min-height: 0">
          <template #header>
            <div class="d-flex flex-wrap align-items-end gap-3 w-100">
              <TFormField label="Model" style="width: 13rem">
                <TSelect v-model="sourceName" :items="sourceItems" size="sm" />
              </TFormField>
              <TFormField label="Columns" class="flex-fill" style="min-width: 13rem">
                <TSelectMenu v-model="columns" :items="fieldItems" multiple :disabled="summarizes"
                  :placeholder="summarizes ? 'The groups and totals' : 'All columns'" size="sm" />
              </TFormField>
              <TFormField label="Rows per page">
                <TSelect v-model="pageSize" :items="[10, 25, 50, 100, 250]" size="sm" style="width: 6rem" @update:model-value="page = 1" />
              </TFormField>
              <TButton size="sm" icon="player-play" label="Run" :loading="busy" @click="page = 1; run()" />
              <TButton v-if="!external" size="sm" color="neutral" variant="outline" icon="chart-histogram" label="Profile" :disabled="!sourceName" @click="profileModel" />
            </div>
          </template>

          <!-- The query's steps, a tab each: Filter, Join, Group By, Total, Sort -->
          <div class="border-bottom px-3 pt-2">
            <TTabs v-model="stepTab" :items="stepTabs" size="sm" />
          </div>
          <div class="card-body query-body">
            <TAlert v-if="translateError" color="warning" :title="translateError" class="mb-3" />
            <TAlert v-for="w in translation?.warnings ?? []" :key="w" color="info" :description="w" class="mb-3" />
            <div class="query-step">
              <template v-if="stepTab === 'filter'">
                <FilterGroupEditor v-if="source" :group="filter" :fields="allFields" />
                <p v-else class="small text-secondary mb-0">Choose a model to filter its rows.</p>
              </template>
              <template v-else-if="stepTab === 'join'">
                <JoinEditor v-if="source && canJoin" v-model:joins="joins" :main="source.name" :sources="schema.sources" :datasets="schema.datasets ?? []"
                  @rename="renameJoin" @remove="removeJoin" />
                <p v-else-if="!source" class="small text-secondary mb-0">Choose a model first.</p>
                <p v-else class="small text-secondary mb-0">
                  Queries on {{ dataSource }} run in memory, on one model: they don't join.
                </p>
              </template>
              <template v-else-if="stepTab === 'groups' || stepTab === 'totals'">
                <SummaryEditor v-if="source" v-model:group-by="groupBy" v-model:aggregates="aggregates" :fields="allFields" :part="stepTab" />
                <p v-else class="small text-secondary mb-0">Choose a model first.</p>
                <p class="small text-secondary mt-2 mb-0">
                  {{ stepTab === 'groups' ? 'With groups, the query returns a row per group, with its totals.' : 'Totals are worked out over every row, or over each group\'s.' }}
                </p>
              </template>
              <div v-else class="d-flex flex-column gap-1">
                <div v-for="(s, i) in sort" :key="i" class="d-flex align-items-center gap-1">
                  <TSelect v-model="s.field" :items="sortSelectItems" size="sm" class="flex-fill" aria-label="Sort field" />
                  <TTooltip :text="s.descending ? 'Descending' : 'Ascending'">
                    <TButton size="sm" color="neutral" variant="outline" :icon="s.descending ? 'sort-descending' : 'sort-ascending'"
                      :aria-label="s.descending ? 'Descending' : 'Ascending'" @click="s.descending = !s.descending" />
                  </TTooltip>
                  <TButton size="sm" color="neutral" variant="ghost" icon="x" aria-label="Remove sort" @click="sort.splice(i, 1)" />
                </div>
                <div><TButton size="xs" color="neutral" variant="ghost" icon="plus" label="Sort by" @click="addSort" /></div>
              </div>
            </div>
          </div>
        </TCard>

        <!-- Editor: the query in the provider's language replaces the builder -->
        <TCard v-else flush class="flex-fill mb-0 d-flex flex-column" style="min-height: 0">
          <template #header>
            <div class="d-flex flex-wrap align-items-center justify-content-between gap-3 w-100">
              <span class="small text-secondary">
                {{ schema.language === 'json' ? 'A MongoDB command document, such as find or aggregate.'
                  : schema.dialect === 'Cosmos' ? 'Azure Cosmos DB SQL, naming its container in FROM (SELECT * FROM Orders o).' : `${dialect} SQL.` }}
                Ctrl+Enter runs it.
              </span>
              <div class="d-flex align-items-center gap-3">
                <span v-if="live" class="small text-secondary">Read-only. {{ dataSource }} is another application's database; queries here only read it, and aren't saved.</span>
                <TSwitch v-else-if="schema.canWrite && environment === 'development'" v-model="allowWrites" label="Allow changes" class="mb-0" />
                <span v-else-if="environment !== 'development'" class="small text-secondary">Read-only. {{ environmentName(environment) }} changes through its app.</span>
                <span v-else class="small text-secondary">Read-only. Only project owners can change data.</span>
                <TButton size="sm" icon="player-play" label="Run" :loading="busy" :disabled="!raw.trim()" @click="runRaw" />
              </div>
            </div>
          </template>
          <TCodeEditor v-model="raw" :language="schema.language" :completions="completions" label="Query" flush class="flex-fill" @run="runRaw" />
        </TCard>
      </template>

      <template #end>
        <QueryResults v-model:maximized="maximized" :result="result" :paged="mode === 'builder'" :page="page" :page-size="pageSize" @update:page="setPage" />
      </template>
    </TSplitter>
    <!-- A model's profile: its table's values, per property, against a target -->
    <TModal v-model:open="profileOpen" :title="`Profile of ${profiled?.model ?? sourceName ?? ''}`" size="xl" scrollable
      :description="`${environmentName(environment)}'s table, per property: how full it is, its values and formats, and what won't fit the target.`">
      <div class="d-flex flex-wrap align-items-end gap-2 mb-3">
        <TFormField label="Compare with" style="width: 16rem">
          <TSelect :model-value="profileTarget ?? ''" :items="targetItems" size="sm" aria-label="Compare with"
            @update:model-value="v => { profileTarget = v ? String(v) : null; profileModel() }" />
        </TFormField>
        <TButton size="sm" color="neutral" variant="outline" icon="refresh" label="Profile again" :loading="profiling" @click="profileModel" />
      </div>
      <TAlert v-if="profileError" color="error" :title="profileError" class="mb-3" />
      <div v-else-if="profiling && !profiled" class="text-secondary small">Reading the table…</div>
      <template v-else-if="profiled">
        <p class="small text-secondary mb-2">
          {{ profiled.rows.toLocaleString() }} {{ profiled.rows === 1 ? 'row' : 'rows' }}<template v-if="profiled.partial">: the first only, as a profile reads at most that many</template>.
          <template v-if="profiled.properties.some(p => p.attention.length)">{{ profiled.properties.filter(p => p.attention.length).length }} need attention.</template>
        </p>
        <ProfileTable :properties="profiled.properties" :target="profiled.target" />
      </template>
    </TModal>
  </TSectionLayout>
</template>

<style scoped>
.query-body { flex: 1 1 auto; min-height: 0; overflow: auto; container-type: inline-size; }
/* A step's settings: wide enough to read, not across the whole page. */
.query-step { max-width: 52rem; }
</style>
