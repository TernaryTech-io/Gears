<script setup lang="ts">
// A component's data in the inspector (the Data property kind): the page's data item it reads
// (one of a kind it takes, chosen or made here in the setup modal) and how the component shows it:
// rows per page, its filters (ANDed together) and its sort.
import { computed, ref } from 'vue'
import { kindOf, type DataBinding, type DataFilter, type DataItem, type JsonValue, type PageComponent, type PropertyDefinition } from '../../api'
import { useBuilder } from './builder'
import DataItemModal from './DataItemModal.vue'
import FilterEditor from './FilterEditor.vue'
import { bindingOf, fieldsFor, kindLabels, kindsFor, maxFilters, ownBindingOf, pageSizes, savesTo, useDataScope, usePageData } from './pageData'
import { isChart } from './charts/chartData'
// The code editor's own entry; Monaco loads the first time an editor is shown.
import CodeField from './CodeField.vue'
import { scriptCompletionsFor } from './scriptReference'

const props = defineProps<{ definition: PropertyDefinition; component: PageComponent; value: JsonValue | undefined; disabled?: boolean }>()
const emit = defineEmits<{ change: [value: JsonValue] }>()
const builder = useBuilder()
const data = usePageData()
const scope = useDataScope(() => props.component)

const own = computed(() => ownBindingOf(props.value))
const binding = computed(() => bindingOf(props.value, scope))
const item = computed(() => binding.value.dataItem)
/** A chart's rows are its groups: no pages or sort of its own (its Series set the order). */
const chart = computed(() => isChart(props.component.type) || ['statCard', 'trendCard'].includes(props.component.type))
// An Editable table and a Form save to a model of the Project Database or a read-write database; a form reads one record, so it has no pages, filter or sort.
const form = computed(() => props.component.type === 'form')
const editsModel = computed(() => props.component.type === 'editableTable' || form.value)
const schema = computed(() => data?.schema.value ?? null)
/** The setup modal: open on its item (null for a new one). */
const modalOpen = ref(false)
const modalItem = ref<string | null>(null)
/** The kinds of item it takes: a form a Record item, the others a Model or Query item. */
const accepts = computed(() => kindsFor(props.component.type))
// A transformer reads values and logs; it gets the rows it reshapes.
const transformCompletions = scriptCompletionsFor('transformer')

function set(change: Partial<DataBinding>) {
  const next: Record<string, JsonValue> = {}
  for (const [k, v] of Object.entries({ ...own.value, ...change })) if (v !== null && v !== undefined) next[k] = v as JsonValue
  emit('change', next)
}

const readOnly = (i: DataItem) => !savesTo(schema.value, i)
function describe(i: DataItem) {
  const what = i.parent ? `through ${i.relation}` : kindOf(i) === 'query' ? schema.value?.queries.find(q => q.id === i.query)?.name ?? 'A saved query'
    : i.model ? (i.source ? `${i.model} · ${i.source}` : i.model) : 'Reads nothing yet'
  return `${kindLabels[kindOf(i)]} · ${what}`
}
const itemChoices = computed(() => scope.items.value
  .filter(i => i.name === own.value.item || (accepts.value.includes(kindOf(i)) && (!editsModel.value || !readOnly(i))))
  .map(i => ({ label: i.name, value: i.name, description: describe(i) })))
/** Its item is of a kind it doesn't take. */
const wrongKind = computed(() => !!item.value && !accepts.value.includes(kindOf(item.value)))
const readsSame = (a: DataItem | null, b: DataItem | null) => !!a && !!b && (a.source ?? null) === (b.source ?? null) && (a.model ?? null) === (b.model ?? null) && (a.query ?? null) === (b.query ?? null)
/** Other data, other fields: its columns, filters and sort start over. */
function choose(name: string | null | undefined) {
  if (!name || name === own.value.item) return
  const next = scope.items.value.find(i => i.name === name) ?? null
  const same = readsSame(item.value, next)
  set({ item: name, ...(same ? {} : { filters: [], sort: null }) })
  const columns = builder.prop(props.component, 'columns')
  if (!same && Array.isArray(columns) && columns.length) builder.setProp(props.component.id, 'columns', [])
}
function create() {
  modalItem.value = null
  modalOpen.value = true
}
function edit() {
  modalItem.value = item.value?.id ?? null
  modalOpen.value = true
}
/** A new item, made in the modal, is the one it reads. */
function saved(made: DataItem) {
  if (!modalItem.value) choose(made.name)
}
const readers = computed(() => (item.value ? builder.usersOf(item.value.id).length : 0))

// What it can filter and sort on (not Files).
const fields = computed(() => fieldsFor(schema.value, binding.value).filter(f => f.operators.length > 0))
const fieldItems = computed(() => fields.value.map(f => ({ label: f.name, value: f.name, description: f.type })))
const pageSizeItems = pageSizes.map(s => ({ label: s ? String(s) : 'No pages', value: s }))
const missing = computed(() => !!own.value.item && !item.value)

function addFilter() {
  const field = fields.value.find(f => f.type === 'Text') ?? fields.value[0]
  if (field) set({ filters: [...own.value.filters, { field: field.name, operator: field.operators.includes('Equals') ? 'Equals' : field.operators[0]!, value: '' }] })
}
const setFilter = (index: number, filter: DataFilter) => set({ filters: own.value.filters.map((f, i) => (i === index ? filter : f)) })
const removeFilter = (index: number) => set({ filters: own.value.filters.filter((_, i) => i !== index) })
const sort = computed(() => own.value.sort)
function addSort() {
  const field = fields.value[0]
  if (field) set({ sort: { field: field.name, descending: false } })
}
</script>

<template>
  <div class="data-field vstack gap-2">
    <div class="d-flex align-items-center">
      <label class="property-label">{{ definition.label }}
        <TTooltip v-if="definition.help" :text="definition.help"><TIcon name="info-circle" class="text-secondary" /></TTooltip>
      </label>
    </div>
    <div class="d-flex gap-1">
      <TSelect :model-value="own.item" :items="itemChoices" size="sm" class="flex-fill" :placeholder="itemChoices.length ? 'Choose a data item' : 'No data items yet'"
        :disabled="disabled" :invalid="missing" aria-label="Data item" @update:model-value="choose" />
      <TButton v-if="item" size="sm" variant="outline" color="neutral" icon="pencil" square :aria-label="`Edit ${item.name}`" :disabled="disabled" @click="edit" />
    </div>
    <div v-if="missing" class="small text-danger">The page has no data item {{ own.item }} now.</div>
    <div v-else-if="wrongKind" class="small text-danger">{{ form ? `A form edits one record: choose a Record item, not ${item!.name}.` : `${item!.name} is a Record item, one record: this shows rows, from a Model or Query item.` }}</div>
    <div v-else-if="item && readers > 1" class="small text-secondary">{{ readers }} components read {{ item.name }}: a change to it changes theirs.</div>
    <TButton size="sm" variant="ghost" color="primary" icon="plus" label="New data item…" class="align-self-start" :disabled="disabled" @click="create" />
    <div v-if="editsModel" class="small text-secondary">A model of the Project Database or a read-write database, saved through the environment's app.</div>
    <DataItemModal v-model:open="modalOpen" :item-id="modalItem" :accepts="accepts" :saves="editsModel" :disabled="disabled" @saved="saved" />

    <template v-if="item && (binding.model || binding.query) && !chart && !form">
      <div class="data-row">
        <span class="small text-secondary">Rows per page</span>
        <TSelect :model-value="own.pageSize" :items="pageSizeItems" size="sm" :disabled="disabled" aria-label="Rows per page"
          @update:model-value="v => v != null && set({ pageSize: v })" />
      </div>
      <div v-if="own.pageSize === 0" class="small text-secondary">Shows the first rows, up to the environment's result limit.</div>
    </template>

    <template v-if="item && binding.model && !form">
      <FilterEditor v-for="(f, i) in own.filters" :key="i" :filter="f" :fields="fields" :self="component.id" :disabled="disabled" :label="`Filter ${i + 1}`"
        expressions :from="component"
        @change="next => setFilter(i, next)" @remove="removeFilter(i)" />
      <TButton v-if="own.filters.length < maxFilters" size="sm" variant="outline" color="neutral" icon="filter" label="Add a filter"
        :disabled="disabled || !fields.length" @click="addFilter" />

      <template v-if="!chart">
        <div v-if="sort" class="item-box">
          <div class="d-flex align-items-center gap-1">
            <span class="small fw-medium flex-fill">Its own sort</span>
            <TButton size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the sort" :disabled="disabled" @click="set({ sort: null })" />
          </div>
          <TSelect :model-value="sort.field" :items="fieldItems" size="sm" :disabled="disabled" :invalid="!fields.some(f => f.name === sort!.field)"
            aria-label="Sort field" @update:model-value="v => v && set({ sort: { field: v, descending: sort!.descending } })" />
          <TTabs :model-value="sort.descending ? 'desc' : 'asc'" :items="[{ label: 'Ascending', value: 'asc' }, { label: 'Descending', value: 'desc' }]"
            variant="segmented" size="sm" :class="{ 'pe-none opacity-50': disabled }"
            @update:model-value="v => set({ sort: { field: sort!.field, descending: v === 'desc' } })" />
        </div>
        <TButton v-else size="sm" variant="outline" color="neutral" icon="arrows-sort" label="Add a sort"
          :disabled="disabled || !fields.length" @click="addSort" />
      </template>
    </template>

    <!-- Its transformer: a script reshaping the rows it gets. -->
    <div v-if="item && !form" class="vstack gap-1">
      <div class="d-flex align-items-center gap-1">
        <span class="small fw-medium flex-fill">Transformer</span>
        <TButton v-if="own.transform != null" size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the transformer" :disabled="disabled"
          @click="set({ transform: null })" />
      </div>
      <template v-if="own.transform != null">
        <div class="small text-secondary">JavaScript, in the sandbox: <code>rows</code> is what it read (rows, a chart's groups, a card's totals); return the rows it shows. <code>await gears.get(…)</code> reads a value; <code>console.log</code> goes to the Console below the canvas.</div>
        <CodeField :model-value="own.transform ?? ''" language="javascript" :completions="transformCompletions" label="Transformer"
          :title="`${component.name}: transformer`" reference="transformers" :read-only="disabled"
          @update:model-value="(v: string) => set({ transform: v })" />
      </template>
      <TButton v-else size="sm" variant="outline" color="neutral" icon="code" label="Add a transformer" :disabled="disabled" class="align-self-start"
        @click="set({ transform: 'return rows.map(row => ({ ...row }))' })" />
    </div>
  </div>
</template>

<style scoped>
.property-label { display: inline-flex; align-items: center; gap: 0.25rem; font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
.data-row { display: grid; grid-template-columns: 8.75rem minmax(0, 1fr); align-items: center; gap: 0.5rem; }
.item-box { display: flex; flex-direction: column; gap: 0.35rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); background: var(--tblr-bg-surface-secondary); }
.data-field :deep(.nav-segmented) { display: flex; width: 100%; flex-wrap: nowrap; }
.data-field :deep(.nav-segmented .nav-link) { flex: 1 1 0; justify-content: center; padding-inline: 0.25rem; white-space: nowrap; font-size: 0.625rem; }
</style>
