<script setup lang="ts">
// A container's filters, in the inspector's Data tab (Page-Data-Plan Q2): each on a model (of the
// Project Database or an External Data Source), with a field, a comparison and a value that's fixed,
// a component's or an expression's (worked out where the container is). Every component inside the
// container that reads a Model item of that model adds them to its own filters: a dashboard's date
// range, say. Each says which components it reaches.
import { computed } from 'vue'
import { kindOf, type ContainerFilter, type DataFilter, type JsonValue, type PageComponent, type PropertyDefinition } from '../../api'
import { useBuilder } from './builder'
import FilterEditor from './FilterEditor.vue'
import { containerFiltersOf, fieldsFor, maxFilters, usePageData } from './pageData'

const props = defineProps<{ definition: PropertyDefinition; value: JsonValue | undefined; component: PageComponent; disabled?: boolean }>()
const emit = defineEmits<{ change: [value: JsonValue] }>()
const builder = useBuilder()
const data = usePageData()
const schema = computed(() => data?.schema.value ?? null)

const filters = computed(() => containerFiltersOf(props.value))
/** A model as a choice: by its name, and its source's when it isn't the Project Database's. */
const SEP = '\u0000'
const keyOf = (model: string, source: string | null | undefined) => `${source ?? ''}${SEP}${model}`
const modelItems = computed(() => (schema.value?.sources ?? []).flatMap(s => s.models.map(m => ({
  label: s.name ? `${m.name} · ${s.label}` : m.name, value: keyOf(m.name, s.name)
}))))
/** The models the page's Model items read, which a new filter starts from. */
const pageModels = computed(() => (builder.page.value.data ?? []).filter(i => kindOf(i) === 'model' && i.model))

/** The components inside it that a filter on `model` reaches: those reading a Model item of it. */
function reached(f: ContainerFilter): string[] {
  const names: string[] = []
  for (const { component } of builder.all()) {
    if (component.id === props.component.id || !builder.within(component.id, props.component.id)) continue
    for (const p of builder.types.get(component.type)?.properties ?? []) {
      if (p.kind !== 'Data') continue
      const v = component.props?.[p.key]
      const name = v && typeof v === 'object' && !Array.isArray(v) && typeof v.item === 'string' ? v.item : null
      const item = name ? (builder.page.value.data ?? []).find(i => i.name === name) : null
      if (item && kindOf(item) === 'model' && item.model === f.model && (item.source ?? null) === (f.source ?? null) && !names.includes(component.name)) names.push(component.name)
    }
  }
  return names
}

const write = (next: ContainerFilter[]) => emit('change', next.map(f => ({ ...f, ...(f.source ? {} : { source: undefined }) })) as unknown as JsonValue)
function add() {
  const first = pageModels.value[0]
  const source = first?.source ?? schema.value?.sources[0]?.name ?? null
  const model = first?.model ?? schema.value?.sources[0]?.models[0]?.name
  const field = fieldsFor(schema.value, { source, model: model ?? null, query: null })[0]
  if (!model || !field) return
  write([...filters.value, { model, ...(source ? { source } : {}), field: field.name, operator: field.operators.includes('Equals') ? 'Equals' : field.operators[0]!, value: '' }])
}
function chooseModel(index: number, key: string | number | null | undefined) {
  const [source, model] = String(key ?? '').split(SEP)
  const field = fieldsFor(schema.value, { source: source || null, model: model ?? null, query: null })[0]
  if (!model || !field) return
  write(filters.value.map((f, i) => (i === index
    ? { model, ...(source ? { source } : {}), field: field.name, operator: field.operators.includes('Equals') ? 'Equals' : field.operators[0]!, value: '' }
    : f)))
}
function setFilter(index: number, filter: DataFilter) {
  write(filters.value.map((f, i) => (i === index ? { ...filter, model: f.model, ...(f.source ? { source: f.source } : {}) } : f)))
}
const remove = (index: number) => write(filters.value.filter((_, i) => i !== index))
</script>

<template>
  <div class="vstack gap-2">
    <div class="small text-secondary">Filters on a model, for every component inside that reads a Model item of it, on top of its own.</div>
    <div v-for="(f, i) in filters" :key="i" class="vstack gap-1">
      <TSelect :model-value="keyOf(f.model, f.source)" :items="modelItems" size="sm" :disabled="disabled" :aria-label="`Filter ${i + 1} model`"
        @update:model-value="v => chooseModel(i, v)" />
      <FilterEditor :filter="f" :fields="fieldsFor(schema, { source: f.source ?? null, model: f.model, query: null })" :disabled="disabled"
        :label="`Filter ${i + 1}`" expressions :from="component" @change="next => setFilter(i, next)" @remove="remove(i)" />
      <div class="small text-secondary">{{ reached(f).length ? `Filters ${reached(f).join(', ')}.` : `Nothing inside reads ${f.model} rows yet.` }}</div>
    </div>
    <TButton v-if="filters.length < maxFilters" size="sm" variant="outline" color="neutral" icon="filter" label="Add a filter"
      :disabled="disabled || !schema" @click="add" />
  </div>
</template>
