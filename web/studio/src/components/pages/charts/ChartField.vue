<script setup lang="ts">
// A chart's fields in the inspector (the Chart property kind), by what its type reads: the X axis
// (a date by year, month or day), a second field (Y, targets, sub-groups), a bubble's size, a split
// into a series per value, and its series, each a field and how it's totaled (a count of rows, a
// sum, an average, the smallest or largest), with a label, a color and, on a mixed chart, how it's
// drawn. Then how many groups are shown, and their order. On a summarizing saved query, the fields
// are its columns and its totals are its own.
import { computed, ref } from 'vue'
import type { ChartAggregate, ChartMapping, ChartSeriesMapping, DateBucket, JsonValue, PageComponent, PropertyDefinition } from '../../../api'
import { useBuilder } from '../builder'
import { bindingOf, fieldsFor, isBound, useDataScope, usePageData } from '../pageData'
import { aggregateLabels, bucketLabels, kindOf, manySeries, mappingOf, seriesName, splits } from './chartData'

const props = defineProps<{ definition: PropertyDefinition; component: PageComponent; value: JsonValue | undefined; disabled?: boolean }>()
const emit = defineEmits<{ change: [value: JsonValue] }>()
const builder = useBuilder()
const data = usePageData()

const type = computed(() => props.component.type)
const kind = computed(() => kindOf(type.value))
const scope = useDataScope(() => props.component)
const binding = computed(() => bindingOf(builder.prop(props.component, 'data'), scope))
const query = computed(() => (binding.value.query ? data?.schema.value?.queries.find(q => q.id === binding.value.query) ?? null : null))
/** A summarizing query's columns are taken as they are. */
const own = computed(() => !!query.value?.summarizes)
const fields = computed(() => own.value
  ? (query.value?.columns ?? []).map(name => ({ name, type: null as string | null }))
  : fieldsFor(data?.schema.value ?? null, binding.value).map(f => ({ name: f.name, type: f.type as string | null })))
const typeOf = (name: string | null | undefined) => fields.value.find(f => f.name === name)?.type ?? null
const numeric = (t: string | null) => t === 'Integer' || t === 'Decimal' || t === 'Double'
const dated = (t: string | null) => t === 'Date' || t === 'DateTime'

const m = computed(() => mappingOf(props.value))
function set(change: Partial<ChartMapping>) {
  emit('change', { ...m.value, ...change } as unknown as JsonValue)
}

const fieldItems = computed(() => fields.value.map(f => ({ label: f.name, value: f.name, description: f.type ?? undefined })))
const optionalItems = computed(() => [{ label: 'None', value: '' }, ...fieldItems.value])
const bucketItems = [{ label: 'Each date', value: '' }, ...(Object.keys(bucketLabels) as DateBucket[]).map(b => ({ label: bucketLabels[b], value: b }))]

// What this type reads, and what it calls each field.
const labels = computed(() => {
  switch (type.value) {
    case 'pieChart': return { x: 'Slices', y: '' }
    case 'funnelChart': return { x: 'Stages', y: '' }
    case 'waterfallChart': return { x: 'Steps', y: '' }
    case 'heatMap': return { x: 'X axis', y: 'Y axis' }
    case 'sankeyChart': return { x: 'From', y: 'To' }
    case 'treemapChart': return { x: 'Groups', y: 'Sub-groups (optional)' }
    case 'sunburstChart': return { x: 'Inner ring', y: 'Outer ring' }
    case 'scatterChart': case 'bubbleChart': return { x: 'X axis', y: 'Y axis' }
    case 'customChart': return { x: 'X axis (optional)', y: '' }
    default: return { x: 'X axis', y: '' }
  }
})
const points = computed(() => kind.value === 'scatter')
const many = computed(() => manySeries(type.value) && !(splits(type.value) && m.value.splitBy))

// ---- Series ----
const aggregateItems = computed(() => own.value
  ? [{ label: aggregateLabels.None, value: 'None' as ChartAggregate }]
  : (['Count', 'Sum', 'Average', 'Minimum', 'Maximum'] as ChartAggregate[]).map(a => ({ label: aggregateLabels[a], value: a })))
/** A series' field choices: any field to count, numbers to sum or average, numbers, dates and text for the smallest and largest. */
function seriesFields(s: ChartSeriesMapping) {
  if (own.value) return fieldItems.value
  const rows = { label: 'Rows', value: '', description: 'Every row' }
  if (s.aggregate === 'Count') return [rows, ...fieldItems.value]
  return fieldItems.value.filter(f => (s.aggregate === 'Sum' || s.aggregate === 'Average' ? numeric(typeOf(f.value)) : true))
}
function setSeries(index: number, change: Partial<ChartSeriesMapping>) {
  const series = m.value.series.map((s, i) => (i === index ? { ...s, ...change } : s))
  // A sum or average of something that isn't a number falls back to the first number.
  const s = series[index]!
  if ((s.aggregate === 'Sum' || s.aggregate === 'Average') && !numeric(typeOf(s.field))) s.field = fields.value.find(f => numeric(f.type))?.name ?? null
  if (s.aggregate !== 'Count' && s.aggregate !== 'None' && !s.field) s.field = fields.value.find(f => numeric(f.type))?.name ?? fields.value[0]?.name ?? null
  set({ series })
}
function addSeries() {
  const number = fields.value.find(f => numeric(f.type))?.name
  set({ series: [...m.value.series, own.value ? { field: fields.value[1]?.name ?? null, aggregate: 'None' } : number ? { field: number, aggregate: 'Sum' } : { field: null, aggregate: 'Count' }] })
}
const removeSeries = (index: number) => set({ series: m.value.series.filter((_, i) => i !== index) })
const opened = ref<number | null>(null)
const colorItems = [{ label: 'Theme', value: '' }, ...['blue', 'azure', 'indigo', 'purple', 'pink', 'red', 'orange', 'yellow', 'lime', 'green', 'teal', 'cyan']
  .map(c => ({ label: c[0]!.toUpperCase() + c.slice(1), value: c }))]
const typeItems = [{ label: 'Bar', value: 'bar' }, { label: 'Line', value: 'line' }, { label: 'Area', value: 'area' }]

// A summarizing query's series are its columns, its totals its own: switching to one starts them over.
function fixOwn() {
  set({ x: fields.value[0] ? { field: fields.value[0].name } : null, series: fields.value.slice(1, 2).map(f => ({ field: f.name, aggregate: 'None' as const })) })
}
const needsFix = computed(() => own.value ? m.value.series.some(s => s.aggregate !== 'None') : m.value.series.some(s => s.aggregate === 'None'))
function fixModel() {
  set({ series: [{ field: null, aggregate: 'Count' }] })
}

const orderItems = computed(() => [{ label: labels.value.x.replace(' (optional)', ''), value: 'x' }, { label: 'Value', value: 'value' }])
</script>

<template>
  <div class="chart-field vstack gap-2">
    <label class="property-label">{{ definition.label }}
      <TTooltip v-if="definition.help" :text="definition.help"><TIcon name="info-circle" class="text-secondary" /></TTooltip>
    </label>
    <p v-if="!isBound(binding)" class="small text-secondary mb-0">Choose its data first.</p>
    <template v-else>
      <div v-if="needsFix" class="small text-warning d-flex align-items-center gap-2">
        <span>{{ own ? 'A summarizing query\'s columns are mapped as they are.' : 'These series are from a summarizing query.' }}</span>
        <TButton size="sm" variant="ghost" color="neutral" label="Start over" :disabled="disabled" @click="own ? fixOwn() : fixModel()" />
      </div>
      <div class="chart-grid">
        <label>{{ labels.x }}</label>
        <div class="d-flex gap-1 min-w-0">
          <TSelect :model-value="m.x?.field ?? ''" :items="type === 'customChart' ? optionalItems : fieldItems" size="sm" placeholder="Choose a field"
            :disabled="disabled" aria-label="X axis field" class="flex-fill min-w-0"
            @update:model-value="v => set({ x: v ? { field: v, bucket: dated(typeOf(v)) ? (m.x?.bucket ?? 'Month') : null } : null })" />
          <TSelect v-if="m.x && dated(typeOf(m.x.field)) && !points && !own" :model-value="m.x.bucket ?? ''" :items="bucketItems" size="sm"
            :disabled="disabled" aria-label="Group dates" class="chart-bucket"
            @update:model-value="v => set({ x: { field: m.x!.field, bucket: (v || null) as DateBucket | null } })" />
        </div>

        <template v-if="labels.y">
          <label>{{ labels.y }}</label>
          <TSelect :model-value="m.y ?? ''" :items="labels.y.includes('optional') ? optionalItems : fieldItems" size="sm" placeholder="Choose a field"
            :disabled="disabled" aria-label="Second field" @update:model-value="v => set({ y: v || null })" />
        </template>
        <template v-if="type === 'bubbleChart'">
          <label>Size</label>
          <TSelect :model-value="m.size ?? ''" :items="fieldItems.filter(f => numeric(typeOf(f.value)))" size="sm" placeholder="A number field"
            :disabled="disabled" aria-label="Bubble size" @update:model-value="v => set({ size: v || null })" />
        </template>
        <template v-if="splits(type) && !own">
          <label>Split by</label>
          <TSelect :model-value="m.splitBy ?? ''" :items="optionalItems" size="sm" :disabled="disabled" aria-label="Split by"
            @update:model-value="v => set({ splitBy: v || null, series: v && !points ? m.series.slice(0, 1) : m.series })" />
        </template>
      </div>

      <template v-if="!points">
        <div class="d-flex align-items-center">
          <span class="small fw-medium flex-fill">{{ many ? 'Series' : 'Value' }}</span>
          <TButton v-if="many || !m.series.length" size="sm" variant="ghost" color="neutral" icon="plus" label="Add series" :disabled="disabled || m.series.length >= 20"
            @click="addSeries" />
        </div>
        <div v-for="(s, i) in (many ? m.series : m.series.slice(0, 1))" :key="i" :class="['series-row', { open: opened === i }]">
          <div class="d-flex gap-1 align-items-center">
            <TSelect :model-value="s.aggregate" :items="aggregateItems" size="sm" :disabled="disabled || own" :aria-label="`Series ${i + 1} total`" class="series-aggregate"
              @update:model-value="v => v && setSeries(i, { aggregate: v })" />
            <TSelect :model-value="s.field ?? ''" :items="seriesFields(s)" size="sm" :disabled="disabled" :aria-label="`Series ${i + 1} field`" class="flex-fill min-w-0"
              @update:model-value="v => setSeries(i, { field: v || null })" />
            <TButton size="sm" variant="ghost" color="neutral" icon="adjustments-horizontal" square :aria-label="`Series ${i + 1} settings`"
              :aria-expanded="opened === i" @click="opened = opened === i ? null : i" />
            <TButton v-if="many && m.series.length > 1" size="sm" variant="ghost" color="neutral" icon="x" square :aria-label="`Remove series ${i + 1}`"
              :disabled="disabled" @click="removeSeries(i)" />
          </div>
          <div class="small text-secondary text-truncate">{{ seriesName(s) }}</div>
          <div v-if="opened === i" class="chart-grid">
            <label>Label</label>
            <TInput :model-value="s.label ?? ''" size="sm" :placeholder="seriesName({ ...s, label: null })" :disabled="disabled" :aria-label="`Series ${i + 1} label`"
              @update:model-value="v => setSeries(i, { label: String(v ?? '') || null })" />
            <template v-if="type === 'mixedChart'">
              <label>Drawn as</label>
              <TSelect :model-value="s.type ?? (i === 0 ? 'bar' : 'line')" :items="typeItems" size="sm" :disabled="disabled" :aria-label="`Series ${i + 1} drawn as`"
                @update:model-value="v => setSeries(i, { type: v as ChartSeriesMapping['type'] })" />
            </template>
            <template v-if="many">
              <label>Color</label>
              <TSelect :model-value="s.color ?? ''" :items="colorItems" size="sm" :disabled="disabled" :aria-label="`Series ${i + 1} color`"
                @update:model-value="v => setSeries(i, { color: v || null })" />
            </template>
          </div>
        </div>
      </template>

      <div class="chart-grid">
        <label>{{ points ? 'Most points' : 'Most groups' }}</label>
        <TInputNumber :model-value="m.limit" size="sm" :min="0" :max="1000" :disabled="disabled" aria-label="Most groups"
          @update:model-value="v => set({ limit: Math.max(0, Math.min(1000, Math.round(v ?? 0))) })" />
        <template v-if="!points && type !== 'customChart'">
          <label>Order by</label>
          <div class="d-flex gap-1">
            <TSelect :model-value="m.order" :items="orderItems" size="sm" :disabled="disabled" aria-label="Order by" class="flex-fill"
              @update:model-value="v => v && set({ order: v as ChartMapping['order'] })" />
            <TButton size="sm" variant="ghost" color="neutral" :icon="m.descending ? 'sort-descending' : 'sort-ascending'" square :disabled="disabled"
              :aria-label="m.descending ? 'Descending' : 'Ascending'" :title="m.descending ? 'Descending' : 'Ascending'" @click="set({ descending: !m.descending })" />
          </div>
        </template>
      </div>
      <div class="small text-secondary">{{ m.limit ? `The first ${m.limit} ${points ? 'rows' : 'groups'}` : `Up to 1,000 ${points ? 'rows' : 'groups'}` }}{{ points ? '' : ', totaled on the server' }}.</div>
    </template>
  </div>
</template>

<style scoped>
.property-label { display: inline-flex; align-items: center; gap: 0.25rem; font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
.chart-grid { display: grid; grid-template-columns: 5.5rem minmax(0, 1fr); align-items: center; gap: 0.35rem 0.5rem; }
.chart-grid > label { font-size: 0.75rem; color: var(--tblr-secondary); margin: 0; }
.min-w-0 { min-width: 0; }
.chart-bucket { flex: 0 0 6.5rem; }
.series-aggregate { flex: 0 0 6.25rem; }
.series-row { display: flex; flex-direction: column; gap: 0.3rem; padding: 0.25rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.series-row.open { border-color: var(--tblr-primary); }
.series-row :deep(.btn) { flex-shrink: 0; }
</style>
