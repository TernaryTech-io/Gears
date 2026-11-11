<script setup lang="ts">
// A Stat card or Trend card (TStatCard), on the builder's canvas and in the app. Its value is fixed,
// or a total of its data's rows (cards.ts, worked out on the server, with the data's filter, which
// follows another component's value as a table's does); a Trend card compares it with a second
// total (the change in percent, green when it's good) and draws the value's total over recent
// periods as a sparkline. Values are written in the card's format, with a prefix and suffix.
// With click handlers it's a button. On the canvas, an unbound card shows a dash and says so.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import TStatCard from '@ternarytech-io/gears-ui/components/TStatCard.vue'
import type { Color } from '@ternarytech-io/gears-ui'
import type { EnvironmentSlug, JsonValue, PageComponent } from '../../../api'
import { errorText } from '../../../api'
import { bindingKey, bindingOf, filterKey, filterOf, isBound, useDataScope } from '../pageData'
import { formatter } from '../charts/chartOptions'
import { change, loadPeriods, loadTotal, ready, totalOf } from './cards'

const props = defineProps<{
  component: PageComponent
  prop: (key: string) => JsonValue | undefined
  projectId: string
  environment: EnvironmentSlug
  valueOf: (name: string) => JsonValue | undefined
  preview?: boolean
}>()
/** What others can read of it: its value, the compared value and the change. */
export interface CardState { value: number | string | null; compareValue: number | null; trend: number | null }
const emit = defineEmits<{ click: []; load: []; error: []; state: [state: CardState] }>()

const text = (key: string) => String(props.prop(key) ?? '')
const trendCard = computed(() => props.component.type === 'trendCard')
const fixed = computed(() => props.prop('valueFrom') === 'fixed')
const scope = useDataScope(() => props.component)
const binding = computed(() => bindingOf(props.prop('data'), scope, props.valueOf))
const compareBinding = computed(() => bindingOf(props.prop('compareData'), scope, props.valueOf))
const total = computed(() => totalOf(props.prop('total')))
const compareTotal = computed(() => totalOf(props.prop('compareTotal')))
const filter = computed(() => filterOf(binding.value, props.valueOf))
const compareFilter = computed(() => filterOf(compareBinding.value, props.valueOf))
const bound = computed(() => !fixed.value && isBound(binding.value) && ready(total.value))
const comparing = computed(() => trendCard.value && !fixed.value && isBound(compareBinding.value) && ready(compareTotal.value))
const periods = computed(() => trendCard.value && !fixed.value && text('sparkline') !== 'none' && !!total.value.trend)

const value = ref<number | null>(null)
const compared = ref<number | null>(null)
const spark = ref<number[]>([])
const loading = ref(false)
const error = ref('')

let asked = 0
async function load() {
  if (!bound.value) {
    value.value = compared.value = null
    spark.value = []
    error.value = ''
    return
  }
  const at = ++asked
  loading.value = true
  // Its data items are being read (their state and load or error events in the app).
  const done = scope.reading([binding.value, ...(comparing.value ? [compareBinding.value] : [])], props.component.id)
  let failed: string | undefined
  try {
    const [v, c, s] = await Promise.all([
      loadTotal(props.projectId, props.environment, binding.value, filter.value, total.value),
      comparing.value ? loadTotal(props.projectId, props.environment, compareBinding.value, compareFilter.value, compareTotal.value) : Promise.resolve(null),
      periods.value ? loadPeriods(props.projectId, props.environment, binding.value, filter.value, total.value) : Promise.resolve([])
    ])
    if (at !== asked) return
    value.value = v
    compared.value = c
    spark.value = s
    error.value = ''
    emit('load')
  } catch (e) {
    failed = errorText(e, 'Its totals could not be worked out.')
    if (at !== asked) return
    error.value = errorText(e, 'Its totals could not be worked out.')
    emit('error')
  } finally {
    if (at === asked) loading.value = false
    done(failed)
  }
}
let timer: ReturnType<typeof setTimeout> | undefined
watch(() => JSON.stringify([fixed.value, bindingKey(binding.value), bindingKey(compareBinding.value), total.value, compareTotal.value, text('sparkline')]), () => void load(), { immediate: true })
watch(() => `${binding.value.version}.${compareBinding.value.version}`, (now, before) => { if (before !== undefined && now !== before) void load() })
watch(() => filterKey(filter.value, binding.value) + filterKey(compareFilter.value, compareBinding.value), () => {
  clearTimeout(timer)
  timer = setTimeout(() => void load(), 300)
})
onBeforeUnmount(() => clearTimeout(timer))

const format = computed(() => formatter(key => (key === 'valueFormat' ? props.prop('format') : props.prop(key))))
const shown = computed(() => {
  if (fixed.value) return `${text('prefix')}${text('value')}${text('suffix')}` || '—'
  if (!bound.value || value.value === null) return '—'
  return `${text('prefix')}${format.value(value.value)}${text('suffix')}`
})
const trend = computed(() => {
  if (!trendCard.value) return null
  if (fixed.value) return typeof props.prop('trend') === 'number' ? props.prop('trend') as number : null
  return change(value.value, compared.value)
})
const detail = computed(() => {
  if (error.value) return ''
  if (props.preview && !fixed.value && !bound.value) return 'Choose its data in Content › Data.'
  return text('detail') || (trendCard.value ? text('trendLabel') : '')
})
const clickable = computed(() => !props.preview && (props.component.events ?? []).some(e => e.event === 'click'))
const color = computed(() => (text('color') || 'primary') as Color)

watch(() => [value.value, compared.value, trend.value, fixed.value], () => emit('state', {
  value: fixed.value ? text('value') : value.value, compareValue: compared.value, trend: trend.value
}), { immediate: true })

defineExpose({ refresh: load })
</script>

<template>
  <TStatCard class="page-card" :label="text('label')" :value="shown" :icon="text('icon') || undefined" :color="color"
    :trend="trend" :trend-label="text('trendLabel') || undefined" :trend-good="text('trendGood') === 'down' ? 'down' : 'up'"
    :sparkline="trendCard && text('sparkline') !== 'none' ? spark : undefined" :sparkline-type="text('sparkline') === 'bar' ? 'bar' : 'line'"
    :loading="loading && value === null && !error" :clickable="clickable" @click="emit('click')">
    <template #detail>
      <span v-if="error" class="text-danger" :title="error">{{ error }}</span>
      <span v-else>{{ detail }}</span>
    </template>
  </TStatCard>
</template>

<style scoped>
/* The value shrinks with a narrow card (a long amount), so the icon stays in view. */
.page-card { height: 100%; margin: 0; container-type: inline-size; }
.page-card :deep(.card-body) { overflow: hidden; }
.page-card :deep(.h1) { font-size: clamp(1rem, 13cqi, var(--tblr-font-size-h1, 1.5rem)); white-space: nowrap; }
.page-card :deep(.t-stat-icon) { flex-shrink: 0; }
.page-card :deep(.subheader), .page-card :deep(.text-secondary.small) { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
/* A narrow card gives its icon's room to the value. */
@container (max-width: 220px) { .page-card :deep(.t-stat-icon) { display: none; } }
</style>
