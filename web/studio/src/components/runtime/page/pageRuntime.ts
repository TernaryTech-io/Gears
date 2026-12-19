// A Page Builder page running in the app: each component's properties (as saved, with the
// component types' defaults) and what's changed since the page opened (a panel shown, a text's
// value set), the components' methods, and their event handlers, run in order: calling a
// component's (or a data item's) method, refreshing data, setting a page variable, going to a page
// or URL, a notification, asking first (Confirm stops the handlers after it on Cancel), copying
// and downloading. The page's data items have a state (loading, an error, a total) and events
// (load, error), and can be refreshed. The page has variables and address values (page.params).
import { inject, nextTick, reactive, watch, type InjectionKey } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import {
  api, ApiError, appData, errorText, kindOf, type ComponentCatalog, type ComponentEventHandler, type ComponentType, type DataItem, type EnvironmentSlug, type JsonValue,
  type AddableFileType, type FileAnswer, type FileValue, type ModuleDocument, type PageComponent, type PageDataChild, type PageDataResult, type PageDocument,
  type PropertyDefinition, type RuntimeModel
} from '../../../api'
import { EXPR_VALUE, PARENT_VALUE, RECORD_VALUE, labelOf, rowObjects } from '../../pages/pageData'
import { sourceOf, urlOf } from '../../pages/media/media'
import { listKeyOf, stepsOf } from '../../pages/slots'
import { rulesOf, validate } from '../../pages/validation'
import { asKind, display, evaluateText, hasExpression, truthy, type NameReader } from '../../pages/expressions'
import { moment, normalTime, timeSeconds, usesHour12, utcText } from '../../pages/dateTimes'
import { toastLook, toastPlace } from '../../pages/look'
import { escapeHtml } from '../../pages/html'
import { rowOf } from '../../pages/rows'
import { createSandbox, type ScriptApi } from './sandbox'
import { asResult, rowObjectsOf, transformApi, transformError, type TransformOwner } from '../../pages/transforms'
import { editFields, keysOf, problemOf, toApp, type EditField } from '../../pages/tableEdits'
import { fieldOf, toInput } from '../../pages/formFields'
import { filesIn, letGo } from '../../../files'

export type PageRuntime = ReturnType<typeof createPageRuntime>
/**
 * What the app's components read and call: in the app, the page runtime; on the Page Builder's
 * canvas, its design host (pages/designHost.ts), which reads the builder's page as it opens, runs
 * no handlers, and lets a container's steps and tabs choose what's being edited. One set of
 * components draws both, so the canvas shows what the app will.
 */
export type PageHost = Pick<PageRuntime,
  'page' | 'catalog' | 'data' | 'types' | 'definition' | 'prop' | 'hidden' | 'setHidden' | 'collapsed' | 'steps' | 'step' | 'value' | 'setValue'
  | 'problem' | 'check' | 'registerFocus' | 'registerTable' | 'registerChart' | 'tableState' | 'valueOfName' | 'call' | 'fire' | 'readName'
  | 'linkOf' | 'follow' | 'reloads' | 'htmlClick' | 'goToPath' | 'forms' | 'openForm' | 'registerModule' | 'refreshModel' | 'files' | 'names'>
  & Partial<Pick<PageRuntime, 'give'>>
export const pageRuntimeKey: InjectionKey<PageHost> = Symbol('page-runtime')

export function usePageRuntime(): PageHost {
  const runtime = inject(pageRuntimeKey)
  if (!runtime) throw new Error('No page runtime here.')
  return runtime
}

/** The inputs: their value lives in the runtime. */
const inputs = new Set(['textInput', 'textArea', 'codeEditor', 'richTextEditor', 'select', 'multiSelect', 'tags', 'numberInput', 'slider', 'rating',
  'checkbox', 'checkboxGroup', 'checkboxTree', 'listBox', 'radioGroup', 'segmentedControl', 'switch', 'switchGroup', 'dateInput', 'dateRange', 'datePicker',
  'timeInput', 'dateTimeInput', 'fileInput'])
/** The inputs whose value is on or off. */
const toggles = new Set(['checkbox', 'switch'])
/** The inputs whose value is a number (or nothing). */
const numbers = new Set(['numberInput', 'rating'])
// Inputs choosing from options, which Set value can name by an option's label.
const choosers = new Set(['select', 'radioGroup', 'listBox', 'multiSelect'])
/** The inputs whose value is a list. */
const lists = new Set(['multiSelect', 'tags', 'checkboxGroup', 'checkboxTree', 'switchGroup', 'dateRange', 'datePicker'])

/** A JSON value copied (a page's values are reactive proxies, which structuredClone can't copy). */
const copy = (v: JsonValue): JsonValue => (v === null || typeof v !== 'object' ? v : JSON.parse(JSON.stringify(v)) as JsonValue)

/** How deep handlers may call each other (a button whose click clicks itself, say). */
const maxDepth = 20

/**
 * Where a page's data components read from: the project, the environment, and its result limit;
 * the environment's models (an Editable table saves through one's route), and why rows can't be
 * changed here (null when they can).
 */
export interface PageDataTarget {
  projectId: string; environment: EnvironmentSlug; resultLimit: number; models?: RuntimeModel[]; readOnly?: string | null
  /** The address's values (the route's query), and how to go to a page of the app (with values for its address) or a URL. */
  query?: () => Record<string, string>
  navigate?: (to: { page?: string; url?: string; values?: Record<string, string>; newTab?: boolean; replace?: boolean }) => void
  /** A page of the app's address, with values for its address (a Link's href). */
  href?: (to: { page: string; values?: Record<string, string> }) => string
  /** Who's signed in (with their User Groups in the environment), and whether the app is light or dark (for expressions' user and app). */
  user?: () => { name: string; email: string; groups?: string[] } | null
  theme?: () => 'light' | 'dark'
  /** The environment's modules, for the page's Module components. */
  modules?: ModuleDocument[]
  /** In a module: the page's own refresh of the data items on a model (after a save in the module). */
  refreshModel?: (model: string) => void
  /** In a module: its name (its data items are read by it). */
  module?: string
  /** In a module: its data inputs, by name, as the page placing it gives them (one of the page's items each). */
  given?: Record<string, GivenItem>
  /** In a module: the page and the Module component that place it (a data input's reads are the page's item's). */
  placement?: { page: string; component: string }
  /** Whether Run script handlers run (the project's Settings), and how long one may, in seconds. */
  scripts?: boolean
  scriptSeconds?: number
  /** The app's footer: its record() calls are read as the footer's. */
  footer?: boolean
}

/**
 * A module's data input as the page gives it: the page's item, and its runtime's state, values and
 * refreshes for it. The input reads as that item: it shares its state, and its reads, refreshes and
 * totals are the page's.
 */
export interface GivenItem {
  item: DataItem
  state: DataItemState
  values: () => Record<string, JsonValue>
  version: () => number
  reading: (reader: string) => (error?: string) => void
  refresh: () => Promise<boolean>
  countFrom: () => void
  /** A record made through the module (its form, creating): the page's address takes it, as the page's own form would. */
  made: (record: Record<string, unknown>) => void
  /** setRecord on the input: the page's item reads that record. */
  setRecord: (id: JsonValue) => Promise<boolean>
}

/** What Confirm is asking, while it's open; `answer` closes it. */
export interface Confirming { title: string; message: string; okLabel: string; cancelLabel: string; answer: (ok: boolean) => void }

/**
 * A data item's state, for others to read (openTickets.total): whether it, or a component reading
 * it, is loading, the last error of a load, and a Model or Query item's rows (its total: worked out
 * once an expression reads it, or it has handlers; null until then).
 */
export interface DataItemState {
  loading: boolean; error: string | null; total: number | null
  /** A Record item's: the record, by field (null while it loads or when there's none), and whether there's one. */
  record?: Record<string, unknown> | null; found?: boolean | null
}

/** What the runtime calls on a chart, card, image grid or PDF viewer (those of its methods it has). */
export interface ComponentControl { refresh?: () => void; setPage?: (page: number) => void; download?: () => void }

/** What the runtime calls on a table (its methods). */
export interface TableControl {
  refresh: () => void; setPage: (page: number) => void; selectRow: (row: string) => void; clearSelection: () => void
  setSort: (field: string, descending: boolean) => void; setFilter: (value: string) => void; clearFilter: () => void
  /** The Advanced table's. */
  setSearch: (text: string) => void; clearFilters: () => void; download: () => void
  /** The Editable table's. */
  save: () => Promise<boolean> | void; discard: () => void; addRow: () => void
  /** Whether it holds edits not saved yet (a refresh interval waits for them). */
  hasEdits?: () => boolean
}

export function createPageRuntime(page: PageDocument, catalog: ComponentCatalog, data: PageDataTarget) {
  const types = new Map(catalog.types.map(t => [t.type, t]))
  const byName = new Map<string, PageComponent>()
  const walk = (list: PageComponent[] | undefined) => {
    for (const component of list ?? []) {
      byName.set(component.name.toLowerCase(), component)
      Object.values(component.slots ?? {}).forEach(walk)
    }
  }
  walk(page.components)
  walk(page.frames)

  /** What's changed since the page opened, by component id and property. */
  const changed = reactive<Record<string, Record<string, JsonValue>>>({})
  let depth = 0

  const typeOf = (component: PageComponent | null): ComponentType | undefined => types.get(component ? component.type : 'page')
  const definition = (component: PageComponent | null, key: string): PropertyDefinition | undefined =>
    typeOf(component)?.properties.find(p => p.key === key)

  /**
   * A property's value: changed since the page opened, as saved, or its default. A bindable
   * property's expression is worked out (live: what it reads is reactive).
   */
  function prop(component: PageComponent | null, key: string): JsonValue | undefined {
    // An input in a form: View mode, the model's Required, a relation's choices.
    if (component && (key === 'disabled' || key === 'readOnly' || key === 'required' || key === 'options' || key === 'label') && formOf.has(component.id)) {
      const fromForm = formProp(component, key)
      if (fromForm !== undefined) return fromForm
    }
    if (component && changed[component.id] && key in changed[component.id]!) return changed[component.id]![key]
    const saved = component ? component.props?.[key] : page.props?.[key]
    const raw = saved !== undefined && saved !== null ? saved : definition(component, key)?.default ?? undefined
    if (hasExpression(raw) && definition(component, key)?.bindable) return bound(component, key, raw)
    return component ? sourceWorkedOut(component, key, raw) : raw
  }
  /**
   * A picture's or a PDF's source whose URL is an expression ({{ item.url }}, in a List view's
   * template): the URL it gives, where it's shown. One that isn't an http(s) address or a path on
   * the app is reported, and nothing loads.
   */
  function sourceWorkedOut(component: PageComponent, key: string, raw: JsonValue | undefined): JsonValue | undefined {
    if (!raw || typeof raw !== 'object' || Array.isArray(raw) || raw.from !== 'url' || !hasExpression(raw.url)) return raw
    const kind = definition(component, key)?.kind
    if (kind !== 'Image' && kind !== 'Pdf') return raw
    const what = `${component.name}'s ${definition(component, key)!.label}`
    const url = display(evaluate(raw.url as string, component, what)).trim()
    const fits = !url || /^https?:\/\//i.test(url) || (url.startsWith('/') && !url.startsWith('//'))
    if (!fits) report(`${what}: ${url} isn't an http(s) address or a path on the app; nothing is shown.`)
    return { ...raw, url: fits && url ? url : null }
  }

  // ---- Expressions ----

  /** The bound properties being worked out, so one that reads itself stops. */
  const evaluating = new Set<string>()
  /** Problems already reported, so a render doesn't repeat them. */
  const reported = new Set<string>()
  function report(message: string) {
    if (reported.has(message)) return
    reported.add(message)
    console.warn(`Page ${page.name}: ${message}`)
  }
  function bound(component: PageComponent | null, key: string, text: string): JsonValue | undefined {
    const property = definition(component, key)!
    const id = `${component?.id ?? 'page'}.${key}.${rowOf(component)?.index ?? ''}`
    const where = `${component?.name ?? 'the page'}'s ${property.label}`
    if (evaluating.has(id)) {
      report(`${where} reads itself; it has its default.`)
      return property.default ?? undefined
    }
    evaluating.add(id)
    try {
      // HTML's values go in escaped.
      return asKind(property.kind, evaluateText(text, names(component), property.kind === 'Html' ? escapeHtml : undefined)) as JsonValue
    } catch (e) {
      report(`${where}: ${errorText(e, 'its expression failed')}`)
      return property.default ?? undefined
    } finally {
      evaluating.delete(id)
    }
  }
  /** What a name gives an expression where `from` is: user, app, a List view's row (item, index), or the page's state (stateOf). */
  function readName(name: string, from: PageComponent | null): unknown {
    if (name === 'item' || name === 'index') {
      const row = rowOf(from)
      return row ? (name === 'item' ? row.item : row.index) : null
    }
    if (name === 'user') {
      const user = data.user?.()
      return { name: user?.name ?? null, email: user?.email ?? null, groups: user?.groups ?? [] }
    }
    if (name === 'app') return { environment: data.environment, theme: data.theme?.() ?? 'light' }
    return stateOf(name)
  }
  // ---- record('Model', key) (Related-Records-Plan step 5) ----
  // Read through the server for this page (or module, or footer), which reads only the models its
  // expressions name; kept by data source, model and key. A record not read yet gives null, and the
  // expressions reading it are worked out again when it comes (recordCache is reactive).
  const recordCache = reactive<Record<string, Record<string, unknown> | null>>({})
  const recordWanted = new Map<string, { model: string; source: string | null; keys: Set<string> }>()
  const recordAsked = new Set<string>()
  let recordBatch: Promise<void> | null = null
  const recordId = (model: string, key: string, source: string | null) => `${source ?? ''}|${model}|${key}`
  function readRecord(model: string, key: string, source: string | null): unknown {
    const id = recordId(model, key, source)
    if (id in recordCache) return recordCache[id]
    if (!recordAsked.has(id)) {
      recordAsked.add(id)
      const group = `${source ?? ''}|${model}`
      const wanted = recordWanted.get(group) ?? { model, source, keys: new Set<string>() }
      wanted.keys.add(key)
      recordWanted.set(group, wanted)
      // The calls of one pass of working out go together, a request per model (of at most 100 keys).
      recordBatch ??= Promise.resolve().then(loadRecords)
    }
    return null
  }
  async function loadRecords() {
    const groups = [...recordWanted.values()]
    recordWanted.clear()
    recordBatch = null
    const target = data.module ? { module: data.module } : data.footer ? { footer: true } : { page: page.name }
    await Promise.all(groups.flatMap(g => {
      const keys = [...g.keys]
      return Array.from({ length: Math.ceil(keys.length / 100) }, (_, i) => keys.slice(i * 100, i * 100 + 100)).map(async chunk => {
        let found: Record<string, Record<string, unknown>> = {}
        try {
          found = (await api.pageRecords(data.projectId, data.environment, { ...target, model: g.model, source: g.source, keys: chunk })).records
        } catch (e) {
          report(`record('${g.model}', …)${g.source ? ` from ${g.source}` : ''}: ${errorText(e, "it couldn't be read")}`)
        }
        for (const key of chunk) {
          const id = recordId(g.model, key, g.source)
          recordCache[id] = found[key] ?? null
          recordAsked.delete(id)
        }
      })
    }))
  }
  /** Waits for the records being read (an action's values that read one are then worked out again). */
  async function recordsRead(): Promise<boolean> {
    if (!recordAsked.size) return false
    while (recordAsked.size) {
      const waiting = recordBatch
      await (waiting ?? new Promise(resolve => setTimeout(resolve, 20)))
    }
    return true
  }
  /** Forgets a model's records (after a save to it), so they're read again. */
  function forgetRecords(model: string) {
    for (const id of Object.keys(recordCache)) if (id.split('|')[1] === model) delete recordCache[id]
  }
  /** What an expression reads where `from` is: its names (readName), and record()'s records. */
  function names(from: PageComponent | null): NameReader {
    return Object.assign((name: string) => readName(name, from), { records: readRecord })
  }

  /** Works out text with expressions for a handler on `from`; null (reported) when it fails. */
  function evaluate(text: string, from: PageComponent | null, what: string): JsonValue {
    try {
      const v = evaluateText(text, names(from))
      return (v === undefined ? null : v) as JsonValue
    } catch (e) {
      report(`${what}: ${errorText(e, 'its expression failed')}`)
      return null
    }
  }
  /** A handler's values worked out: those with expressions, and its address values'. */
  const asIs = new Set(['page', 'look', 'icon', 'color', 'duration', 'newTab', 'src', 'script', 'result'])
  function handlerValues(handler: ComponentEventHandler, from: PageComponent | null): Record<string, JsonValue> {
    const out: Record<string, JsonValue> = {}
    for (const [key, v] of Object.entries(handler.params ?? {})) {
      const what = `${from?.name ?? 'the page'}'s ${handler.event || 'handler'} handler's ${key}`
      if (asIs.has(key)) out[key] = v
      else if (hasExpression(v)) out[key] = evaluate(v, from, what)
      else if (key === 'values' && v && typeof v === 'object' && !Array.isArray(v))
        out[key] = Object.fromEntries(Object.entries(v).map(([k, x]) => [k, hasExpression(x) ? evaluate(x, from, what) : x]))
      else out[key] = v
    }
    return out
  }

  function set(component: PageComponent, key: string, value: JsonValue) {
    changed[component.id] = { ...changed[component.id], [key]: value }
  }

  const hidden = (component: PageComponent) => prop(component, 'hidden') === true

  /** Shows or hides a component, reporting show or hide when it changes. */
  function setHidden(component: PageComponent, value: boolean) {
    if (hidden(component) === value) return
    set(component, 'hidden', value)
    fire(component, value ? 'hide' : 'show')
  }

  const collapsed = (component: PageComponent) => prop(component, 'collapsed') === true
  /** Folds or opens a collapsible container, reporting collapse or expand when it changes. */
  function setCollapsed(component: PageComponent, value: boolean) {
    if (collapsed(component) === value) return
    set(component, 'collapsed', value)
    fire(component, value ? 'collapse' : 'expand')
  }

  /** A stepped container's steps, and the one shown (the first until another is chosen). */
  const shownStep = reactive<Record<string, string>>({})
  const steps = (component: PageComponent) => stepsOf(key => prop(component, key), listKeyOf(types.get(component.type)) ?? 'steps')
  function step(component: PageComponent) {
    const all = steps(component)
    return Math.max(0, all.findIndex(s => s.id === shownStep[component.id]))
  }
  /** Shows a step by its place, reporting stepChange when it changes. */
  function setStep(component: PageComponent, index: number) {
    const all = steps(component)
    const to = Math.max(0, Math.min(all.length - 1, index))
    if (!all[to] || to === step(component)) return
    shownStep[component.id] = all[to].id
    fire(component, component.type === 'tabbedContainer' ? 'tabChange' : component.type === 'hero' ? 'slideChange' : 'stepChange')
  }

  // ---- Inputs: their values (the default until changed), what's wrong with them once checked,
  // and how to put the cursor in them. ----
  const values = reactive<Record<string, JsonValue>>({})
  const problems = reactive<Record<string, string | null>>({})
  const checked = reactive<Record<string, boolean>>({})
  const focusers = new Map<string, () => void>()
  /** An input's value: text, a select's chosen value, or tags' list; its default until changed. */
  const value = (component: PageComponent): JsonValue => {
    if (component.id in values) return values[component.id]!
    if (component.type === 'slider')
      return prop(component, 'range') === true ? [prop(component, 'from') ?? 20, prop(component, 'to') ?? 80] : prop(component, 'value') ?? 50
    if (toggles.has(component.type)) return prop(component, 'value') === true
    // A date range holds [from, to] (none until both are set).
    if (component.type === 'dateRange') {
      const from = prop(component, 'from'), to = prop(component, 'to')
      return typeof from === 'string' && from && typeof to === 'string' && to ? [from, to] : []
    }
    // A list box holds its chosen values, or (one at a time) the first of them.
    if (component.type === 'listBox') {
      const chosen = Array.isArray(prop(component, 'value')) ? prop(component, 'value') as JsonValue[] : []
      return prop(component, 'multiple') === true ? chosen : chosen[0] ?? ''
    }
    // A time is HH:mm (or with seconds); a date and time, UTC (an expression's moment is made so).
    if (component.type === 'timeInput') return normalTime(prop(component, 'value'))
    if (component.type === 'dateTimeInput') return utcText(prop(component, 'value'))
    return prop(component, 'value') ?? (lists.has(component.type) ? [] : numbers.has(component.type) ? null : '')
  }
  // Empty: no items, or no text (a rich text editor's HTML without any, such as <p></p>).
  const empty = (v: JsonValue) => v === null || v === false || (Array.isArray(v) ? !v.length : !String(v ?? '').replace(/<[^>]*>|&nbsp;/g, '').trim())
  const problem = (component: PageComponent) => (checked[component.id] ? problems[component.id] ?? null : null)
  /** Checks an input (its rules, or Required) and shows what's wrong; true when it's fine. */
  function check(component: PageComponent) {
    checked[component.id] = true
    const v = value(component)
    problems[component.id] = component.type === 'textInput' || component.type === 'textArea'
      ? validate(String(v ?? ''), rulesOf(prop(component, 'rules')))
      : prop(component, 'required') === true && empty(v)
        ? (component.type === 'tags' ? 'Add at least one.' : component.type === 'checkbox' ? 'This must be checked.' : component.type === 'switch' ? 'This must be on.'
          : component.type === 'dateRange' ? 'Choose the dates.' : component.type === 'datePicker' ? 'Choose at least one date.' : Array.isArray(v) ? 'Choose at least one.' : ['select', 'radioGroup', 'listBox'].includes(component.type) ? 'Choose one.'
            : component.type === 'rating' ? 'Choose a rating.' : component.type === 'dateInput' ? 'Choose a date.'
              : component.type === 'timeInput' ? 'Choose a time.' : component.type === 'dateTimeInput' ? 'Choose a date and time.'
                : component.type === 'fileInput' ? 'Choose a file.' : 'This is required.')
        : component.type === 'numberInput' ? outOfRange(component, v)
          : component.type === 'timeInput' || component.type === 'dateTimeInput' ? outOfTimes(component, v) : null
    // In a form: the model's rules for its field (a maximum length, a number or date that reads).
    const field = problems[component.id] ? null : formFieldOf(component)?.field
    if (field) problems[component.id] = problemOf(field, Array.isArray(v) ? v.join(',') : v)
    return !problems[component.id]
  }
  /** What's wrong with a number input's value against its minimum and maximum; null when it's within them. */
  function outOfRange(component: PageComponent, v: JsonValue) {
    if (typeof v !== 'number') return null
    const min = prop(component, 'min'), max = prop(component, 'max')
    if (typeof min === 'number' && v < min) return `At least ${min.toLocaleString()}.`
    if (typeof max === 'number' && v > max) return `At most ${max.toLocaleString()}.`
    return null
  }

  /** What's wrong with a time's (or a date and time's) value against its earliest and latest; null when it's within them. */
  function outOfTimes(component: PageComponent, v: JsonValue) {
    const time = component.type === 'timeInput'
    const at = (x: JsonValue | undefined) => (time ? timeSeconds(x) : moment(x)?.getTime() ?? null)
    const shown = (x: JsonValue | undefined) => {
      const hour12 = usesHour12(prop(component, 'hours'))
      if (!time) return moment(x)!.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short', hour12 })
      const t = timeSeconds(x)!
      return new Date(2000, 0, 1, Math.floor(t / 3600), Math.floor(t / 60) % 60).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit', hour12 })
    }
    const now = at(v), min = prop(component, 'min'), max = prop(component, 'max')
    if (now === null) return null
    if (at(min) !== null && now < at(min)!) return `${shown(min)} or later.`
    if (at(max) !== null && now > at(max)!) return `${shown(max)} or earlier.`
    return null
  }

  /** Changes an input's value, reporting change; once it's been checked, it's checked again. */
  function setValue(component: PageComponent, next: JsonValue) {
    if (JSON.stringify(value(component)) === JSON.stringify(next)) return
    values[component.id] = next
    if (checked[component.id]) check(component)
    fire(component, 'change')
    const form = formOf.get(component.id)
    if (form && inputs.has(component.type)) void fire(form, 'change')
  }
  /**
   * File inputs: a file goes to the environment's File Storage, tagged with its field (or input),
   * and downloads from there. One uploaded into a form is its until the form saves: then the files
   * the record let go of (replaced or removed) are deleted, and so are the uploads it didn't keep.
   * A form that drops its changes (reset, load, open, the page closing) deletes its unsaved uploads.
   * Deleting is File Storage's: hidden, and kept until a Builder purges it.
   */
  const unsaved = new Map<string, Set<string>>()
  let addable: Promise<AddableFileType[]> | null = null
  const files = {
    upload: async (file: File, component: PageComponent, answer?: FileAnswer | null): Promise<FileValue> => {
      const field = typeof component.props?.field === 'string' && component.props.field ? component.props.field : component.name
      // Its property's storage (the Form tab), else App files.
      const storage = typeof component.props?.storage === 'string' && component.props.storage ? component.props.storage : null
      // Classified at upload (Fixed or Ask): with its type and fields.
      const form = formOf.get(component.id)
      const stored = await api.uploadFile(data.projectId, data.environment, file, [field], storage, undefined, answer, null, undefined, form ? submitting(form) : null)
      if (form) {
        if (!unsaved.has(form.id)) unsaved.set(form.id, new Set())
        unsaved.get(form.id)!.add(stored.id)
      }
      return { id: stored.id, name: stored.fileName, size: stored.size, type: stored.mimeType }
    },
    href: (file: FileValue) => api.fileContentUrl(data.projectId, data.environment, file.id),
    /** The file types the person may add here, read once for the page. */
    addable: (): Promise<AddableFileType[]> => (addable ??= api.addableFileTypes(data.projectId, data.environment).catch(e => { addable = null; throw e }))
  }
  /** Deletes stored files, as a record let them go; one that's already gone is fine. */
  function deleteFiles(ids: Iterable<string>) {
    for (const id of ids) void api.deleteFile(data.projectId, data.environment, id).catch(() => undefined)
  }
  /** Deletes a form's uploads but those its saved record keeps. */
  function dropUploads(form: PageComponent, kept: Set<string> = new Set()) {
    const pending = unsaved.get(form.id)
    if (!pending) return
    unsaved.delete(form.id)
    deleteFiles([...pending].filter(id => !kept.has(id)))
  }

  /** Registers how to focus an input (its element), for the focus method. */
  function registerFocus(component: PageComponent, focus: (() => void) | null) {
    if (focus) focusers.set(component.id, focus)
    else focusers.delete(component.id)
  }

  // ---- Forms: their inputs edit one record of a model of the Project Database, saved through the
  // environment's app. An input's Field names the property it edits; the model's rules (Required,
  // maximum length, a number or date that reads) apply to it, a relation's select offers the
  // related records, and in View mode (or while it loads or saves) the inputs can't be changed. ----

  /** Each component inside a form, by id: the form; and every component by id. */
  const formOf = new Map<string, PageComponent>()
  const byId = new Map<string, PageComponent>()
  const walkForms = (list: PageComponent[] | undefined, form: PageComponent | null) => {
    for (const c of list ?? []) {
      byId.set(c.id, c)
      if (form) formOf.set(c.id, form)
      Object.values(c.slots ?? {}).forEach(l => walkForms(l, form ?? (c.type === 'form' ? c : null)))
    }
  }
  walkForms(page.components, null)
  walkForms(page.frames, null)

  /** A form's state: its mode, the record loaded (or saved last), its inputs' values as they started, and what it's doing. */
  interface FormState { mode: string; record: Record<string, unknown> | null; start: string; loading: boolean; saving: boolean; error: string | null }
  const forms = reactive<Record<string, FormState>>({})
  for (const form of byId.values())
    if (form.type === 'form') forms[form.id] = { mode: 'create', record: null, start: '{}', loading: false, saving: false, error: null }

  /**
   * A form people who only view may submit (AU11): where it is, for the server to check it, as
   * `page=…&component=…` (`module=…` in a module); null when it isn't such a form.
   */
  function submitting(form: PageComponent): string | null {
    if (form.props?.viewersCanSubmit !== true || (typeof form.props?.mode === 'string' && form.props.mode !== 'create')) return null
    const where: Record<string, string> = data.module ? { module: data.module } : { page: page.name }
    return new URLSearchParams({ ...where, component: form.id }).toString()
  }

  /** An input's field (its own setting, as saved). */
  const fieldOfInput = (input: PageComponent) => (typeof input.props?.field === 'string' && input.props.field ? input.props.field : null)
  /** A form's inputs that edit a field. */
  const formInputs = (form: PageComponent) =>
    [...formOf].filter(([id, f]) => f.id === form.id && inputs.has(byId.get(id)?.type ?? '') && fieldOfInput(byId.get(id)!)).map(([id]) => byId.get(id)!)
  /** A form's Record item, from its data; null when it reads none. */
  function formItem(form: PageComponent): DataItem | null {
    const binding = form.props?.data
    const name = binding && typeof binding === 'object' && !Array.isArray(binding) && typeof binding.item === 'string' ? binding.item : null
    const item = name ? itemNamed(name) : null
    return item && kindOf(item) === 'record' ? item : null
  }
  /**
   * A form's model (with what its fields take), from its Record item; null when it reads no model
   * of the Project Database or of a read-write database (the runtime lists only those it saves).
   */
  function formModel(form: PageComponent): { model: RuntimeModel; fields: Map<string, EditField> } | null {
    const item = formItem(form)
    const model = item ? data.models?.find(m => m.name === item.model) : null
    return model ? { model, fields: editFields(model, {}) } : null
  }
  /** The form an input belongs to, and its field's rules. */
  function formFieldOf(input: PageComponent): { form: PageComponent; field: EditField | null; model: string | null } | null {
    const form = formOf.get(input.id)
    if (!form || !inputs.has(input.type)) return null
    const name = fieldOfInput(input)
    const model = formModel(form)
    return { form, field: name ? model?.fields.get(name) ?? null : null, model: model?.model.name ?? null }
  }

  // A relation's select offers the related records (by their names), loaded once per field.
  const choices = reactive<Record<string, JsonValue>>({})
  const askedChoices = new Set<string>()
  function choiceOptions(model: string, field: string): JsonValue {
    void loadChoices(model, field)
    return choices[`${model}.${field}`] ?? []
  }
  /** A relation's choices, read once (each model and field). */
  const choiceReads = new Map<string, Promise<void>>()
  function loadChoices(model: string, field: string): Promise<void> {
    const key = `${model}.${field}`
    if (!choiceReads.has(key)) {
      askedChoices.add(key)
      choiceReads.set(key, api.pageDataChoices(data.projectId, data.environment, model, field)
        .then(r => { choices[key] = r.choices.map(c => ({ value: c.key, label: c.name ?? c.key, ...(c.value != null ? { data: c.value } : {}) })) })
        .catch(() => { choices[key] = [] }))
    }
    return choiceReads.get(key)!
  }
  /**
   * A value given by its option's data value (a dataset's "approved") or name (its "Approved", a
   * customer's name) rather than its own value (the record's key): each turned into the option's
   * value, matched in any case, by data value before name (as the server's filters match them); a
   * value that's an option's already, or matches none, stays.
   */
  function matchOption(options: unknown, given: JsonValue): JsonValue {
    if (!Array.isArray(options) || options.length === 0) return given
    const all = options as { value?: JsonValue; label?: JsonValue; data?: JsonValue }[]
    const one = (v: JsonValue): JsonValue => {
      if (v === null || v === '' || all.some(o => String(o.value) === String(v))) return v
      const name = String(v).trim().toLowerCase()
      const like = (x: JsonValue | undefined) => x !== undefined && x !== null && String(x).trim().toLowerCase() === name
      return (all.find(o => like(o.data)) ?? all.find(o => like(o.label)))?.value ?? v
    }
    return Array.isArray(given) ? given.map(one) : one(given)
  }
  /**
   * A chooser's value given by its option's data value or name, as its option's value. A form's
   * relation field's options are read first. (AI-Build-Quality-Plan step 1's lookup, for Set value.)
   */
  async function byOption(component: PageComponent, given: JsonValue): Promise<JsonValue> {
    const at = formFieldOf(component)
    if (at?.field?.relation && at.model) await loadChoices(at.model, at.field.name)
    return matchOption(prop(component, 'options') ?? [], given)
  }
  /**
   * A relation field's value as its record's key, when it's given by a dataset's data value or a
   * record's name (an input's default of "pending", as a page made by AI has it): the app takes keys only.
   */
  async function relationKey(model: string, field: string, given: JsonValue): Promise<JsonValue> {
    if (given === null || given === '' || (Array.isArray(given) && given.length === 0)) return given
    await loadChoices(model, field)
    return matchOption(choices[`${model}.${field}`] ?? [], given)
  }
  /** What a form says of one of its inputs' properties (View mode, the model's Required, a relation's choices); undefined to leave it to the input. */
  function formProp(input: PageComponent, key: string): JsonValue | undefined {
    const at = formFieldOf(input)
    if (!at) return undefined
    const state = forms[at.form.id]
    if ((key === 'disabled' || key === 'readOnly') && state && (state.mode === 'view' || state.loading || state.saving || formLoading(at.form))) return true
    if (key === 'required' && at.field?.required) return true
    if (key === 'options' && at.field?.relation && at.model) return choiceOptions(at.model, at.field.name)
    // Labelled after its field until it's given a label of its own.
    if (key === 'label' && input.props?.label === undefined && fieldOfInput(input)) return labelOf(fieldOfInput(input)!, at.field?.type ?? null)
    return undefined
  }

  /** A record from the app (camelCase) by its model's field names (as a list's item and the data's fields are). */
  function named(record: Record<string, unknown>, model: RuntimeModel): Record<string, unknown> {
    const names = [...model.properties.map(p => p.name), ...keysOf(model).map(k => k.name), 'Id', 'Version', 'TimeStamp']
    return Object.fromEntries(Object.entries(record).map(([k, v]) => [names.find(n => n.toLowerCase() === k.toLowerCase()) ?? k, v]))
  }

  /** A form's inputs' values, by field. */
  const formValues = (form: PageComponent) => Object.fromEntries(formInputs(form).map(i => [fieldOfInput(i)!, value(i)]))
  /** Puts a value in an input without reporting change, and hides what was wrong with it. */
  function fill(input: PageComponent, next: JsonValue | undefined) {
    if (next === undefined) delete values[input.id]
    else values[input.id] = next
    checked[input.id] = false
  }
  /** Fills a form's inputs from a record (null: their defaults), and takes that as where it starts. */
  function fillForm(form: PageComponent, record: Record<string, unknown> | null) {
    const model = formModel(form)
    for (const input of formInputs(form)) {
      const name = fieldOfInput(input)!
      fill(input, record ? toInput(input.type, model?.fields.get(name)?.type ?? null, fieldOf(record, name)) : undefined)
    }
    forms[form.id]!.start = JSON.stringify(formValues(form))
  }
  /** Whether a form's Record item is reading its record. */
  const formLoading = (form: PageComponent) => {
    const item = formItem(form)
    return !!item && !!itemState[item.id]?.loading
  }
  /** Whether a form's inputs differ from where they started (its record, or its defaults). */
  const formDirty = (form: PageComponent) => !!forms[form.id] && JSON.stringify(formValues(form)) !== forms[form.id]!.start
  /**
   * Shows a form's Record item's record: when it's read, and again whenever it's read again, unless
   * the form holds edits not saved yet (they're kept). Creating, it starts empty.
   */
  function showItemRecord(form: PageComponent) {
    const state = forms[form.id]!
    if (state.mode === 'create') return
    const item = formItem(form)
    const record = item ? itemState[item.id]?.record ?? null : null
    if (formDirty(form) && state.record) return
    state.record = record
    dropUploads(form)
    fillForm(form, record)
    noteVersion(form)
  }
  /**
   * The version of the record a form edits, as it was when the form showed it: a save checks that
   * no one changed it since. The page's reads carry a record's values, not its version (the data
   * source keeps that), so it's read from the app when an Edit form starts showing a record.
   */
  const startVersions = new Map<string, Promise<number | null>>()
  function noteVersion(form: PageComponent, saved?: Record<string, unknown>) {
    const state = forms[form.id]!
    const model = formModel(form)
    const id = String(fieldOf(state.record, 'Id') ?? '')
    if (state.mode !== 'edit' || !model || !id) return void startVersions.delete(form.id)
    const known = versionNumber(fieldOf(saved ?? state.record, 'Version'))
    startVersions.set(form.id, known !== null ? Promise.resolve(known)
      : appData.fetch(data.projectId, data.environment, model.model.route, id)
        .then(r => versionNumber(fieldOf(r as Record<string, unknown>, 'Version')), () => null))
  }
  for (const form of byId.values())
    if (form.type === 'form') forms[form.id]!.mode = ['create', 'edit', 'view'].includes(String(prop(form, 'mode') ?? '')) ? String(prop(form, 'mode')) : 'create'
  /** Each form follows its Record item's record: started once the runtime is set up (its items' state is below). */
  function watchForms() {
    for (const form of byId.values()) {
      if (form.type !== 'form') continue
      watch(() => {
        const item = formItem(form)
        return item ? JSON.stringify(itemState[item.id]?.record ?? null) : null
      }, (now, before) => {
        showItemRecord(form)
        if (now !== before && now !== 'null' && forms[form.id]!.mode !== 'create') void fire(form, 'load')
      }, { immediate: true })
    }
  }
  /** Opens a form in its mode: creating, at its inputs' defaults; editing or viewing, its Record item's record. */
  function openForm(form: PageComponent, mode?: string) {
    const state = forms[form.id]!
    state.mode = ['create', 'edit', 'view'].includes(mode ?? '') ? mode! : String(prop(form, 'mode') ?? 'create')
    state.error = null
    dropUploads(form)
    if (state.mode === 'create') {
      state.record = null
      fillForm(form, null)
    } else {
      state.record = null
      showItemRecord(form)
    }
    return Promise.resolve(true)
  }
  /** The address value a Record item reads its record by, when its Record id is just that: {{ page.params.id }} → id. */
  const addressValueOf = (item: DataItem) => /^\{\{\s*page\.params\.([A-Za-z_][A-Za-z0-9_]*)\s*\}\}$/.exec(item.recordId?.trim() ?? '')?.[1] ?? null
  /**
   * Before a form on a has-one child item creates a record: the parent it's to be linked to, and
   * how. Null when it isn't a child; an error when there's no parent record to link it to.
   */
  function linkFor(item: DataItem): { parent: DataItem; record: Record<string, unknown>; child: PageDataChild; model: RuntimeModel } | null {
    const parent = itemById(item.parent)
    if (!parent) return null
    const record = itemState[parent.id]?.record
    const child = children[item.id]
    if (!record || !child) throw new Error(`There's no ${parent.name} to add it to: a new ${item.model} is linked to one.`)
    const model = data.models?.find(m => m.name === parent.model)
    if (!model) throw new Error(`${parent.name} can't be changed here, so a new ${item.model} can't be linked to it.`)
    return { parent, record, child, model }
  }
  /** Links a record a form made to its has-one parent: the parent's key takes the new record's. */
  async function link(to: NonNullable<ReturnType<typeof linkFor>>, saved: Record<string, unknown>) {
    const id = String(fieldOf(to.record, 'Id') ?? '')
    const current = await appData.fetch(data.projectId, data.environment, to.model.route, id) as Record<string, unknown>
    const next = { ...current }
    const key = Object.keys(current).find(k => k.toLowerCase() === to.child.key.toLowerCase()) ?? to.child.key[0]!.toLowerCase() + to.child.key.slice(1)
    next[key] = fieldOf(saved, to.child.targetKey) ?? null
    await appData.update(data.projectId, data.environment, to.model.route, id, next)
    await refreshItem(to.parent)
  }
  /** Checks every input of a form (its rules and the model's); true when they're all fine. */
  const validateForm = (form: PageComponent) => formInputs(form).map(check).every(Boolean)
  /** Saves a form's record (creating or updating it); false when it didn't save. */
  async function submitForm(form: PageComponent): Promise<boolean> {
    const state = forms[form.id]!
    if (state.mode === 'view' || state.saving || state.loading) return false
    await fire(form, 'submit')
    state.error = null
    if (!validateForm(form)) {
      state.error = 'Some fields need attention.'
      void fire(form, 'error')
      return false
    }
    const model = formModel(form)
    if (!model) {
      state.error = `${form.name} reads no model of the Project Database or of a read-write database.`
      void fire(form, 'error')
      return false
    }
    state.saving = true
    try {
      // A relation's value given by a dataset's value or a record's name is sent as its key.
      const changes = await Promise.all(formInputs(form).flatMap(input => {
        const field = model.fields.get(fieldOfInput(input)!)
        if (!field) return []
        const given = value(input)
        return [(field.relation ? relationKey(model.model.name, field.name, given) : Promise.resolve(given)).then(v => [field.name, toApp(field, v)] as const)]
      }))
      let saved: Record<string, unknown>
      /** The files the record held before this save. */
      let before = new Set<string>()
      // Editing with no record loaded (an empty Record) creates one, then edits it.
      const creating = state.mode === 'create' || !state.record
      const item = formItem(form)
      // A has-one child's new record is linked to its parent's: there must be one.
      const linking = creating && item?.parent ? linkFor(item) : null
      if (creating) {
        saved = await appData.insert(data.projectId, data.environment, model.model.route,
          Object.fromEntries(changes.map(([name, v]) => [name[0]!.toLowerCase() + name.slice(1), v])), submitting(form)) as Record<string, unknown>
      } else {
        const id = String(fieldOf(state.record, 'Id') ?? '')
        if (!id) throw new Error('There\'s no record loaded to save.')
        // Read again: one someone else changed since it was loaded isn't overwritten.
        const current = await appData.fetch(data.projectId, data.environment, model.model.route, id) as Record<string, unknown>
        const started = await (startVersions.get(form.id) ?? Promise.resolve(versionNumber(fieldOf(state.record, 'Version'))))
        const now = versionNumber(fieldOf(current, 'Version'))
        if (started !== null && now !== null && started !== now)
          throw new Error('Someone else changed this record since it was loaded. Reset to load their changes, then make yours again.')
        const next = { ...current }
        for (const [name, v] of changes) next[Object.keys(current).find(k => k.toLowerCase() === name.toLowerCase()) ?? name[0]!.toLowerCase() + name.slice(1)] = v
        before = filesIn(current, model.model)
        saved = await appData.update(data.projectId, data.environment, model.model.route, id, next) as Record<string, unknown>
      }
      // Saved: the files it let go of (replaced or removed), and the uploads it didn't keep, go.
      const after = filesIn(saved, model.model)
      deleteFiles(letGo(before, after))
      dropUploads(form, after)
      state.record = named(saved, model.model)
      noteVersion(form, state.record)
      if (state.mode === 'create' && prop(form, 'clearAfterCreate') !== false) fillForm(form, null)
      else if (state.mode !== 'create') fillForm(form, state.record)
      else state.start = JSON.stringify(formValues(form))
      if (linking) await link(linking, state.record)
      // A record made in Edit mode: the page's address takes it (on a data input, the page's item's).
      if (creating && state.mode !== 'create' && item && state.record) {
        if (givenOf(item)) givenOf(item)!.made(state.record)
        else madeRecord(item, state.record)
      }
      if (item) void refreshItem(item)
      if (prop(form, 'refreshAfterSave') !== false) refreshModel(model.model.name)
      void fire(form, 'success')
      return true
    } catch (e) {
      // The app's own checks: shown on their fields.
      const wrong = e instanceof ApiError && e.body && typeof e.body.errors === 'object' ? e.body.errors as Record<string, string[] | string> : null
      let shown = false
      if (wrong)
        for (const input of formInputs(form)) {
          const name = fieldOfInput(input)!.toLowerCase()
          const said = Object.entries(wrong).find(([k]) => k.toLowerCase() === name || k.toLowerCase().endsWith(`.${name}`))?.[1]
          if (said) {
            checked[input.id] = true
            problems[input.id] = Array.isArray(said) ? String(said[0] ?? '') : String(said)
            shown = true
          }
        }
      // The app's checks (the model's rules, kept as DataAnnotations) on their fields; the rest, said here.
      state.error = shown ? 'Some fields need attention.'
        : e instanceof Error && !(e instanceof ApiError) ? e.message : errorText(e, 'The record could not be saved.')
      void fire(form, 'error')
      return false
    } finally {
      state.saving = false
    }
  }
  /**
   * A record made in Edit mode on a Record item read by an address value (not a child, not a
   * module's own): the address takes it, so the page reads it (and its child items can add to it).
   */
  function madeRecord(item: DataItem, record: Record<string, unknown>) {
    if (item.parent) return
    const key = fieldOf(record, item.recordField?.trim() || 'Id')
    if (key === null || key === undefined) return
    const address = !data.module ? addressValueOf(item) : null
    if (address && data.navigate) data.navigate({ page: page.name, values: { ...(data.query?.() ?? {}), [address]: String(key) }, replace: true })
    // Read by no address value: the item takes it, as setRecord would.
    else chosen[item.id] = typeof key === 'number' ? key : String(key)
  }
  /** A form's methods: submit, reset, clear, load, setMode, validate. */
  /**
   * Puts a form back as it was shown. Editing its item's record, the item is read again first, so
   * changes someone else saved meanwhile are what it shows (and what its next save starts from).
   */
  async function resetForm(form: PageComponent) {
    const state = forms[form.id]!
    state.error = null
    dropUploads(form)
    fillForm(form, state.mode === 'create' ? null : state.record)
    const item = formItem(form)
    if (state.mode !== 'create' && item && state.record) {
      await refreshItem(item)
      showItemRecord(form)
    }
    return fire(form, 'reset')
  }
  function formMethod(form: PageComponent, method: string, params: Record<string, JsonValue>): unknown {
    switch (method) {
      case 'submit': return submitForm(form)
      case 'reset': return resetForm(form)
      case 'clear':
        for (const input of formInputs(form))
          fill(input, lists.has(input.type) ? [] : numbers.has(input.type) ? null : toggles.has(input.type) ? false : '')
        return fire(form, 'change')
      case 'setMode': return openForm(form, text(params.mode))
      case 'validate': return validateForm(form)
    }
    return undefined
  }

  // ---- Tables: how to refresh them and change their page. ----
  const tables = new Map<string, TableControl>()
  function registerTable(component: PageComponent, control: TableControl | null) {
    if (control) tables.set(component.id, control)
    else tables.delete(component.id)
  }
  // ---- Charts, cards, image grids and PDF viewers: how to refresh them, change their page, download. ----
  const charts = new Map<string, ComponentControl>()
  function registerChart(component: PageComponent, control: ComponentControl | null) {
    if (control) charts.set(component.id, control)
    else charts.delete(component.id)
  }
  /** What each table (and chart) shows, by id: its selected rows, page and rows, or its selected point (for phase 2's expressions, such as table1.selectedRow). */
  const tableState = reactive<Record<string, Record<string, unknown>>>({})
  /** Another component's value by name, for a table's filter: an input's value, or another's value property. */
  function valueOfName(name: string): JsonValue | undefined {
    // A component's filter's expression, worked out where the component is ($expr:{component}:{expression}).
    if (name.startsWith(`${EXPR_VALUE}:`)) {
      const rest = name.slice(EXPR_VALUE.length + 1)
      const at = rest.indexOf(':')
      const reader = at > 0 ? byName.get(rest.slice(0, at).toLowerCase()) ?? null : null
      return filterValueOf(reader, rest.slice(at + 1))
    }
    const component = byName.get(name.toLowerCase())
    // In a module, a filter can take one of its inputs (a variable).
    if (!component) return (page.variables ?? []).some(v => v.name === name) ? variables[name] as JsonValue : undefined
    return inputs.has(component.type) ? value(component) : prop(component, 'value')
  }

  // ---- Data items: the page's, their state, refreshes and events. A Record item loads its record; a
  // Model or Query item is read by its components (each with its own filters), and works out its total
  // when something reads it. A child item follows its parent's record. ----
  const items: { item: DataItem }[] = (page.data ?? []).map(item => ({ item }))
  const itemById = (id: string | null | undefined) => (id ? items.find(i => i.item.id === id)?.item ?? null : null)
  /** An item's children, and theirs: everything a refresh of it reads again (A5). */
  function descendants(item: DataItem): DataItem[] {
    const found: DataItem[] = []
    const visit = (id: string) => {
      for (const { item: child } of items) if (child.parent === id && !found.includes(child)) { found.push(child); visit(child.id) }
    }
    visit(item.id)
    return found
  }
  /** A module's data input, as the page gives it; null for any other item, and an input given none. */
  const givenOf = (item: DataItem | null | undefined): GivenItem | null => (item?.input ? data.given?.[item.name] ?? null : null)
  /** Each item's state, by id. A data input the page gives one shares the page item's. */
  const itemState = reactive<Record<string, DataItemState>>(Object.fromEntries(items.map(({ item }) => [item.id,
    givenOf(item)?.state
      ?? (kindOf(item) === 'record' ? { loading: false, error: null, total: null, record: null, found: item.input ? false : null } : { loading: false, error: null, total: null })])))
  /** How many times an item has been refreshed (a data input: its page item). */
  const versionOf = (item: DataItem) => givenOf(item)?.version() ?? versions[item.id] ?? 0
  /** How many times each item has been refreshed, by id: its readers load again when it changes. */
  const versions = reactive<Record<string, number>>({})
  /** What a child item last said keeps its records under its parent's, by id (from its reads). */
  const children = reactive<Record<string, PageDataChild | null>>({})
  /** The reads under way for each item, and the error of one that failed, until they're all done. */
  const pending = new Map<string, Set<number>>()
  const failures = new Map<string, string | null>()
  /** Who's waiting for an item's reads to be done (Refresh data's Then and If it fails), by id. */
  const waiters = new Map<string, ((error: string | null) => void)[]>()
  let reads = 0
  /**
   * A component started reading items; what it returns is called when it's done. When an item's
   * reads are all done, it reports load (or error, if one failed).
   */
  function reading(read: DataItem[], reader: string): (error?: string) => void {
    // A data input's reads are its page item's.
    const others = read.filter(i => givenOf(i)).map(i => givenOf(i)!.reading(reader))
    const own = readingOwn(read.filter(i => !givenOf(i)))
    return error => { own(error); others.forEach(done => done(error)) }
  }
  function readingOwn(read: DataItem[]): (error?: string) => void {
    const token = ++reads
    const ids = [...new Set(read.map(i => i.id))].filter(id => id in itemState)
    for (const id of ids) {
      let under = pending.get(id)
      if (!under?.size) {
        under = new Set()
        pending.set(id, under)
        failures.set(id, null)
        itemState[id]!.loading = true
      }
      under.add(token)
    }
    return (error?: string) => {
      for (const id of ids) {
        const under = pending.get(id)
        if (!under?.delete(token)) continue
        if (error) failures.set(id, error)
        if (!under.size) {
          itemState[id]!.loading = false
          itemState[id]!.error = failures.get(id) ?? null
          const waiting = waiters.get(id)
          waiters.delete(id)
          waiting?.forEach(w => w(itemState[id]!.error))
          fireItem(id, itemState[id]!.error ? 'error' : 'load')
        }
      }
    }
  }
  /**
   * What an item's reads send, worked out here: a child's parent's record ($parent, the server takes
   * the relation's field from it; none while the parent has none), a Record item's Record id ($record).
   */
  function itemValues(item: DataItem): Record<string, JsonValue> {
    if (item.input) return givenOf(item)?.values() ?? {}
    if (item.parent) {
      const parent = itemState[item.parent]?.record
      return parent ? { [PARENT_VALUE]: JSON.parse(JSON.stringify(parent)) as JsonValue } : {}
    }
    if (kindOf(item) === 'record') return { [RECORD_VALUE]: recordIdOf(item) }
    return {}
  }
  /** A filter's expression's value, worked out where its component is: text, a number, yes or no, or a list of them; null when it's empty or fails. */
  function filterValueOf(reader: PageComponent | null, expression: string): JsonValue {
    try {
      const v = evaluateText(expression, names(reader))
      if (v === undefined || v === null || v === '') return null
      if (Array.isArray(v)) return v.filter(x => x !== null && x !== undefined && x !== '').map(x => (typeof x === 'object' ? JSON.stringify(x) : x)) as JsonValue
      return typeof v === 'object' ? JSON.stringify(v) : v as JsonValue
    } catch (e) {
      report(`${reader?.name ?? 'A'}'s filter on ${expression}: ${errorText(e, 'its expression failed')}`)
      return null
    }
  }
  /** What reads an item by its name: the saved page's (or module's). */
  const target = (item?: DataItem) => ({ page: page.name, ...(data.module ? { module: data.module } : {}),
    ...(item?.input && data.placement ? { placement: data.placement } : {}) })
  /** Works out how many rows a Model or Query item reads (its total), as one of its reads. A total it can't have (a query that groups) is left out. */
  async function count(item: DataItem) {
    const done = reading([item], 'total')
    try {
      const result = await api.pageData(data.projectId, data.environment, {
        ...target(), item: item.name, component: null, values: itemValues(item),
        filter: null, sort: [], skip: 0, take: 1, aggregates: [{ function: 'Count', field: null, name: 'v' }]
      })
      const v = Number(result.rows[0]?.[result.columns.findIndex(c => c.name === 'v')])
      itemState[item.id]!.total = Number.isFinite(v) ? v : null
      if (item.parent) children[item.id] = result.child ?? null
    } catch (e) {
      itemState[item.id]!.total = null
      console.warn(`Page ${page.name}: ${item.name}'s total: ${errorText(e, 'it could not be worked out.')}`)
    } finally {
      done()
    }
  }
  /**
   * A Model or Query item's total is worked out once something needs it (an expression reads the
   * item, or it has handlers), then again when what it reads changes or it's refreshed.
   */
  const counting = new Set<string>()
  function countFrom(item: DataItem) {
    if (givenOf(item)) return givenOf(item)!.countFrom()
    if (counting.has(item.id) || kindOf(item) === 'record' || item.input) return
    counting.add(item.id)
    let timer: ReturnType<typeof setTimeout> | undefined
    watch(() => JSON.stringify([itemValues(item), versions[item.id] ?? 0]), () => {
      clearTimeout(timer)
      timer = setTimeout(() => void count(item), 0)
    }, { immediate: true })
  }
  // Items with handlers, when the page opens (after its components start reading).
  setTimeout(() => items.forEach(({ item }) => { if (item.events?.length) countFrom(item) }), 0)

  // A data input's page item refreshed: what's under the input in the module is read again too (A5).
  for (const { item } of items) {
    const given = givenOf(item)
    if (given) watch(() => given.version(), () => { for (const each of descendants(item)) versions[each.id] = (versions[each.id] ?? 0) + 1 })
  }

  // ---- Record items: each loads its record, by its Record id or (a child) its parent's record. ----
  /**
   * The record a handler chose for a Record item (setRecord), by id; it's the item's until its Record
   * id's value changes, or another is chosen. Null chooses none.
   */
  const chosen = reactive<Record<string, JsonValue>>({})
  /** A Record item's record: the one a handler chose, else its Record id's. */
  function recordIdOf(item: DataItem): JsonValue {
    return item.id in chosen ? chosen[item.id]! : givenIdOf(item)
  }
  /** A Record item's Record id, worked out on the page: text or a number; null when there's none, it's empty or it fails. */
  function givenIdOf(item: DataItem): JsonValue {
    if (!item.recordId) return null
    try {
      const v = evaluateText(item.recordId, names(null))
      return v === undefined || v === null || v === '' ? null : typeof v === 'number' ? v : typeof v === 'string' ? v.trim() || null : String(v)
    } catch (e) {
      report(`${item.name}'s Record id: ${errorText(e, 'its expression failed')}`)
      return null
    }
  }
  /** Loads a Record item's record: load when there's one, notFound when there's none (or nothing to find it by), error when it fails. */
  async function loadRecord(item: DataItem) {
    const state = itemState[item.id]!
    const values = itemValues(item)
    const by = item.parent ? values[PARENT_VALUE] : values[RECORD_VALUE]
    const done = reading([item], 'record')
    try {
      if (by === null || by === undefined) {
        state.record = null
        state.found = false
        if (item.parent) children[item.id] = null
      } else {
        const result = await api.pageData(data.projectId, data.environment, {
          ...target(), item: item.name, component: null, values, filter: null, sort: [], skip: 0, take: 1
        })
        const row = rowObjects(result)[0] ?? null
        if (row) delete row.__row
        state.record = row
        state.found = !!row
        if (item.parent) children[item.id] = result.child ?? null
      }
      done()
      if (!state.found) fireItem(item.id, 'notFound')
    } catch (e) {
      state.record = null
      state.found = false
      done(errorText(e, 'The record couldn\'t be read.'))
    }
  }
  // A Record id whose value changes takes over from a record a handler chose.
  for (const { item } of items)
    if (kindOf(item) === 'record' && !item.parent && !item.input && item.recordId)
      watch(() => JSON.stringify(givenIdOf(item)), () => { delete chosen[item.id] })
  /** Reads the record `id` into a Record item (setRecord): done when it, and what reads it, have; false when one failed. */
  async function setRecord(item: DataItem, id: JsonValue): Promise<boolean> {
    const given = givenOf(item)
    if (given) return given.setRecord(id)
    if (kindOf(item) !== 'record' || item.parent) return false
    const next: JsonValue = id === undefined || id === null || id === '' ? null : typeof id === 'number' ? id : typeof id === 'string' ? id.trim() || null : String(id)
    chosen[item.id] = next
    return whenRead([item, ...descendants(item)])
  }
  for (const { item } of items) {
    // A data input's record is the page item's.
    if (kindOf(item) !== 'record' || item.input) continue
    let timer: ReturnType<typeof setTimeout> | undefined
    // When it opens, and again when its Record id (or its parent's record) changes, or it's refreshed.
    watch(() => JSON.stringify([itemValues(item), versions[item.id] ?? 0]), () => {
      clearTimeout(timer)
      timer = setTimeout(() => void loadRecord(item), 0)
    }, { immediate: true })
  }

  /**
   * Refreshes an item and everything under it (A5): every component reading them loads again
   * (keeping its page), a Record item its record, and a total that's worked out, again. It's done
   * when they all are: false when one of them failed.
   */
  async function refreshItem(item: DataItem): Promise<boolean> {
    // A data input: the page refreshes its item (and the module, what's under the input, as it follows).
    const given = givenOf(item)
    if (given) return given.refresh()
    const all = [item, ...descendants(item)]
    for (const each of all) versions[each.id] = (versions[each.id] ?? 0) + 1
    return whenRead(all)
  }
  /** Waits for what's reading `all` to start (on Vue's next update) and finish: false when one of them failed. */
  async function whenRead(all: DataItem[]): Promise<boolean> {
    await nextTick()
    await new Promise(resolve => setTimeout(resolve, 0))
    const results = await Promise.all(all.map(each => !pending.get(each.id)?.size ? Promise.resolve(true) : new Promise<boolean>(resolve => {
      const list = waiters.get(each.id) ?? []
      list.push(error => resolve(!error))
      waiters.set(each.id, list)
    })))
    return results.every(Boolean)
  }
  /** Refreshes the items reading a model of the Project Database (after a save to it). */
  function refreshModel(model: string) {
    forgetRecords(model)
    for (const { item } of items) if (!item.source && kindOf(item) !== 'query' && item.model === model) void refreshItem(item)
    // A module's save refreshes the page's data on the model too.
    data.refreshModel?.(model)
  }
  /**
   * The page's item `name`, given to a module's data input: when it's of the input's kind and model.
   * Its state, reads, refreshes and a record made through the module are the page item's.
   */
  function give(name: string, input: DataItem): GivenItem | null {
    const item = itemNamed(name)
    if (!item || item.input || item.model !== input.model || kindOf(item) !== kindOf(input) || (item.source ?? null) !== (input.source ?? null)) return null
    return {
      item, state: itemState[item.id]!,
      values: () => itemValues(item), version: () => versionOf(item),
      reading: reader => reading([item], reader), refresh: () => refreshItem(item),
      countFrom: () => countFrom(item), made: record => madeRecord(item, record), setRecord: id => setRecord(item, id)
    }
  }
  /** The data item a handler means by `name`. */
  // A function, not a const: forms' watches find their item while the runtime is still being set up.
  function itemNamed(name: string) { return (page.data ?? []).find(i => i.name === name) ?? null }
  function fireItem(id: string, event: string) {
    const item = itemById(id)
    if (item) run(item.events ?? [], event, undefined, null)
  }

  // ---- Refresh intervals (A6): an item read again every so often, with its children; not while the
  // tab is hidden, nor while the page has unsaved edits (a form, an Editable table). ----
  const intervals: ReturnType<typeof setInterval>[] = []
  /** Whether the page holds edits a refresh would lose. */
  function hasUnsavedEdits(): boolean {
    for (const form of byId.values())
      if (form.type === 'form' && forms[form.id] && forms[form.id]!.mode !== 'view' && JSON.stringify(formValues(form)) !== forms[form.id]!.start) return true
    return [...tables.values()].some(t => t.hasEdits?.() === true)
  }
  for (const { item } of items) {
    const seconds = item.refreshSeconds ?? 0
    // A child is read with its parent's; one of its own runs too (when it's quicker).
    if (seconds < 5) continue
    intervals.push(setInterval(() => {
      if (typeof document !== 'undefined' && document.visibilityState === 'hidden') return
      if (pending.get(item.id)?.size || hasUnsavedEdits()) return
      void refreshItem(item)
    }, Math.min(seconds, 86_400) * 1000))
  }

  // ---- Page variables and address values ----
  /** The page's variables' values, by name: their starting values until set. */
  const variables = reactive<Record<string, JsonValue>>(Object.fromEntries((page.variables ?? []).map(v => [v.name, copy((v.default ?? null) as JsonValue)])))
  /** The address's values the page declares, typed, with their defaults (page.params). */
  function params(): Record<string, JsonValue> {
    const query = data.query?.() ?? {}
    const found: Record<string, JsonValue> = {}
    for (const p of page.params ?? []) {
      const raw = Object.entries(query).find(([k]) => k.toLowerCase() === p.name.toLowerCase())?.[1] ?? p.default ?? null
      found[p.name] = raw === null || raw === '' ? null : p.type === 'number' ? (Number.isFinite(Number(raw)) ? Number(raw) : null)
        : p.type === 'boolean' ? raw === 'true' : raw
    }
    return found
  }
  // The page reports paramsChange when its address's values change while it's open.
  if (data.query) watch(() => JSON.stringify(params()), (now, before) => { if (before !== undefined && now !== before) fire(null, 'paramsChange') })

  /**
   * What others can read of a name (for expressions): page (its params), a page variable, a
   * component's values (as its type declares them), or a data item's state.
   */
  function stateOf(name: string): JsonValue | Record<string, unknown> | undefined {
    if (name === 'page') return { params: params() }
    const variable = (page.variables ?? []).find(v => v.name === name)
    if (variable) return variables[variable.name]
    const component = byName.get(name.toLowerCase())
    if (component) {
      const declared = typeOf(component)?.state ?? []
      const own: Record<string, unknown> = { ...tableState[component.id] }
      if (inputs.has(component.type)) own.value = value(component)
      own.hidden = hidden(component)
      if (component.type === 'collapsibleContainer') own.collapsed = collapsed(component)
      if (component.type === 'toast') own.open = component.id in openToasts
      // A module: its components' state, by their names (customerSummary1.ordersTable.selectedRow).
      if (component.type === 'module') {
        const child = shownModules.get(component.id)
        return { hidden: hidden(component), ...(child ? Object.fromEntries(child.componentNames().map(n => [n, child.stateOf(n)])) : {}) }
      }
      if (component.type === 'form' && forms[component.id]) {
        const state = forms[component.id]!
        own.values = formValues(component)
        own.record = state.record
        own.dirty = JSON.stringify(own.values) !== state.start
        own.valid = formInputs(component).every(i => !problems[i.id])
        own.mode = state.mode
      }
      if (component.type === 'steppedContainer') own.step = steps(component)[step(component)]?.id ?? null
      if (component.type === 'tabbedContainer') own.tab = steps(component)[step(component)]?.id ?? null
      if (component.type === 'hero') own.slide = steps(component)[step(component)]?.id ?? null
      return Object.fromEntries(declared.map(s => [s.name, own[s.name] ?? null]))
    }
    const item = itemNamed(name)
    if (!item) return undefined
    // Reading a Model or Query item's total works it out (from now on).
    countFrom(item)
    return { ...itemState[item.id] }
  }

  /** Whether a handler's Only when holds: its expression's value is set (not empty, 0, false or null). One that fails doesn't hold. */
  function holds(when: string, from: PageComponent | null): boolean {
    try {
      return truthy(evaluateText(when, names(from)))
    } catch (e) {
      report(`Only when ${when}: ${errorText(e, 'it failed')}; the handler didn't run.`)
      return false
    }
  }

  // ---- Notifications and Confirm ----
  const toast = useToast()
  /** What Confirm is asking, while it's open (BuiltPage shows it). */
  const confirming = reactive<{ current: Confirming | null }>({ current: null })
  function ask(title: string, message: string, okLabel: string, cancelLabel: string): Promise<boolean> {
    return new Promise(resolve => {
      confirming.current?.answer(false)
      confirming.current = { title, message, okLabel, cancelLabel, answer: ok => { confirming.current = null; resolve(ok) } }
    })
  }
  const text = (v: JsonValue | undefined) => (v === null || v === undefined ? '' : typeof v === 'object' ? JSON.stringify(v) : String(v))

  // ---- Toasts: each Toast component's notification while it shows (its id in Gears UI's toaster). ----
  const openToasts = reactive<Record<string, number>>({})
  /**
   * Shows a Toast (again, if it's showing: the new one takes its place), with a title or message
   * given by show() instead of its own; reports show, then hide however it closes, and click when
   * it has click handlers (which make it clickable).
   */
  function showToast(component: PageComponent, given: Record<string, JsonValue>) {
    const before = openToasts[component.id]
    if (before !== undefined) {
      delete openToasts[component.id]
      toast.remove(before)
    }
    const title = text(given.title) || text(prop(component, 'title'))
    const message = text(given.message) || text(prop(component, 'message'))
    const clickable = (component.events ?? []).some(h => h.event === 'click' && !h.disabled)
    const id: number = toast.add({
      title: title || message, description: title ? message || undefined : undefined,
      ...toastLook(prop(component, 'look'), prop(component, 'icon'), prop(component, 'color')),
      duration: Math.max(0, Number(prop(component, 'duration') ?? 5) || 0) * 1000, position: toastPlace(prop(null, 'toastPosition')),
      onClick: clickable ? () => void fire(component, 'click') : undefined,
      onClose: () => {
        if (openToasts[component.id] !== id) return
        delete openToasts[component.id]
        void fire(component, 'hide')
      }
    })
    openToasts[component.id] = id
    return fire(component, 'show')
  }
  function hideToast(component: PageComponent) {
    const id = openToasts[component.id]
    if (id !== undefined) toast.remove(id)
  }

  /**
   * Does what a handler says: ok, failed (a save, a refresh, a check, a copy), or cancelled
   * (Confirm's Cancel, which stops the handlers after it). `from` is where the handler is (its
   * targets are its components and the data items it can read).
   */
  async function perform(handler: ComponentEventHandler, from: PageComponent | null): Promise<'ok' | 'failed' | 'cancelled'> {
    let params_ = handlerValues(handler, from)
    // Its values read a record still being read: worked out again once it's there.
    if (await recordsRead()) params_ = handlerValues(handler, from)
    switch (handler.action) {
      case 'controlComponent': {
        if (!handler.target || !handler.method) return 'failed'
        const result = await call(handler.target, handler.method, params_, from)
        return result === false ? 'failed' : 'ok'
      }
      case 'refreshData': {
        const item = handler.target ? itemNamed(handler.target) : null
        if (item) return (await refreshItem(item)) ? 'ok' : 'failed'
        console.warn(`Page ${page.name}: there's no data item ${handler.target} to refresh.`)
        return 'failed'
      }
      case 'setVariable':
        if (handler.target && (page.variables ?? []).some(v => v.name === handler.target)) variables[handler.target] = copy(params_.value ?? null)
        else console.warn(`Page ${page.name}: there's no variable ${handler.target}.`)
        return 'ok'
      case 'goTo': {
        const values = params_.values && typeof params_.values === 'object' && !Array.isArray(params_.values)
          ? Object.fromEntries(Object.entries(params_.values).filter(([, v]) => v !== null && v !== '').map(([k, v]) => [k, text(v)]))
          : undefined
        const url = text(params_.url)
        // Only https addresses and paths on the app.
        if (url && !(/^https:\/\//i.test(url) || (url.startsWith('/') && !url.startsWith('//')))) {
          console.warn(`Page ${page.name}: Go to ${url} isn't an https address or a path on the app.`)
          return 'ok'
        }
        data.navigate?.({ page: text(params_.page) || undefined, url: url || undefined, values, newTab: params_.newTab === true })
        return 'ok'
      }
      case 'showNotification': {
        const seconds = typeof params_.duration === 'number' ? params_.duration : 5
        toast.add({
          title: text(params_.title) || text(params_.message), description: text(params_.title) ? text(params_.message) || undefined : undefined,
          ...toastLook(params_.look, params_.icon, params_.color),
          duration: seconds * 1000, position: toastPlace(prop(null, 'toastPosition'))
        })
        return 'ok'
      }
      case 'confirm':
        return (await ask(text(params_.title) || 'Are you sure?', text(params_.message), text(params_.okLabel) || 'OK', text(params_.cancelLabel) || 'Cancel'))
          ? 'ok' : 'cancelled'
      case 'copyToClipboard':
        try {
          await navigator.clipboard.writeText(text(params_.text))
          return 'ok'
        } catch (e) {
          console.warn(`Page ${page.name}: the text couldn't be copied (${errorText(e, 'the browser refused')}).`)
          return 'failed'
        }
      case 'runScript': {
        const where = `${from?.name ?? 'the page'}'s script`
        if (data.scripts === false) {
          report(`Scripts are off for this project (Settings); ${where} didn't run.`)
          return 'failed'
        }
        const row = rowOf(from)
        try {
          const value = await sandbox().run(text(handler.params?.script), { item: row?.item ?? null, index: row?.index ?? null }, scriptApi(from, where),
            data.scriptSeconds ?? 5)
          // Its result, for Then.
          const into = text(handler.params?.result)
          if (into && (page.variables ?? []).some(v => v.name === into && !v.input)) variables[into] = copy((value ?? null) as JsonValue)
          return 'ok'
        } catch (e) {
          console.warn(`Page ${page.name}: ${where} failed: ${e instanceof Error ? e.message : errorText(e, 'it failed')}`)
          return 'failed'
        }
      }
      case 'runAutomation': {
        // A workflow or a pipeline with a Page action trigger (decision 42), as the signed-in person; the server checks their role.
        const name = text(params_.name)
        const rows = Array.isArray(params_.rows) ? params_.rows : params_.rows && typeof params_.rows === 'object' ? [params_.rows] : null
        const values = params_.values && typeof params_.values === 'object' && !Array.isArray(params_.values) ? params_.values as Record<string, unknown> : null
        try {
          const run = await api.runPageAction(data.projectId, data.environment, { kind: text(params_.kind) || 'workflow', name, rows, values, model: text(params_.model) || null })
          if (run.status === 'Failed') {
            toast.add({ title: `${name} failed.`, description: run.error ?? undefined, color: 'error', position: toastPlace(prop(null, 'toastPosition')) })
            return 'failed'
          }
          const into = text(params_.result)
          if (into && (page.variables ?? []).some(v => v.name === into && !v.input)) variables[into] = copy((run.result ?? null) as JsonValue)
          return 'ok'
        } catch (e) {
          toast.add({ title: `${name || 'The automation'} couldn't run.`, description: errorText(e, ''), color: 'error', position: toastPlace(prop(null, 'toastPosition')) })
          return 'failed'
        }
      }
      case 'download': {
        const href = urlOf(sourceOf(params_.src), data.projectId, data.environment)
        if (!href) return 'ok'
        const link = document.createElement('a')
        link.href = href
        link.download = text(params_.fileName) || ''
        link.rel = 'noopener'
        document.body.appendChild(link)
        link.click()
        link.remove()
        return 'ok'
      }
      default:
        console.warn(`Page ${page.name}: there's no action ${handler.action}.`)
        return 'failed'
    }
  }

  /**
   * Calls a component's method by the component's name, or a data item's (one `from` can read).
   * False (or a promise of false) when it failed: there's no such method, a check found a problem,
   * a save or a refresh failed.
   */
  function call(name: string, method: string, params: Record<string, JsonValue> = {}, _from: PageComponent | null = null): unknown {
    const component = byName.get(name.toLowerCase())
    if (!component) {
      const item = itemNamed(name)
      if (item && method === 'refresh') return refreshItem(item)
      if (item && method === 'setRecord' && kindOf(item) === 'record' && !item.parent) return setRecord(item, params.id ?? null)
      console.warn(`Page ${page.name}: there's no ${name}.${method}().`)
      return false
    }
    if (!typeOf(component)?.methods.some(m => m.name === method)) {
      console.warn(`Page ${page.name}: there's no ${name}.${method}().`)
      return false
    }
    if (component.type === 'toast') return method === 'show' ? showToast(component, params) : hideToast(component)
    if (component.type === 'form' && method !== 'show' && method !== 'hide') return formMethod(component, method, params)
    if (component.type === 'iframe' && method === 'reload') return void (reloads[component.id] = (reloads[component.id] ?? 0) + 1)
    if (component.type === 'iframe' && method === 'setUrl') return set(component, 'url', text(params.url))
    switch (method) {
      case 'show': return setHidden(component, false)
      case 'hide': return setHidden(component, true)
      case 'toggle': return setHidden(component, !hidden(component))
      case 'setValue': {
        const next = params.value ?? ''
        // Numbers given as text (a handler's parameter) are read as numbers.
        // A time is kept as HH:mm, and a date and time in UTC, whatever way they're given.
        const typed = numbers.has(component.type) || (component.type === 'slider' && !Array.isArray(next)) ? (next === '' || next === null ? null : Number(next))
          : toggles.has(component.type) ? next === true || next === 'true'
            : component.type === 'timeInput' ? normalTime(next) : component.type === 'dateTimeInput' ? utcText(next) : next
        if (choosers.has(component.type)) return byOption(component, typed).then(v => setValue(component, v))
        return inputs.has(component.type) ? setValue(component, typed) : set(component, 'value', next)
      }
      case 'clearValue': return setValue(component, lists.has(component.type) || (component.type === 'listBox' && prop(component, 'multiple') === true) ? []
        : numbers.has(component.type) ? null : toggles.has(component.type) ? false : '')
      case 'resetValue': {
        const before = JSON.stringify(value(component))
        delete values[component.id]
        checked[component.id] = false
        return before === JSON.stringify(value(component)) ? undefined : fire(component, 'change')
      }
      case 'focus': return focusers.get(component.id)?.()
      case 'validate': return check(component)
      case 'clearValidation': return void (checked[component.id] = false)
      case 'click':
        if (component.type === 'link') return follow(component)
        return prop(component, 'disabled') === true ? undefined : fire(component, 'click')
      case 'expand': return setCollapsed(component, false)
      case 'collapse': return setCollapsed(component, true)
      case 'toggleCollapse': return setCollapsed(component, !collapsed(component))
      // A hero goes round: after the last, the first.
      case 'next': return setStep(component, component.type === 'hero' ? (step(component) + 1) % Math.max(1, steps(component).length) : step(component) + 1)
      case 'previous': {
        const count = Math.max(1, steps(component).length)
        return setStep(component, component.type === 'hero' ? (step(component) - 1 + count) % count : step(component) - 1)
      }
      case 'setSlide': {
        const index = steps(component).findIndex(s => s.id === String(params.slide ?? ''))
        if (index < 0) return console.warn(`Page ${page.name}: ${component.name} has no slide ${String(params.slide)}.`), false
        return setStep(component, index)
      }
      case 'setTab': {
        const index = steps(component).findIndex(s => s.id === String(params.tab ?? ''))
        if (index < 0) return console.warn(`Page ${page.name}: ${component.name} has no tab ${String(params.tab)}.`), false
        return setStep(component, index)
      }
      case 'refresh': return (tables.get(component.id) ?? charts.get(component.id))?.refresh?.()
      case 'setPage': return (tables.get(component.id) ?? charts.get(component.id))?.setPage?.(Number(params.page ?? 1))
      case 'selectRow': return tables.get(component.id)?.selectRow(String(params.row ?? ''))
      case 'selectItem': return tables.get(component.id)?.selectRow(String(params.index ?? ''))
      case 'clearSelection': return tables.get(component.id)?.clearSelection()
      case 'setSort': return tables.get(component.id)?.setSort(String(params.field ?? ''), params.descending === true || params.descending === 'true')
      case 'setFilter': return tables.get(component.id)?.setFilter(String(params.value ?? ''))
      case 'clearFilter': return tables.get(component.id)?.clearFilter()
      case 'setSearch': return tables.get(component.id)?.setSearch(String(params.text ?? ''))
      case 'clearFilters': return tables.get(component.id)?.clearFilters()
      case 'download': return (tables.get(component.id) ?? charts.get(component.id))?.download?.()
      case 'save': return tables.get(component.id)?.save()
      case 'discard': return tables.get(component.id)?.discard()
      case 'addRow': return tables.get(component.id)?.addRow()
      case 'setStep': {
        const index = steps(component).findIndex(s => s.id === String(params.step ?? ''))
        if (index < 0) return console.warn(`Page ${page.name}: ${component.name} has no step ${String(params.step)}.`), false
        return setStep(component, index)
      }
    }
  }

  // ---- Links ----

  /** Only https addresses and paths on the app are followed. */
  const safeUrl = (url: string) => /^https:\/\//i.test(url) || (url.startsWith('/') && !url.startsWith('//'))
  /**
   * Where a Link goes now (its URL and address values worked out): its address (null: nowhere, or
   * not a safe one), whether in a new tab, and what Go to takes to go there.
   */
  function linkOf(component: PageComponent): { href: string | null; newTab: boolean; page?: string; url?: string; values?: Record<string, string> } {
    const target = prop(component, 'target')
    if (!target || typeof target !== 'object' || Array.isArray(target)) return { href: null, newTab: false }
    const newTab = target.newTab === true
    const what = `${component.name}'s link`
    const text = (v: JsonValue | undefined) => (hasExpression(v) ? display(evaluate(v, component, what)) : typeof v === 'string' ? v : display(v))
    if (target.to === 'page' && typeof target.page === 'string' && target.page) {
      const raw = target.values && typeof target.values === 'object' && !Array.isArray(target.values) ? target.values : {}
      const values = Object.fromEntries(Object.entries(raw).map(([k, v]) => [k, text(v)]).filter(([, v]) => v !== ''))
      return { href: data.href?.({ page: target.page, values }) ?? null, newTab, page: target.page, values }
    }
    if (target.to === 'url') {
      const url = text(target.url).trim()
      if (url && safeUrl(url)) return { href: url, newTab, url }
      if (url) report(`${what}: ${url} isn't an https address or a path on the app; it goes nowhere.`)
    }
    return { href: null, newTab: false }
  }
  /** Follows a Link: its click handlers run (and finish), then it goes where it goes. */
  async function follow(component: PageComponent) {
    if (prop(component, 'disabled') === true) return
    const link = linkOf(component)
    await fire(component, 'click')
    if (link.page || link.url) data.navigate?.({ page: link.page, url: link.url, values: link.values, newTab: link.newTab })
  }

  // ---- Modules: each Module component runs its module with a runtime of its own (PageModule). ----
  const shownModules = new Map<string, PageRuntime>()
  function registerModule(component: PageComponent, child: PageRuntime | null) {
    if (child) shownModules.set(component.id, child)
    else shownModules.delete(component.id)
  }
  /** Its components' names (a module's, read by the page through its Module component). */
  const componentNames = () => [...byName.values()].map(c => c.name)

  // ---- Scripts: Run script's sandbox (made the first time one runs), and what a script may ask. ----
  let shownSandbox: ReturnType<typeof createSandbox> | null = null
  const sandbox = () => (shownSandbox ??= createSandbox())
  /** Takes the page's sandbox away, and its forms' unsaved uploads (the page closing). */
  function dispose() {
    intervals.forEach(clearInterval)
    for (const form of byId.values()) if (form.type === 'form') dropUploads(form)
    shownSandbox?.dispose()
    shownSandbox = null
  }
  /** Runs a component's transformer on what it read (in the page's sandbox), with what's read where the component is. */
  async function transform(owner: TransformOwner, result: PageDataResult): Promise<PageDataResult> {
    const where = `${owner.name}'s transformer`
    if (data.scripts === false) throw new ApiError(0, 'transform', `Scripts are off for this project (Settings), so ${where} didn't run.`)
    const reader = byName.get(owner.name.toLowerCase()) ?? null
    try {
      const rows = await sandbox().run(owner.script, { item: null, index: null, rows: rowObjectsOf(result) },
        transformApi(path => scriptApi(reader, where).get(path), (level, args) => console[level](`Page ${page.name}: ${where}:`, ...args)), data.scriptSeconds ?? 5)
      return asResult(result, rows, owner.name)
    } catch (e) {
      if (e instanceof ApiError) throw e
      throw transformError(owner.name, e)
    }
  }

  /** What a script on `from` may do, each checked: the same as its handlers could. */
  function scriptApi(from: PageComponent | null, where: string): ScriptApi {
    const name = (v: unknown, what: string) => {
      if (typeof v !== 'string' || !/^[A-Za-z_][A-Za-z0-9_]{0,63}$/.test(v)) throw new Error(`${what} must be a name.`)
      return v
    }
    const dataItem = (v: unknown) => {
      const item = itemNamed(name(v, 'A data item'))
      if (!item) throw new Error(`There's no data item ${v} here.`)
      return item
    }
    return {
      // A value, as an expression reads it: ordersTable.selectedRow, page.params.ticket, item.Name.
      get: path => {
        if (typeof path !== 'string' || !path.trim() || path.length > 500 || /[{}]/.test(path)) throw new Error('get takes a path, such as ordersTable.selectedRow.')
        return evaluateText(`{{ ${path} }}`, names(from))
      },
      call: async (target, method, params) => {
        const n = name(target, 'A component')
        const component = byName.get(n.toLowerCase())
        if (!component && !itemNamed(n)) throw new Error(`There's no component or data item ${n}.`)
        if (component && !typeOf(component)?.methods.some(m => m.name === method)) throw new Error(`${n} has no method ${method}.`)
        if (!component && method !== 'refresh' && method !== 'setRecord') throw new Error('A data item\'s methods are refresh and setRecord (a Record item\'s).')
        if (!component && method === 'setRecord' && (kindOf(itemNamed(n)!) !== 'record' || itemNamed(n)!.parent)) throw new Error(`${n} isn't a Record item with a record of its own to set.`)
        return await call(n, String(method), (params && typeof params === 'object' ? params : {}) as Record<string, JsonValue>, from)
      },
      set: (variable, value) => {
        const v = (page.variables ?? []).find(x => x.name === variable)
        if (!v) throw new Error(`There's no variable ${variable}.`)
        if (v.input) throw new Error(`${v.name} is an input: the page sets it.`)
        variables[v.name] = copy((value ?? null) as JsonValue)
        return true
      },
      refresh: async item => refreshItem(dataItem(item)),
      // A data item's rows, read through the server as its components read them, before their own filters (at most 1,000).
      read: async (item, options) => {
        const found = dataItem(item)
        const take = Math.max(1, Math.min(1000, Number(options?.take ?? 1000) || 1000))
        const skip = Math.max(0, Number(options?.skip ?? 0) || 0)
        const result = await api.pageData(data.projectId, data.environment, {
          ...target(found), item: found.name, component: null, values: itemValues(found), filter: null, sort: [], skip, take
        })
        return result.rows.map(row => Object.fromEntries(result.columns.map((c, i) => [c.name, row[i]])))
      },
      notify: (title, message, look) => {
        toast.add({
          title: display(title) || display(message), description: display(title) ? display(message) || undefined : undefined,
          ...toastLook(['success', 'warning', 'error'].includes(String(look)) ? String(look) : 'neutral', null, null), position: toastPlace(prop(null, 'toastPosition'))
        })
        return true
      },
      goTo: (target, values) => {
        if (typeof target !== 'string' || !target) throw new Error('goTo takes a page\'s name.')
        const v = values && typeof values === 'object' ? Object.fromEntries(Object.entries(values).map(([k, x]) => [k, display(x)])) : undefined
        data.navigate?.({ page: target, values: v })
        return true
      },
      log: (level, args) => console[level](`Page ${page.name}: ${where}:`, ...args)
    }
  }

  // ---- HTML and iframes ----

  /** How many times each iframe has been reloaded, by id (it's drawn again when it changes). */
  const reloads = reactive<Record<string, number>>({})
  /** A click in an HTML component: its handlers for that data-action, and those for any. */
  function htmlClick(component: PageComponent, action: string | undefined) {
    return fire(component, 'click', action, true)
  }
  /** A link in an HTML component to a path on the app: there, in the app. */
  function goToPath(path: string) {
    data.navigate?.({ url: path })
  }

  /**
   * Runs the handlers of a component's (or the page's) event; `source` names the part it came from
   * (a footer button, a button of a group, a menu item; an HTML component's data-action). Done when
   * they are (debounced ones apart). `any`: handlers that name no part run too.
   */
  function fire(component: PageComponent | null, event: string, source?: string, any = false): Promise<void> {
    // A save through an Editable table refreshes the data items reading its model.
    if (component?.type === 'editableTable' && event === 'save') {
      const data = component.props?.data
      const name = data && typeof data === 'object' && !Array.isArray(data) && typeof data.item === 'string' ? data.item : null
      const model = name ? itemNamed(name)?.model : null
      if (model) refreshModel(model)
    }
    return run((component ? component.events : page.events) ?? [], event, source, component, any)
  }

  /** The debounced handlers waiting for quiet. */
  const timers = new WeakMap<ComponentEventHandler, ReturnType<typeof setTimeout>>()

  /**
   * Runs handlers for an event, in order (each waits for the one before: Confirm's answer); `from`
   * is where they are (their targets are its components and the data items it can read). Those that
   * are off don't run; a debounced one runs apart, once the event has been quiet for its time.
   */
  function run(handlers: ComponentEventHandler[], event: string, source: string | undefined, from: PageComponent | null, any = false): Promise<void> {
    const chosen = handlers.filter(h => !h.disabled && h.event === event && (!source || h.source === source || (any && !h.source)))
    for (const handler of chosen.filter(h => h.debounce)) {
      clearTimeout(timers.get(handler))
      timers.set(handler, setTimeout(() => { timers.delete(handler); sequence([handler], from) }, handler.debounce!))
    }
    const now = chosen.filter(h => !h.debounce)
    return now.length ? sequence(now, from) : Promise.resolve()
  }
  function sequence(handlers: ComponentEventHandler[], from: PageComponent | null): Promise<void> {
    if (depth >= maxDepth) {
      console.warn(`Page ${page.name}: event handlers called each other more than ${maxDepth} deep; stopped.`)
      return Promise.resolve()
    }
    depth++
    return runList(handlers, from).finally(() => { depth-- })
  }
  /** Runs handlers one after another; Confirm's Cancel stops the rest. */
  async function runList(handlers: ComponentEventHandler[], from: PageComponent | null) {
    for (const handler of handlers) if (!(await runOne(handler, from))) break
  }
  /** Runs a handler (unless it's off or its Only when doesn't hold), then its Then or If it fails; false when Confirm was cancelled. */
  async function runOne(handler: ComponentEventHandler, from: PageComponent | null): Promise<boolean> {
    if (handler.disabled || (handler.when && !holds(handler.when, from))) return true
    let outcome: 'ok' | 'failed' | 'cancelled'
    try {
      outcome = await perform(handler, from)
    } catch (e) {
      console.warn(`Page ${page.name}: an event handler failed (${errorText(e, 'unknown')}).`)
      outcome = 'failed'
    }
    const after = outcome === 'ok' ? handler.onSuccess : handler.onFailure
    if (after?.length) await runList(after, from)
    return outcome !== 'cancelled'
  }

  watchForms()

  return {
    page, catalog, data, types, typeOf, definition, prop, hidden, setHidden, collapsed, steps, step, value, setValue, problem, check, registerFocus,
    registerTable, registerChart, tableState, valueOfName, call, fire,
    itemState, versions, reading, refreshItem, variables, params, stateOf, readName, confirming, linkOf, follow, reloads, htmlClick, goToPath,
    forms, openForm, registerModule, componentNames, refreshModel, dispose, transform, files, names, itemValues, children,
    versionOf, countFrom, madeRecord, itemNamed, give
  }
}

/**
 * A record's version number, however it comes: the app's API gives an object
 * ({ versionNum: 2, updatedAt, ... }), a database column its JSON text, an older row a number.
 * Null when there's none to read.
 */
export function versionNumber(version: unknown): number | null {
  if (typeof version === 'number') return Number.isFinite(version) ? version : null
  if (typeof version === 'string') {
    const text = version.trim()
    if (/^-?\d+$/.test(text)) return Number(text)
    if (!text.startsWith('{')) return null
    try { return versionNumber(JSON.parse(text)) } catch { return null }
  }
  if (version && typeof version === 'object' && !Array.isArray(version)) {
    const key = Object.keys(version).find(k => k.toLowerCase() === 'versionnum')
    return key ? versionNumber((version as Record<string, unknown>)[key]) : null
  }
  return null
}
