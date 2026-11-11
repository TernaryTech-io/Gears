<script setup lang="ts">
// An ECharts chart in the theme where it's drawn: its colors (the accent, then Tabler's chart
// colors, in a fixed order), text, grid lines and tooltip resolved from the CSS around it (so a
// page's theme and light or dark mode apply), redrawn when they change, and resized with its box.
// `build` makes the chart's options from the theme; `custom` (a custom chart's own options) is
// merged over them, arrays replaced. A click on a mark emits `point`.
import { onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { EChartsOption } from 'echarts'
import type { EChartsType } from 'echarts/core'
import { loadECharts } from './echarts'
import type { ChartTheme } from './chartOptions'

const props = defineProps<{ build: (theme: ChartTheme) => EChartsOption; custom?: Record<string, unknown> | null; label: string; renderer?: 'svg' | 'canvas' }>()
const emit = defineEmits<{ point: [point: { name: string; series: string; value: unknown; dataIndex: number }]; error: [message: string] }>()

const el = ref<HTMLElement>()
let chart: EChartsType | null = null

// Tabler's chart colors after the accent, in an order that keeps neighbors apart.
const palette = ['primary', 'green', 'orange', 'purple', 'cyan', 'pink', 'yellow', 'red', 'teal', 'indigo']
const themeColors = new Set([...palette, 'blue', 'azure', 'lime', 'secondary', 'success', 'warning', 'danger', 'info'])

let pixel: CanvasRenderingContext2D | null = null
/** Any CSS color as rgb(): ECharts reads hex, rgb() and hsl(), and the theme's can be oklch(). */
function rgb(color: string): string {
  if (/^(rgb|#)/i.test(color)) return color
  pixel ??= document.createElement('canvas').getContext('2d', { willReadFrequently: true })
  if (!pixel) return color
  pixel.clearRect(0, 0, 1, 1)
  pixel.fillStyle = color
  pixel.fillRect(0, 0, 1, 1)
  const [r, g, b, a] = pixel.getImageData(0, 0, 1, 1).data
  return a === 255 ? `rgb(${r}, ${g}, ${b})` : `rgba(${r}, ${g}, ${b}, ${Math.round(a! / 255 * 100) / 100})`
}
/** A theme color's name, or any CSS color, as the browser resolves it here. */
function resolve(color: string): string {
  if (!el.value) return color
  const css = themeColors.has(color) ? `var(--tblr-${color})` : color
  const probe = document.createElement('span')
  probe.style.display = 'none'
  probe.style.color = css
  el.value.appendChild(probe)
  const value = getComputedStyle(probe).color
  probe.remove()
  return value ? rgb(value) : color
}

function theme(): ChartTheme {
  return {
    palette: palette.map(resolve), text: resolve('var(--tblr-secondary)'), body: resolve('var(--tblr-body-color)'),
    border: resolve('var(--tblr-border-color)'), surface: resolve('var(--tblr-bg-surface)'),
    font: el.value ? getComputedStyle(el.value).fontFamily : 'inherit',
    accent: resolve('primary'), positive: resolve('success'), negative: resolve('danger'), resolve
  }
}

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}
/** Objects merged deeply; arrays and values replaced. */
function merge(target: unknown, source: unknown): unknown {
  if (!isObject(target) || !isObject(source)) return source === undefined ? target : source
  const result: Record<string, unknown> = { ...target }
  for (const [key, value] of Object.entries(source)) result[key] = isObject(value) && isObject(result[key]) ? merge(result[key], value) : value
  return result
}

function options(): EChartsOption {
  const t = theme()
  const base: EChartsOption = {
    color: t.palette, backgroundColor: 'transparent', animationDuration: 300, animationDurationUpdate: 200,
    textStyle: { fontFamily: t.font, color: t.text },
    tooltip: {
      confine: true, backgroundColor: t.surface, borderColor: t.border, textStyle: { color: t.body, fontFamily: t.font, fontSize: 12 },
      extraCssText: 'box-shadow: var(--tblr-box-shadow-dropdown); border-radius: var(--tblr-border-radius);'
    }
  }
  return merge(merge(base, props.build(t)), props.custom ?? {}) as EChartsOption
}

function redraw() {
  if (!chart) return
  try {
    chart.setOption(options(), { notMerge: true })
  } catch (e) {
    emit('error', e instanceof Error ? e.message : 'The chart could not be drawn.')
  }
}

let observer: MutationObserver | null = null
let sized: ResizeObserver | null = null
let gone = false
onMounted(async () => {
  const echarts = await loadECharts()
  if (!el.value || gone) return
  chart = echarts.init(el.value, null, { renderer: props.renderer ?? 'svg' })
  chart.on('click', p => emit('point', { name: String(p.name ?? ''), series: String(p.seriesName ?? ''), value: p.value, dataIndex: p.dataIndex ?? 0 }))
  redraw()
  // The theme around it can change: light and dark, or the app's accent.
  observer = new MutationObserver(redraw)
  for (let node: Element | null = el.value; node; node = node.parentElement)
    if (node === document.documentElement || [...node.attributes].some(a => a.name.startsWith('data-bs-theme')))
      observer.observe(node, { attributes: true, attributeFilter: ['data-bs-theme', 'data-bs-theme-primary', 'data-bs-theme-base', 'style', 'class'] })
  sized = new ResizeObserver(() => chart?.resize())
  sized.observe(el.value)
})
watch(() => [props.build, props.custom], redraw)
onBeforeUnmount(() => {
  gone = true
  observer?.disconnect()
  sized?.disconnect()
  chart?.dispose()
  chart = null
})
defineExpose({ redraw })
</script>

<template>
  <div ref="el" class="echart-view" role="img" :aria-label="label" />
</template>

<style scoped>
.echart-view { width: 100%; height: 100%; min-height: 40px; }
</style>
