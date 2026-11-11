// Checks a value typed in the designer against a property's type and settings, the way the
// database and Ternary.Data will treat it. Used by each property's try-out field and its default.
import type { PropertyModel, PropertyType } from './api'

export interface ValueCheck { ok: boolean; message: string }

const INT32 = [-2147483648n, 2147483647n]
const INT64 = [-9223372036854775808n, 9223372036854775807n]
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** The HTML input that fits a type. */
export function inputType(type: PropertyType): string {
  switch (type) {
    case 'Bool': return 'checkbox'
    case 'DateTime': return 'datetime-local'
    case 'Date': return 'date'
    case 'Time': return 'time'
    default: return 'text'
  }
}

/** A placeholder showing what a value looks like. */
export function example(p: PropertyModel): string {
  switch (p.type) {
    case 'String': return p.maxLength ? `Text, up to ${p.maxLength} characters` : 'Text'
    case 'Int': return 'Whole number, e.g. 42'
    case 'Long': return 'Whole number, e.g. 9000000000'
    case 'Decimal': return p.precision ? `Number with up to ${p.scale ?? 0} decimals, e.g. ${sampleDecimal(p)}` : 'Exact number, e.g. 19.99'
    case 'Double': return 'Number, e.g. 3.14'
    case 'Guid': return 'e.g. 3f2504e0-4f89-11d3-9a0c-0305e82c3301'
    default: return ''
  }
}

function sampleDecimal(p: PropertyModel): string {
  const whole = Math.max(1, Math.min(3, (p.precision ?? 3) - (p.scale ?? 0)))
  const fraction = p.scale ?? 0
  return '9'.repeat(whole) + (fraction > 0 ? '.' + '9'.repeat(fraction) : '')
}

/**
 * Whether `raw` is a valid value for `p`. `asDefault` skips the required check, since a
 * default is what's stored when nothing is given.
 */
export function checkValue(p: PropertyModel, raw: string | boolean | null | undefined, asDefault = false): ValueCheck {
  const text = typeof raw === 'boolean' ? String(raw) : (raw ?? '').trim()
  if (text === '') {
    if (!asDefault && p.required) return { ok: false, message: 'A value is required.' }
    if (!asDefault && !p.nullable && !p.default) return { ok: true, message: `Empty is stored as ${emptyValue(p.type)}.` }
    return { ok: true, message: asDefault ? 'No default.' : 'Empty is allowed.' }
  }
  switch (p.type) {
    case 'String':
      if (p.maxLength && text.length > p.maxLength) return { ok: false, message: `Too long: ${text.length} of ${p.maxLength} characters.` }
      return { ok: true, message: p.maxLength ? `${text.length} of ${p.maxLength} characters.` : 'Valid text.' }
    case 'Int':
    case 'Long': {
      if (!/^[-+]?\d+$/.test(text)) return { ok: false, message: 'Not a whole number.' }
      const [min, max] = p.type === 'Int' ? INT32 : INT64
      const value = BigInt(text)
      return value < min || value > max
        ? { ok: false, message: `Out of range for ${p.type === 'Int' ? 'Int (±2.1 billion)' : 'Long'}.` }
        : { ok: true, message: 'Valid whole number.' }
    }
    case 'Decimal': {
      const match = /^[-+]?(\d*)(?:\.(\d*))?$/.exec(text)
      if (!match || (match[1] === '' && !match[2])) return { ok: false, message: 'Not a number. Use a point for decimals, e.g. 19.99.' }
      const whole = match[1].replace(/^0+(?=\d)/, '').length
      const fraction = (match[2] ?? '').replace(/0+$/, '').length
      if (p.precision) {
        const scale = p.scale ?? 0
        if (fraction > scale) return { ok: false, message: `Too many decimals: at most ${scale}.` }
        if (whole > p.precision - scale) return { ok: false, message: `Too large: at most ${p.precision - scale} digits before the point.` }
      }
      return { ok: true, message: 'Valid decimal.' }
    }
    case 'Double':
      return /^[-+]?(\d+\.?\d*|\.\d+)(e[-+]?\d+)?$/i.test(text) && Number.isFinite(Number(text))
        ? { ok: true, message: 'Valid number.' }
        : { ok: false, message: 'Not a number.' }
    case 'Bool':
      return text === 'true' || text === 'false' ? { ok: true, message: 'Valid true/false.' } : { ok: false, message: 'Use true or false.' }
    case 'Guid':
      return GUID.test(text) ? { ok: true, message: 'Valid GUID.' } : { ok: false, message: 'Not a GUID (8-4-4-4-12 hex digits).' }
    case 'Date':
      return /^\d{4}-\d{2}-\d{2}$/.test(text) && !Number.isNaN(Date.parse(text)) ? { ok: true, message: 'Valid date.' } : { ok: false, message: 'Use a date like 2026-10-28.' }
    case 'Time':
      return /^\d{2}:\d{2}(:\d{2}(\.\d+)?)?$/.test(text) ? { ok: true, message: 'Valid time.' } : { ok: false, message: 'Use a time like 14:30.' }
    case 'DateTime':
      return !Number.isNaN(Date.parse(text)) ? { ok: true, message: 'Valid date and time.' } : { ok: false, message: 'Use a date and time like 2026-10-28T14:30.' }
  }
}

function emptyValue(type: PropertyType): string {
  switch (type) {
    case 'String': return 'empty text'
    case 'Bool': return 'false'
    case 'DateTime': case 'Date': case 'Time': return 'the minimum date'
    case 'Guid': return 'an all-zero id'
    default: return '0'
  }
}

/** "Decimal(18,2)", "String(200)", "Int". */
export function typeLabel(p: PropertyModel): string {
  if (p.array) return `${p.type}[]`
  if (p.file) return 'File'
  if (p.textFormat) return p.textFormat === 'Plain' ? 'Long text' : `Long text (${p.textFormat})`
  if (p.type === 'String' && p.maxLength) return `String(${p.maxLength})`
  if (p.type === 'Decimal' && p.precision) return `Decimal(${p.precision},${p.scale ?? 0})`
  return p.type
}
