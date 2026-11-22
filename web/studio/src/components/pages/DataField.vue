<script setup lang="ts">
// A component's data in the inspector (the Data property kind): the page's data item it reads
// (chosen, or a new one made here), which can be edited in place, and how the component shows it:
// rows per page, a filter of its own (ANDed with the item's) and a sort (instead of the item's).
import { computed, ref } from 'vue'
import type { DataBinding, DataItem, JsonValue, PageComponent, PropertyDefinition } from '../../api'
import { useBuilder } from './builder'
import DataItemEditor from './DataItemEditor.vue'
import FilterEditor from './FilterEditor.vue'
import { bindingOf, fieldsFor, ownBindingOf, pageSizes, savesTo, useDataScope, usePageData } from './pageData'
import { isChart } from './charts/chartData'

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
const editing = ref(false)

function set(change: Partial<DataBinding>) {
  const next: Record<string, JsonValue> = {}
  for (const [k, v] of Object.entries({ ...own.value, ...change })) if (v !== null && v !== undefined) next[k] = v as JsonValue
  emit('change', next)
}

const readOnly = (i: DataItem) => !savesTo(schema.value, i)
function describe(i: DataItem) {
  if (i.query) return schema.value?.queries.find(q => q.id === i.query)?.name ?? 'A saved query'
  if (i.model) return i.source ? `${i.model} · ${i.source}` : i.model
  return 'Reads nothing yet'
}
const itemChoices = computed(() => scope.items.value
  .filter(i => !editsModel.value || !readOnly(i) || i.name === own.value.item)
  .map(i => {
    const owner = builder.locateItem(i.id)?.owner
    return { label: i.name, value: i.name, description: owner ? `${describe(i)} · in ${owner.name}` : describe(i) }
  }))
const readsSame = (a: DataItem | null, b: DataItem | null) => !!a && !!b && (a.source ?? null) === (b.source ?? null) && (a.model ?? null) === (b.model ?? null) && (a.query ?? null) === (b.query ?? null)
/** Other data, other fields: its columns, filter and sort start over. */
function choose(name: string | null | undefined) {
  if (!name || name === own.value.item) return
  const next = scope.items.value.find(i => i.name === name) ?? null
  const same = readsSame(item.value, next)
  set({ item: name, ...(same ? {} : { filter: null, sort: null }) })
  const columns = builder.prop(props.component, 'columns')
  if (!same && Array.isArray(columns) && columns.length) builder.setProp(props.component.id, 'columns', [])
}
/** Where a new data item can go, nearest first: the containers and panels this is in, then the page. */
const owners = computed(() => builder.dataOwners(props.component.id).filter(o => o?.id !== props.component.id))
const ownerLabel = (o: PageComponent | null) => (o ? `In ${o.name}` : 'On the page')
function create(ownerId: string | null) {
  const made = builder.addItem({}, ownerId)
  if (!made) return
  choose(made.name)
  editing.value = true
}
/** Where the chosen item is: a container's or panel's name, or the page. */
const whereOf = (i: DataItem) => {
  const at = builder.locateItem(i.id)
  return at?.owner ? `${at.owner.name}'s` : "the page's"
}
const readers = computed(() => (item.value ? builder.usersOf(item.value.id).length : 0))

// What it can filter and sort on (not Files).
const fields = computed(() => fieldsFor(schema.value, binding.value).filter(f => f.operators.length > 0))
const fieldItems = computed(() => fields.value.map(f => ({ label: f.name, value: f.name, description: f.type })))
const pageSizeItems = pageSizes.map(s => ({ label: s ? String(s) : 'No pages', value: s }))
const missing = computed(() => !!own.value.item && !item.value)

function addFilter() {
  const field = fields.value.find(f => f.type === 'Text') ?? fields.value[0]
  if (field) set({ filter: { field: field.name, operator: field.operators.includes('Equals') ? 'Equals' : field.operators[0]!, value: '' } })
}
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
      <TButton v-if="item" size="sm" :variant="editing ? 'solid' : 'outline'" color="neutral" icon="pencil" square :aria-label="`Edit ${item.name}`"
        :aria-pressed="editing" @click="editing = !editing" />
    </div>
    <div v-if="missing" class="small text-danger">The page has no data item {{ own.item }} now.</div>
    <template v-if="!item || !editing">
      <TButton v-if="owners.length === 1" size="sm" variant="ghost" color="primary" icon="plus" label="New data item…" class="align-self-start" :disabled="disabled"
        @click="create(null)" />
      <TDropdown v-else :items="[owners.map(o => ({ label: ownerLabel(o), icon: o ? 'box' : 'file', onSelect: () => create(o?.id ?? null) }))]" class="align-self-start">
        <TButton size="sm" variant="ghost" color="primary" icon="plus" trailing-icon="chevron-down" label="New data item…" :disabled="disabled" />
      </TDropdown>
    </template>
    <div v-if="editsModel" class="small text-secondary">A model of the Project Database, saved through the environment's app.</div>

    <div v-if="item && editing" class="item-box">
      <div class="small text-secondary">Editing {{ whereOf(item) }} data item {{ item.name }}{{ readers > 1 ? `, which ${readers} components read` : '' }}.</div>
      <DataItemEditor :item="item" :disabled="disabled" :edits-model="editsModel" />
    </div>

    <template v-if="item && (binding.model || binding.query) && !chart && !form">
      <div class="data-row">
        <span class="small text-secondary">Rows per page</span>
        <TSelect :model-value="own.pageSize" :items="pageSizeItems" size="sm" :disabled="disabled" aria-label="Rows per page"
          @update:model-value="v => v != null && set({ pageSize: v })" />
      </div>
      <div v-if="own.pageSize === 0" class="small text-secondary">Shows the first rows, up to the environment's result limit.</div>
    </template>

    <template v-if="item && binding.model && !form">
      <FilterEditor v-if="own.filter" :filter="own.filter" :fields="fields" :self="component.id" :disabled="disabled" label="Its own filter"
        @change="f => set({ filter: f })" @remove="set({ filter: null })" />
      <TButton v-else size="sm" variant="outline" color="neutral" icon="filter" label="Add a filter of its own" :disabled="disabled || !fields.length" @click="addFilter" />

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
        <TButton v-else size="sm" variant="outline" color="neutral" icon="arrows-sort" :label="binding.itemSort ? `Sort its own way (${item.name} sorts by ${binding.itemSort.field})` : 'Add a sort'"
          :disabled="disabled || !fields.length" @click="addSort" />
      </template>
    </template>
  </div>
</template>

<style scoped>
.property-label { display: inline-flex; align-items: center; gap: 0.25rem; font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
.data-row { display: grid; grid-template-columns: 8.75rem minmax(0, 1fr); align-items: center; gap: 0.5rem; }
.item-box { display: flex; flex-direction: column; gap: 0.35rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); background: var(--tblr-bg-surface-secondary); }
.data-field :deep(.nav-segmented) { display: flex; width: 100%; flex-wrap: nowrap; }
.data-field :deep(.nav-segmented .nav-link) { flex: 1 1 0; justify-content: center; padding-inline: 0.25rem; white-space: nowrap; font-size: 0.625rem; }
</style>
