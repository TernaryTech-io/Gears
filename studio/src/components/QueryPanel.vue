<script setup lang="ts">
// The Data tab: query the Development database with the filter builder, see the query in the
// provider's own language, or write it directly in the editor. The query sits above the results,
// with a handle between them to resize; the results can also fill the tab.
import { computed, h, onMounted, ref, watch } from 'vue'
import { createReusableTemplate } from '@vueuse/core'
import type { TableColumn, TabsItem } from '@nuxt/ui'
import { api, errorText, type FilterGroup, type QueryModel, type QueryResult, type QuerySchema, type Translation } from '../api'
import CodeEditor, { type Completion } from './CodeEditor.vue'
import FilterGroupEditor from './FilterGroupEditor.vue'

const props = defineProps<{ projectId: string }>()

const modes: TabsItem[] = [
  { label: 'Builder', value: 'builder', icon: 'i-lucide-list-filter' },
  { label: 'Editor', value: 'editor', icon: 'i-lucide-square-code' }
]
const mode = ref<string>('builder')
const schema = ref<QuerySchema | null>(null)
const sourceName = ref<string | undefined>()
const columns = ref<string[]>([])
const filter = ref<FilterGroup>({ kind: 'group', logic: 'And', children: [] })
const sort = ref<{ field: string; descending: boolean }[]>([])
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
// The results card shows in the splitter or, maximized, alone; it's written once.
const [DefineResults, Results] = createReusableTemplate()
// The query pane on top, the results below. Sizes are percentages, remembered per browser.
const panes = [{ defaultSize: 45, minSize: 20, slot: 'query' }, { defaultSize: 55, minSize: 15, slot: 'results' }]

const source = computed(() => schema.value?.sources.find(s => s.name === sourceName.value))
const dialectNames: Record<string, string> = {
  PostgreSql: 'PostgreSQL', SqlServer: 'SQL Server', MySql: 'MySQL', Sqlite: 'SQLite', MongoDb: 'MongoDB', LiteDb: 'LiteDB'
}
const dialect = computed(() => dialectNames[schema.value?.dialect ?? ''] ?? schema.value?.dialect ?? '')
const sourceItems = computed(() => {
  const groups = new Map<string, { label: string; value: string }[]>()
  for (const s of schema.value?.sources ?? []) {
    if (!groups.has(s.category)) groups.set(s.category, [])
    groups.get(s.category)!.push({ label: s.name, value: s.name })
  }
  return [...groups.entries()].map(([category, items]) => [{ type: 'label' as const, label: category }, ...items])
})
const fieldItems = computed(() => source.value?.fields.map(f => ({ label: f.name, value: f.name })) ?? [])
const query = computed<QueryModel | null>(() => sourceName.value ? {
  source: sourceName.value,
  columns: columns.value,
  filter: filter.value,
  sort: sort.value.filter(s => s.field),
  skip: (page.value - 1) * pageSize.value,
  take: pageSize.value
} : null)

// Suggestions for the editor: the models and fields (by name; stored names can differ after renames).
const completions = computed<Completion[]>(() => [
  ...(schema.value?.sources ?? []).map(s => ({ label: s.name, kind: 'table' as const, detail: s.category })),
  ...(source.value?.fields ?? []).map(f => ({ label: f.name, kind: 'field' as const, detail: f.type })),
  ...(schema.value?.language === 'sql'
    ? ['SELECT', 'FROM', 'WHERE', 'AND', 'OR', 'ORDER BY', 'GROUP BY', 'LIMIT', 'COUNT(*)'].map(k => ({ label: k, kind: 'keyword' as const }))
    : ['find', 'filter', 'projection', 'sort', 'limit', 'aggregate', 'pipeline', '$match', '$group'].map(k => ({ label: k, kind: 'keyword' as const })))
])

onMounted(async () => {
  try {
    schema.value = await api.querySchema(props.projectId)
    sourceName.value = schema.value.sources[0]?.name
  } catch (e) {
    error.value = errorText(e, 'The models could not be loaded.')
  }
})

// A new model starts a new query.
watch(sourceName, () => {
  columns.value = []
  filter.value = { kind: 'group', logic: 'And', children: [] }
  sort.value = []
  page.value = 1
  result.value = null
})

// The native query follows the builder as it changes.
let timer: ReturnType<typeof setTimeout> | undefined
watch(query, value => {
  clearTimeout(timer)
  if (!value) return
  timer = setTimeout(async () => {
    try {
      translation.value = await api.translateQuery(props.projectId, value)
      translateError.value = ''
    } catch (e) {
      translateError.value = errorText(e, 'The query could not be translated.')
    }
  }, 300)
}, { deep: true, immediate: true })

async function run() {
  if (!query.value) return
  error.value = ''
  busy.value = true
  try {
    const response = await api.runQuery(props.projectId, query.value)
    translation.value = response.query
    result.value = response.result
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
    result.value = await api.rawQuery(props.projectId, raw.value, allowWrites.value)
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

/** Opens the editor with the builder's query in the provider's language. */
function editTranslation() {
  if (translation.value) raw.value = translation.value.text
  result.value = null
  mode.value = 'editor'
}

function addSort() {
  const used = new Set(sort.value.map(s => s.field))
  const fields = source.value?.fields ?? []
  const next = fields.find(f => f.name !== 'Id' && !used.has(f.name)) ?? fields.find(f => !used.has(f.name))
  sort.value.push({ field: next?.name ?? '', descending: false })
}

// The table shows any columns: rows become objects keyed by position.
const tableColumns = computed<TableColumn<Record<string, unknown>>[]>(() => (result.value?.columns ?? []).map((c, i) => ({
  accessorKey: `c${i}`,
  header: c.name,
  cell: ({ row }) => display(row.getValue(`c${i}`))
})))
const tableRows = computed(() => (result.value?.rows ?? []).map(r => Object.fromEntries(r.map((v, i) => [`c${i}`, v]))))

function display(value: unknown) {
  if (value === null || value === undefined) return h('span', { class: 'text-dimmed italic' }, 'null')
  if (typeof value === 'boolean') return h('span', { class: value ? 'text-success' : 'text-muted' }, String(value))
  const text = typeof value === 'object' ? JSON.stringify(value) : String(value)
  return h('span', { class: 'block max-w-80 truncate', title: text }, text)
}
</script>

<template>
  <div class="flex min-h-0 flex-col gap-3">
    <DefineResults>
      <UCard class="flex min-h-0 w-full flex-1 flex-col"
        :ui="{ header: 'py-3', body: 'min-h-0 flex-1 overflow-auto p-0 sm:p-0', footer: 'py-2' }">
        <template #header>
          <div class="flex flex-wrap items-center justify-between gap-2">
            <h2 class="font-semibold text-highlighted">Results</h2>
            <div class="flex items-center gap-3">
              <p v-if="result" class="text-sm text-muted">
                <template v-if="result.affected !== null">{{ result.affected }} changed · </template>
                <template v-if="result.total !== null">{{ result.total }} matching · </template>
                <template v-else>{{ result.rows.length }} rows{{ result.truncated ? ' (more not shown)' : '' }} · </template>
                {{ result.milliseconds }} ms
              </p>
              <UTooltip :text="maximized ? 'Restore' : 'Fill the tab'">
                <UButton size="xs" color="neutral" variant="ghost" :icon="maximized ? 'i-lucide-minimize-2' : 'i-lucide-maximize-2'"
                  :aria-label="maximized ? 'Restore results' : 'Fill the tab with the results'" @click="maximized = !maximized" />
              </UTooltip>
            </div>
          </div>
        </template>
        <UTable v-if="result" :data="tableRows" :columns="tableColumns" sticky
          :empty="result.affected !== null ? 'The query changed data and returned no rows.' : 'No rows match.'" />
        <UEmpty v-else icon="i-lucide-table" title="Run a query" description="Results show here." class="py-8" />
        <template v-if="mode === 'builder' && result?.total" #footer>
          <div class="flex justify-end">
            <UPagination :page="page" :items-per-page="pageSize" :total="result.total" size="sm" @update:page="setPage" />
          </div>
        </template>
      </UCard>
    </DefineResults>

    <div class="flex shrink-0 flex-wrap items-center justify-between gap-3">
      <UTabs v-model="mode" :items="modes" :content="false" size="sm" class="w-auto" />
      <p class="text-sm text-muted">
        Development database<template v-if="schema"> · {{ dialect }}</template>
      </p>
    </div>

    <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" class="shrink-0" :close="true" @update:open="error = ''" />
    <UAlert v-if="schema && !schema.sources.length" color="info" variant="subtle" icon="i-lucide-info" class="shrink-0"
      title="No models yet" description="Design and save a model on the Model tab, then query its data here." />

    <Results v-if="schema?.sources.length && maximized" />
    <USplitter v-else-if="schema?.sources.length" id="gears-query" auto-save-id="gears-query" orientation="vertical" :items="panes"
      class="min-h-0 flex-1" :ui="{ panel: 'flex min-h-0' }">
      <template #query>
        <!-- Builder: the query's parts across the top, with the translation beside them -->
        <UCard v-if="mode === 'builder'" class="flex min-h-0 w-full flex-1 flex-col"
          :ui="{ header: 'py-3', body: 'grid min-h-0 flex-1 gap-5 overflow-auto lg:grid-cols-[minmax(0,1fr)_17rem_minmax(0,1fr)]' }">
          <template #header>
            <div class="flex flex-wrap items-end gap-3">
              <UFormField label="Model" class="w-56">
                <USelect v-model="sourceName" :items="sourceItems" size="sm" class="w-full" />
              </UFormField>
              <UFormField label="Columns" class="min-w-56 flex-1">
                <USelectMenu v-model="columns" :items="fieldItems" value-key="value" multiple placeholder="All columns" size="sm" class="w-full" />
              </UFormField>
              <UFormField label="Rows per page">
                <USelect v-model="pageSize" :items="[10, 25, 50, 100, 250]" size="sm" class="w-24" @update:model-value="page = 1" />
              </UFormField>
              <UButton icon="i-lucide-play" :loading="busy" @click="page = 1; run()">Run</UButton>
            </div>
          </template>

          <div v-if="source" class="min-w-0">
            <p class="mb-2 text-sm font-medium text-highlighted">Filter</p>
            <FilterGroupEditor :group="filter" :fields="source.fields" />
          </div>

          <div class="min-w-0">
            <p class="mb-2 text-sm font-medium text-highlighted">Sort</p>
            <div class="flex flex-col gap-1.5">
              <div v-for="(s, i) in sort" :key="i" class="flex items-center gap-1">
                <USelect v-model="s.field" :items="fieldItems" size="sm" class="min-w-0 flex-1" aria-label="Sort field" />
                <UTooltip :text="s.descending ? 'Descending' : 'Ascending'">
                  <UButton size="sm" color="neutral" variant="outline" :icon="s.descending ? 'i-lucide-arrow-down-wide-narrow' : 'i-lucide-arrow-up-narrow-wide'"
                    :aria-label="s.descending ? 'Descending' : 'Ascending'" @click="s.descending = !s.descending" />
                </UTooltip>
                <UButton size="sm" color="neutral" variant="ghost" icon="i-lucide-x" aria-label="Remove sort" @click="sort.splice(i, 1)" />
              </div>
              <div><UButton size="xs" color="neutral" variant="ghost" icon="i-lucide-plus" @click="addSort">Sort by</UButton></div>
            </div>
          </div>

          <div class="flex min-h-48 min-w-0 flex-col gap-2">
            <div class="flex items-center justify-between gap-2">
              <UTooltip text="What runs on the database. Values show inline; the server sends them as parameters.">
                <p class="text-sm font-medium text-highlighted">{{ dialect }} query</p>
              </UTooltip>
              <UButton size="xs" color="neutral" variant="outline" icon="i-lucide-square-code" :disabled="!translation" @click="editTranslation">
                Edit as {{ schema.language === 'json' ? 'JSON' : 'SQL' }}
              </UButton>
            </div>
            <UAlert v-if="translateError" color="warning" variant="subtle" icon="i-lucide-triangle-alert" :title="translateError" />
            <UAlert v-for="w in translation?.warnings ?? []" :key="w" color="info" variant="subtle" icon="i-lucide-info" :title="w" />
            <CodeEditor :model-value="translation?.text ?? ''" :language="translation?.language ?? schema.language" read-only label="Translated query"
              class="min-h-40 flex-1" />
          </div>
        </UCard>

        <!-- Editor: the query in the provider's language replaces the builder -->
        <UCard v-else class="flex min-h-0 w-full flex-1 flex-col" :ui="{ header: 'py-3', body: 'flex min-h-0 flex-1 p-3 sm:p-3' }">
          <template #header>
            <div class="flex flex-wrap items-center justify-between gap-3">
              <p class="text-sm text-muted">
                {{ schema.language === 'json' ? 'A MongoDB command document, such as find or aggregate.' : `${dialect} SQL.` }}
                Ctrl+Enter runs it.
              </p>
              <div class="flex items-center gap-4">
                <USwitch v-if="schema.canWrite" v-model="allowWrites" label="Allow changes" size="sm" />
                <span v-else class="text-xs text-muted">Read-only. Only project owners can change data.</span>
                <UButton icon="i-lucide-play" :loading="busy" :disabled="!raw.trim()" @click="runRaw">Run</UButton>
              </div>
            </div>
          </template>
          <CodeEditor v-model="raw" :language="schema.language" :completions="completions" label="Query" class="min-h-0 w-full flex-1" @run="runRaw" />
        </UCard>
      </template>

      <template #resize-handle>
        <div class="group flex h-3 shrink-0 cursor-row-resize items-center justify-center" aria-label="Resize">
          <div class="h-1 w-12 rounded-full bg-accented transition-colors group-hover:bg-primary group-data-[resize-handle-state=drag]:bg-primary" />
        </div>
      </template>

      <template #results>
        <Results />
      </template>
    </USplitter>
  </div>
</template>
