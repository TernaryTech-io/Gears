// The Page Builder's state: the component types, the page being edited (a draft of
// .gears/pages/{name}.json, see PageDocument.cs), the selection, undo and redo, and the operations on
// the page's tree. The builder's parts (canvas, outline, inspector) share one through
// provide/inject. Grids are 12 columns of 8 px rows; a component moved or resized onto others
// pushes them down rather than overlapping.
import { computed, inject, reactive, ref, type InjectionKey, type Ref } from 'vue'
import type {
  ComponentCatalog, ComponentEventHandler, ComponentType, DataItem, GridLayout, JsonValue, ModuleDocument, PageComponent, PageDocument, PageParam, PageVariable,
  PageDataField, PageDataRelated, PropertyDefinition, SlotLayout
} from '../../api'
import { kindOf } from '../../api'
import { slotLayoutOf, slotsOf, type Slot } from './slots'
import { itemNameFor, labelOf } from './pageData'
import { inputFor, startingProps } from './formFields'
import { useColorMode } from '@ternarytech-io/gears-ui'
import { session } from '../../session'
import { asKind, evaluateText, hasExpression, namesIn, renameIn } from './expressions'
import { escapeHtml } from './html'
import { rowOf, type Row } from './rows'

/** The page's own canvas, as an owner of components. */
export const PAGE = 'page'
/** The names kept for expressions (PageRules.ReservedNames). */
export const reservedNames = new Set(['page', 'app', 'user', 'query', 'queries', 'utils', 'self', 'event', 'this', 'true', 'false', 'null'])
const namePattern = /^[A-Za-z_][A-Za-z0-9_]{0,63}$/

/** Where a component sits: the list it's in, its place in it, its owner (a component, or the page) and how that slot lays it out. */
export interface Location {
  component: PageComponent
  list: PageComponent[]
  index: number
  owner: PageComponent | null
  slot: string
  /** null for frames. */
  layout: SlotLayout | null
}

/** A drop target: a slot of a component (or the page's canvas) and the place in it. */
export interface DropTarget {
  owner: string
  slot: string
  layout: SlotLayout
  x: number
  y: number
  index: number
}

/** What's being dragged: a new component from the Components tab, a component being moved, or one being resized. */
export interface DragState {
  mode: 'none' | 'new' | 'move' | 'resize'
  /** For a new component: the ready-made version being dragged, if it's one. */
  preset: string
  /** Past the few pixels that tell a drag from a click. */
  active: boolean
  type: string
  id: string
  w: number
  h: number
  /** Where in the component it was grabbed, in columns and rows. */
  grabCol: number
  grabRow: number
  edge: 'e' | 'w' | 's' | 'se' | 'sw'
  start: GridLayout | null
  startX: number
  startY: number
  pointerX: number
  pointerY: number
  target: DropTarget | null
  /** The target grid's layouts as they'd be after the drop (the dragged one under GHOST when new). */
  preview: Record<string, GridLayout> | null
}

export const GHOST = '__ghost'

export function newDrag(): DragState {
  return {
    mode: 'none', preset: '', active: false, type: '', id: '', w: 0, h: 0, grabCol: 0, grabRow: 0, edge: 'se', start: null,
    startX: 0, startY: 0, pointerX: 0, pointerY: 0, target: null, preview: null
  }
}

const clone = <T>(value: T): T => JSON.parse(JSON.stringify(value))
const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b)

/** Event handlers with those after their actions (Then, If it fails), each before its own. */
export function flattenHandlers(list: ComponentEventHandler[] | undefined): ComponentEventHandler[] {
  return (list ?? []).flatMap(h => [h, ...flattenHandlers(h.onSuccess), ...flattenHandlers(h.onFailure)])
}

/** Handlers without those naming a component that's gone, at every depth. */
function prune(list: ComponentEventHandler[] | undefined, gone: Set<string>): ComponentEventHandler[] | undefined {
  return list?.filter(h => !h.target || !gone.has(h.target)).map(h => ({
    ...h, ...(h.onSuccess ? { onSuccess: prune(h.onSuccess, gone) } : {}), ...(h.onFailure ? { onFailure: prune(h.onFailure, gone) } : {})
  }))
}

/** Whose event handlers: the page's, a component's, or a data item's (by id). */
/** A data item a component reads: by a data property (`key`), or a Module component's data input (`input`). */
export interface ItemRead { key: string; name: string; id: string | null; input?: string }
/** A component reading a data item, and how. */
export interface ItemUser { component: PageComponent; key: string; input?: string }

export type HandlerOwner = { kind: 'page' } | { kind: 'component'; id: string } | { kind: 'item'; id: string }

/** A short random id for a component or handler. */
export function newId() {
  return Math.random().toString(36).slice(2, 10)
}

// ---- Grids ----

export function overlaps(a: GridLayout, b: GridLayout) {
  return a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h
}

/**
 * The layouts of a grid's components once `fixedId` is at `fixed`: the others keep their order
 * from the top, and each that would overlap one already placed moves down below it.
 */
export function settle(items: { id: string; layout: GridLayout }[], fixedId: string, fixed: GridLayout): Record<string, GridLayout> {
  const placed: GridLayout[] = [fixed]
  const result: Record<string, GridLayout> = { [fixedId]: fixed }
  const others = items.filter(i => i.id !== fixedId).sort((a, b) => a.layout.y - b.layout.y || a.layout.x - b.layout.x)
  for (const item of others) {
    const layout = { ...item.layout }
    for (let blocker = placed.find(p => overlaps(p, layout)); blocker; blocker = placed.find(p => overlaps(p, layout)))
      layout.y = blocker.y + blocker.h
    placed.push(layout)
    result[item.id] = layout
  }
  return result
}

/** The first free row below a grid's components. */
export function bottom(list: PageComponent[]) {
  return list.reduce((max, c) => Math.max(max, c.layout ? c.layout.y + c.layout.h : 0), 0)
}

// ---- Sizes ----

/** A Size property's value as CSS: a preset's size (from its hint), or the custom size itself. */
export function cssSize(property: PropertyDefinition | undefined, value: JsonValue | undefined): string | null {
  if (typeof value !== 'string') return null
  const option = property?.options?.find(o => o.value === value)
  if (option) return option.hint ?? (/^\d/.test(option.value) ? option.value : null)
  return /^\d+(\.\d+)?(px|%)$/.test(value) ? value : null
}

// ---- The builder ----

export type Builder = ReturnType<typeof createBuilder>
const key: InjectionKey<Builder> = Symbol('page-builder')

export function useBuilder(): Builder {
  const builder = inject(key)
  if (!builder) throw new Error('No Page Builder here.')
  return builder
}
export const builderKey = key

/** A Page Builder over `catalog`, editing a page; `canEdit` is false for Viewers and Editors. */
export function createBuilder(catalog: ComponentCatalog, canEdit: Ref<boolean>) {
  const types = new Map(catalog.types.map(t => [t.type, t]))
  const page = ref<PageDocument>({ name: '', props: {}, components: [], frames: [], events: [] })
  /** The selected component's id; null for the page itself. */
  const selected = ref<string | null>(null)
  const drag = reactive<DragState>(newDrag())
  const zoom = ref(1)
  /** The width the canvas shows the page at (Columns take their widths for it), and a density to preview it in (null: the theme's). */
  const device = ref<'desktop' | 'tablet' | 'phone'>('desktop')
  const previewDensity = ref<'compact' | 'comfortable' | 'spacious' | null>(null)
  /** The step shown on the canvas for each stepped container, by its id (the first when unset). */
  const editingStep = reactive<Record<string, string>>({})

  // ---- Undo and redo: whole-page snapshots. Changes to one value close together are one step. ----
  const undoStack = ref<string[]>([])
  const redoStack = ref<string[]>([])
  let lastKey: string | null = null
  let lastAt = 0

  /** Starts editing `next`: the selection and history start over. */
  function load(next: PageDocument) {
    next.props ??= {}
    next.components ??= []
    next.frames ??= []
    next.events ??= []
    next.data ??= []
    next.variables ??= []
    next.params ??= []
    page.value = next
    selected.value = null
    undoStack.value = []
    redoStack.value = []
    lastKey = null
  }

  /** Changes the page, as one undo step (or part of the last one, when `coalesce` names the same value within a second). */
  function change(mutate: (page: PageDocument) => void, coalesce?: string) {
    if (!canEdit.value) return
    const now = Date.now()
    const before = JSON.stringify(page.value)
    if (!(coalesce && coalesce === lastKey && now - lastAt < 1000)) {
      undoStack.value.push(before)
      if (undoStack.value.length > 200) undoStack.value.shift()
    }
    lastKey = coalesce ?? null
    lastAt = now
    mutate(page.value)
    redoStack.value = []
  }
  function undo() {
    const previous = undoStack.value.pop()
    if (previous === undefined) return
    redoStack.value.push(JSON.stringify(page.value))
    page.value = JSON.parse(previous)
    lastKey = null
    if (selected.value && !locate(selected.value)) selected.value = null
  }
  function redo() {
    const next = redoStack.value.pop()
    if (next === undefined) return
    undoStack.value.push(JSON.stringify(page.value))
    page.value = JSON.parse(next)
    lastKey = null
    if (selected.value && !locate(selected.value)) selected.value = null
  }

  // ---- The tree ----

  function slotLayout(owner: PageComponent | null, slot: string): SlotLayout {
    // The page's own (a stack, since page format 3).
    if (!owner) return types.get(PAGE)?.slots[0]?.layout ?? 'Stack'
    return slotLayoutOf(types.get(owner.type), key => prop(owner, key), slot) ?? 'Grid'
  }

  /** The slots a component has now (a stepped container's are its steps). */
  function slots(component: PageComponent): Slot[] {
    return slotsOf(types.get(component.type), key => prop(component, key))
  }

  /** The slot shown on the canvas: a stepped container's step being edited, or the only one. */
  function activeSlot(component: PageComponent): Slot | null {
    const all = slots(component)
    return all.find(s => s.name === editingStep[component.id]) ?? all[0] ?? null
  }

  /** Whether a stack lays its components out in a row (a container's Direction); panels stack in a column. */
  function isRow(owner: PageComponent | null) {
    return !!owner && prop(owner, 'direction') === 'row' && prop(owner, 'display') === 'stack'
  }

  /** Every component, depth first: the canvas's, then the frames and theirs. */
  function* all(): Generator<Location> {
    function* walk(list: PageComponent[], owner: PageComponent | null, slot: string, layout: SlotLayout | null): Generator<Location> {
      for (let index = 0; index < list.length; index++) {
        const component = list[index]!
        yield { component, list, index, owner, slot, layout }
        for (const [name, children] of Object.entries(component.slots ?? {}))
          yield* walk(children, component, name, slotLayout(component, name))
      }
    }
    yield* walk(page.value.components!, null, 'body', slotLayout(null, 'body'))
    yield* walk(page.value.frames!, null, 'frames', null)
  }

  function locate(id: string): Location | null {
    for (const location of all()) if (location.component.id === id) return location
    return null
  }

  /** A slot's list: the page's canvas, or a component's slot (made when it's first used). */
  function listOf(owner: string, slot: string): PageComponent[] {
    if (owner === PAGE) return page.value.components!
    const component = locate(owner)?.component
    if (!component) return []
    component.slots ??= {}
    return (component.slots[slot] ??= [])
  }

  /** Whether `id` is `ancestor` or inside it. */
  function within(id: string, ancestor: string) {
    for (let at = locate(id); at; at = at.owner ? locate(at.owner.id) : null)
      if (at.component.id === ancestor) return true
    return false
  }

  // Components and data items share one set of names.
  const names = () => new Set([...[...all()].map(l => l.component.name), ...[...allItems()].map(a => a.item.name),
    ...(page.value.variables ?? []).map(v => v.name)].map(n => n.toLowerCase()))
  function uniqueName(prefix: string, taken = names()) {
    for (let n = 1; ; n++) if (!taken.has(`${prefix}${n}`.toLowerCase())) return `${prefix}${n}`
  }

  /** Why `name` can't name `id`; null when it can. */
  function nameProblem(name: string, id: string | null): string | null {
    if (!namePattern.test(name)) return 'Start with a letter or _, then letters, digits or _ (at most 64).'
    if (reservedNames.has(name.toLowerCase())) return `${name} is kept for Gears.`
    if ([...all()].some(l => l.component.id !== id && l.component.name.toLowerCase() === name.toLowerCase())) return `There's already a component named ${name}.`
    if ((page.value.data ?? []).some(i => i.id !== id && i.name.toLowerCase() === name.toLowerCase())) return `There's already a data item named ${name}.`
    if ((page.value.variables ?? []).some(v => v.id !== id && v.name.toLowerCase() === name.toLowerCase())) return `There's already a variable named ${name}.`
    return null
  }

  // ---- Data items: the page's ----

  /** Every data item, with the list it's in. */
  function* allItems(): Generator<{ item: DataItem; list: DataItem[] }> {
    for (const item of page.value.data ?? []) yield { item, list: page.value.data! }
  }
  function locateItem(id: string) {
    for (const at of allItems()) if (at.item.id === id) return at
    return null
  }

  /** The data item named `name`. */
  const itemFor = (name: string): DataItem | null => (page.value.data ?? []).find(i => i.name === name) ?? null

  /**
   * What reads `component`'s data properties, by key: the item ids they find. A Module component's
   * data inputs (`input`: which) each read the page item they're mapped to.
   */
  function readsOf(component: PageComponent): ItemRead[] {
    const found: ItemRead[] = []
    for (const p of types.get(component.type)?.properties ?? []) {
      const v = component.props?.[p.key]
      if (!v || typeof v !== 'object' || Array.isArray(v)) continue
      if (p.kind === 'Data' && typeof v.item === 'string' && v.item)
        found.push({ key: p.key, name: v.item, id: itemFor(v.item)?.id ?? null })
      if (p.kind === 'ModuleDataInputs')
        for (const [input, name] of Object.entries(v))
          if (typeof name === 'string' && name) found.push({ key: p.key, input, name, id: itemFor(name)?.id ?? null })
    }
    return found
  }

  /** The components (and which of their data properties, or a Module component's data input) that read the data item `id`. */
  function usersOf(id: string): ItemUser[] {
    const found: ItemUser[] = []
    for (const { component } of all())
      for (const read of readsOf(component)) if (read.id === id) found.push({ component, key: read.key, ...(read.input ? { input: read.input } : {}) })
    return found
  }
  /** Points what reads an item at another name: a data property's item, or a data input's mapping. */
  function pointAt({ component, key, input }: ItemUser, name: string) {
    const v = component.props![key] as Record<string, JsonValue>
    if (input) v[input] = name
    else v.item = name
  }

  /** Settings an item no longer has are left out of the file. */
  function tidyItem(item: DataItem) {
    const optional = ['recordId', 'recordField', 'include', 'refreshSeconds', 'parent', 'relation'] as const
    for (const key of optional) if (item[key] === null || item[key] === undefined) delete item[key]
    if (!item.input) delete item.input
    if (!item.events?.length) delete item.events
  }

  /** An item's children, and theirs: what goes with it. */
  function descendantsOf(id: string): DataItem[] {
    const found: DataItem[] = []
    const walk = (parent: string) => {
      for (const child of page.value.data ?? []) if (child.parent === parent && !found.includes(child)) { found.push(child); walk(child.id) }
    }
    walk(id)
    return found
  }
  /** The components reading `id` or any item under it. */
  const readersUnder = (id: string): PageComponent[] =>
    [...new Set([id, ...descendantsOf(id).map(i => i.id)].flatMap(i => usersOf(i).map(u => u.component)))]

  /** Renames a data item inside a change: the components that read it, the handlers that call it and the expressions that read it follow. */
  function renameItemIn(item: DataItem, name: string) {
    const users = usersOf(item.id)
    const before = item.name
    item.name = name
    for (const user of users) pointAt(user, name)
    // Event handlers that call it follow, unless a component has the old name.
    if (![...all()].some(l => l.component.name === before)) {
      for (const h of allHandlers()) if (h.target === before) h.target = name
      // Expressions that read it, unless another data item keeps the name.
      if (![...allItems()].some(a => a.item.name === before)) renameExpressions(before, name)
    }
  }


  /** Deletes a data item and the child items under it; refused (returning who reads them) while a component reads one. */
  function removeItem(id: string): PageComponent[] {
    const at = locateItem(id)
    if (!at) return []
    const readers = readersUnder(id)
    if (readers.length) return readers
    const gone = new Set([id, ...descendantsOf(id).map(i => i.id)])
    change(p => { p.data = (p.data ?? []).filter(i => !gone.has(i.id)) })
    return []
  }

  /** A child item's name, from its parent's and the relation's: project and Tasks → projectTasks. */
  function childNameFor(parent: string, relation: PageDataRelated, taken: Set<string>): string {
    // A relation pointing back (Task.Project) is named after its model.
    const base = relation.name.includes('.') ? (relation.many ? itemNameFor(relation.target, new Set()) : relation.target) : relation.name
    const name = `${parent}${base[0]!.toUpperCase()}${base.slice(1)}`.replace(/[^A-Za-z0-9_]/g, '').slice(0, 64)
    for (let n = 1; ; n++) {
      const next = n === 1 ? name : `${name}${n}`
      if (!taken.has(next.toLowerCase())) return next
    }
  }

  /** The address value a new Record item reads: `id`, or `{model}Id` when `id` is taken. */
  function addressValueFor(model: string | null): string {
    const taken = new Set((page.value.params ?? []).map(p => p.name.toLowerCase()))
    if (!taken.has('id')) return 'id'
    const base = model ? `${model[0]!.toLowerCase()}${model.slice(1).replace(/[^A-Za-z0-9_]/g, '')}Id` : 'recordId'
    for (let n = 1; ; n++) if (!taken.has((n === 1 ? base : `${base}${n}`).toLowerCase())) return n === 1 ? base : `${base}${n}`
  }

  /**
   * Saves a data item from the setup modal, as one undo step: the item (new or changed, renamed with
   * what reads it), its related items (a Record item's child items: one per relation in `related`,
   * kept, made or removed with what's under them), and a new Record item's address value. When it
   * reads other data, the columns, filters and sort of the components reading it start over.
   */
  function saveItem(draft: DataItem, related: PageDataRelated[] | null, options: { addressValue?: string | null } = {}): DataItem | null {
    if (!canEdit.value) return null
    const at = locateItem(draft.id)
    const before = at ? clone(at.item) : null
    const rereads = !!before && ((before.source ?? null) !== (draft.source ?? null) || (before.model ?? null) !== (draft.model ?? null)
      || (before.query ?? null) !== (draft.query ?? null) || kindOf(before) !== kindOf(draft))
    const readers = rereads ? usersOf(draft.id) : []
    change(p => {
      const data = (p.data ??= [])
      const { name, ...rest } = clone(draft)
      let item: DataItem
      if (at) {
        item = at.item
        if (name !== item.name) renameItemIn(item, name)
        for (const key of Object.keys(item) as (keyof DataItem)[]) if (key !== 'id' && key !== 'name' && !(key in rest)) delete item[key]
        Object.assign(item, rest)
      } else {
        item = { ...rest, name }
        data.push(item)
      }
      tidyItem(item)
      // Other data: its readers' columns, filters and sort start over; a data input it no longer suits isn't given it.
      for (const { component, key, input } of readers) {
        if (input) {
          const module = moduleNamed(component.props?.module)?.data?.find(i => i.input && i.name === input)
          if (!module || module.model !== item.model || kindOf(module) !== kindOf(item)) delete (component.props![key] as Record<string, JsonValue>)[input]
          continue
        }
        const binding = component.props![key] as Record<string, JsonValue>
        delete binding.filters
        delete binding.sort
        if (Array.isArray(component.props!.columns) && component.props!.columns.length) component.props!.columns = []
      }
      // Its related items: only a Record item has them.
      if (related) {
        const wanted = kindOf(item) === 'record' ? related : []
        const gone = new Set<string>()
        for (const child of data.filter(i => i.parent === item.id))
          if (!wanted.some(r => r.name === child.relation) || child.source !== item.source) {
            gone.add(child.id)
            for (const under of descendantsOf(child.id)) gone.add(under.id)
          }
        p.data = data.filter(i => !gone.has(i.id))
        const taken = names()
        for (const relation of wanted)
          if (!p.data.some(i => i.parent === item.id && i.relation === relation.name)) {
            const childName = childNameFor(item.name, relation, taken)
            taken.add(childName.toLowerCase())
            const child: DataItem = { id: newId(), name: childName, kind: relation.many ? 'model' : 'record', source: item.source ?? null, model: relation.target, query: null, parent: item.id, relation: relation.name }
            p.data.push(child)
          }
      }
      // A new Record item opens the record its address names.
      if (options.addressValue) {
        const params = (p.params ??= [])
        if (!params.some(x => x.name === options.addressValue)) params.push({ name: options.addressValue, type: 'text', default: null })
      }
    })
    return locateItem(draft.id)?.item ?? null
  }

  // ---- Page variables and address values ----

  /** Every event handler on the page: the page's, the components', the data items'. */
  const allHandlers = (): ComponentEventHandler[] => flattenHandlers([
    ...(page.value.events ?? []), ...[...all()].flatMap(l => l.component.events ?? []), ...[...allItems()].flatMap(a => a.item.events ?? [])
  ])

  // ---- Event handlers ----

  /** The project's other pages (and this one, as saved), for Go to: their names and address values. */
  const otherPages = ref<PageDocument[]>([])

  /** An owner's event handlers: the page's, a component's or a data item's. */
  function handlersOf(owner: HandlerOwner): ComponentEventHandler[] {
    if (owner.kind === 'page') return page.value.events ?? []
    if (owner.kind === 'component') return locate(owner.id)?.component.events ?? []
    return locateItem(owner.id)?.item.events ?? []
  }
  /** Replaces an owner's event handlers (one undo step, or part of the last for the same `coalesce`). Empty lists are left out. */
  function setHandlers(owner: HandlerOwner, next: ComponentEventHandler[], coalesce?: string) {
    const tidy = (list: ComponentEventHandler[]): ComponentEventHandler[] => list.map(h => {
      const { onSuccess, onFailure, ...rest } = clone(h)
      const out: ComponentEventHandler = rest
      if (!out.disabled) delete out.disabled
      if (!out.when) delete out.when
      if (out.debounce === null || out.debounce === undefined) delete out.debounce
      if (onSuccess?.length) out.onSuccess = tidy(onSuccess)
      if (onFailure?.length) out.onFailure = tidy(onFailure)
      return out
    })
    const list = tidy(next)
    change(p => {
      if (owner.kind === 'page') p.events = list
      else if (owner.kind === 'component') { const c = locate(owner.id)?.component; if (c) c.events = list }
      else { const item = locateItem(owner.id)?.item; if (item) item.events = list }
    }, coalesce)
  }
  /** The data items an owner's handlers can name: the page's. */
  const itemsFor = (_owner: HandlerOwner): DataItem[] => page.value.data ?? []

  /** Adds a page variable (text, empty to start) and returns it. */
  function addVariable(input = false): PageVariable | null {
    if (!canEdit.value) return null
    const variable: PageVariable = { id: newId(), name: uniqueName(input ? 'input' : 'variable'), type: 'text', default: '', ...(input ? { input: true } : {}) }
    change(p => { (p.variables ??= []).push(variable) })
    return page.value.variables!.find(v => v.id === variable.id) ?? null
  }
  /** Changes a page variable; a new type starts its value over. */
  function setVariable(id: string, next: Partial<PageVariable>, coalesce?: string) {
    change(p => {
      const variable = p.variables?.find(v => v.id === id)
      if (!variable) return
      if (next.type && next.type !== variable.type) variable.default = { text: '', number: 0, boolean: false, list: [], object: {} }[next.type] ?? ''
      Object.assign(variable, clone(next as unknown as JsonValue))
    }, coalesce)
  }
  /** Renames a page variable; Set variable handlers follow. */
  function renameVariable(id: string, name: string) {
    const variable = page.value.variables?.find(v => v.id === id)
    if (!variable || nameProblem(name, id)) return
    const before = variable.name
    change(() => {
      variable.name = name
      for (const h of allHandlers()) if (h.action === 'setVariable' && h.target === before) h.target = name
      renameExpressions(before, name)
    })
  }

  /** Expressions that read `before` (in bindable properties, handlers' Only when and values) read `after` instead. */
  function renameExpressions(before: string, after: string) {
    const fix = (props: Record<string, JsonValue> | undefined) => {
      if (props) for (const [k, v] of Object.entries(props)) if (hasExpression(v)) props[k] = renameIn(v, before, after)
    }
    fix(page.value.props)
    for (const l of all()) {
      fix(l.component.props)
      // Its filters' expressions (a data property's, or a container's).
      for (const p of types.get(l.component.type)?.properties ?? []) {
        const v = l.component.props?.[p.key]
        const list = p.kind === 'Data' && v && typeof v === 'object' && !Array.isArray(v) ? v.filters : p.kind === 'ContainerFilters' ? v : null
        if (Array.isArray(list))
          for (const f of list) if (f && typeof f === 'object' && !Array.isArray(f) && hasExpression(f.expression)) f.expression = renameIn(f.expression as string, before, after)
      }
    }
    for (const h of allHandlers()) {
      if (h.when) h.when = renameIn(h.when, before, after)
      fix(h.params)
      const values = h.params?.values
      if (values && typeof values === 'object' && !Array.isArray(values)) fix(values)
    }
  }
  /** Deletes a page variable; refused (returning how many) while handlers set it. */
  function removeVariable(id: string): number {
    const variable = page.value.variables?.find(v => v.id === id)
    if (!variable) return 0
    const setters = allHandlers().filter(h => h.action === 'setVariable' && h.target === variable.name).length
    if (setters) return setters
    change(p => { p.variables = p.variables!.filter(v => v.id !== id) })
    return 0
  }
  /** Replaces the page's address values. */
  function setParams(next: PageParam[], coalesce?: string) {
    change(p => { p.params = clone(next) }, coalesce)
  }

  // ---- Properties ----

  function typeOf(component: PageComponent | null): ComponentType {
    return types.get(component ? component.type : PAGE)!
  }

  /** A property's value: the one set, or its default. */
  function prop(component: PageComponent | null, key: string): JsonValue | undefined {
    const props = component ? component.props : page.value.props
    const value = props?.[key]
    return value !== undefined && value !== null ? value : typeOf(component).properties.find(p => p.key === key)?.default ?? undefined
  }

  /**
   * The parts an event from part of a component names (its `source`: the list property, such as a
   * panel's footerButtons, a button group's buttons, a split button's menu items), by id and label.
   */
  function partsOf(component: PageComponent | null, list: string): { id: string; label: string }[] {
    const value = prop(component, list)
    return (Array.isArray(value) ? value : []).flatMap(p => p && typeof p === 'object' && !Array.isArray(p) && typeof p.id === 'string' && p.divider !== true
      ? [{ id: p.id, label: String(p.label || p.tooltip || p.icon || p.id) }] : [])
  }
  /** What a part is called: a footer button, a button, a menu item. */
  const partNoun = (list: string) => ({ footerButtons: 'Footer button', buttons: 'Button', items: 'Menu item', slides: 'Slide' } as Record<string, string>)[list] ?? 'Part'

  // ---- Expressions, as the canvas shows them ----

  const colorMode = useColorMode()
  const previewing = new Set<string>()
  /**
   * A property as the canvas shows it: an expression worked out with the page as it opens (inputs'
   * starting values, variables' starting values, address values' defaults, data items not loaded
   * yet). One that doesn't read, or reads itself, shows the property's default.
   */
  function shown(component: PageComponent | null, key: string): JsonValue | undefined {
    // An input with a Field and no label of its own is labelled after it (as the app does).
    if (key === 'label' && component?.props?.label === undefined && typeof component?.props?.field === 'string' && component.props.field)
      return labelOf(component.props.field)
    const raw = prop(component, key)
    const definition = typeOf(component).properties.find(p => p.key === key)
    if (!hasExpression(raw) || !definition?.bindable) return raw
    const id = `${component?.id ?? PAGE}.${key}.${rowOf(component)?.index ?? ''}`
    if (previewing.has(id)) return definition.default ?? undefined
    previewing.add(id)
    try {
      // HTML's values go in escaped.
      return asKind(definition.kind, evaluateText(raw, name => previewName(name, component), definition.kind === 'Html' ? escapeHtml : undefined)) as JsonValue
    } catch {
      return definition.kind === 'Html' ? raw : definition.default ?? undefined
    } finally {
      previewing.delete(id)
    }
  }
  // ---- List views ----
  /** The first rows each List view shows on the canvas, by its id (its PageListView loads them, under the design context). */
  const rowPreviews = reactive<Record<string, Record<string, unknown>[]>>({})
  /** The List view whose template a component is in (at any depth); the List view itself for its own handlers. */
  function listAround(id: string): PageComponent | null {
    for (let at = locate(id); at; at = at.owner ? locate(at.owner.id) : null)
      if (at.component.type === 'listView' || at.component.type === 'gridView') return at.component
    return null
  }

  /** What a name gives in the builder, where `from` is (for the data items it can read): the page as it opens. */
  function previewName(name: string, from: PageComponent | null): unknown {
    // A List view's row: the repetition's (a faded one), or its first row for the template.
    if (name === 'item' || name === 'index') {
      const row: Row | null = rowOf(from) ?? (from ? { item: rowPreviews[listAround(from.id)?.id ?? '']?.[0] ?? null, index: 0 } : null)
      return row ? (name === 'item' ? row.item : row.index) : null
    }
    if (name === 'user') return { name: session.user?.name ?? null, email: session.user?.email ?? null }
    if (name === 'app') return { environment: 'development', theme: colorMode.resolved.value }
    if (name === 'page') {
      return {
        params: Object.fromEntries((page.value.params ?? []).map(p => {
          const d = p.default ?? null
          return [p.name, d === null || d === '' ? null : p.type === 'number' ? Number(d) : p.type === 'boolean' ? d === 'true' : d]
        }))
      }
    }
    const variable = page.value.variables?.find(v => v.name === name)
    if (variable) return variable.default ?? null
    const item = (page.value.data ?? []).find(i => i.name === name)
    if (item) return kindOf(item) === 'record' ? { loading: false, error: null, record: null, found: false } : { loading: false, error: null, total: null }
    const component = [...all()].find(l => l.component.name.toLowerCase() === name.toLowerCase())?.component
    if (!component) return null
    const type = types.get(component.type)
    const state: Record<string, unknown> = {}
    for (const s of type?.state ?? []) {
      if (s.name === 'value' || s.name === 'hidden' || s.name === 'collapsed') state[s.name] = shown(component, s.name) ?? null
      else if (s.name === 'step' || s.name === 'tab') {
        const steps = prop(component, 'steps')
        const first = Array.isArray(steps) ? steps[0] : null
        state[s.name] = first && typeof first === 'object' && !Array.isArray(first) ? first.id ?? null : null
      } else state[s.name] = s.type === 'list' ? [] : null
    }
    return state
  }

  /**
   * Sets a property; a value equal to its default is left out of the file. A container switching
   * between grid and stack keeps its components in their order: a stack takes them top to bottom
   * (then left to right), a grid puts them one under another. Removing a step removes what's in it,
   * after asking.
   */
  function setProp(id: string | null, key: string, value: JsonValue | undefined) {
    const component = id ? locate(id)?.component ?? null : null
    if (id && !component) return
    const type = typeOf(component)
    if (component && type.slots.some(s => s.listProperty === key)) {
      // Steps are named by their id, tabs by their value.
      const kept = new Set(Array.isArray(value) ? value.map(v => (v && typeof v === 'object' && !Array.isArray(v) ? String(v.id ?? v.value) : '')) : [])
      const lost = Object.entries(component.slots ?? {}).filter(([name, list]) => !kept.has(name) && list.length)
      const what = key === 'tabs' ? 'tab' : key === 'columns' ? 'column' : key === 'slides' ? 'slide' : 'step'
      if (lost.length && !confirm(`Remove ${lost.length === 1 ? `a ${what}` : `${lost.length} ${what}s`} and the components in ${lost.length === 1 ? 'it' : 'them'}?`)) return
    }
    change(p => {
      const target = component ?? p
      target.props ??= {}
      const before = component ? slots(component) : []
      const fallback = type.properties.find(d => d.key === key)?.default
      if (value === undefined || value === null || same(value, fallback)) delete target.props[key]
      else target.props[key] = clone(value)
      if (!component) return
      const after = slots(component)
      // Slots that are gone (removed steps) go with what's in them.
      for (const name of Object.keys(component.slots ?? {}))
        if (!after.some(s => s.name === name)) delete component.slots![name]
      // Slots that changed between grid and stack.
      for (const slot of after) {
        const list = component.slots?.[slot.name]
        const was = before.find(b => b.name === slot.name)?.layout
        if (!list?.length || !was || was === slot.layout) continue
        if (slot.layout === 'Stack') {
          list.sort((a, b) => (a.layout?.y ?? 0) - (b.layout?.y ?? 0) || (a.layout?.x ?? 0) - (b.layout?.x ?? 0))
        } else {
          let y = 0
          for (const c of list) {
            const h = c.layout?.h || types.get(c.type)?.height || 5
            c.layout = { x: 0, y, w: c.layout?.w ?? 12, h }
            y += h
          }
        }
      }
    }, `${id ?? PAGE}.${key}`)
  }

  // ---- Changes to the tree ----

  /**
   * A new component of `type`, named after its type (or a ready-made version of it, `preset`, with
   * its properties set). Content gets its default size at `at`.
   */
  function make(type: ComponentType, at?: Partial<GridLayout>, preset?: string): PageComponent {
    const ready = preset ? catalog.presets.find(p => p.id === preset && p.type === type.type) : undefined
    const component: PageComponent = { id: newId(), type: type.type, name: uniqueName(ready?.namePrefix ?? type.namePrefix) }
    if (ready) component.props = clone(ready.props)
    if (type.placement === 'Content') component.layout = { x: 0, y: 0, w: type.width, h: type.height, ...at }
    if (type.type === 'splitPanel' && splitSides().has('right')) component.props = { position: 'left' }
    return component
  }

  /** The sides that have a split panel. */
  function splitSides() {
    return new Set(page.value.frames!.filter(f => f.type === 'splitPanel').map(f => String(prop(f, 'position'))))
  }

  /** Whether a component of `type` can be added: a page has at most two split panels, one on each side. */
  function canAdd(type: ComponentType) {
    return canEdit.value && type.placement !== 'Page' && (type.type !== 'splitPanel' || splitSides().size < 2)
  }

  /** Adds a component (or a ready-made version of one): a frame to the page, anything else into the selected container or panel, or at the bottom of the canvas. */
  function add(typeName: string, preset?: string) {
    const type = types.get(typeName)
    if (!type || !canAdd(type)) return
    if (type.placement === 'Frame') {
      const component = make(type)
      change(p => { p.frames!.push(component) })
      selected.value = component.id
      return
    }
    // Into the selected container or panel, or the one holding the selection (a stepped
    // container's step being edited).
    let owner = PAGE, slot = 'body'
    for (let at = selected.value ? locate(selected.value) : null; at; at = at.owner ? locate(at.owner.id) : null) {
      const active = activeSlot(at.component)
      if (active) {
        owner = at.component.id
        slot = active.name
        break
      }
    }
    const component = make(type, undefined, preset)
    drop(component, { owner, slot, layout: slotLayout(owner === PAGE ? null : locate(owner)!.component, slot), x: 0, y: bottom(listOf(owner, slot)), index: listOf(owner, slot).length })
    selected.value = component.id
  }

  /**
   * Puts `component` (new, or moved: it's taken from where it was) at `target`, pushing the
   * components below it down on a grid. In a stack, components keep only their height.
   */
  function drop(component: PageComponent, target: DropTarget, w = component.layout?.w ?? 12, h = component.layout?.h) {
    change(() => {
      const from = locate(component.id)
      if (from) from.list.splice(from.index, 1)
      const list = listOf(target.owner, target.slot)
      const height = h ?? types.get(component.type)?.height ?? 5
      if (target.layout === 'Grid') {
        const layout = { x: Math.max(0, Math.min(12 - w, target.x)), y: Math.max(0, target.y), w: Math.min(12, w), h: height }
        component.layout = layout
        list.push(component)
        const settled = settle(list.map(c => ({ id: c.id, layout: c.layout! })), component.id, layout)
        for (const c of list) c.layout = settled[c.id]!
      } else {
        // A row keeps the component's width; a column (and a panel) gives it the whole width.
        const owner = target.owner === PAGE ? null : locate(target.owner)?.component ?? null
        const width = isRow(owner) ? Math.min(12, component.layout?.w ?? types.get(component.type)?.width ?? 4) : 12
        component.layout = { x: 0, y: 0, w: width, h: height }
        list.splice(Math.min(target.index, list.length), 0, component)
      }
    })
  }

  /**
   * Fills a form with an input for each of its model's fields that no input edits yet (not Id, nor
   * a key that isn't a relation's), one under another, each labelled after its field. How many it added.
   */
  function generateFormFields(formId: string, fields: PageDataField[]): number {
    let added = 0
    change(() => {
      const form = locate(formId)?.component
      if (!form) return
      const used = new Set<string>()
      const walk = (list: PageComponent[] | undefined) => list?.forEach(c => {
        if (typeof c.props?.field === 'string') used.add(c.props.field)
        Object.values(c.slots ?? {}).forEach(walk)
      })
      walk(form.slots?.body)
      const list = listOf(formId, 'body')
      let y = bottom(list)
      for (const field of fields) {
        const type = field.name === 'Id' || used.has(field.name) ? null : types.get(inputFor(field) ?? '')
        if (!type) continue
        const input = make(type, { x: 0, y, w: 12 })
        // Named after its field: nameInput, supplierInput (then supplierInput2).
        const base = `${field.name[0]!.toLowerCase()}${field.name.slice(1).replace(/(.)Id$/, '$1')}Input`
        const taken = names()
        input.name = nameProblem(base, input.id) || taken.has(base.toLowerCase()) ? uniqueName(base, taken) : base
        input.props = { field: field.name, label: labelOf(field.name, field.type), ...startingProps(field, type.type) }
        list.push(input)
        y += type.height
        added++
      }
    })
    return added
  }

  /** Resizes (or moves within its grid) a component, pushing the others down. */
  function place(id: string, layout: GridLayout) {
    change(() => {
      const at = locate(id)
      if (!at) return
      const settled = settle(at.list.map(c => ({ id: c.id, layout: c.layout! })), id, layout)
      for (const c of at.list) c.layout = settled[c.id]!
    })
  }

  /** Deletes a component and what's in it; event handlers that named them go too. */
  // ---- Modules ----
  /** What's being built: a page, or (the Module Builder) a module as a page. */
  // What's built: a page, a module (modules.ts) or the Application's footer (components only).
  const kind = ref<'page' | 'module' | 'footer'>('page')
  /** The project's modules, for the Modules tab, the Module component's choice and its preview. */
  const modules = ref<ModuleDocument[]>([])
  const moduleNamed = (name: unknown) => modules.value.find(m => m.name.toLowerCase() === String(name ?? '').toLowerCase()) ?? null

  /** Whether a page item can be given to a module's data input: of its kind, model and source. */
  const suits = (item: DataItem, input: DataItem) =>
    kindOf(item) === kindOf(input) && item.model === input.model && (item.source ?? null) === (input.source ?? null)
  /** The page's items a module's data input can be given. */
  const itemsGivable = (input: DataItem) => (page.value.data ?? []).filter(i => !i.input && suits(i, input))
  /**
   * Gives a placed module's data inputs the page's items, inside a change: each the page's one item
   * that suits it; with none, a new one (a Record item reading the record an address value names, or
   * a Model item); with several, none (the builder chooses).
   */
  function giveInputs(p: PageDocument, component: PageComponent, module: ModuleDocument) {
    const given: Record<string, JsonValue> = {}
    for (const input of (module.data ?? []).filter(i => i.input)) {
      const choices = itemsGivable(input)
      const same = choices.find(i => i.name === input.name)
      if (same) given[input.name] = same.name
      else if (choices.length === 1) given[input.name] = choices[0]!.name
      else if (!choices.length && input.model) given[input.name] = makeItemFor(p, input)
    }
    if (Object.keys(given).length) component.props = { ...component.props, dataInputs: given }
  }
  /** A new page item for a data input, inside a change: a Record item reading the record a new address value names, or a Model item. Its name. */
  function makeItemFor(p: PageDocument, input: DataItem): string {
    const name = itemNameFor(input.model, names(), kindOf(input))
    const address = kindOf(input) === 'record' ? addressValueFor(input.model) : null
    ;(p.data ??= []).push({
      id: newId(), name, kind: kindOf(input), source: input.source ?? null, model: input.model, query: null,
      ...(address ? { recordId: `{{ page.params.${address} }}` } : {})
    })
    if (address) (p.params ??= []).push({ name: address, type: 'text', default: null })
    return name
  }
  /** Gives a Module component's data input a page item (`item`), a new one (`'new'`), or none (null). */
  function setDataInput(id: string, input: DataItem, item: string | null | 'new') {
    const at = locate(id)
    if (!at) return
    change(p => {
      const given = { ...(at.component.props?.dataInputs as Record<string, JsonValue> | undefined) }
      if (item === null) delete given[input.name]
      else given[input.name] = item === 'new' ? makeItemFor(p, input) : item
      at.component.props = { ...at.component.props, dataInputs: given }
    })
  }
  /** Shows `module` in a Module component: it takes the module's size, and its data inputs are given page items afresh. */
  function setModule(id: string, module: ModuleDocument | null) {
    const at = locate(id)
    if (!at) return
    change(p => {
      const { dataInputs: _given, ...rest } = at.component.props ?? {}
      at.component.props = module ? { ...rest, module: module.name } : (({ module: _module, ...others }) => others)(rest)
      if (!module) return
      if (at.component.layout) at.component.layout = { ...at.component.layout, w: module.width, h: module.height }
      giveInputs(p, at.component, module)
    })
  }

  /** The names a component and what's in it read: in expressions, handlers' targets, and data bindings. */
  function namesUsedIn(component: PageComponent): Set<string> {
    const found = new Set<string>()
    const walk = (v: unknown) => {
      if (typeof v === 'string') {
        if (hasExpression(v)) try { namesIn(v).forEach(n => found.add(n)) } catch { /* left out */ }
      } else if (Array.isArray(v)) v.forEach(walk)
      else if (v && typeof v === 'object') {
        const o = v as Record<string, unknown>
        if (typeof o.item === 'string') found.add(o.item)
        if (typeof o.target === 'string') found.add(o.target)
        if (typeof o.component === 'string') found.add(o.component)
        Object.values(o).forEach(walk)
      }
    }
    walk(component)
    return found
  }

  /**
   * A container's contents as a module: its components (as they're laid out in it), the page's data
   * items they read (and the items those are under), the page's variables they read or set, and its
   * size. A Record or Model item that isn't a child becomes a data input, which the page gives the
   * same item when the module takes the container's place.
   */
  function moduleFrom(id: string, name: string): ModuleDocument | null {
    const at = locate(id)
    if (!at) return null
    const container = at.component
    const used = namesUsedIn(container)
    return {
      name, description: null, width: container.layout?.w ?? 12, height: container.layout?.h ?? 30,
      components: clone(container.slots?.body ?? []),
      data: itemsForModule(used),
      variables: clone((page.value.variables ?? []).filter(v => used.has(v.name)))
    }
  }
  /** The page's items that names in `used` read, and those they're under: a Record or Model item at the top is an input. */
  function itemsForModule(used: Set<string>): DataItem[] {
    const all = page.value.data ?? []
    const wanted = new Set(all.filter(i => used.has(i.name)))
    for (const item of [...wanted])
      for (let up = all.find(i => i.id === item.parent); up && !wanted.has(up); up = all.find(i => i.id === up!.parent)) wanted.add(up)
    return clone(all.filter(i => wanted.has(i))).map(item => {
      if (item.parent || kindOf(item) === 'query') return item
      const { recordId: _id, recordField: _field, include: _include, refreshSeconds: _refresh, events: _events, ...input } = item
      return { ...input, input: true }
    })
  }
  /** Puts a Module component showing `module` where a container was, in its place. */
  function placeModule(id: string, module: ModuleDocument) {
    const at = locate(id)
    if (!at) return
    const base = `${module.name.replace(/[^A-Za-z0-9]+(.)?/g, (_, c: string | undefined) => (c ?? '').toUpperCase()).replace(/^./, c => c.toLowerCase())}`
    const component: PageComponent = {
      id: newId(), type: 'module', name: uniqueName(/^[A-Za-z_]/.test(base) ? base : `module${base}`),
      ...(at.component.layout ? { layout: { ...at.component.layout } } : {}), props: { module: module.name }
    }
    change(p => {
      at.list.splice(at.index, 1, component)
      giveInputs(p, component, module)
    })
    selected.value = component.id
  }
  /** The rows a container's header takes, above its body. */
  const containerHeaderRows = 7
  /**
   * Adds a Module component showing `module`, into the selected container or panel, or at the
   * bottom of the canvas. On the canvas it takes the module's size. In a container, panel or modal
   * it fills it: every column, and the container's body below it (a container too short for the
   * module grows to hold it); a panel or modal, which has no height of its own, gives it the
   * module's. It can be resized after.
   */
  function addModule(module: ModuleDocument) {
    const type = types.get('module')
    if (!type || !canEdit.value) return
    add('module')
    const id = selected.value
    const at = id ? locate(id) : null
    if (!at || at.component.type !== 'module') return
    change(p => {
      at.component.props = { module: module.name }
      giveInputs(p, at.component, module)
      const layout = at.component.layout
      if (!layout) return
      const owner = at.owner
      if (!owner) {
        at.component.layout = { ...layout, w: module.width, h: module.height }
        return
      }
      let h = module.height
      const box = owner.layout
      if (box && at.layout === 'Grid') {
        const header = prop(owner, 'showHeader') === false ? 0 : containerHeaderRows
        h = Math.max(module.height, box.h - header - layout.y)
        if (layout.y + h + header > box.h) {
          // Grown, it pushes what's below it down, as resizing it would.
          const grown = { ...box, h: layout.y + h + header }
          const outer = locate(owner.id)
          if (outer?.layout === 'Grid' && outer.list.every(c => c.layout)) {
            const settled = settle(outer.list.map(c => ({ id: c.id, layout: c.layout! })), owner.id, grown)
            for (const c of outer.list) c.layout = settled[c.id]!
          } else owner.layout = grown
        }
      }
      at.component.layout = { ...layout, x: 0, w: catalog.columns, h }
    })
  }
  /**
   * Replaces a Module component with a container holding a copy of its module: its components and
   * data items (new ids), and its variables and inputs as the page's (an input with the value it's
   * given, when that's fixed). A data input given a page item becomes that item: what reads the input
   * reads it, and the items under the input are under it; one given none is the page's own. Refused
   * (with why) when one of their names is taken on the page.
   */
  function detachModule(id: string): string | null {
    const at = locate(id)
    const module = at ? moduleNamed(at.component.props?.module) : null
    if (!at || !module) return 'Its module isn\'t here.'
    const taken = names()
    taken.delete(at.component.name.toLowerCase())
    const inside: string[] = []
    const collect = (list: PageComponent[]) => list.forEach(c => { inside.push(c.name); Object.values(c.slots ?? {}).forEach(collect) })
    collect(module.components)
    // Its data inputs, and the page items they're given.
    const mapped = (at.component.props?.dataInputs ?? {}) as Record<string, JsonValue>
    const inputs = new Map<string, DataItem>()
    for (const input of (module.data ?? []).filter(i => i.input)) {
      const named = mapped[input.name]
      const item = typeof named === 'string' ? itemFor(named) : null
      if (item && !item.input && suits(item, input)) inputs.set(input.name, item)
    }
    const items = (module.data ?? []).filter(i => inputs.get(i.name)?.name !== i.name)
    const clash = [...inside, ...items.map(i => i.name), ...(module.variables ?? []).map(v => v.name)].find(n => taken.has(n.toLowerCase()))
    if (clash) return `${clash} is already a name on the page. Rename it there (or in the module) first.`
    const renew = (c: PageComponent): PageComponent => ({
      ...c, id: newId(), ...(c.slots ? { slots: Object.fromEntries(Object.entries(c.slots).map(([k, l]) => [k, l.map(renew)])) } : {})
    })
    const given = (at.component.props?.inputs ?? {}) as Record<string, JsonValue>
    const container: PageComponent = {
      id: newId(), type: 'container', name: uniqueName('container'), ...(at.component.layout ? { layout: { ...at.component.layout } } : {}),
      props: { title: module.name }, slots: { body: clone(module.components).map(renew) }
    }
    change(p => {
      at.list.splice(at.index, 1, container)
      // The module's data items join the page's; a data input given a page item is that item.
      const ids = new Map<string, string>()
      const copies: DataItem[] = []
      const renamed: DataItem[] = []
      for (const item of clone(module.data ?? [])) {
        const to = item.input ? inputs.get(item.name) : undefined
        const { input: _input, ...rest } = item
        const copy = { ...rest, id: newId() }
        ids.set(item.id, to?.id ?? copy.id)
        if (!to) copies.push(copy)
        else if (to.name !== item.name) renamed.push(copy)
      }
      for (const copy of [...copies, ...renamed]) if (copy.parent) copy.parent = ids.get(copy.parent) ?? copy.parent
      const data = (p.data ??= [])
      data.push(...copies)
      // What reads an input reads the page's item: renamed as the input, then the input's let go.
      for (const copy of renamed) {
        data.push(copy)
        renameItemIn(copy, inputs.get(copy.name)!.name)
        data.splice(data.indexOf(copy), 1)
      }
      for (const v of clone(module.variables ?? [])) {
        const value = given[v.name]
        const fixed = v.input && value !== undefined && value !== null && value !== '' && !hasExpression(value)
        ;(p.variables ??= []).push({ id: newId(), name: v.name, type: v.type, default: fixed ? value : v.default })
      }
    })
    selected.value = container.id
    return null
  }

  function remove(id: string) {
    const at = locate(id)
    if (!at) return
    const gone = new Set<string>()
    const collect = (c: PageComponent) => { gone.add(c.name); Object.values(c.slots ?? {}).flat().forEach(collect) }
    collect(at.component)
    change(() => {
      at.list.splice(at.index, 1)
      for (const l of all()) l.component.events = prune(l.component.events, gone)
      page.value.events = prune(page.value.events, gone)
      for (const { item } of allItems()) item.events = prune(item.events, gone)
    })
    if (selected.value && !locate(selected.value)) selected.value = at.owner?.id ?? null
  }

  /** Copies a component and what's in it, with new ids and names, below it (or after it). */
  function duplicate(id: string) {
    const at = locate(id)
    if (!at || !canEdit.value) return
    if (at.component.type === 'splitPanel' && splitSides().size >= 2) return
    const taken = names()
    const copy = clone(at.component)
    const rename = (c: PageComponent) => {
      c.id = newId()
      c.name = uniqueName(types.get(c.type)?.namePrefix ?? c.type, taken)
      taken.add(c.name.toLowerCase())
      c.events = []
      Object.values(c.slots ?? {}).flat().forEach(rename)
    }
    rename(copy)
    if (copy.type === 'splitPanel') copy.props = { ...copy.props, position: splitSides().has('left') ? 'right' : 'left' }
    if (at.layout === null) change(() => { at.list.splice(at.index + 1, 0, copy) })
    else {
      const owner = at.owner?.id ?? PAGE
      drop(copy, { owner, slot: at.slot, layout: at.layout, x: copy.layout?.x ?? 0, y: (at.component.layout?.y ?? 0) + (at.component.layout?.h ?? 0), index: at.index + 1 })
    }
    selected.value = copy.id
  }

  /** Renames a component; event handlers that named it follow. */
  function rename(id: string, name: string) {
    const at = locate(id)
    if (!at || nameProblem(name, id)) return
    const before = at.component.name
    change(() => {
      at.component.name = name
      for (const h of allHandlers()) if (h.target === before && h.action !== 'setVariable') h.target = name
      renameExpressions(before, name)
      // Components' and containers' filters that take its value, or read it in an expression.
      for (const { component } of all())
        for (const p of types.get(component.type)?.properties ?? []) {
          const v = component.props?.[p.key]
          const list = p.kind === 'Data' && v && typeof v === 'object' && !Array.isArray(v) ? v.filters : p.kind === 'ContainerFilters' ? v : null
          if (!Array.isArray(list)) continue
          for (const f of list) {
            if (!f || typeof f !== 'object' || Array.isArray(f)) continue
            if (f.component === before) f.component = name
          }
        }
    })
  }

  // ---- Frames shown on the canvas ----

  /** The side or modal panel the selection is in (or is), which the canvas shows open. */
  const openPanel = computed(() => {
    for (let at = selected.value ? locate(selected.value) : null; at; at = at.owner ? locate(at.owner.id) : null)
      if (at.layout === null) return ['sidePanel', 'modalPanel'].includes(at.component.type) ? at.component : null
    return null
  })

  /** Whether the selection is `frame` or inside it. */
  function selectionIn(frame: PageComponent) {
    return !!selected.value && within(selected.value, frame.id)
  }

  function select(id: string | null) {
    selected.value = id
  }

  return {
    catalog, types, page, selected, drag, zoom, device, previewDensity, canEdit, editingStep, slots, activeSlot, isRow, rowPreviews, listAround, generateFormFields,
    undoStack, redoStack, load, change, undo, redo,
    all, locate, listOf, within, slotLayout, uniqueName, nameProblem, names,
    usersOf, saveItem, removeItem, locateItem, descendantsOf, readersUnder, childNameFor, addressValueFor,
    addVariable, setVariable, renameVariable, removeVariable, setParams,
    otherPages, handlersOf, setHandlers, itemsFor, kind, modules, moduleNamed, moduleFrom, placeModule, addModule, detachModule,
    suits, itemsGivable, setDataInput, setModule,
    typeOf, prop, shown, previewName, partsOf, partNoun, setProp, make, canAdd, add, drop, place, remove, duplicate, rename,
    openPanel, selectionIn, select
  }
}
