// The Editable table's changes, kept in the browser until they're saved together (as Retool's):
// cells edited (by row key and field), rows added, and rows marked to be deleted. Each cell is
// checked by its model's rules (required, maximum length, a number or date that reads). Saving
// goes through the environment's app (appData): the changed records are read again first, so a
// value someone else changed since the rows were loaded is reported rather than overwritten, then
// updated whole (the app's update replaces a record), then the new rows inserted, then the marked
// rows deleted. What saved is cleared; what didn't stays, with the reason.
import { computed, ref, type Ref } from 'vue'
import { appData, errorText, type EnvironmentSlug, type FieldType, type PropertyModel, type RuntimeKey, type RuntimeModel } from '../../api'
import { filesToApp } from '../../files'

/** A field an Editable table can edit, with its model's rules. */
export interface EditField {
  name: string
  type: FieldType | null
  /** The property's rules; null for a relation's key, which has none of its own here. */
  property: PropertyModel | null
  /** A relation's key: the model it points to. */
  relation: string | null
  required: boolean
}

/** A row added in the browser, not saved yet: a key of its own, and its values. */
export interface NewRow { key: string; values: Record<string, unknown> }

/**
 * The fields of `model` an Editable table (or a form) can edit: its properties (not long text, and
 * of the lists only Files, which a form's File input edits), and its relations' keys.
 */
export function editFields(model: RuntimeModel | null, types: Record<string, FieldType | null>): Map<string, EditField> {
  const found = new Map<string, EditField>()
  if (!model) return found
  for (const p of model.properties) {
    // A database's key that the database makes (an identity) isn't edited.
    if (p.name === 'Id' || (p.array && !p.file) || (p.textFormat && p.textFormat !== 'Plain') || madeByDatabase(model, p)) continue
    found.set(p.name, { name: p.name, type: types[p.name] ?? typeOfProperty(p), property: p, relation: null,
      required: !p.array && (p.required || (!p.nullable && p.type === 'String')) })
  }
  for (const k of keysOf(model))
    found.set(k.name, { name: k.name, type: 'Key', property: null, relation: k.target, required: false })
  return found
}

/**
 * Whether a database's key column is made by the database: marked so, or (EF's conventions) a
 * table's single whole-number key with no marking. As the server's DatabaseCode.MadeByDatabase.
 */
function madeByDatabase(model: RuntimeModel, p: PropertyModel): boolean {
  if (p.key == null) return false
  if (p.generated) return p.generated === 'Database'
  return (p.type === 'Int' || p.type === 'Long') && model.properties.filter(x => x.key != null).length === 1
}

/** The keys a model's records hold: as the server lists them, else its has-ones'. */
export function keysOf(model: RuntimeModel): RuntimeKey[] {
  return model.keys ?? model.relations.flatMap(r => (r.kind === 'HasOne' && r.foreignKey ? [{ name: r.foreignKey, target: r.target }] : []))
}

function typeOfProperty(p: PropertyModel): FieldType {
  switch (p.type) {
    case 'Int': case 'Long': return 'Integer'
    case 'Decimal': return 'Decimal'
    case 'Double': return 'Double'
    case 'Bool': return 'Boolean'
    case 'Date': return 'Date'
    case 'DateTime': return 'DateTime'
    case 'Time': return 'Time'
    case 'Guid': return 'Guid'
    default: return 'Text'
  }
}

const empty = (value: unknown) => value === null || value === undefined || value === ''

/** What's wrong with a cell's value by its field's rules (its type, then the model's checks); null when it's fine. */
export function problemOf(field: EditField, value: unknown): string | null {
  if (empty(value)) return field.required ? 'Required.' : null
  const text = String(value)
  switch (field.type) {
    case 'Text': return field.property?.maxLength && text.length > field.property.maxLength ? `At most ${field.property.maxLength.toLocaleString()} characters.` : textProblem(field.property, text)
    case 'Integer': return /^-?\d+$/.test(text) ? rangeProblem(field.property, Number(text), Number) : 'A whole number.'
    case 'Decimal': case 'Double': return Number.isFinite(Number(text)) ? rangeProblem(field.property, Number(text), Number) : 'A number.'
    case 'Date': return /^\d{4}-\d{2}-\d{2}$/.test(text) && !Number.isNaN(Date.parse(text)) ? rangeProblem(field.property, text.slice(0, 10), v => v.slice(0, 10)) : 'A date, as YYYY-MM-DD.'
    case 'DateTime': return !Number.isNaN(Date.parse(text)) ? rangeProblem(field.property, Date.parse(utcOf(text)), v => Date.parse(utcOf(v))) : 'A date and time.'
    case 'Time': return /^([01]\d|2[0-3]):[0-5]\d(:[0-5]\d)?$/.test(text) ? rangeProblem(field.property, seconds(text), seconds) : 'A time, as HH:MM.'
    case 'Guid': return /^[0-9a-f]{8}-?([0-9a-f]{4}-?){3}[0-9a-f]{12}$/i.test(text) ? null : 'A GUID.'
    default: return null
  }
}

/** A moment without a zone, read as UTC (as the model keeps them). */
const utcOf = (v: string) => (/[zZ]$|[+-]\d{2}:\d{2}$/.test(v) ? v : `${v}Z`)
const seconds = (v: string) => { const [h, m, s] = v.split(':').map(Number); return (h ?? 0) * 3600 + (m ?? 0) * 60 + (s ?? 0) }

/** Short text against the model's checks: its least length, and an email address, a phone number, a URL or its pattern (the whole value). */
function textProblem(p: PropertyModel | null, text: string): string | null {
  if (!p) return null
  if (p.minLength && text.length < p.minLength) return `At least ${p.minLength.toLocaleString()} characters.`
  switch (p.check) {
    case 'Email': return /^[^@\s]+@[^@\s]+$/.test(text) ? null : 'An email address.'
    case 'Phone': return /^\+?[\d\s().-]{6,}(\s*(x|ext\.?)\s*\d+)?$/i.test(text) ? null : 'A phone number.'
    case 'Url': return /^(https?|ftp):\/\/\S+$/i.test(text) ? null : 'A URL, starting http:// or https://.'
    case 'Pattern': {
      if (!p.pattern) return null
      try {
        return new RegExp(`^(?:${p.pattern})$`, 'u').test(text) ? null : p.patternMessage || "Doesn't match the pattern."
      } catch {
        // A .NET pattern JavaScript can't read: the server checks it.
        return null
      }
    }
    default: return null
  }
}

/** A number, date or time against the model's least and most, compared as `read` makes them. */
function rangeProblem<T extends number | string>(p: PropertyModel | null, value: T, read: (v: string) => T): string | null {
  if (!p) return null
  const shown = (v: string) => (p.type === 'DateTime' ? new Date(utcOf(v)).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })
    : p.type === 'Date' ? new Date(`${v}T00:00:00`).toLocaleDateString(undefined, { dateStyle: 'medium' })
      : p.type === 'Time' ? v.slice(0, 5) : Number(v).toLocaleString())
  const dates = p.type === 'Date' || p.type === 'DateTime' || p.type === 'Time'
  if (p.minimum && value < read(p.minimum)) return dates ? `${shown(p.minimum)} or later.` : `At least ${shown(p.minimum)}.`
  if (p.maximum && value > read(p.maximum)) return dates ? `${shown(p.maximum)} or earlier.` : `At most ${shown(p.maximum)}.`
  return null
}

/** A value as the app takes it: numbers as numbers, a time with its seconds, nothing as null. */
export function toApp(field: EditField, value: unknown): unknown {
  // Files: a list of File values (each JSON text), never missing.
  if (field.property?.array && field.property.file) return filesToApp(value)
  if (empty(value)) return field.type === 'Boolean' ? false : null
  switch (field.type) {
    case 'Integer': case 'Decimal': case 'Double': return Number(value)
    case 'Boolean': return value === true || value === 'true'
    case 'Time': return String(value).length === 5 ? `${value}:00` : String(value)
    default: return value
  }
}

/** Two values of a field compared as values (a date's text, a number's digits and a key's case aside). */
function same(field: EditField, a: unknown, b: unknown): boolean {
  if (empty(a) && empty(b)) return true
  if (empty(a) || empty(b)) return false
  switch (field.type) {
    case 'Integer': case 'Decimal': case 'Double': return Number(a) === Number(b)
    case 'Boolean': return String(a) === String(b)
    case 'Date': return String(a).slice(0, 10) === String(b).slice(0, 10)
    case 'DateTime': return Date.parse(String(a)) === Date.parse(String(b)) || String(a).slice(0, 16) === String(b).slice(0, 16)
    case 'Time': return String(a).slice(0, 5) === String(b).slice(0, 5)
    default: return String(a).toLowerCase() === String(b).toLowerCase() || String(a) === String(b)
  }
}

/** A record's value for a field however the app cased its name (it writes camelCase). */
function keyIn(record: Record<string, unknown>, name: string) {
  return Object.keys(record).find(k => k.toLowerCase() === name.toLowerCase()) ?? name[0]!.toLowerCase() + name.slice(1)
}

/** A field's starting value in a new row: its default, else nothing (no for a yes/no that can't be empty). */
function startOf(field: EditField): unknown {
  const text = field.property?.default
  if (text != null && text !== '') {
    if (field.type === 'Boolean') return text.toLowerCase() === 'true'
    if (['Integer', 'Decimal', 'Double'].includes(field.type ?? '')) return Number.isFinite(Number(text)) ? Number(text) : null
    return text
  }
  return field.type === 'Boolean' && !field.property?.nullable ? false : null
}

/** Where changes are saved; `fixed`: values every new row takes, by field (a child item's key to its parent). */
export interface SaveTarget { projectId: string; environment: EnvironmentSlug; route: string; fixed?: Record<string, unknown> }

/**
 * An Editable table's changes. `deletedRows` hears of the rows deleted by a save, as they were
 * loaded (to delete the files they held).
 */
export function useTableEdits(fields: Ref<Map<string, EditField>>, original: (key: string) => Record<string, unknown> | null,
  deletedRows?: (rows: Record<string, unknown>[]) => void) {
  /** Edited cells: row key → field → value. */
  const edits = ref<Record<string, Record<string, unknown>>>({})
  const added = ref<NewRow[]>([])
  const deleted = ref<string[]>([])
  const saving = ref(false)
  const saveError = ref('')
  /** Rows (by key) someone else changed since they were loaded: their fields. */
  const conflicts = ref<Record<string, string[]>>({})
  let counter = 0

  const isNew = (key: string) => key.startsWith('new:')
  const newRow = (key: string) => added.value.find(r => r.key === key) ?? null
  /** A cell's value as it stands: edited, new, or as loaded. */
  function valueOf(key: string, field: string, loaded: unknown): unknown {
    const row = newRow(key)
    if (row) return row.values[field] ?? null
    const edited = edits.value[key]
    return edited && field in edited ? edited[field] : loaded
  }
  const changed = (key: string, field: string) => !isNew(key) && !!edits.value[key] && field in edits.value[key]!

  function set(key: string, field: string, value: unknown) {
    const row = newRow(key)
    if (row) {
      row.values = { ...row.values, [field]: value }
      return
    }
    const loaded = original(key)?.[field]
    const definition = fields.value.get(field)
    const next = { ...(edits.value[key] ?? {}) }
    if (definition && same(definition, value, loaded)) delete next[field]
    else next[field] = value
    const all = { ...edits.value }
    if (Object.keys(next).length) all[key] = next
    else delete all[key]
    edits.value = all
  }

  function addRow(): string {
    const key = `new:${++counter}`
    const values: Record<string, unknown> = {}
    for (const f of fields.value.values()) values[f.name] = startOf(f)
    added.value = [{ key, values }, ...added.value]
    return key
  }
  /** Marks rows to delete when saved; a new row is just dropped. */
  function remove(keys: string[]) {
    added.value = added.value.filter(r => !keys.includes(r.key))
    deleted.value = [...new Set([...deleted.value, ...keys.filter(k => !isNew(k))])]
  }
  const restore = (key: string) => { deleted.value = deleted.value.filter(k => k !== key) }

  function discard() {
    edits.value = {}
    added.value = []
    deleted.value = []
    conflicts.value = {}
    saveError.value = ''
  }

  /** Every cell that breaks its rules, by row key and field. */
  const problems = computed(() => {
    const found: Record<string, Record<string, string>> = {}
    const check = (key: string, values: Record<string, unknown>, every: boolean) => {
      for (const field of fields.value.values()) {
        if (!every && !(field.name in values)) continue
        const problem = problemOf(field, values[field.name])
        if (problem) (found[key] ??= {})[field.name] = problem
      }
    }
    for (const [key, values] of Object.entries(edits.value)) if (!deleted.value.includes(key)) check(key, values, false)
    for (const row of added.value) check(row.key, row.values, true)
    return found
  })
  const problemCount = computed(() => Object.values(problems.value).reduce((n, p) => n + Object.keys(p).length, 0))
  /** Rows changed, added or to delete. */
  const count = computed(() => Object.keys(edits.value).filter(k => !deleted.value.includes(k)).length + added.value.length + deleted.value.length)

  /** Saves every change; true when all of it saved. The caller confirms deletes first. */
  async function save(target: SaveTarget): Promise<boolean> {
    if (problemCount.value || saving.value) return false
    saving.value = true
    saveError.value = ''
    conflicts.value = {}
    try {
      // Updates: each record read again, checked against what was loaded, and sent whole.
      const keys = Object.keys(edits.value).filter(k => !deleted.value.includes(k))
      if (keys.length) {
        const current = await appData.fetchMany(target.projectId, target.environment, target.route, keys)
        const byKey = new Map(current.map(r => [String(r[keyIn(r as Record<string, unknown>, 'Id')] ?? '').toLowerCase(), r as Record<string, unknown>]))
        const records: Record<string, unknown>[] = []
        const clashes: Record<string, string[]> = {}
        for (const key of keys) {
          const record = byKey.get(key.toLowerCase())
          if (!record) {
            clashes[key] = ['(deleted)']
            continue
          }
          const loaded = original(key) ?? {}
          const next = { ...record }
          for (const [name, value] of Object.entries(edits.value[key]!)) {
            const field = fields.value.get(name)
            if (!field) continue
            const at = keyIn(record, name)
            if (name in loaded && !same(field, record[at], loaded[name])) (clashes[key] ??= []).push(name)
            next[at] = toApp(field, value)
          }
          records.push(next)
        }
        if (Object.keys(clashes).length) {
          conflicts.value = clashes
          const rows = Object.keys(clashes).length
          throw new Error(`${rows === 1 ? 'A row was' : `${rows} rows were`} changed or deleted by someone else since they were loaded. Discard to load their new values, then make your changes again.`)
        }
        await appData.updateMany(target.projectId, target.environment, target.route, records)
        edits.value = {}
      }
      // New rows.
      if (added.value.length) {
        const records = added.value.slice().reverse().map(row => {
          const record: Record<string, unknown> = {}
          for (const field of fields.value.values()) record[field.name[0]!.toLowerCase() + field.name.slice(1)] = toApp(field, row.values[field.name])
          for (const [name, value] of Object.entries(target.fixed ?? {})) record[name[0]!.toLowerCase() + name.slice(1)] = value
          return record
        })
        await appData.insertMany(target.projectId, target.environment, target.route, records)
        added.value = []
      }
      // Deletes.
      if (deleted.value.length) {
        const rows = deleted.value.map(original).filter((r): r is Record<string, unknown> => !!r)
        await appData.removeMany(target.projectId, target.environment, target.route, deleted.value)
        deleted.value = []
        deletedRows?.(rows)
      }
      return true
    } catch (e) {
      saveError.value = e instanceof Error && !('status' in e) ? e.message : errorText(e, 'The changes could not be saved.')
      return false
    } finally {
      saving.value = false
    }
  }

  return { edits, added, deleted, saving, saveError, conflicts, problems, problemCount, count, isNew, valueOf, changed, set, addRow, remove, restore, discard, save }
}
