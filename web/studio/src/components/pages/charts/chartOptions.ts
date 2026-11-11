// A chart's ECharts options, by its type, from its shaped data (chartData.ts), its settings and the
// theme where it's drawn (colors resolved by EChartView): thin bars with rounded ends, smooth lines
// that don't overshoot, a dashed recessive grid, a legend once there's more than one series, values
// written by the chart's format, and a tooltip on every mark.
import type { EChartsOption } from 'echarts'
import type { ChartMapping, PageDataResult } from '../../../api'
import { categoryData, datasetOf, kindOf, pairData, pointData, summarized, type CategoryData } from './chartData'

/** The theme where a chart is drawn, resolved to colors ECharts reads. */
export interface ChartTheme {
  palette: string[]; text: string; body: string; border: string; surface: string; font: string
  accent: string; positive: string; negative: string
  /** A CSS color (or a theme color's name) as rgb(). */
  resolve: (color: string) => string
}

/** A chart's settings, as its props hold them. */
export type ChartSettings = (key: string) => unknown

/** How values are written: auto, number, compact (1.2k), currency or percent (of 1). */
export function formatter(settings: ChartSettings): (v: unknown) => string {
  const kind = String(settings('valueFormat') ?? 'auto')
  const currency = /^[A-Z]{3}$/.test(String(settings('currency') ?? '')) ? String(settings('currency')) : 'USD'
  const options: Intl.NumberFormatOptions = kind === 'compact' ? { notation: 'compact', maximumFractionDigits: 1 }
    : kind === 'currency' ? { style: 'currency', currency, maximumFractionDigits: 2 }
      : kind === 'percent' ? { style: 'percent', maximumFractionDigits: 1 }
        : { maximumFractionDigits: 2 }
  const format = new Intl.NumberFormat(undefined, options)
  return v => (v === null || v === undefined || v === '' || !Number.isFinite(Number(v)) ? '' : format.format(Number(v)))
}

function legendOf(settings: ChartSettings, show: boolean, theme: ChartTheme): EChartsOption['legend'] {
  const place = String(settings('legend') ?? 'auto')
  const shown = place === 'hidden' ? false : place === 'auto' ? show : true
  const at = place === 'auto' ? 'bottom' : place
  return {
    show: shown, type: 'scroll', icon: 'circle', itemWidth: 8, itemHeight: 8, itemGap: 14,
    textStyle: { color: theme.text, fontFamily: theme.font },
    pageIconColor: theme.text, pageTextStyle: { color: theme.text },
    ...(at === 'top' ? { top: 0 } : at === 'right' ? { right: 0, top: 'middle', orient: 'vertical' as const } : { bottom: 0 })
  }
}
/** Room for the legend where it sits. */
function gridOf(settings: ChartSettings, legend: boolean) {
  const place = String(settings('legend') ?? 'auto')
  const shown = place === 'hidden' ? false : place === 'auto' ? legend : true
  const at = place === 'auto' ? 'bottom' : place
  return { left: 4, right: shown && at === 'right' ? 110 : 12, top: shown && at === 'top' ? 36 : 14, bottom: shown && at === 'bottom' ? 34 : 4, containLabel: true }
}
function valueAxis(theme: ChartTheme, format: (v: unknown) => string) {
  return {
    type: 'value' as const,
    axisLabel: { color: theme.text, formatter: (v: number) => format(v), hideOverlap: true },
    splitLine: { lineStyle: { color: theme.border, type: 'dashed' as const } },
    axisLine: { show: false }, axisTick: { show: false }
  }
}
function categoryAxis(theme: ChartTheme, categories: string[], gap: boolean, inverse = false) {
  return {
    type: 'category' as const, data: categories, boundaryGap: gap, inverse,
    axisLabel: { color: theme.text, hideOverlap: true },
    axisLine: { lineStyle: { color: theme.border } }, axisTick: { show: false }
  }
}
const tooltipAxis = (bars: boolean, theme: ChartTheme, format: (v: unknown) => string) => ({
  trigger: 'axis' as const, valueFormatter: format as never,
  axisPointer: bars ? { type: 'shadow' as const, shadowStyle: { color: theme.border, opacity: 0.35 } } : { type: 'line' as const, lineStyle: { color: theme.border } }
})
const seriesColor = (theme: ChartTheme, color: string | null | undefined) => (color ? theme.resolve(color) : undefined)

/** The options for a chart of `type`, its data loaded. */
export function optionsFor(type: string, m: ChartMapping, result: PageDataResult, settings: ChartSettings, theme: ChartTheme): EChartsOption {
  const format = formatter(settings)
  const labels = settings('showLabels') === true
  switch (kindOf(type)) {
    case 'pie': return type === 'funnelChart' ? funnel(m, result, settings, theme, format) : pie(m, result, settings, theme, format)
    case 'scatter': return scatter(type, m, result, settings, theme, format)
    case 'matrix': return heatMap(m, result, settings, theme, format, labels)
    case 'flow': return sankey(m, result, theme, format)
    case 'hierarchy': return hierarchy(type, m, result, settings, theme, format)
    case 'custom': {
      // The theme's axes, under the chart's own options (an axis it gives as a list replaces them).
      const axis = {
        axisLabel: { color: theme.text, hideOverlap: true }, axisLine: { lineStyle: { color: theme.border } }, axisTick: { show: false },
        splitLine: { lineStyle: { color: theme.border, type: 'dashed' as const } }
      }
      return {
        dataset: { source: datasetOf(m, result) as never }, tooltip: { trigger: 'item' }, xAxis: axis, yAxis: axis,
        legend: { textStyle: { color: theme.text, fontFamily: theme.font }, icon: 'circle', itemWidth: 8, itemHeight: 8 },
        grid: { left: 4, right: 12, top: 14, bottom: 4, containLabel: true }
      }
    }
    default:
      if (type === 'waterfallChart') return waterfall(m, result, settings, theme, format)
      return categories(type, categoryData(type, m, result), settings, theme, format, labels)
  }
}

function categories(type: string, data: CategoryData, settings: ChartSettings, theme: ChartTheme, format: (v: unknown) => string, labels: boolean): EChartsOption {
  const spark = type === 'sparkline'
  const horizontal = ['barChart', 'stackedBarChart'].includes(type) && settings('orientation') === 'horizontal'
  const stacked = type === 'stackedBarChart' || (type === 'barChart' && settings('barMode') === 'stack') || (type === 'lineChart' && settings('stacked') === true)
  const percent = type === 'stackedBarChart' && settings('percent') === true
  const smooth = settings('smooth') !== false
  let series = data.series
  if (percent) {
    const totals = data.categories.map((_, i) => series.reduce((t, s) => t + Math.abs(s.data[i] ?? 0), 0))
    series = series.map(s => ({ ...s, data: s.data.map((v, i) => (v == null || !totals[i] ? null : v / totals[i]!)) }))
  }
  const shown = percent ? formatter(() => 'percent') : format
  const kindOfSeries = (i: number) => type === 'mixedChart' ? data.series[i]?.mapping?.type ?? (i === 0 ? 'bar' : 'line')
    : ['barChart', 'stackedBarChart'].includes(type) ? 'bar' : type === 'lineChart' && settings('area') === true ? 'area'
      : spark && settings('area') !== false ? 'area' : 'line'
  const anyBar = series.some((_, i) => kindOfSeries(i) === 'bar')
  const legend = !spark && series.length > 1
  const value = valueAxis(theme, shown)
  const category = categoryAxis(theme, data.categories, anyBar, horizontal)
  return {
    grid: spark ? { left: 0, right: 0, top: 4, bottom: 4 } : gridOf(settings, legend),
    legend: spark ? { show: false } : legendOf(settings, legend, theme),
    tooltip: tooltipAxis(anyBar, theme, shown),
    xAxis: spark ? { ...category, show: false } : horizontal ? value : category,
    yAxis: spark ? { ...value, show: false } : horizontal ? category : value,
    series: series.map((s, i) => {
      const drawn = kindOfSeries(i)
      const color = seriesColor(theme, s.mapping?.color)
      return drawn === 'bar'
        ? {
            type: 'bar' as const, name: s.name, data: s.data, stack: stacked ? 'total' : undefined, barMaxWidth: 40,
            itemStyle: { borderRadius: stacked ? 0 : horizontal ? [0, 4, 4, 0] : [4, 4, 0, 0], color, borderColor: stacked ? theme.surface : undefined, borderWidth: stacked ? 1 : 0 },
            label: { show: labels, position: stacked ? 'inside' as const : horizontal ? 'right' as const : 'top' as const, color: stacked ? '#fff' : theme.text, formatter: (p: { value: unknown }) => shown(p.value) }
          }
        : {
            type: 'line' as const, name: s.name, data: s.data, stack: stacked ? 'total' : undefined,
            smooth: smooth ? 0.35 : false, smoothMonotone: 'x' as const, showSymbol: settings('showPoints') === true, symbolSize: 8,
            lineStyle: { width: 2, color }, itemStyle: { color }, areaStyle: drawn === 'area' ? { opacity: spark ? 0.2 : 0.16, color } : undefined,
            label: { show: labels, position: 'top' as const, color: theme.text, formatter: (p: { value: unknown }) => shown(p.value) }
          }
    })
  }
}

function pie(m: ChartMapping, result: PageDataResult, settings: ChartSettings, theme: ChartTheme, format: (v: unknown) => string): EChartsOption {
  const data = categoryData('pieChart', m, result)
  const slices = data.categories.map((c, i) => ({ name: c, value: data.series[0]?.data[i] ?? 0 }))
  const show = String(settings('labels') ?? 'percent')
  const legend = legendOf(settings, true, theme)
  const place = String(settings('legend') ?? 'auto')
  return {
    legend,
    tooltip: { trigger: 'item', valueFormatter: format as never },
    series: [{
      type: 'pie', name: data.series[0]?.name, data: slices,
      radius: settings('donut') === true ? ['50%', '74%'] : [0, '74%'],
      center: [place === 'right' ? '40%' : '50%', place === 'hidden' ? '50%' : place === 'top' ? '55%' : '45%'],
      itemStyle: { borderColor: theme.surface, borderWidth: 2 },
      label: show === 'none' ? { show: false } : {
        show: true, color: theme.text,
        formatter: show === 'percent' ? '{d}%' : show === 'name' ? '{b}' : (p: { value: unknown }) => format(p.value)
      },
      labelLine: { lineStyle: { color: theme.border } }
    }]
  }
}

function funnel(m: ChartMapping, result: PageDataResult, settings: ChartSettings, theme: ChartTheme, format: (v: unknown) => string): EChartsOption {
  const data = categoryData('funnelChart', m, result)
  const sort = String(settings('sort') ?? 'descending') as 'descending' | 'ascending' | 'none'
  const place = String(settings('legend') ?? 'auto')
  return {
    legend: legendOf(settings, false, theme),
    tooltip: { trigger: 'item', valueFormatter: format as never },
    series: [{
      type: 'funnel', name: data.series[0]?.name, sort, gap: 2, left: '8%', right: place === 'right' ? '30%' : '8%', top: place === 'top' ? 40 : 8, bottom: place === 'bottom' ? 40 : 8,
      data: data.categories.map((c, i) => ({ name: c, value: data.series[0]?.data[i] ?? 0 })),
      itemStyle: { borderColor: theme.surface, borderWidth: 1 },
      label: { show: settings('showLabels') !== false, position: 'inside', color: '#fff', formatter: (p: { name: string; value: unknown }) => `${p.name}: ${format(p.value)}` }
    }]
  }
}

function waterfall(m: ChartMapping, result: PageDataResult, settings: ChartSettings, theme: ChartTheme, format: (v: unknown) => string): EChartsOption {
  const data = categoryData('waterfallChart', m, result)
  const values = data.series[0]?.data.map(v => v ?? 0) ?? []
  const withTotal = settings('showTotal') !== false
  const categories = [...data.categories, ...(withTotal ? ['Total'] : [])]
  // Each step is an invisible base up to where it starts, then its rise or fall.
  const base: (number | string)[] = [], up: (number | string)[] = [], down: (number | string)[] = [], total: (number | string)[] = []
  let running = 0
  for (const v of values) {
    const next = running + v
    base.push(Math.min(running, next))
    up.push(v >= 0 ? v : '-')
    down.push(v < 0 ? -v : '-')
    total.push('-')
    running = next
  }
  if (withTotal) { base.push(Math.min(0, running)); up.push('-'); down.push('-'); total.push(Math.abs(running)) }
  const bar = (name: string, data: (number | string)[], color: string) => ({
    type: 'bar' as const, name, stack: 'steps', data, barMaxWidth: 40, itemStyle: { color, borderRadius: 2 },
    label: { show: settings('showLabels') === true, position: 'top' as const, color: theme.text, formatter: (p: { value: unknown }) => format(p.value) }
  })
  return {
    grid: gridOf(settings, true),
    // The base isn't a series to list.
    legend: { ...(legendOf(settings, true, theme) as object), data: ['Increase', 'Decrease', ...(withTotal ? ['Total'] : [])] },
    tooltip: {
      trigger: 'axis', axisPointer: { type: 'shadow', shadowStyle: { color: theme.border, opacity: 0.35 } },
      formatter: (params: unknown) => {
        const i = (params as { dataIndex: number }[])[0]?.dataIndex ?? 0
        const isTotal = withTotal && i === values.length
        const change = isTotal ? running : values[i] ?? 0
        const after = isTotal ? running : values.slice(0, i + 1).reduce((a, b) => a + b, 0)
        return `${categories[i]}<br>${isTotal ? 'Total' : `Change ${change >= 0 ? '+' : ''}${format(change)}`}<br>Running total ${format(after)}`
      }
    },
    xAxis: categoryAxis(theme, categories, true),
    yAxis: valueAxis(theme, format),
    series: [
      { type: 'bar', name: 'base', stack: 'steps', data: base, itemStyle: { color: 'transparent' }, emphasis: { disabled: true }, tooltip: { show: false } },
      bar('Increase', up, theme.positive), bar('Decrease', down, theme.negative), ...(withTotal ? [bar('Total', total, theme.accent)] : [])
    ]
  }
}

function scatter(type: string, m: ChartMapping, result: PageDataResult, settings: ChartSettings, theme: ChartTheme, format: (v: unknown) => string): EChartsOption {
  const data = pointData(m, result)
  const bubble = type === 'bubbleChart'
  const largest = Math.max(1, ...data.groups.flatMap(g => g.points.map(p => Math.abs(p[2] ?? 0))))
  const maxSize = Number(settings('maxSize') ?? 40), pointSize = Number(settings('pointSize') ?? 8)
  const axis = (kind: 'value' | 'time' | 'category') => kind === 'value' ? valueAxis(theme, format) : {
    type: kind, axisLabel: { color: theme.text, hideOverlap: true }, axisLine: { lineStyle: { color: theme.border } }, axisTick: { show: false },
    splitLine: { show: kind === 'time', lineStyle: { color: theme.border, type: 'dashed' as const } }
  }
  const legend = data.groups.length > 1
  const option = {
    grid: gridOf(settings, legend),
    legend: legendOf(settings, legend, theme),
    tooltip: {
      trigger: 'item',
      formatter: (p: unknown) => {
        const { seriesName, value } = p as { seriesName: string; value: [unknown, number, number] }
        return `${legend ? `${seriesName}<br>` : ''}${m.x!.field}: ${data.xType === 'value' ? format(value[0]) : value[0]}<br>${m.y}: ${format(value[1])}${bubble ? `<br>${m.size}: ${format(value[2])}` : ''}`
      }
    },
    xAxis: { ...axis(data.xType), scale: data.xType === 'value' },
    yAxis: { ...axis(data.yType), scale: data.yType === 'value' },
    series: data.groups.map(g => ({
      type: 'scatter' as const, name: g.name, data: g.points,
      symbolSize: bubble ? (v: number[]) => Math.max(4, Math.sqrt(Math.abs(v[2] ?? 0) / largest) * maxSize) : pointSize,
      itemStyle: { opacity: bubble ? 0.7 : 0.85, borderColor: theme.surface, borderWidth: 1 }
    }))
  }
  return option as unknown as EChartsOption
}

function heatMap(m: ChartMapping, result: PageDataResult, settings: ChartSettings, theme: ChartTheme, format: (v: unknown) => string, labels: boolean): EChartsOption {
  const data = pairData(m, result)
  const values = data.cells.map(c => c.value)
  const shown = settings('legend') !== 'hidden'
  const option = {
    grid: { left: 4, right: 12, top: 8, bottom: shown ? 52 : 4, containLabel: true },
    tooltip: { trigger: 'item', formatter: (p: unknown) => {
      const { value } = p as { value: [number, number, number] }
      return `${data.xs[value[0]]} · ${data.ys[value[1]]}<br>${data.name}: ${format(value[2])}`
    } },
    xAxis: { ...categoryAxis(theme, data.xs, true), splitArea: { show: false } },
    yAxis: { ...categoryAxis(theme, data.ys, true) },
    // One hue, light to dark (the accent): magnitude, not identity.
    visualMap: {
      show: shown, min: Math.min(0, ...values), max: Math.max(1, ...values), calculable: false, orient: 'horizontal', left: 'center', bottom: 0,
      itemHeight: 120, itemWidth: 10, textStyle: { color: theme.text }, formatter: (v: unknown) => format(v),
      inRange: { color: [theme.resolve('color-mix(in srgb, var(--tblr-primary) 8%, var(--tblr-bg-surface))'), theme.accent] }
    },
    series: [{
      type: 'heatmap', name: data.name,
      data: data.cells.map(c => [data.xs.indexOf(c.x), data.ys.indexOf(c.y), c.value]),
      itemStyle: { borderColor: theme.surface, borderWidth: 2, borderRadius: 3 },
      label: { show: labels, color: theme.body, formatter: (p: { value: number[] }) => format(p.value[2]) },
      emphasis: { itemStyle: { borderColor: theme.body } }
    }]
  }
  return option as unknown as EChartsOption
}

function sankey(m: ChartMapping, result: PageDataResult, theme: ChartTheme, format: (v: unknown) => string): EChartsOption {
  const data = pairData(m, result)
  // A name on both sides would make a loop, which a sankey can't draw: the targets' get a mark.
  const clash = new Set(data.xs.filter(x => data.ys.includes(x)))
  const target = (y: string) => (clash.has(y) ? `${y} ›` : y)
  const nodes = [...new Set([...data.cells.map(c => c.x), ...data.cells.map(c => target(c.y))])].map((name, i) => ({ name, itemStyle: { color: theme.palette[i % theme.palette.length] } }))
  return {
    tooltip: { trigger: 'item', valueFormatter: format as never },
    series: [{
      type: 'sankey', left: 8, right: 90, top: 8, bottom: 8, nodeGap: 10, nodeWidth: 14, draggable: false,
      data: nodes, links: data.cells.filter(c => c.value > 0).map(c => ({ source: c.x, target: target(c.y), value: c.value })),
      emphasis: { focus: 'adjacency' },
      lineStyle: { color: 'gradient', curveness: 0.5, opacity: 0.5 },
      itemStyle: { borderWidth: 0 },
      label: { color: theme.body, fontFamily: theme.font }
    }]
  }
}

function hierarchy(type: string, m: ChartMapping, result: PageDataResult, settings: ChartSettings, theme: ChartTheme, format: (v: unknown) => string): EChartsOption {
  const data = pairData(m, result)
  const tree = data.xs.map(x => {
    const children = data.cells.filter(c => c.x === x && c.y).map(c => ({ name: c.y, value: c.value }))
    return children.length ? { name: x, children } : { name: x, value: data.cells.filter(c => c.x === x).reduce((t, c) => t + c.value, 0) }
  })
  if (type === 'sunburstChart') {
    return {
      tooltip: { trigger: 'item', valueFormatter: format as never },
      series: [{
        type: 'sunburst', data: tree, radius: [0, '92%'], sort: undefined,
        itemStyle: { borderColor: theme.surface, borderWidth: 2 },
        label: { color: '#fff', minAngle: 12, rotate: 'radial' },
        emphasis: { focus: 'ancestor' }
      }]
    }
  }
  return {
    tooltip: { trigger: 'item', formatter: (p: unknown) => {
      const { treePathInfo, value } = p as { treePathInfo: { name: string }[]; value: unknown }
      return `${treePathInfo.map(t => t.name).filter(Boolean).join(' › ')}<br>${data.name}: ${format(value)}`
    } },
    series: [{
      type: 'treemap', data: tree, roam: false, nodeClick: false, breadcrumb: { show: false }, left: 0, right: 0, top: 0, bottom: 0,
      label: { show: settings('showLabels') !== false, color: '#fff', formatter: (p: { name: string; value: unknown }) => `${p.name}\n${format(p.value)}` },
      upperLabel: { show: m.y != null, height: 22, color: '#fff' },
      itemStyle: { borderColor: theme.surface, borderWidth: 2, gapWidth: 2 },
      levels: [{ itemStyle: { borderColor: theme.surface, borderWidth: 2, gapWidth: 2 } }, { colorSaturation: [0.35, 0.6], itemStyle: { borderColorSaturation: 0.7, gapWidth: 1, borderWidth: 1 } }]
    }]
  }
}

export { summarized }
