// How a table's cell shows its value, by its column's format (auto goes by the field's type):
// numbers, currency and percentages with the browser's separators; dates in the date inputs'
// formats; yes/no as a tick; tags as colored badges; links and email addresses; and a relation's
// key as the related record's name (found by the server, PageDataService).
import type { ColumnFormat, DataColumn, FieldType } from '../../api'
import { fileValueOf, fileValuesOf } from '../../files'

/** What a cell shows: text, a tick, a tag (with its color), a link, a file, or a Files property's files. */
export interface CellView {
  kind: 'text' | 'tick' | 'tag' | 'link' | 'file' | 'files'; text: string; href?: string; color?: string; fileId?: string
  files?: { id: string; name: string }[]
}

/** The colors a tag can be (Tabler's; PageRules.TagColors), in the order tags take them. */
export const tagColors = ['blue', 'green', 'orange', 'purple', 'teal', 'pink', 'yellow', 'azure', 'red', 'lime', 'indigo', 'cyan', 'secondary']

export const formatLabels: Record<ColumnFormat, string> = {
  auto: 'Auto', text: 'Text', number: 'Number', currency: 'Currency', percent: 'Percent', date: 'Date', dateTime: 'Date and time', time: 'Time',
  boolean: 'Yes/no (a tick)', tag: 'Tag', link: 'Link', email: 'Email', relation: 'Related record'
}
export const dateFormats = [
  { label: 'As the browser does', value: 'locale' }, { label: 'MM/DD/YYYY', value: 'MM/DD/YYYY' }, { label: 'DD/MM/YYYY', value: 'DD/MM/YYYY' },
  { label: 'DD.MM.YYYY', value: 'DD.MM.YYYY' }, { label: 'YYYY-MM-DD', value: 'iso' }
]

/** The format a column has: its own, or its field's type's (a relation's key names its record). */
export function formatOf(column: DataColumn, type: FieldType | null): Exclude<ColumnFormat, 'auto'> {
  if (column.format && column.format !== 'auto') return column.format
  switch (type) {
    case 'Integer': case 'Decimal': case 'Double': return 'number'
    case 'Boolean': return 'boolean'
    case 'Date': return 'date'
    case 'DateTime': return 'dateTime'
    case 'Time': return 'time'
    case 'Key': return column.field === 'Id' ? 'text' : 'relation'
    default: return 'text'
  }
}

/** How a column lines up: its own alignment, or numbers to the right and ticks in the middle. */
export function alignOf(column: DataColumn, format: ColumnFormat): 'start' | 'center' | 'end' | undefined {
  if (column.align === 'left') return 'start'
  if (column.align === 'center') return 'center'
  if (column.align === 'right') return 'end'
  return ['number', 'currency', 'percent'].includes(format) ? 'end' : format === 'boolean' ? 'center' : undefined
}

/** A tag's color: chosen for its value, or one of the palette's by the value's text. */
export function tagColorOf(text: string, chosen: Record<string, string> | null | undefined) {
  if (chosen?.[text]) return chosen[text]!
  let hash = 0
  for (const c of text) hash = (hash * 31 + c.charCodeAt(0)) | 0
  return tagColors[Math.abs(hash) % (tagColors.length - 1)]!
}

function number(value: unknown): number | null {
  const n = typeof value === 'number' ? value : typeof value === 'string' && value.trim() ? Number(value) : NaN
  return Number.isFinite(n) ? n : null
}

/** A date (YYYY-MM-DD, or the start of a date and time) in one of the date inputs' formats. */
export function formatDate(value: string, format: string | null | undefined) {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(value)
  if (!match) return value
  const [, y, m, d] = match
  switch (format ?? 'locale') {
    case 'MM/DD/YYYY': return `${m}/${d}/${y}`
    case 'DD/MM/YYYY': return `${d}/${m}/${y}`
    case 'DD.MM.YYYY': return `${d}.${m}.${y}`
    case 'iso': return `${y}-${m}-${d}`
    default: return new Date(Number(y), Number(m) - 1, Number(d)).toLocaleDateString()
  }
}

/** A time (HH:MM:SS…) as HH:MM. */
const formatTime = (value: string) => /^(\d{1,2}:\d{2})/.exec(value)?.[1] ?? value

/** What a cell shows for `value` in `column` (of the field's `type`); `related` names a relation's keys. */
export function cellView(value: unknown, column: DataColumn, type: FieldType | null, related?: Record<string, string | null> | null): CellView {
  const format = formatOf(column, type)
  const empty: CellView = { kind: 'text', text: '' }
  if (value === null || value === undefined || value === '') return empty
  // A Files property's value: a list (from the app), or its JSON text (from a query).
  if (Array.isArray(value) || (typeof value === 'string' && /^\s*\[\s*["{]/.test(value))) {
    const files = fileValuesOf(value)
    if (files.length) return { kind: 'files', text: files.map(f => f.name).join(', '), files: files.map(f => ({ id: f.id, name: f.name })) }
  }
  const text = String(value)
  switch (format) {
    case 'number': case 'currency': case 'percent': {
      const n = number(value)
      if (n === null) return { kind: 'text', text }
      const decimals = typeof column.decimals === 'number' ? column.decimals : format === 'currency' ? 2 : null
      const digits = decimals === null ? { maximumFractionDigits: 10 } : { minimumFractionDigits: decimals, maximumFractionDigits: decimals }
      if (format === 'currency') {
        try {
          return { kind: 'text', text: n.toLocaleString(undefined, { style: 'currency', currency: column.currency || 'USD', ...digits }) }
        } catch {
          return { kind: 'text', text: n.toLocaleString(undefined, digits) }
        }
      }
      return { kind: 'text', text: n.toLocaleString(undefined, digits) + (format === 'percent' ? '%' : '') }
    }
    case 'date': return { kind: 'text', text: formatDate(text, column.dateFormat) }
    case 'dateTime': {
      const time = /[T ](\d{2}:\d{2})/.exec(text)?.[1]
      if (!column.dateFormat || column.dateFormat === 'locale') {
        const date = new Date(text)
        return { kind: 'text', text: Number.isNaN(date.getTime()) ? text : date.toLocaleString(undefined, { dateStyle: 'short', timeStyle: 'short' }) }
      }
      return { kind: 'text', text: `${formatDate(text, column.dateFormat)}${time ? ` ${time}` : ''}` }
    }
    case 'time': return { kind: 'text', text: formatTime(text) }
    case 'boolean': return value === true || text === 'true' || text === '1' ? { kind: 'tick', text: 'Yes' } : empty
    case 'tag': {
      const shown = related?.[text] ?? text
      return { kind: 'tag', text: shown, color: tagColorOf(shown, column.tagColors) }
    }
    case 'relation': return { kind: 'text', text: related?.[text] ?? text }
    case 'link': return /^https?:\/\//i.test(text) ? { kind: 'link', text, href: text } : { kind: 'text', text }
    case 'email': return text.includes('@') ? { kind: 'link', text, href: `mailto:${text}` } : { kind: 'text', text }
    default: {
      // A File property's value: the file's name, linked to it.
      const file = fileValueOf(value)
      return file ? { kind: 'file', text: file.name, fileId: file.id } : { kind: 'text', text }
    }
  }
}
