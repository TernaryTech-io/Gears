<script setup lang="ts">
// A card's total in the inspector (the Total property kind): how its data's rows are totaled (a
// count, or the sum, average, smallest or largest of a field) and, for a Trend card's value, the
// same total over recent periods by a date field (its sparkline). The compared total can start
// from the value's data, to change only its filter.
import { computed } from 'vue'
import type { AggregateFunction, CardTotal, DateBucket, JsonValue, PageComponent, PropertyDefinition } from '../../../api'
import { useBuilder } from '../builder'
import { bindingOf, fieldsFor, isBound, useDataScope, usePageData } from '../pageData'
import { totalOf } from './cards'

const props = defineProps<{ definition: PropertyDefinition; component: PageComponent; value: JsonValue | undefined; disabled?: boolean }>()
const emit = defineEmits<{ change: [value: JsonValue] }>()
const builder = useBuilder()
const data = usePageData()

const compared = computed(() => props.definition.key === 'compareTotal')
const dataKey = computed(() => (compared.value ? 'compareData' : 'data'))
const scope = useDataScope(() => props.component)
const binding = computed(() => bindingOf(builder.prop(props.component, dataKey.value), scope))
const query = computed(() => (binding.value.query ? data?.schema.value?.queries.find(q => q.id === binding.value.query) ?? null : null))
const fields = computed(() => fieldsFor(data?.schema.value ?? null, binding.value))
const total = computed(() => totalOf(props.value))
const set = (change: Partial<CardTotal>) => emit('change', { ...total.value, ...change } as unknown as JsonValue)

const numeric = (t: string | null | undefined) => t === 'Integer' || t === 'Decimal' || t === 'Double'
const aggregateItems: { label: string; value: AggregateFunction }[] = [
  { label: 'Count', value: 'Count' }, { label: 'Sum', value: 'Sum' }, { label: 'Average', value: 'Average' },
  { label: 'Minimum', value: 'Minimum' }, { label: 'Maximum', value: 'Maximum' }
]
const fieldItems = computed(() => {
  const all = fields.value.filter(f => total.value.aggregate === 'Sum' || total.value.aggregate === 'Average' ? numeric(f.type) : true)
    .map(f => ({ label: f.name, value: f.name, description: f.type }))
  return total.value.aggregate === 'Count' ? [{ label: 'Rows', value: '', description: 'Every row' }, ...all] : all
})
function chooseAggregate(aggregate: AggregateFunction | null | undefined) {
  if (!aggregate) return
  const keeps = aggregate === 'Count' || (aggregate === 'Sum' || aggregate === 'Average'
    ? numeric(fields.value.find(f => f.name === total.value.field)?.type) : !!total.value.field)
  set({ aggregate, field: keeps ? total.value.field : fields.value.find(f => numeric(f.type))?.name ?? fields.value[0]?.name ?? null })
}

// ---- Over time (the Trend card's sparkline) ----
const overTime = computed(() => props.component.type === 'trendCard' && !compared.value)
const dateItems = computed(() => [{ label: 'None', value: '' },
  ...fields.value.filter(f => f.type === 'Date' || f.type === 'DateTime').map(f => ({ label: f.name, value: f.name }))])
const bucketItems: { label: string; value: DateBucket }[] = [{ label: 'Days', value: 'Day' }, { label: 'Months', value: 'Month' }, { label: 'Years', value: 'Year' }]

// The compared total can start from the value's data.
const valueBinding = computed(() => builder.prop(props.component, 'data'))
function copyData() {
  builder.setProp(props.component.id, 'compareData', JSON.parse(JSON.stringify(valueBinding.value ?? null)))
  emit('change', JSON.parse(JSON.stringify(builder.prop(props.component, 'total') ?? total.value)) as JsonValue)
}
</script>

<template>
  <div class="total-field vstack gap-2">
    <label class="property-label">{{ definition.label }}
      <TTooltip v-if="definition.help" :text="definition.help"><TIcon name="info-circle" class="text-secondary" /></TTooltip>
    </label>
    <template v-if="!isBound(binding)">
      <p class="small text-secondary mb-0">Choose its data first{{ compared ? ' (Compared with)' : '' }}.</p>
      <TButton v-if="compared && isBound(bindingOf(valueBinding, scope))" size="sm" variant="outline" color="neutral" icon="copy" label="Start from the value's data"
        :disabled="disabled" @click="copyData" />
    </template>
    <p v-else-if="query?.summarizes" class="small text-danger mb-0">{{ query.name }} already groups its rows; a card totals rows itself. Choose a model, or a query that doesn't group.</p>
    <template v-else>
      <div class="d-flex gap-1">
        <TSelect :model-value="total.aggregate" :items="aggregateItems" size="sm" :disabled="disabled" :aria-label="`${definition.label}: total`" class="total-aggregate"
          @update:model-value="chooseAggregate" />
        <TSelect :model-value="total.field ?? ''" :items="fieldItems" size="sm" :disabled="disabled" :aria-label="`${definition.label}: field`" class="flex-fill min-w-0"
          :placeholder="total.aggregate === 'Sum' || total.aggregate === 'Average' ? 'A number field' : 'A field'"
          @update:model-value="(v: string | null | undefined) => set({ field: v || null })" />
      </div>
      <template v-if="overTime">
        <div class="small fw-medium">Over time</div>
        <div class="total-grid">
          <label>By</label>
          <TSelect :model-value="total.trend?.field ?? ''" :items="dateItems" size="sm" :disabled="disabled" aria-label="Date field for the sparkline"
            @update:model-value="(v: string | null | undefined) => set({ trend: v ? { field: v, bucket: total.trend?.bucket ?? 'Month', periods: total.trend?.periods ?? 12 } : null })" />
          <template v-if="total.trend">
            <label>Each</label>
            <TSelect :model-value="total.trend.bucket" :items="bucketItems" size="sm" :disabled="disabled" aria-label="Periods"
              @update:model-value="(v: DateBucket | null | undefined) => v && set({ trend: { ...total.trend!, bucket: v } })" />
            <label>The last</label>
            <TInputNumber :model-value="total.trend.periods ?? 12" size="sm" :min="2" :max="60" :disabled="disabled" aria-label="How many periods"
              @update:model-value="v => set({ trend: { ...total.trend!, periods: Math.max(2, Math.min(60, Math.round(v ?? 12))) } })" />
          </template>
        </div>
        <div v-if="!dateItems.slice(1).length" class="small text-secondary">{{ binding.model ?? query?.model }} has no date field for a sparkline.</div>
      </template>
      <TButton v-if="compared" size="sm" variant="ghost" color="neutral" icon="copy" label="Copy the value's data" :disabled="disabled" @click="copyData" />
    </template>
  </div>
</template>

<style scoped>
.property-label { display: inline-flex; align-items: center; gap: 0.25rem; font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
.total-aggregate { flex: 0 0 6.5rem; }
.min-w-0 { min-width: 0; }
.total-grid { display: grid; grid-template-columns: 4.5rem minmax(0, 1fr); align-items: center; gap: 0.35rem 0.5rem; }
.total-grid > label { font-size: 0.75rem; color: var(--tblr-secondary); margin: 0; }
</style>
