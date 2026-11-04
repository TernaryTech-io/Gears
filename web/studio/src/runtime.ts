// The app runtime's view of a model: what each field of a view is (a property, a has-one relation
// or the id), how its values look in the app's JSON, and how form input becomes JSON again.
import { appData, type AppRecord, type PropertyModel, type ProjectRole, type Runtime, type RuntimeModel, type RuntimeRelation, type ViewDefinition } from './api'

/**
 * A field a view shows: a property, a has-one relation (through its foreign key), several related
 * records (a multi-select dataset: a many-to-many set through its own route), or the id.
 */
export type FieldInfo =
  | { kind: 'property'; name: string; label: string; property: PropertyModel }
  | { kind: 'relation'; name: string; label: string; relation: RuntimeRelation; key: string }
  | { kind: 'many'; name: string; label: string; relation: RuntimeRelation }
  | { kind: 'id'; name: 'Id'; label: string }

/** "OrderLine" → "Order line", "unitPrice" → "Unit price". */
export function humanize(name: string): string {
  const words = name.replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/([A-Z])([A-Z][a-z])/g, '$1 $2').replace(/[_-]+/g, ' ').trim()
  return words.charAt(0).toUpperCase() + words.slice(1).toLowerCase()
}

/** The JSON name of a C# property, as System.Text.Json's camelCase policy writes it ("OrderId" → "orderId", "SKU" → "sku"). */
export function jsonName(name: string): string {
  const chars = [...name]
  for (let i = 0; i < chars.length; i++) {
    if (i === 1 && chars[i] === chars[i].toLowerCase()) break
    const next = chars[i + 1]
    if (i > 0 && next !== undefined && next !== next.toUpperCase()) break
    chars[i] = chars[i].toLowerCase()
  }
  return chars.join('')
}

export function fieldInfo(model: RuntimeModel, name: string, label?: string | null): FieldInfo | null {
  if (name === 'Id') return { kind: 'id', name: 'Id', label: label || 'Id' }
  const property = model.properties.find(p => p.name === name)
  if (property) return { kind: 'property', name, label: label || property.label || humanize(name), property }
  const relation = model.relations.find(r => r.name === name && r.foreignKey)
  if (relation) return { kind: 'relation', name, label: label || humanize(name), relation, key: relation.foreignKey! }
  // A has many that nothing points back to: a many-to-many the target doesn't list.
  const many = model.relations.find(r => r.name === name && r.kind === 'HasMany' && !r.inverseProperty && !r.inverseKey)
  if (many) return { kind: 'many', name, label: label || humanize(name), relation: many }
  return null
}

/** The value of a field in a record: the property, the relation's key, or the id (several related records are loaded on their own). */
export function rawValue(record: AppRecord, field: FieldInfo): unknown {
  if (field.kind === 'id') return record.id
  if (field.kind === 'many') return undefined
  return record[jsonName(field.kind === 'relation' ? field.key : field.name)]
}

/** The text a record is known by: its display property, or a short id. A retired dataset value says so. */
export function recordLabel(model: RuntimeModel, record: AppRecord | undefined): string {
  if (!record) return ''
  const value = model.display === 'Id' ? null : record[jsonName(model.display)]
  const label = value === null || value === undefined || value === '' ? `#${String(record.id).slice(-6)}` : String(value)
  return model.dataset && isRetired(record) ? `${label} (removed)` : label
}

/** A property's value as text for tables and detail views. */
export function formatValue(property: PropertyModel, value: unknown): string {
  if (value === null || value === undefined || value === '') return ''
  switch (property.type) {
    case 'Bool': return value ? 'Yes' : 'No'
    case 'DateTime': {
      const date = new Date(String(value))
      return Number.isNaN(date.getTime()) ? String(value) : date.toLocaleString()
    }
    case 'Date': {
      const date = new Date(`${value}T00:00:00`)
      return Number.isNaN(date.getTime()) ? String(value) : date.toLocaleDateString()
    }
    case 'Decimal': case 'Double':
      return typeof value === 'number'
        ? value.toLocaleString(undefined, {
          maximumFractionDigits: property.scale ?? 10,
          minimumFractionDigits: property.type === 'Decimal' && property.scale ? property.scale : property.format === 'Currency' ? 2 : 0
        })
        : String(value)
    case 'Int': case 'Long':
      return typeof value === 'number' ? value.toLocaleString() : String(value)
    default: return String(value)
  }
}

/** A value as a form input holds it: text (or a boolean for checkboxes). */
export function toInput(property: PropertyModel, value: unknown): string | boolean {
  if (property.type === 'Bool') return value === true
  if (value === null || value === undefined) return ''
  if (property.type === 'DateTime') return String(value).slice(0, 16)
  if (property.type === 'Time') return String(value).slice(0, 5)
  return String(value)
}

/** Why an input isn't valid for a property, or null: required, length, numbers. */
export function inputProblem(property: PropertyModel, input: string | boolean): string | null {
  if (typeof input === 'boolean') return null
  const text = input.trim()
  if (text === '') return property.required ? 'Required.' : null
  if (property.type === 'String' && property.maxLength && input.length > property.maxLength) return `At most ${property.maxLength} characters.`
  if ((property.type === 'Int' || property.type === 'Long') && !/^[-+]?\d+$/.test(text)) return 'A whole number.'
  if ((property.type === 'Decimal' || property.type === 'Double') && !Number.isFinite(Number(text))) return 'A number.'
  return null
}

/** Form input as JSON for the app: numbers, booleans, ISO dates; empty is null, or "" for text that can't be null. */
export function fromInput(property: PropertyModel, input: string | boolean): unknown {
  if (typeof input === 'boolean') return input
  const text = property.type === 'String' ? input : input.trim()
  if (text === '') return property.type === 'String' && !property.nullable ? '' : property.nullable ? null : defaultFor(property)
  switch (property.type) {
    case 'Int': case 'Long': case 'Decimal': case 'Double': return Number(text)
    case 'DateTime': return text.length === 16 ? `${text}:00` : text
    case 'Time': return text.length === 5 ? `${text}:00` : text
    default: return text
  }
}

function defaultFor(property: PropertyModel): unknown {
  switch (property.type) {
    case 'Int': case 'Long': case 'Decimal': case 'Double': return 0
    case 'Bool': return false
    default: return null
  }
}

/** The HTML input for a property. */
export function inputType(property: PropertyModel): string {
  switch (property.type) {
    case 'DateTime': return 'datetime-local'
    case 'Date': return 'date'
    case 'Time': return 'time'
    case 'Int': case 'Long': case 'Decimal': case 'Double': return 'number'
    default: return 'text'
  }
}

/** Editors and above change data; Viewers only read. */
export function canWrite(role: ProjectRole): boolean {
  return role !== 'Viewer'
}

/** A record's body for saving: without navigations (relations are set through their keys). */
export function withoutNavigations(model: RuntimeModel, record: Record<string, unknown>): Record<string, unknown> {
  const body = { ...record }
  for (const relation of model.relations) delete body[jsonName(relation.name)]
  return body
}

/** A dataset's values that can be chosen, in order: retired ones (removed while records used them) are left out. */
export async function datasetValues(context: RuntimeContext, dataset: RuntimeModel): Promise<AppRecord[]> {
  const retired = dataset.properties.some(p => p.name === 'Retired')
  const { items } = await appData.query(context.projectId, context.runtime.environment, dataset.route, {
    filter: retired ? { kind: 'group', logic: 'And', children: [{ kind: 'condition', field: 'Retired', operator: 'Equals', value: 'false' }] } : null,
    sort: [{ field: 'Order', descending: false }, { field: 'Value', descending: false }], skip: 0, take: 1000
  })
  return items
}

/** Whether a dataset value was removed while records used it. */
export function isRetired(record: AppRecord | undefined): boolean {
  return record?.retired === true
}

/**
 * Where a new value goes in a dataset's list: after the last for None, else at its sorted place
 * (numbers by number, text ignoring case), as the Studio and the server sort.
 */
export function sortedPlace(dataset: RuntimeModel, values: AppRecord[], value: unknown, display: string): number {
  const sort = dataset.dataset?.sort ?? 'None'
  if (sort === 'None') return values.length
  const text = (a: string, b: string) => a.localeCompare(b, undefined, { sensitivity: 'base' })
  const byValue = sort.startsWith('Value')
  const direction = sort.endsWith('Descending') ? -1 : 1
  const compare = (record: AppRecord) => byValue
    ? (typeof value === 'number' ? value - Number(record.value) : text(String(value), String(record.value)))
    : text(display, String(record.displayValue ?? record.value))
  const at = values.findIndex(record => compare(record) * direction < 0)
  return at < 0 ? values.length : at
}

/** Several related records as text: their labels, in the dataset's order when it's one. */
export function relatedLabel(target: RuntimeModel | undefined, records: AppRecord[] | undefined): string {
  if (!target || !records) return ''
  return [...records].sort((a, b) => (Number(a.order) || 0) - (Number(b.order) || 0)).map(r => recordLabel(target, r)).join(', ')
}

/** The runtime's lookups: models and views by name. */
export interface RuntimeContext {
  projectId: string
  runtime: Runtime
  model: (name: string) => RuntimeModel | undefined
  view: (name: string | null | undefined) => ViewDefinition | undefined
}

export function runtimeContext(projectId: string, runtime: Runtime): RuntimeContext {
  return {
    projectId,
    runtime,
    model: name => runtime.models.find(m => m.name === name),
    view: name => name ? runtime.views.find(v => v.name.toLowerCase() === name.toLowerCase()) : undefined
  }
}
