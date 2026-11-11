// A chart's data: what it asks the server for (its groups and totals, from its fields), and the
// rows that come back shaped for its kind: categories with series, a grid of cells, flows, a tree,
// or points. Totals are always the database's (PageDataService groups them), so they cover every
// row. A summarizing saved query's columns are taken as they are (every series' total `None`).
import type { ChartAggregate, ChartMapping, ChartSeriesMapping, DateBucket, FieldType, JsonValue, PageDataResult, QueryAggregate, QueryGroup, QuerySort } from '../../../api'

/** How a chart reads its data. */
export type ChartKind = 'category' | 'pie' | 'scatter' | 'matrix' | 'flow' | 'hierarchy' | 'custom'

const kinds: Record<string, ChartKind> = {
  barChart: 'category', stackedBarChart: 'category', lineChart: 'category', mixedChart: 'category', sparkline: 'category',
  waterfallChart: 'category', pieChart: 'pie', funnelChart: 'pie', scatterChart: 'scatter', bubbleChart: 'scatter',
  heatMap: 'matrix', sankeyChart: 'flow', treemapChart: 'hierarchy', sunburstChart: 'hierarchy', customChart: 'custom'
}
export const isChart = (type: string) => type in kinds
export const kindOf = (type: string): ChartKind => kinds[type] ?? 'category'
/** Charts that split into a series per value of a field. */
export const splits = (type: string) => ['barChart', 'stackedBarChart', 'lineChart', 'scatterChart', 'bubbleChart'].includes(type)
/** Charts with several series (without a split). */
export const manySeries = (type: string) => ['barChart', 'stackedBarChart', 'lineChart', 'mixedChart', 'customChart'].includes(type)

/** A chart property's value, with the defaults filled in. */
export function mappingOf(value: JsonValue | undefined): ChartMapping {
  const v = value && typeof value === 'object' && !Array.isArray(value) ? value as unknown as Partial<ChartMapping> : {}
  return {
    x: v.x && typeof v.x === 'object' && v.x.field ? { field: v.x.field, bucket: v.x.bucket ?? null } : null,
    y: v.y || null, size: v.size || null, splitBy: v.splitBy || null,
    series: Array.isArray(v.series) ? v.series.filter(s => s && typeof s === 'object') : [],
    limit: typeof v.limit === 'number' ? v.limit : 12,
    order: v.order === 'value' ? 'value' : 'x',
    descending: v.descending === true
  }
}

/** Whether the series are a summarizing query's own columns. */
export const summarized = (m: ChartMapping) => m.series.length > 0 && m.series.every(s => s.aggregate === 'None')

export const aggregateLabels: Record<ChartAggregate, string> = {
  Count: 'Count', Sum: 'Sum', Average: 'Average', Minimum: 'Minimum', Maximum: 'Maximum', None: 'As it is'
}
/** A series' name: its label, else such as "Sum of Total" or "Count". */
export function seriesName(s: ChartSeriesMapping): string {
  if (s.label) return s.label
  if (s.aggregate === 'None') return s.field ?? 'Value'
  if (s.aggregate === 'Count') return s.field ? `Count of ${s.field}` : 'Count'
  return `${aggregateLabels[s.aggregate]} of ${s.field ?? ''}`
}

/** What a chart asks the server for; null until its fields are chosen. */
export interface ChartRequest { groupBy?: QueryGroup[]; aggregates?: QueryAggregate[]; sort: QuerySort[]; take: number; related: string[] }

const value = (i: number) => `v${i}`

export function requestOf(type: string, m: ChartMapping): ChartRequest | null {
  const kind = kindOf(type)
  const most = m.limit > 0 ? Math.min(m.limit, 1000) : 1000
  if (kind === 'scatter') {
    if (!m.x || !m.y || (type === 'bubbleChart' && !m.size)) return null
    return { sort: [], take: most, related: m.splitBy ? [m.splitBy] : [] }
  }
  if (kind === 'custom' && (!m.x || !m.series.length)) return { sort: [], take: 1000, related: [] }
  if (!m.x || !m.series.length) return null
  if (['matrix', 'flow'].includes(kind) && !m.y) return null
  if (kind === 'hierarchy' && type === 'sunburstChart' && !m.y) return null
  const second = ['matrix', 'flow', 'hierarchy'].includes(kind) ? m.y : splits(type) ? m.splitBy : null
  const related = [m.x.field, ...(second ? [second] : [])]
  // A summarizing query's columns, as they are.
  if (summarized(m)) return { sort: [], take: 1000, related }
  const series = kind === 'category' && !(splits(type) && m.splitBy) || kind === 'custom' ? m.series : m.series.slice(0, 1)
  const groupBy: QueryGroup[] = [{ field: m.x.field, bucket: m.x.bucket ?? null }, ...(second ? [{ field: second }] : [])]
  const aggregates: QueryAggregate[] = series.map((s, i) => ({
    function: s.aggregate === 'None' ? 'Sum' : s.aggregate, field: s.field || null, name: value(i)
  }))
  const sort: QuerySort[] = m.order === 'value' ? [{ field: value(0), descending: m.descending }] : [{ field: m.x.field, descending: m.descending }]
  // With a second field, the limit counts the X axis' groups, so every row comes back and is cut here.
  return { groupBy, aggregates, sort, take: second ? 1000 : most, related }
}

// ---- Shaping ----

/** A cell's value as a number (totals come back as numbers or text). */
const num = (v: unknown): number | null => (v === null || v === undefined || v === '' ? null : Number.isFinite(Number(v)) ? Number(v) : null)

/** A group's name: a relation key's record, a date bucket's text, or the value; `(empty)` for none. */
function namer(result: PageDataResult, column: string) {
  const names = result.related?.[column]
  return (v: unknown) => (v === null || v === undefined || v === '' ? '(empty)' : names?.[String(v)] ?? String(v))
}
function columnIndex(result: PageDataResult, name: string) {
  const at = result.columns.findIndex(c => c.name === name)
  return at >= 0 ? at : result.columns.findIndex(c => c.name.toLowerCase() === name.toLowerCase())
}

export interface CategoryData { categories: string[]; series: { name: string; data: (number | null)[]; mapping?: ChartSeriesMapping }[] }

/** Categories along the X axis, with a series each (or one per split value). */
export function categoryData(type: string, m: ChartMapping, result: PageDataResult): CategoryData {
  const x = columnIndex(result, m.x!.field)
  const name = namer(result, m.x!.field)
  const own = summarized(m)
  const seriesColumns = m.series.map((s, i) => columnIndex(result, own ? s.field ?? '' : value(i)))
  if (splits(type) && m.splitBy) {
    const split = columnIndex(result, m.splitBy)
    const splitName = namer(result, m.splitBy)
    const v = own ? seriesColumns[0]! : columnIndex(result, value(0))
    const totals = new Map<string, number>()
    const cells = new Map<string, Map<string, number | null>>()
    for (const row of result.rows) {
      const c = name(row[x]), s = splitName(row[split])
      totals.set(c, (totals.get(c) ?? 0) + (num(row[v]) ?? 0))
      if (!cells.has(s)) cells.set(s, new Map())
      cells.get(s)!.set(c, num(row[v]))
    }
    let categories = [...totals.keys()]
    if (m.limit > 0 && categories.length > m.limit) {
      const kept = new Set(m.order === 'value'
        ? [...totals.entries()].sort((a, b) => (m.descending ? b[1] - a[1] : a[1] - b[1])).slice(0, m.limit).map(e => e[0])
        : categories.slice(0, m.limit))
      categories = categories.filter(c => kept.has(c))
    }
    return { categories, series: [...cells.entries()].map(([s, byCategory]) => ({ name: s, data: categories.map(c => byCategory.get(c) ?? null) })) }
  }
  const rows = m.limit > 0 ? result.rows.slice(0, m.limit) : result.rows
  return {
    categories: rows.map(r => name(r[x])),
    series: m.series.map((s, i) => ({ name: seriesName(s), mapping: s, data: rows.map(r => num(r[seriesColumns[i]!])) }))
  }
}

/** Two fields' groups, each pair with its total: a heat map's cells, a sankey's flows, a tree's leaves. */
export interface PairData { xs: string[]; ys: string[]; cells: { x: string; y: string; value: number }[]; name: string }
export function pairData(m: ChartMapping, result: PageDataResult): PairData {
  const own = summarized(m)
  const x = columnIndex(result, m.x!.field), y = m.y ? columnIndex(result, m.y) : -1
  const v = columnIndex(result, own ? m.series[0]?.field ?? '' : value(0))
  const xName = namer(result, m.x!.field), yName = m.y ? namer(result, m.y) : () => ''
  const cells = result.rows.map(r => ({ x: xName(r[x]), y: y >= 0 ? yName(r[y]) : '', value: num(r[v]) ?? 0 }))
  // The limit counts the first field's groups, the largest first when ordered by value.
  const totals = new Map<string, number>()
  for (const c of cells) totals.set(c.x, (totals.get(c.x) ?? 0) + c.value)
  let xs = [...totals.keys()]
  if (m.order === 'value') xs.sort((a, b) => (m.descending ? totals.get(b)! - totals.get(a)! : totals.get(a)! - totals.get(b)!))
  if (m.limit > 0) xs = xs.slice(0, m.limit)
  const kept = new Set(xs)
  const shown = cells.filter(c => kept.has(c.x))
  return { xs, ys: [...new Set(shown.map(c => c.y))], cells: shown, name: m.series[0] ? seriesName(m.series[0]) : 'Value' }
}

/** Points: each row's X, Y and size, in groups by the split field. */
export interface PointData {
  groups: { name: string; points: [unknown, number | null, number | null][] }[]
  xType: 'value' | 'time' | 'category'; yType: 'value' | 'time' | 'category'
}
const axisType = (t: FieldType | null | undefined) =>
  t === 'Date' || t === 'DateTime' ? 'time' as const : t === 'Integer' || t === 'Decimal' || t === 'Double' ? 'value' as const : t ? 'category' as const : 'value' as const
export function pointData(m: ChartMapping, result: PageDataResult): PointData {
  const x = columnIndex(result, m.x!.field), y = columnIndex(result, m.y!)
  const size = m.size ? columnIndex(result, m.size) : -1
  const split = m.splitBy ? columnIndex(result, m.splitBy) : -1
  const splitName = m.splitBy ? namer(result, m.splitBy) : () => ''
  const groups = new Map<string, [unknown, number | null, number | null][]>()
  for (const r of result.rows) {
    const g = split >= 0 ? splitName(r[split]) : m.y!
    if (!groups.has(g)) groups.set(g, [])
    groups.get(g)!.push([r[x], num(r[y]), size >= 0 ? num(r[size]) : null])
  }
  return {
    groups: [...groups.entries()].map(([name, points]) => ({ name, points })),
    xType: axisType(result.columns[x]?.type), yType: axisType(result.columns[y]?.type)
  }
}

/** The rows as a dataset (a header row, then a row each), for a custom chart. */
export function datasetOf(m: ChartMapping, result: PageDataResult): unknown[][] {
  if (m.x && m.series.length) {
    const data = categoryData('customChart', m, result)
    return [[m.x.field, ...data.series.map(s => s.name)], ...data.categories.map((c, i) => [c, ...data.series.map(s => s.data[i] ?? null)])]
  }
  return [result.columns.map(c => c.name), ...result.rows]
}

/** Placeholder data for the builder's canvas while a chart isn't bound. */
export function sampleResult(type: string): { mapping: ChartMapping; result: PageDataResult } {
  const kind = kindOf(type)
  const months = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun']
  const base = { limit: 0, order: 'x' as const, descending: false }
  if (kind === 'scatter') {
    const rows = Array.from({ length: 24 }, (_, i) => [10 + ((i * 37) % 90), 20 + ((i * 53) % 70), 5 + ((i * 13) % 30), i % 2 ? 'A' : 'B'])
    return {
      mapping: { ...base, x: { field: 'x' }, y: 'y', size: 'size', splitBy: 'group', series: [] },
      result: { columns: [{ name: 'x', type: 'Decimal' }, { name: 'y', type: 'Decimal' }, { name: 'size', type: 'Decimal' }, { name: 'group', type: 'Text' }], rows, total: rows.length }
    }
  }
  if (kind === 'matrix' || kind === 'flow' || kind === 'hierarchy') {
    const xs = kind === 'flow' ? ['Web', 'Email', 'Phone'] : ['North', 'South', 'East']
    const ys = kind === 'flow' ? ['Sales', 'Support'] : ['Q1', 'Q2', 'Q3']
    const rows = xs.flatMap((x, i) => ys.map((y, j) => [x, y, 10 + ((i * 7 + j * 11) % 25)]))
    return {
      mapping: { ...base, x: { field: 'a' }, y: 'b', series: [{ field: 'v', aggregate: 'None' }] },
      result: { columns: [{ name: 'a', type: 'Text' }, { name: 'b', type: 'Text' }, { name: 'v', type: 'Decimal' }], rows, total: rows.length }
    }
  }
  const values = [[12, 7], [19, 9], [15, 11], [24, 8], [21, 13], [28, 10]]
  const two = manySeries(type) && type !== 'customChart'
  return {
    mapping: { ...base, x: { field: 'month' }, series: [{ field: 'a', aggregate: 'None', label: 'Series A' }, ...(two ? [{ field: 'b', aggregate: 'None' as const, label: 'Series B' }] : [])] },
    result: { columns: [{ name: 'month', type: 'Text' }, { name: 'a', type: 'Decimal' }, { name: 'b', type: 'Decimal' }], rows: months.map((m, i) => [m, ...values[i]!]), total: 6 }
  }
}

/** A date bucket's label, for the inspector. */
export const bucketLabels: Record<DateBucket, string> = { Year: 'By year', Month: 'By month', Day: 'By day' }
