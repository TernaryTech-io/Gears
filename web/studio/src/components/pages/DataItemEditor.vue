<script setup lang="ts">
// One data item in the inspector: its name, its data source (the Project Database or an External
// Data Source), then a model or a shared saved query. A model has filters (all must hold; each a
// fixed value or another component's) and a sort its components start in. A saved query brings
// its own filter and sort. A model's item can load one record instead (Page-Records-Plan step 2):
// the one its Record id names ({{ page.params.id }}), found by Id or another field, read as
// {{ name.record.Field }}; one of the page's own can be the page's record ({{ page.record.Field }}).
// A model's item can include its relations (Related-Records-Plan step 3): each row then carries the
// related record (row.Client) or list (row.Tasks, row.TasksMore) as well as the key.
import { computed, ref, watch } from 'vue'
import type { DataFilter, DataItem } from '../../api'
import { useBuilder } from './builder'
import FilterEditor from './FilterEditor.vue'
import ExpressionInput from './ExpressionInput.vue'
import HandlerList from './HandlerList.vue'
import { fieldsFor, savesTo, usePageData } from './pageData'
// The code editor's own entry; Monaco loads the first time an editor is shown.
import CodeField from './CodeField.vue'
import { scriptCompletionsFor } from './scriptReference'

const props = defineProps<{ item: DataItem; disabled?: boolean; /** Opened from an Editable table, which edits a model of the Project Database. */ editsModel?: boolean }>()
const builder = useBuilder()
const data = usePageData()
const schema = computed(() => data?.schema.value ?? null)
const maxFilters = 10
// A transformer reads values and logs; it gets the rows it reshapes.
const transformCompletions = scriptCompletionsFor('transformer')

// The name, applied when it's valid (on Enter or leaving the field).
const name = ref(props.item.name)
watch(() => props.item.name, value => { name.value = value })
const nameProblem = computed(() => (name.value.trim() === props.item.name ? null : builder.nameProblem(name.value.trim(), props.item.id)))
function applyName() {
  const value = name.value.trim()
  if (!nameProblem.value && value !== props.item.name) builder.renameItem(props.item.id, value)
}

/** Reads other data: its filters and sort start over, and so do the columns of the components reading it. */
function reread(change: Partial<DataItem>) {
  builder.setItem(props.item.id, { ...change, filters: [], sort: null, include: null })
  for (const { component } of builder.usersOf(props.item.id)) {
    const columns = component.props?.columns
    if (Array.isArray(columns) && columns.length) builder.setProp(component.id, 'columns', [])
  }
}

const PROJECT = '@project'
const sourceItems = computed(() => (schema.value?.sources ?? []).map(s => ({
  label: s.label, value: s.name ?? PROJECT, description: s.name == null ? undefined : s.kind === 'Database' ? (s.writable ? 'Database, read and written live' : 'Database, read live') : s.kind === 'Csv' ? 'CSV file' : 'Excel workbook'
})))
const source = computed(() => schema.value?.sources.find(s => s.name === (props.item.source ?? null)) ?? null)
function chooseSource(value: string | null | undefined) {
  const next = !value || value === PROJECT ? null : value
  if (next !== (props.item.source ?? null)) reread({ source: next, model: null, query: null })
}
const modeItems = [{ label: 'Model', value: 'model' }, { label: 'Saved query', value: 'query' }]
// A saved query, chosen or not yet (its id is empty until one is).
const queryMode = computed(() => props.item.query != null)
function chooseMode(value: string | number | undefined) {
  if ((value === 'query') !== queryMode.value) reread({ model: null, query: value === 'query' ? '' : null })
}
const modelItems = computed(() => (source.value?.models ?? []).map(m => ({ label: m.name, value: m.name })))
const queryItems = computed(() => (schema.value?.queries ?? []).filter(q => q.source === (props.item.source ?? null))
  .map(q => ({ label: q.name, value: q.id, description: q.summarizes ? `${q.model}, summarized` : q.model })))
const query = computed(() => schema.value?.queries.find(q => q.id === props.item.query) ?? null)
const missingModel = computed(() => !!schema.value && !!props.item.model && !modelItems.value.some(m => m.value === props.item.model))
const missingQuery = computed(() => !!schema.value && !!props.item.query && !query.value)
/** An Editable table can't edit what this reads. */
const readOnlyForTable = computed(() => props.editsModel && !savesTo(schema.value, props.item))

// What it can filter and sort on (not Files).
const fields = computed(() => fieldsFor(schema.value, { source: props.item.source ?? null, model: props.item.query ? null : props.item.model, query: props.item.query || null })
  .filter(f => f.operators.length > 0))
const fieldItems = computed(() => fields.value.map(f => ({ label: f.name, value: f.name, description: f.type })))

// ---- Filters ----
const filters = computed(() => props.item.filters ?? [])
const setFilters = (next: DataFilter[], coalesce?: string) => builder.setItem(props.item.id, { filters: next }, coalesce)
function addFilter() {
  const field = fields.value.find(f => f.type === 'Text') ?? fields.value[0]
  if (field) setFilters([...filters.value, { field: field.name, operator: field.operators.includes('Equals') ? 'Equals' : field.operators[0]!, value: '' }])
}

// ---- One record ----
const loadItems = [{ label: 'Rows', value: 'rows' }, { label: 'One record', value: 'one' }]
const owner = computed(() => builder.locateItem(props.item.id)?.owner ?? null)
function chooseLoads(value: string | number | undefined) {
  if (value === 'one') builder.setItem(props.item.id, { one: true, recordId: props.item.recordId ?? '{{ page.params.id }}' })
  else builder.setItem(props.item.id, { one: false, recordId: null, recordField: null, pageRecord: false })
}
// The fields it can be found by: its key first, then the rest that can be compared as equal.
const keyItems = computed(() => [{ label: 'Id', value: '' }, ...fields.value.filter(f => f.name !== 'Id' && f.operators.includes('Equals')).map(f => ({ label: f.name, value: f.name, description: f.type }))])
function choosePageRecord(on: boolean) {
  // One per page: marking this one unmarks the others.
  if (on) for (const other of builder.page.value.data ?? []) if (other.id !== props.item.id && other.pageRecord) builder.setItem(other.id, { pageRecord: false })
  builder.setItem(props.item.id, { pageRecord: on })
}

// ---- Included relations ----
const includes = computed(() => (props.item.query ? [] : source.value?.models.find(m => m.name === props.item.model)?.includes ?? []))
const includeItems = computed(() => includes.value.map(i => ({ label: i.name, value: i.name, description: i.many ? `${i.target} list` : i.target })))
/** What it includes that its model can't (any more). */
const missingIncludes = computed(() => (props.item.include ?? []).filter(n => !includes.value.some(i => i.name === n)))
function chooseIncludes(value: unknown) {
  const next = Array.isArray(value) ? value.map(String) : []
  builder.setItem(props.item.id, { include: next.length ? next : null })
}
/** How a row reads the first one it includes, for the hint. */
const includeHint = computed(() => {
  const first = includes.value.find(i => (props.item.include ?? []).includes(i.name))
  return first ? (first.many ? `row.${first.name} (a list), row.${first.name}More` : `row.${first.name}.Field`) : null
})

// ---- The sort ----
const sort = computed(() => props.item.sort ?? null)
function addSort() {
  const field = fields.value[0]
  if (field) builder.setItem(props.item.id, { sort: { field: field.name, descending: false } })
}
</script>

<template>
  <div class="data-item vstack gap-2">
    <TFormField label="Name" :error="nameProblem ?? undefined" class="mb-0" description="Components choose it by this.">
      <TInput v-model="name" size="sm" class="font-monospace" :disabled="disabled" :invalid="!!nameProblem" aria-label="Data item name"
        @keydown.enter="applyName" @blur="applyName" />
    </TFormField>
    <TAlert v-if="data?.error.value" color="error" :title="data.error.value" class="mb-0" />
    <TSkeleton v-else-if="!schema" :lines="2" />
    <template v-else>
      <TSelect :model-value="item.source ?? PROJECT" :items="sourceItems" size="sm" :disabled="disabled" aria-label="Data source" @update:model-value="chooseSource" />
      <TTabs :model-value="queryMode ? 'query' : 'model'" :items="modeItems" variant="segmented" size="sm" :class="{ 'pe-none opacity-50': disabled }"
        @update:model-value="chooseMode" />
      <div v-if="readOnlyForTable" class="small text-danger">An Editable table edits a model of the Project Database or a read-write database. This reads something read-only.</div>

      <template v-if="!queryMode">
        <TSelect :model-value="item.model" :items="modelItems" size="sm" placeholder="Choose a model" :disabled="disabled" :invalid="missingModel" aria-label="Model"
          @update:model-value="v => v && v !== item.model && reread({ model: v, query: null })" />
        <div v-if="missingModel" class="small text-danger">{{ source?.label }} has no model {{ item.model }} now.</div>
        <div v-else-if="!modelItems.length" class="small text-secondary">{{ source?.label }} has no models yet.</div>
      </template>
      <template v-else>
        <TSelect :model-value="item.query || null" :items="queryItems" size="sm" placeholder="Choose a saved query" :disabled="disabled" :invalid="missingQuery"
          aria-label="Saved query" @update:model-value="v => v && v !== item.query && reread({ query: v, model: null })" />
        <div v-if="missingQuery" class="small text-danger">That query is gone, or isn't shared any more.</div>
        <div v-else-if="!queryItems.length" class="small text-secondary">No shared queries on {{ source?.label }}. Save one in Queries and share it.</div>
        <div v-else-if="query" class="small text-secondary">Its filter and sort are the query's own{{ query.summarizes ? ', and its rows are its groups' : '' }}.</div>
      </template>

      <template v-if="item.model && !queryMode">
        <TTabs :model-value="item.one ? 'one' : 'rows'" :items="loadItems" variant="segmented" size="sm" :class="{ 'pe-none opacity-50': disabled }"
          aria-label="Loads" @update:model-value="chooseLoads" />
        <template v-if="item.one">
          <TFormField label="Record id" required class="mb-0" description="Which record: {{ page.params.id }} opens the one the address names.">
            <ExpressionInput :model-value="item.recordId ?? ''" :from="owner" whole placeholder="{{ page.params.id }}" aria-label="Record id" :disabled="disabled"
              @update:model-value="v => builder.setItem(item.id, { recordId: v || null }, `${item.id}.recordId`)" />
          </TFormField>
          <TFormField label="Found by" class="mb-0" description="The field that holds it: Id, or another that's one per record (a code, a slug).">
            <TSelect :model-value="item.recordField ?? ''" :items="keyItems" size="sm" :disabled="disabled" aria-label="Found by"
              @update:model-value="v => builder.setItem(item.id, { recordField: v ? String(v) : null })" />
          </TFormField>
          <TSwitch v-if="!owner" :model-value="!!item.pageRecord" :disabled="disabled" label="The page's record" class="mb-0"
            description="Read anywhere on the page, its modules and footer too, as {{ page.record.Name }}." @update:model-value="v => choosePageRecord(!!v)" />
          <div class="small text-secondary">Read it as <code v-pre>{{</code> <code>{{ item.pageRecord ? 'page' : item.name }}.record.Field</code> <code v-pre>}}</code>; <code>{{ item.name }}.found</code> says whether there's one.</div>
        </template>
        <TFormField v-if="includes.length || item.include?.length" label="Include" class="mb-0"
          description="Related records each row carries, as well as their key. A list holds at most 100.">
          <TSelectMenu :model-value="item.include ?? []" :items="includeItems" multiple size="sm" placeholder="None" :disabled="disabled"
            aria-label="Include" @update:model-value="chooseIncludes" />
        </TFormField>
        <div v-if="missingIncludes.length" class="small text-danger">{{ item.model }} can't include {{ missingIncludes.join(', ') }} now.</div>
        <div v-else-if="includeHint" class="small text-secondary">A row reads it as <code>{{ includeHint }}</code>{{ item.one ? `, the record as ${item.pageRecord ? 'page' : item.name}.record.${includeHint.slice(4)}` : '' }}.</div>
        <FilterEditor v-for="(f, i) in filters" :key="i" :filter="f" :fields="fields" :disabled="disabled" :label="filters.length > 1 ? `Filter ${i + 1}` : 'Filter'"
          expressions :from="owner"
          @change="next => setFilters(filters.map((x, j) => (j === i ? next : x)), `${item.id}.filter${i}`)"
          @remove="setFilters(filters.filter((_, j) => j !== i))" />
        <div v-if="filters.length > 1" class="small text-secondary">Rows meet every filter.</div>
        <TButton v-if="filters.length < maxFilters" size="sm" variant="outline" color="neutral" icon="filter" :label="filters.length ? 'Add another filter' : 'Add a filter'"
          :disabled="disabled || !fields.length" @click="addFilter" />

        <div v-if="sort" class="sort-box">
          <div class="d-flex align-items-center gap-1">
            <span class="small fw-medium flex-fill">Sort</span>
            <TButton size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the sort" :disabled="disabled" @click="builder.setItem(item.id, { sort: null })" />
          </div>
          <TSelect :model-value="sort.field" :items="fieldItems" size="sm" :disabled="disabled" :invalid="!fields.some(f => f.name === sort!.field)"
            aria-label="Sort field" @update:model-value="v => v && builder.setItem(item.id, { sort: { field: v, descending: sort!.descending } })" />
          <TTabs :model-value="sort.descending ? 'desc' : 'asc'" :items="[{ label: 'Ascending', value: 'asc' }, { label: 'Descending', value: 'desc' }]"
            variant="segmented" size="sm" :class="{ 'pe-none opacity-50': disabled }"
            @update:model-value="v => builder.setItem(item.id, { sort: { field: sort!.field, descending: v === 'desc' } })" />
          <div class="small text-secondary">The order its components start in, unless one has its own.</div>
        </div>
        <TButton v-else size="sm" variant="outline" color="neutral" icon="arrows-sort" label="Add a sort" :disabled="disabled || !fields.length" @click="addSort" />
      </template>

      <!-- Its transformer: a script reshaping the rows its components get. -->
      <div class="vstack gap-1">
        <div class="d-flex align-items-center gap-1">
          <span class="small fw-medium flex-fill">Transformer</span>
          <TButton v-if="item.transform != null" size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the transformer" :disabled="disabled"
            @click="builder.setItem(item.id, { transform: null })" />
        </div>
        <template v-if="item.transform != null">
          <div class="small text-secondary">JavaScript, in the sandbox: <code>rows</code> is what a component read (rows, a chart's groups, a card's totals); return the rows it gets. <code>await gears.get(…)</code> reads a value; <code>console.log</code> goes to the Console below the canvas.</div>
          <CodeField :model-value="item.transform ?? ''" language="javascript" :completions="transformCompletions" label="Transformer"
            :title="`${item.name}: transformer`" reference="transformers" :read-only="disabled"
            @update:model-value="(v: string) => builder.setItem(item.id, { transform: v }, `${item.id}.transform`)" />
        </template>
        <TButton v-else size="sm" variant="outline" color="neutral" icon="code" label="Add a transformer" :disabled="disabled" class="align-self-start"
          @click="builder.setItem(item.id, { transform: 'return rows.map(row => ({ ...row }))' })" />
      </div>

      <!-- Its event handlers, and what others' can call. -->
      <div class="vstack gap-1">
        <div class="small fw-medium">Event handlers</div>
        <div class="small text-secondary">
          It reports <code v-for="e in builder.catalog.dataItem.events" :key="e.name" class="me-1" :title="e.description">{{ e.name }}</code>
          when the components reading it have loaded. Handlers can call
          <code v-for="m in builder.catalog.dataItem.methods" :key="m.name" :title="m.description">{{ item.name }}.{{ m.name }}()</code>.
        </div>
        <HandlerList :handlers="item.events ?? []" :type="builder.catalog.dataItem" :component="null" :items="builder.itemsFor({ kind: 'item', id: item.id })"
          :level="0" :disabled="disabled" @change="(next, coalesce) => builder.setHandlers({ kind: 'item', id: item.id }, next, coalesce)" />
      </div>
    </template>
  </div>
</template>

<style scoped>
.sort-box { display: flex; flex-direction: column; gap: 0.35rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.data-item :deep(.nav-segmented) { display: flex; width: 100%; flex-wrap: nowrap; }
.data-item :deep(.nav-segmented .nav-link) { flex: 1 1 0; justify-content: center; padding-inline: 0.25rem; white-space: nowrap; font-size: 0.625rem; }
</style>
