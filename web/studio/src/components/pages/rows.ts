// A List view's rows, as its template's components read them: each repetition draws copies of the
// template's components (and what's inside them) that carry the row, `item` and `index`. A copy is
// the component itself to everything else (its id, properties and handlers), so the runtime and the
// builder work them out as they do any component, and read the row from it when an expression
// names item or index. The builder and the app share this.
import { api, type EnvironmentSlug, type FilterGroup, type JsonValue, type PageComponent, type PageDataResult } from '../../api'
import { readOf, type BoundData } from './pageData'

/** A repetition's row: its values by field, and its place on the page (0 first). */
export interface Row { item: Record<string, unknown> | null; index: number }

const ROW = Symbol('row')
type Rowed = PageComponent & { [ROW]?: Row }

/** A component (and its slots' components) carrying a row. */
export function withRow(component: PageComponent, row: Row): PageComponent {
  const slots = component.slots
    ? Object.fromEntries(Object.entries(component.slots).map(([name, list]) => [name, list.map(c => withRow(c, row))]))
    : component.slots
  return { ...component, ...(slots ? { slots } : {}), [ROW]: row } as Rowed
}

/** The row a component carries; null outside a List view's repetitions. */
export function rowOf(component: PageComponent | null | undefined): Row | null {
  return (component as Rowed | null | undefined)?.[ROW] ?? null
}

/** A page of rows as objects by field. */
export function rowItems(result: PageDataResult | null): Record<string, unknown>[] {
  if (!result) return []
  return result.rows.map(row => Object.fromEntries(result.columns.map((c, i) => [c.name, row[i]])))
}

// ---- The user's filters and sort (a List or Grid view's Fields settings) ----

/** A Fields setting's field names. */
export function fieldsOf(value: JsonValue | undefined): string[] {
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === 'string' && v.length > 0) : []
}

/** One of a field's values the user can choose: its key (as text), what's shown, and how many rows have it. */
export interface Choice { key: string; value: unknown; label: string; count: number }

/**
 * A field's values in the data (with its own filter), worked out by the server as groups, the
 * most common first (at most 100). A relation's key is shown by its record's name.
 */
export async function choicesOf(projectId: string, environment: EnvironmentSlug, binding: BoundData, filter: FilterGroup | null, field: string): Promise<Choice[]> {
  const result = await api.pageData(projectId, environment, {
    ...readOf(binding), filter, sort: [], skip: 0, take: 100, groupBy: [{ field }], aggregates: [{ function: 'Count', name: 'count' }], related: [field]
  })
  const at = Math.max(0, result.columns.findIndex(c => c.name === field))
  const counted = result.columns.findIndex(c => c.name === 'count')
  const names = result.related?.[field] ?? {}
  return result.rows
    .map(row => {
      const value = row[at]
      const empty = value === null || value === undefined || value === ''
      const key = empty ? NONE : String(value)
      const shown = empty ? '(none)' : names[key] ?? (typeof value === 'boolean' ? (value ? 'Yes' : 'No') : key)
      return { key, value, label: shown, count: counted >= 0 ? Number(row[counted] ?? 0) : 0 }
    })
    .sort((a, b) => b.count - a.count || a.label.localeCompare(b.label))
}

/** The key of the choice of rows without a value. */
const NONE = '∅'

/** A chosen value as a filter on its field; none for no choice. */
export function choiceGroup(field: string, choice: Choice | null): FilterGroup | null {
  if (!choice) return null
  return {
    kind: 'group', logic: 'And',
    children: [choice.key === NONE ? { kind: 'condition', field, operator: 'IsEmpty' } : { kind: 'condition', field, operator: 'Equals', value: choice.key }]
  }
}
