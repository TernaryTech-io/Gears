// What the model builder offers a property as: a kind (Text, Number, …, Has many), and for each
// kind the choices under it. Kinds are a view of the model document: Number is Int, Long, Double or
// Decimal; Long Text is unlimited text with a format; Array is a list of values; File is one File
// Storage file and Files a list of them (an array of File values); Has one and Has many are
// relations; Dataset is a relation to a dataset (one value, or several). Embeds one and Embeds a
// list are a document database's embedded models, read from its documents (not made here).
import type { AdvancedSelectItem, SelectItem } from '@ternarytech-io/gears-ui'
import type { PropertyModel, PropertyType, TextFormat } from './api'

export type ValueKind = 'Text' | 'Number' | 'Date' | 'Boolean' | 'Identifier' | 'Array' | 'LongText' | 'File' | 'Files'
export type PropertyKind = ValueKind | 'HasOne' | 'HasMany' | 'Dataset' | 'EmbedsOne' | 'EmbedsMany'

export const kindItems: AdvancedSelectItem<PropertyKind>[] = [
  { label: 'Text', value: 'Text', icon: 'letter-case', group: 'Values' },
  { label: 'Number', value: 'Number', icon: '123', group: 'Values' },
  { label: 'Date', value: 'Date', icon: 'calendar', group: 'Values' },
  { label: 'Boolean', value: 'Boolean', icon: 'toggle-left', group: 'Values' },
  { label: 'Identifier', value: 'Identifier', icon: 'fingerprint', group: 'Values', description: 'A GUID' },
  { label: 'Array', value: 'Array', icon: 'brackets', group: 'Values' },
  { label: 'Long Text', value: 'LongText', icon: 'code', group: 'Values' },
  { label: 'File', value: 'File', icon: 'file-upload', group: 'Values', description: 'Kept in File Storage' },
  { label: 'Files', value: 'Files', icon: 'files', group: 'Values', description: 'Several, kept in File Storage' },
  { label: 'Has one', value: 'HasOne', icon: 'link', group: 'Relations' },
  { label: 'Has many', value: 'HasMany', icon: 'list-tree', group: 'Relations' },
  { label: 'Dataset', value: 'Dataset', icon: 'list-details', group: 'Relations', description: 'Picks from a dataset' },
  { label: 'Embeds one', value: 'EmbedsOne', icon: 'box-model-2', group: 'Embedded', description: 'Saved inside the document' },
  { label: 'Embeds a list', value: 'EmbedsMany', icon: 'stack-2', group: 'Embedded', description: 'Saved inside the document' }
]

export const numberTypes: { label: string; value: PropertyType }[] = [
  { label: 'Int', value: 'Int' }, { label: 'Long', value: 'Long' }, { label: 'Double', value: 'Double' }, { label: 'Decimal', value: 'Decimal' }
]
export const dateTypes: { label: string; value: PropertyType }[] = [
  { label: 'Date & Time', value: 'DateTime' }, { label: 'Date Only', value: 'Date' }, { label: 'Time Only', value: 'Time' }
]
/** What an array's items are, in one list: text, each number type, each date type, or booleans. */
export const arrayTypes: SelectItem<PropertyType>[] = [
  { label: 'Text', value: 'String' },
  ...numberTypes.map(t => ({ ...t, group: 'Number' })),
  ...dateTypes.map(t => ({ ...t, group: 'Date' })),
  { label: 'Boolean', value: 'Bool' }
]
/** What a dataset's values are: text, or one of the number types (grouped, as an array's items are). */
export const datasetValueTypes: SelectItem<PropertyType>[] = [
  { label: 'Text', value: 'String' },
  ...numberTypes.map(t => ({ ...t, group: 'Number' }))
]
export const textFormats: { label: string; value: TextFormat }[] = [
  { label: 'Plain', value: 'Plain' }, { label: 'Markdown', value: 'Markdown' }, { label: 'Code', value: 'Code' }, { label: 'JSON', value: 'Json' }
]

/** What a File property takes: any file, images, documents, or the extensions typed. */
export const fileAccepts: SelectItem<string>[] = [
  { label: 'Any file', value: '' }, { label: 'Images', value: 'images' }, { label: 'Documents', value: 'documents' }, { label: 'Extensions…', value: 'custom' }
]

/** A new Text property's max length. */
export const defaultTextLength = 255

const numbers: PropertyType[] = ['Int', 'Long', 'Double', 'Decimal']
const dates: PropertyType[] = ['DateTime', 'Date', 'Time']

export const isNumber = (type: PropertyType) => numbers.includes(type)
export const isDate = (type: PropertyType) => dates.includes(type)

export function kindOf(p: PropertyModel): ValueKind {
  if (p.file) return p.array ? 'Files' : 'File'
  if (p.array) return 'Array'
  if (p.type === 'String') return p.textFormat ? 'LongText' : 'Text'
  if (isNumber(p.type)) return 'Number'
  if (isDate(p.type)) return 'Date'
  if (p.type === 'Bool') return 'Boolean'
  return 'Identifier'
}

/** Makes `p` a value of `kind`, with that kind's starting settings. */
export function applyKind(p: PropertyModel, kind: ValueKind) {
  if (kindOf(p) === kind) return
  const wasArray = p.array
  p.array = false
  p.textFormat = null
  p.file = false
  if (p.form) p.form = { ...p.form, accept: null, maxSize: null }
  p.maxLength = null
  p.precision = null
  p.scale = null
  switch (kind) {
    case 'Text': p.type = 'String'; p.maxLength = defaultTextLength; break
    case 'LongText': p.type = 'String'; p.textFormat = 'Plain'; break
    case 'Number': p.type = 'Int'; break
    case 'Date': p.type = 'DateTime'; break
    case 'Boolean': p.type = 'Bool'; break
    case 'Identifier': p.type = 'Guid'; break
    case 'File': p.type = 'String'; p.file = true; break
    case 'Array': case 'Files':
      // A list starts empty and is never missing; it has no default and isn't indexed.
      p.array = true
      p.file = kind === 'Files'
      p.type = 'String'
      p.nullable = false
      p.required = false
      p.default = null
      p.unique = false
      p.indexed = false
      break
  }
  // A list was never optional; a single value becomes optional again.
  if (wasArray && !p.array) p.nullable = true
}
