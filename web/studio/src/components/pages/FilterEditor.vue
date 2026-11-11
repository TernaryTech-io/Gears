<script setup lang="ts">
// One filter of a data item, or a component's own: a field, a comparison, and a value that's fixed
// (one, two for Between, or a list) or another component's (skipped while it's empty).
import { computed } from 'vue'
import type { DataFilter, FilterOperator, PageDataField } from '../../api'
import { useBuilder } from './builder'
import { listValues, noValue, operatorLabels, twoValues } from './pageData'

const props = defineProps<{
  filter: DataFilter; fields: PageDataField[]; disabled?: boolean
  /** The component the filter is on, which can't take its own value. */
  self?: string | null
  label?: string
}>()
const emit = defineEmits<{ change: [filter: DataFilter]; remove: [] }>()
const builder = useBuilder()

const fieldItems = computed(() => props.fields.map(f => ({ label: f.name, value: f.name, description: f.type })))
const field = computed(() => props.fields.find(f => f.name === props.filter.field) ?? null)
const operatorItems = computed(() => (field.value?.operators ?? []).map(o => ({ label: operatorLabels[o], value: o })))
const set = (change: Partial<DataFilter>) => emit('change', { ...props.filter, ...change })
function chooseField(name: string | null | undefined) {
  const next = props.fields.find(f => f.name === name)
  if (next) set({ field: next.name, operator: next.operators.includes(props.filter.operator) ? props.filter.operator : next.operators[0]! })
}
const fromComponent = computed(() => props.filter.component != null)
function chooseValueSource(value: string | number | undefined) {
  set(value === 'component' ? { component: '', value: null, values: null } : { component: null, value: '', values: null })
}
// The page's inputs (components with a change event), other than the one it's on.
const componentItems = computed(() => [...builder.all()]
  .map(l => l.component)
  .filter(c => c.id !== props.self && builder.types.get(c.type)?.events.some(e => e.name === 'change'))
  .map(c => ({ label: c.name, value: c.name, description: builder.types.get(c.type)?.label })))
const placeholder = computed(() => {
  switch (field.value?.type) {
    case 'Date': return 'YYYY-MM-DD'
    case 'DateTime': return 'YYYY-MM-DDTHH:MM'
    case 'Time': return 'HH:MM'
    case 'Integer': case 'Decimal': case 'Double': return '0'
    default: return 'Value'
  }
})
</script>

<template>
  <div class="data-box">
    <div class="d-flex align-items-center gap-1">
      <span class="small fw-medium flex-fill">{{ label ?? 'Filter' }}</span>
      <TButton size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the filter" :disabled="disabled" @click="emit('remove')" />
    </div>
    <TSelect :model-value="filter.field" :items="fieldItems" size="sm" :disabled="disabled" :invalid="!field" aria-label="Filter field"
      @update:model-value="chooseField" />
    <TSelect :model-value="filter.operator" :items="operatorItems" size="sm" :disabled="disabled || !field" aria-label="Comparison"
      @update:model-value="v => v && set({ operator: v as FilterOperator, values: listValues(v as FilterOperator) || twoValues(v as FilterOperator) ? [] : null })" />
    <template v-if="!noValue(filter.operator)">
      <TTabs :model-value="fromComponent ? 'component' : 'fixed'" :items="[{ label: 'Fixed value', value: 'fixed' }, { label: 'A component', value: 'component' }]"
        variant="segmented" size="sm" :class="{ 'pe-none opacity-50': disabled }" @update:model-value="chooseValueSource" />
      <template v-if="fromComponent">
        <TSelect :model-value="filter.component || null" :items="componentItems" size="sm" placeholder="Choose an input" :disabled="disabled"
          aria-label="Component" @update:model-value="v => v && set({ component: v })" />
        <div class="small text-secondary">Its value filters the rows as it changes. While it's empty, the filter is skipped.</div>
      </template>
      <TInputTags v-else-if="listValues(filter.operator)" :model-value="filter.values ?? []" size="sm" placeholder="Add a value…" :disabled="disabled"
        aria-label="Values" @update:model-value="(v: string[]) => set({ values: v })" />
      <div v-else-if="twoValues(filter.operator)" class="d-flex align-items-center gap-1">
        <TInput :model-value="filter.values?.[0] ?? ''" size="sm" :placeholder="placeholder" :disabled="disabled" aria-label="From"
          @update:model-value="v => set({ values: [String(v ?? ''), filter.values?.[1] ?? ''] })" />
        <span class="small text-secondary">and</span>
        <TInput :model-value="filter.values?.[1] ?? ''" size="sm" :placeholder="placeholder" :disabled="disabled" aria-label="To"
          @update:model-value="v => set({ values: [filter.values?.[0] ?? '', String(v ?? '')] })" />
      </div>
      <TSelect v-else-if="field?.type === 'Boolean'" :model-value="filter.value ?? null" :items="[{ label: 'Yes', value: 'true' }, { label: 'No', value: 'false' }]"
        size="sm" :disabled="disabled" aria-label="Value" @update:model-value="v => set({ value: v ?? null })" />
      <TInput v-else :model-value="filter.value ?? ''" size="sm" :placeholder="placeholder" :disabled="disabled" aria-label="Value"
        @update:model-value="v => set({ value: String(v ?? '') })" />
    </template>
  </div>
</template>

<style scoped>
.data-box { display: flex; flex-direction: column; gap: 0.35rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.data-box :deep(.nav-segmented) { display: flex; width: 100%; flex-wrap: nowrap; }
.data-box :deep(.nav-segmented .nav-link) { flex: 1 1 0; justify-content: center; padding-inline: 0.25rem; white-space: nowrap; font-size: 0.625rem; }
</style>
