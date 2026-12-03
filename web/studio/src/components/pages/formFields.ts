// A Form's fields, as the builder and the app share them: which input fits a field of the form's
// model (Generate fields, and the Field setting's hint), and how a record's value goes into an
// input and back (the app's own conversions are tableEdits' toApp).
import type { FieldType, JsonValue, PageDataField } from '../../api'
import { normalTime, utcText } from './dateTimes'
import { fileValuesOf } from '../../files'

/** The input a field is edited with: a relation (or dataset) a select, yes/no a checkbox, a number a number input, dates their own. */
export function inputFor(field: Pick<PageDataField, 'type' | 'relation' | 'file' | 'form'>): string | null {
  if (field.relation) return 'select'
  if (field.file) return 'fileInput'
  if (field.type === 'Text' && field.form?.input === 'textArea') return 'textArea'
  switch (field.type) {
    case 'Key': return null
    case 'Boolean': return 'checkbox'
    case 'Integer': case 'Decimal': case 'Double': return 'numberInput'
    case 'Date': return 'dateInput'
    case 'DateTime': return 'dateTimeInput'
    case 'Time': return 'timeInput'
    default: return 'textInput'
  }
}

/**
 * The settings an input for `field` starts with, from the model's Form tab (as the forms Gears makes
 * get them, ModelForms.Apply): a number's format and decimals, the placeholder, help, a text input's
 * mask, a file's types and size. Only those the input has and hasn't set itself (`own`).
 */
export function startingProps(field: PageDataField, inputType: string, own: Record<string, JsonValue | undefined> = {}): Record<string, JsonValue> {
  const form = field.form
  const out: Record<string, JsonValue> = {}
  const set = (key: string, value: JsonValue | null | undefined) => {
    if (value === null || value === undefined || value === '') return
    const mine = own[key]
    if (mine === undefined || mine === '' || mine === null) out[key] = value
  }
  if (inputType === 'numberInput') {
    const whole = field.type === 'Integer'
    const format = form?.input || (whole ? null : 'number')
    set('format', format)
    if (format && format !== 'stepper') set('decimals', form?.decimals ?? (whole ? null : 2))
  }
  set('placeholder', form?.placeholder)
  set('helpText', form?.help)
  if (inputType === 'textInput') set('mask', form?.mask)
  if (inputType === 'fileInput') {
    set('accept', form?.accept)
    set('maxSize', form?.maxSize)
    set('storage', form?.storage)
    if (field.multiple) set('multiple', true)
  }
  return out
}

/** The inputs a field's type fits (for the Field setting's note when it's another). */
const fits: Record<string, string[]> = {
  Boolean: ['checkbox', 'switch', 'select', 'radioGroup', 'segmentedControl'],
  Integer: ['numberInput', 'slider', 'rating'], Decimal: ['numberInput', 'slider'], Double: ['numberInput', 'slider'],
  Date: ['dateInput'], DateTime: ['dateTimeInput'], Time: ['timeInput'],
  Text: ['textInput', 'textArea', 'codeEditor', 'richTextEditor', 'select', 'radioGroup', 'segmentedControl', 'listBox'],
  Guid: ['textInput']
}
/** Whether an input type fits a field (a relation takes a select, list box or radio group). */
export function fitsField(inputType: string, field: Pick<PageDataField, 'type' | 'relation' | 'file' | 'form'>): boolean {
  if (field.relation) return ['select', 'listBox', 'radioGroup'].includes(inputType)
  if (field.file) return inputType === 'fileInput'
  return (fits[field.type] ?? ['textInput']).includes(inputType)
}

/** A record's value as an input of `inputType` holds it. */
export function toInput(inputType: string, type: FieldType | null, value: unknown): JsonValue {
  const empty = value === null || value === undefined
  switch (inputType) {
    case 'fileInput': {
      // A Files property comes as a list: the input keeps it as a JSON list of files.
      if (!Array.isArray(value)) return empty ? '' : String(value)
      const files = fileValuesOf(value)
      return files.length ? JSON.stringify(files) : ''
    }
    case 'checkbox': case 'switch': return value === true || value === 'true'
    case 'numberInput': case 'rating': case 'slider': return empty || value === '' || !Number.isFinite(Number(value)) ? null : Number(value)
    case 'dateInput': return empty ? '' : String(value).slice(0, 10)
    case 'dateTimeInput': return empty ? '' : utcText(String(value).endsWith('Z') || /[+-]\d{2}:\d{2}$/.test(String(value)) ? String(value) : `${value}Z`)
    case 'timeInput': return empty ? '' : normalTime(String(value).length > 5 && String(value).endsWith(':00') ? String(value).slice(0, 5) : String(value))
    case 'multiSelect': case 'tags': case 'checkboxGroup': case 'switchGroup': case 'datePicker':
      return Array.isArray(value) ? value.map(v => String(v)) : []
    case 'select': case 'radioGroup': case 'segmentedControl': case 'listBox':
      return empty ? '' : type === 'Boolean' ? String(value) : String(value)
    default: return empty ? '' : String(value)
  }
}

/** A record's value for a field, however the app cased its name (it writes camelCase). */
export function fieldOf(record: Record<string, unknown> | null, name: string): unknown {
  if (!record) return undefined
  const key = Object.keys(record).find(k => k.toLowerCase() === name.toLowerCase())
  return key === undefined ? undefined : record[key]
}
