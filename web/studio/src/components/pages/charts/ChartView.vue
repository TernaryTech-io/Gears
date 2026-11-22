<script setup lang="ts">
// A chart, on the builder's canvas and in the app: its data grouped and totaled on the server
// (chartData.ts asks for the groups and totals its fields name), shaped for its type and drawn by
// ECharts in the theme (chartOptions.ts, EChartView). A filter on another component's value
// follows it, as a table's does. Clicking a bar, point or slice makes it `selectedPoint`. Not bound
// yet, the canvas shows placeholder data; the app says it has no data.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import type { EChartsOption } from 'echarts'
import type { EnvironmentSlug, JsonValue, PageComponent, PageDataResult } from '../../../api'
import { errorText } from '../../../api'
import { bindingOf, filterKey, filterOf, isBound, readOf, readRows, useDataScope } from '../pageData'
import EChartView from './EChartView.vue'
import { kindOf, mappingOf, requestOf, sampleResult } from './chartData'
import { optionsFor, type ChartTheme } from './chartOptions'

const props = defineProps<{
  component: PageComponent
  prop: (key: string) => JsonValue | undefined
  projectId: string
  environment: EnvironmentSlug
  valueOf: (name: string) => JsonValue | undefined
  preview?: boolean
}>()
/** What others can read of it: the point clicked, and its data's rows. */
export interface ChartState { selectedPoint: Record<string, unknown> | null; data: Record<string, unknown>[] }
const emit = defineEmits<{ pointClick: []; load: []; error: []; state: [state: ChartState] }>()

const scope = useDataScope(() => props.component)
const binding = computed(() => bindingOf(props.prop('data'), scope, props.valueOf))
const mapping = computed(() => mappingOf(props.prop('chart')))
const custom = computed(() => props.component.type === 'customChart')
const request = computed(() => requestOf(props.component.type, mapping.value))
const filter = computed(() => filterOf(binding.value, props.valueOf))

const result = ref<PageDataResult | null>(null)
const loading = ref(false)
const error = ref('')
const drawError = ref('')
const selectedPoint = ref<Record<string, unknown> | null>(null)

/** Placeholder data while it isn't bound (the canvas only). */
const sample = computed(() => (props.preview && (!isBound(binding.value) || !request.value) ? sampleResult(props.component.type) : null))

let asked = 0
async function load() {
  const r = request.value
  if (!isBound(binding.value) || !r) {
    result.value = null
    error.value = ''
    return
  }
  const at = ++asked
  loading.value = true
  // Its data items are being read (their state and load or error events in the app).
  const done = scope.reading([binding.value], props.component.id)
  let failed: string | undefined
  try {
    const next = await readRows(props.projectId, props.environment, binding.value, {
      ...readOf(binding.value), filter: filter.value, sort: r.sort, skip: 0, take: r.take,
      ...(r.related.length ? { related: r.related } : {}),
      ...(r.groupBy ? { groupBy: r.groupBy, aggregates: r.aggregates } : {})
    })
    if (at !== asked) return
    result.value = next
    error.value = ''
    emit('load')
  } catch (e) {
    failed = errorText(e, 'The data could not be loaded.')
    if (at !== asked) return
    error.value = errorText(e, 'The data could not be loaded.')
    emit('error')
  } finally {
    if (at === asked) loading.value = false
    done(failed)
  }
}
// It reloads when its data or fields change, or a filter's component's value does (waiting while it's typed).
let timer: ReturnType<typeof setTimeout> | undefined
watch(() => JSON.stringify([binding.value.source, binding.value.model, binding.value.query, binding.value.read, request.value]), () => void load(), { immediate: true })
watch(() => binding.value.version, (now, before) => { if (before !== undefined && now !== before) void load() })
watch(() => filterKey(filter.value, binding.value), () => {
  clearTimeout(timer)
  timer = setTimeout(() => void load(), 300)
})
onBeforeUnmount(() => clearTimeout(timer))

const shown = computed(() => sample.value ?? (result.value ? { mapping: mapping.value, result: result.value } : null))
const empty = computed(() => !!shown.value && !custom.value && shown.value.result.rows.length === 0)
const settings = (key: string) => props.prop(key) as unknown
const build = computed(() => {
  const s = shown.value
  const type = props.component.type
  return (theme: ChartTheme): EChartsOption => {
    if (!s) return {}
    try {
      drawError.value = ''
      return optionsFor(type, s.mapping, s.result, settings, theme)
    } catch (e) {
      drawError.value = e instanceof Error ? e.message : 'The chart could not be drawn.'
      return {}
    }
  }
})
/** A custom chart's own options. */
const customOption = computed(() => {
  const o = props.prop('option')
  return custom.value && o && typeof o === 'object' && !Array.isArray(o) ? o as Record<string, unknown> : null
})

function clicked(point: { name: string; series: string; value: unknown; dataIndex: number }) {
  if (props.preview) return
  selectedPoint.value = { category: point.name, series: point.series, value: point.value as JsonValue, index: point.dataIndex }
  emit('pointClick')
}
watch(() => [selectedPoint.value, result.value], () => emit('state', {
  selectedPoint: selectedPoint.value,
  data: result.value ? result.value.rows.map(row => Object.fromEntries(result.value!.columns.map((c, i) => [c.name, row[i]]))) : []
}), { immediate: true })

const kind = computed(() => kindOf(props.component.type))
const hint = computed(() => {
  if (!isBound(binding.value)) return props.preview ? 'Choose its data in Content › Data.' : 'This chart has no data yet.'
  if (!request.value) return kind.value === 'scatter' ? 'Choose its X and Y fields in Content › Series.' : 'Choose its X axis and a series in Content › Series.'
  return ''
})

defineExpose({ refresh: load })
</script>

<template>
  <div class="page-chart">
    <TAlert v-if="error" color="error" :title="error" class="t-m-2" />
    <TAlert v-else-if="drawError" color="error" :title="drawError" class="t-m-2" />
    <template v-else-if="shown && !empty">
      <EChartView :build="build" :custom="customOption" :label="component.name" :class="{ 'opacity-50': !!sample }" @point="clicked"
        @error="m => (drawError = m)" />
      <div v-if="sample && hint" class="page-chart-note"><TIcon name="chart-bar" /><span>{{ hint }}</span></div>
    </template>
    <div v-else-if="empty" class="page-chart-note">{{ String(prop('emptyText') ?? 'No data') }}</div>
    <TSkeleton v-else-if="loading" :lines="3" class="t-m-2" />
    <div v-else class="page-chart-note"><TIcon name="chart-bar" /><span>{{ hint }}</span></div>
  </div>
</template>

<style scoped>
.page-chart { position: relative; height: 100%; width: 100%; min-height: 0; }
.page-chart-note {
  position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; gap: var(--t-space-2); text-align: center; padding: var(--t-space-2);
  color: var(--tblr-secondary); font-size: 0.875rem;
}
</style>
