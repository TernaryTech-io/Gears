// The Page Builder's state: the component types, the page being edited (a draft of
// .gears/pages/{name}.json, see PageDocument.cs), the selection, undo and redo, and the operations on
// the page's tree. The builder's parts (canvas, outline, inspector) share one through
// provide/inject. Grids are 12 columns of 8 px rows; a component moved or resized onto others
// pushes them down rather than overlapping.
import { computed, inject, reactive, ref, type InjectionKey, type Ref } from 'vue'
import type {
  ComponentCatalog, ComponentType, GridLayout, JsonValue, PageComponent, PageDocument, PropertyDefinition, SlotLayout
} from '../../api'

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
    mode: 'none', active: false, type: '', id: '', w: 0, h: 0, grabCol: 0, grabRow: 0, edge: 'se', start: null,
    startX: 0, startY: 0, pointerX: 0, pointerY: 0, target: null, preview: null
  }
}

const clone = <T>(value: T): T => JSON.parse(JSON.stringify(value))
const same = (a: unknown, b: unknown) => JSON.stringify(a) === JSON.stringify(b)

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
    if (!owner) return 'Grid'
    return types.get(owner.type)?.slots.find(s => s.name === slot)?.layout ?? 'Grid'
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
    yield* walk(page.value.components!, null, 'body', 'Grid')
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

  const names = () => new Set([...all()].map(l => l.component.name.toLowerCase()))
  function uniqueName(prefix: string, taken = names()) {
    for (let n = 1; ; n++) if (!taken.has(`${prefix}${n}`.toLowerCase())) return `${prefix}${n}`
  }

  /** Why `name` can't name `id`; null when it can. */
  function nameProblem(name: string, id: string | null): string | null {
    if (!namePattern.test(name)) return 'Start with a letter or _, then letters, digits or _ (at most 64).'
    if (reservedNames.has(name.toLowerCase())) return `${name} is kept for Gears.`
    if ([...all()].some(l => l.component.id !== id && l.component.name.toLowerCase() === name.toLowerCase())) return `There's already a component named ${name}.`
    return null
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

  /** Sets a property; a value equal to its default is left out of the file. */
  function setProp(id: string | null, key: string, value: JsonValue | undefined) {
    change(p => {
      const component = id ? locate(id)?.component ?? null : null
      if (id && !component) return
      const target = component ?? p
      target.props ??= {}
      const fallback = typeOf(component).properties.find(d => d.key === key)?.default
      if (value === undefined || value === null || same(value, fallback)) delete target.props[key]
      else target.props[key] = clone(value)
    }, `${id ?? PAGE}.${key}`)
  }

  // ---- Changes to the tree ----

  /** A new component of `type`, named after its type. Content gets its default size at `at`. */
  function make(type: ComponentType, at?: Partial<GridLayout>): PageComponent {
    const component: PageComponent = { id: newId(), type: type.type, name: uniqueName(type.namePrefix) }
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

  /** Adds a component: a frame to the page, anything else into the selected container or panel, or at the bottom of the canvas. */
  function add(typeName: string) {
    const type = types.get(typeName)
    if (!type || !canAdd(type)) return
    if (type.placement === 'Frame') {
      const component = make(type)
      change(p => { p.frames!.push(component) })
      selected.value = component.id
      return
    }
    // Into the selected container or panel, or the one holding the selection.
    let owner = PAGE, slot = 'body'
    for (let at = selected.value ? locate(selected.value) : null; at; at = at.owner ? locate(at.owner.id) : null) {
      const slots = typeOf(at.component).slots
      if (slots.length) {
        owner = at.component.id
        slot = slots[0]!.name
        break
      }
    }
    const component = make(type)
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
        component.layout = { x: 0, y: 0, w: 12, h: height }
        list.splice(Math.min(target.index, list.length), 0, component)
      }
    })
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
  function remove(id: string) {
    const at = locate(id)
    if (!at) return
    const gone = new Set<string>()
    const collect = (c: PageComponent) => { gone.add(c.name); Object.values(c.slots ?? {}).flat().forEach(collect) }
    collect(at.component)
    change(() => {
      at.list.splice(at.index, 1)
      for (const l of all()) l.component.events = l.component.events?.filter(h => !h.target || !gone.has(h.target))
      page.value.events = page.value.events?.filter(h => !h.target || !gone.has(h.target))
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
      for (const l of all()) for (const h of l.component.events ?? []) if (h.target === before) h.target = name
      for (const h of page.value.events ?? []) if (h.target === before) h.target = name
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
    catalog, types, page, selected, drag, zoom, canEdit,
    undoStack, redoStack, load, change, undo, redo,
    all, locate, listOf, within, slotLayout, uniqueName, nameProblem,
    typeOf, prop, setProp, make, canAdd, add, drop, place, remove, duplicate, rename,
    openPanel, selectionIn, select
  }
}
