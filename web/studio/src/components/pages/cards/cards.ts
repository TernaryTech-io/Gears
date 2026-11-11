// A Stat or Trend card's totals: what it asks the server for (one total of its data's rows, with
// the data's filter; the same total by recent periods for a sparkline), and the trend between two
// totals. The database works them out (PageDataService), over every row.
import { type CardTotal, type EnvironmentSlug, type FilterGroup, type JsonValue } from '../../../api'
import { readOf, readRows, type BoundData } from '../pageData'

/** A Total property's value, with the defaults filled in. */
export function totalOf(value: JsonValue | undefined): CardTotal {
  const v = value && typeof value === 'object' && !Array.isArray(value) ? value as unknown as Partial<CardTotal> : {}
  const aggregate = v.aggregate && ['Count', 'Sum', 'Average', 'Minimum', 'Maximum'].includes(v.aggregate) ? v.aggregate : 'Count'
  return {
    aggregate, field: v.field || null,
    trend: v.trend && typeof v.trend === 'object' && v.trend.field ? { field: v.trend.field, bucket: v.trend.bucket ?? 'Month', periods: v.trend.periods ?? 12 } : null
  }
}

/** Whether a total can be asked for: a count of rows, or an aggregate with its field. */
export const ready = (t: CardTotal) => t.aggregate === 'Count' || !!t.field

const num = (v: unknown) => (v === null || v === undefined || v === '' || !Number.isFinite(Number(v)) ? null : Number(v))


/** One total of the rows the binding and filter give; null when there are none to total (an average of no rows). */
export async function loadTotal(projectId: string, environment: EnvironmentSlug, binding: BoundData, filter: FilterGroup | null, total: CardTotal) {
  const result = await readRows(projectId, environment, binding, {
    ...readOf(binding), filter, sort: [], skip: 0, take: 1,
    aggregates: [{ function: total.aggregate, field: total.field || null, name: 'v' }]
  })
  const at = result.columns.findIndex(c => c.name === 'v')
  return num(result.rows[0]?.[at])
}

/** The total over the last periods, oldest first (a period with no rows isn't there). */
export async function loadPeriods(projectId: string, environment: EnvironmentSlug, binding: BoundData, filter: FilterGroup | null, total: CardTotal) {
  const trend = total.trend!
  const result = await readRows(projectId, environment, binding, {
    ...readOf(binding), filter, sort: [{ field: trend.field, descending: true }], skip: 0, take: trend.periods ?? 12,
    groupBy: [{ field: trend.field, bucket: trend.bucket }],
    aggregates: [{ function: total.aggregate, field: total.field || null, name: 'v' }]
  })
  const at = result.columns.findIndex(c => c.name === 'v')
  const date = result.columns.findIndex(c => c.name === trend.field)
  // Rows without a date are a group of their own; they're no period.
  return result.rows.filter(r => r[date] !== null && r[date] !== undefined).map(r => num(r[at]) ?? 0).reverse()
}

/** The change from `before` to `now`, in percent; null when it can't be said (nothing before). */
export function change(now: number | null, before: number | null): number | null {
  if (now === null || before === null || before === 0) return null
  return ((now - before) / Math.abs(before)) * 100
}
