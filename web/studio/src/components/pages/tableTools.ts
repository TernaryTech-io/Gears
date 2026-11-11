// The Advanced table's tools, as filters for the server and files for its users: the search box (every
// text column shown, contains), a filter on each heading (comparisons by the column's type), the
// columns its users hide (remembered by the browser), and the rows as CSV.
import { ref, watch, type Ref } from 'vue'
import type { FieldType, FilterCondition, FilterGroup, FilterOperator, PageDataResult } from '../../api'
import { formatOf } from './cellFormat'
import type { ShownColumn } from './pageData'

/** A heading's filter: how it compares, and the value typed. */
export interface HeadingFilter { operator: FilterOperator; value: string }

const textOperators: FilterOperator[] = ['Contains', 'Equals', 'NotEquals', 'StartsWith', 'EndsWith']
const orderedOperators: FilterOperator[] = ['Equals', 'NotEquals', 'GreaterThan', 'GreaterThanOrEqual', 'LessThan', 'LessThanOrEqual']
export const headingOperatorLabels: Partial<Record<FilterOperator, string>> = {
  Contains: 'Contains', Equals: 'Is', NotEquals: 'Is not', StartsWith: 'Starts with', EndsWith: 'Ends with',
  GreaterThan: 'Greater than', GreaterThanOrEqual: 'At least', LessThan: 'Less than', LessThanOrEqual: 'At most'
}

/** The comparisons a column's heading offers; none for keys (a relation's is shown as a name, but filtered by key). */
export function headingOperators(type: FieldType | null): FilterOperator[] {
  switch (type) {
    case 'Text': case null: return textOperators
    case 'Boolean': return ['Equals']
    case 'Key': case 'Guid': return []
    default: return orderedOperators
  }
}

const group = (logic: 'And' | 'Or', children: (FilterGroup | FilterCondition)[]): FilterGroup | null =>
  children.length ? { kind: 'group', logic, children } : null

/** The search: any text column shown containing the term. */
export function searchGroup(term: string, columns: ShownColumn[]): FilterGroup | null {
  const text = term.trim()
  if (!text) return null
  return group('Or', columns.filter(c => c.type === 'Text' && formatOf(c.settings, c.type) !== 'relation')
    .map(c => ({ kind: 'condition' as const, field: c.field, operator: 'Contains' as const, value: text })))
}

/**
 * Whether a heading filter's value is whole for its column's type, so it can be sent: a number, a
 * date (YYYY-MM-DD), a date and time (YYYY-MM-DDTHH:MM, seconds optional) or a time (HH:MM). Text is
 * always whole. A part-typed value is held back until it is, rather than sent and refused.
 */
export function headingValueReady(type: FieldType | null, value: string): boolean {
  const v = value.trim()
  if (!v) return false
  const validDate = (d: string) => { const t = Date.parse(`${d}T00:00:00Z`); return !Number.isNaN(t) && new Date(t).toISOString().startsWith(d) }
  switch (type) {
    case 'Integer': return /^-?\d+$/.test(v)
    case 'Decimal': case 'Double': return /^-?(\d+\.?\d*|\.\d+)$/.test(v)
    case 'Date': return /^\d{4}-\d{2}-\d{2}$/.test(v) && validDate(v)
    case 'DateTime': {
      const m = /^(\d{4}-\d{2}-\d{2})(?:[T ]([01]\d|2[0-3]):[0-5]\d(?::[0-5]\d)?)?$/.exec(v)
      return !!m && validDate(m[1]!)
    }
    case 'Time': return /^([01]\d|2[0-3]):[0-5]\d(:[0-5]\d)?$/.test(v)
    default: return true
  }
}

/** The headings' filters that have a whole value, for the columns shown. */
export function headingGroup(filters: Record<string, HeadingFilter>, columns: ShownColumn[]): FilterGroup | null {
  return group('And', columns.flatMap(c => {
    const filter = filters[c.field]
    const value = filter?.value.trim()
    return filter && value && headingValueReady(c.type, value) && headingOperators(c.type).includes(filter.operator)
      ? [{ kind: 'condition' as const, field: c.field, operator: filter.operator, value }]
      : []
  }))
}

/** Every filter that applies, together. */
export function combine(...groups: (FilterGroup | null)[]): FilterGroup | null {
  const present = groups.filter((g): g is FilterGroup => !!g && g.children.length > 0)
  return present.length === 0 ? null : present.length === 1 ? present[0]! : { kind: 'group', logic: 'And', children: present }
}

/** The columns a user hid, kept in the browser by `key` (none when it can't keep them). */
export function useHiddenColumns(key: string): Ref<string[]> {
  const read = () => {
    try {
      const stored = JSON.parse(localStorage.getItem(key) ?? '[]')
      return Array.isArray(stored) ? stored.filter((v): v is string => typeof v === 'string') : []
    } catch {
      return []
    }
  }
  const hidden = ref<string[]>(read())
  watch(hidden, value => {
    try {
      if (value.length) localStorage.setItem(key, JSON.stringify(value))
      else localStorage.removeItem(key)
    } catch {
      // Not kept; this visit still has them.
    }
  }, { deep: true })
  return hidden
}

/** The rows as CSV: the columns shown, headed by their headings; values as stored, a relation's key as its record's name. */
export function toCsv(columns: ShownColumn[], result: PageDataResult): string {
  const index = new Map(result.columns.map((c, i) => [c.name, i]))
  const quote = (value: unknown) => {
    const text = value === null || value === undefined ? '' : String(value)
    return /[",\r\n]/.test(text) || /^\s|\s$/.test(text) ? `"${text.replace(/"/g, '""')}"` : text
  }
  const lines = [columns.map(c => quote(c.label)).join(',')]
  for (const row of result.rows) {
    lines.push(columns.map(c => {
      const value = row[index.get(c.field) ?? -1]
      const named = value != null ? result.related?.[c.field]?.[String(value)] : undefined
      return quote(named ?? value)
    }).join(','))
  }
  return lines.join('\r\n') + '\r\n'
}

/** Hands the browser a file to save. */
export function saveFile(name: string, text: string, type = 'text/csv;charset=utf-8') {
  // A byte order mark, so spreadsheets read it as UTF-8.
  const url = URL.createObjectURL(new Blob(['﻿', text], { type }))
  const link = document.createElement('a')
  link.href = url
  link.download = name
  document.body.appendChild(link)
  link.click()
  link.remove()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
