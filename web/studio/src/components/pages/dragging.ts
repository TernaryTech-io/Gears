// Dragging in the Page Builder, with pointer events: a component from the Components tab onto a
// grid or into a panel, a component to another place (or into a container), and a component's
// edges to resize it. While dragging, the target grid shows where it would land and the
// components it would push down. Grids and stacks mark themselves with data-surface-* attributes;
// components with data-component-id.
import { GHOST, PAGE, newDrag, settle, type Builder, type DropTarget } from './builder'
import type { GridLayout, PageComponent, SlotLayout } from '../../api'

const threshold = 4

export function useDragging(builder: Builder) {
  const { drag } = builder

  /** A slot's components, without making the slot. */
  function peek(owner: string, slot: string): PageComponent[] {
    if (owner === PAGE) return builder.page.value.components!
    return builder.locate(owner)?.component.slots?.[slot] ?? []
  }

  /** The innermost surface under the pointer that the dragged component isn't in (or is). */
  function surfaceAt(x: number, y: number): HTMLElement | null {
    for (const element of document.elementsFromPoint(x, y)) {
      if (!(element instanceof HTMLElement) || !element.dataset.surfaceOwner) continue
      if (drag.mode === 'move' && element.closest(`[data-component-id="${drag.id}"]`)) continue
      return element
    }
    return null
  }

  /** A grid surface's place and column width on screen (the canvas may be zoomed). */
  function metrics(surface: HTMLElement) {
    const rect = surface.getBoundingClientRect()
    const scale = surface.offsetWidth ? rect.width / surface.offsetWidth : 1
    return { rect, scale, column: rect.width / builder.catalog.columns }
  }

  /**
   * The row of a grid surface at a point on screen, with how far into it (2.5: halfway down the
   * third). Rows are the density's (--page-row) but grow with what's in them, so it goes by the
   * rows as drawn; past the last, by rows of the smallest (an empty row's) size.
   */
  function rowAt(surface: HTMLElement, clientY: number) {
    const { rect, scale } = metrics(surface)
    const tracks = getComputedStyle(surface).gridTemplateRows.split(' ').map(parseFloat).filter(n => Number.isFinite(n) && n > 0)
    const base = tracks.length ? Math.min(...tracks) : builder.catalog.rowHeight
    let y = (clientY - rect.top) / scale
    if (y < 0) return y / base
    for (let i = 0; i < tracks.length; i++) {
      if (y < tracks[i]!) return i + y / tracks[i]!
      y -= tracks[i]!
    }
    return tracks.length + y / base
  }

  function targetAt(x: number, y: number): DropTarget | null {
    const surface = surfaceAt(x, y)
    if (!surface) return null
    const owner = surface.dataset.surfaceOwner!
    const slot = surface.dataset.surfaceSlot!
    const layout = surface.dataset.surfaceLayout as SlotLayout
    if (layout === 'Grid') {
      // The surface is the grid's box; the rows are the grid's.
      const grid = surface.querySelector<HTMLElement>(':scope > .grid-surface') ?? surface
      const { rect, column } = metrics(grid)
      const w = Math.min(builder.catalog.columns, drag.w)
      let row = Math.max(0, Math.round(rowAt(grid, y) - drag.grabRow))
      // In a container that fits its content, below its components is just after them.
      if (surface.dataset.surfaceFit === 'true') {
        const id = drag.mode === 'new' ? GHOST : drag.id
        const bottom = peek(owner, slot).filter(c => c.id !== id && c.layout).reduce((max, c) => Math.max(max, c.layout!.y + c.layout!.h), 0)
        row = Math.min(row, bottom)
      }
      return {
        owner, slot, layout, index: 0,
        x: Math.max(0, Math.min(builder.catalog.columns - w, Math.round((x - rect.left) / column - drag.grabCol))),
        y: row
      }
    }
    // A stack: before the first component whose middle is past the pointer (to its right in a row,
    // below it in a column; a row that wraps goes line by line).
    const row = surface.dataset.surfaceDirection === 'row'
    const items = [...surface.querySelectorAll<HTMLElement>(':scope > [data-component-id]')].filter(e => e.dataset.componentId !== drag.id)
    const index = items.findIndex(e => {
      const r = e.getBoundingClientRect()
      return row ? (y < r.top ? true : y <= r.bottom && x < r.left + r.width / 2) : y < r.top + r.height / 2
    })
    return { owner, slot, layout, x: 0, y: 0, index: index < 0 ? items.length : index }
  }

  /** Where the target grid's components would be after the drop. */
  function previewFor(target: DropTarget | null): Record<string, GridLayout> | null {
    if (!target || target.layout !== 'Grid') return null
    const id = drag.mode === 'new' ? GHOST : drag.id
    const layout = { x: target.x, y: target.y, w: Math.min(builder.catalog.columns, drag.w), h: drag.h }
    const items = peek(target.owner, target.slot).filter(c => c.id !== id && c.layout).map(c => ({ id: c.id, layout: c.layout! }))
    return settle(items, id, layout)
  }

  function follow(event: PointerEvent) {
    drag.pointerX = event.clientX
    drag.pointerY = event.clientY
    if (!drag.active) {
      if (Math.hypot(event.clientX - drag.startX, event.clientY - drag.startY) < threshold) return
      drag.active = true
      document.body.classList.add('t-page-dragging')
    }
    if (drag.mode === 'resize') return resizeTo(event)
    drag.target = targetAt(event.clientX, event.clientY)
    drag.preview = previewFor(drag.target)
  }

  function finish(commit: boolean) {
    window.removeEventListener('pointermove', follow)
    window.removeEventListener('pointerup', up)
    window.removeEventListener('keydown', escape, true)
    document.body.classList.remove('t-page-dragging')
    const done = { ...drag, preview: drag.preview, target: drag.target }
    Object.assign(drag, newDrag())
    if (!commit || !done.active) return done
    if (done.mode === 'resize' && done.preview) builder.place(done.id, done.preview[done.id]!)
    else if (done.mode === 'new') {
      const type = builder.types.get(done.type)
      if (!type) return done
      // Frames belong to the page, wherever they're dropped on the canvas.
      if (type.placement === 'Frame') builder.add(type.type)
      else if (done.target) {
        const component = builder.make(type, undefined, done.preset || undefined)
        builder.drop(component, done.target, done.w, done.h)
        builder.select(component.id)
      }
    } else if (done.mode === 'move' && done.target) {
      const at = builder.locate(done.id)
      if (at) builder.drop(at.component, done.target, done.w, done.h)
    }
    return done
  }
  const up = () => { finish(true) }
  const escape = (event: KeyboardEvent) => {
    if (event.key !== 'Escape') return
    event.stopPropagation()
    finish(false)
  }

  function begin(event: PointerEvent, state: Partial<typeof drag>) {
    if (!builder.canEdit.value || event.button !== 0) return false
    Object.assign(drag, newDrag(), state, { startX: event.clientX, startY: event.clientY, pointerX: event.clientX, pointerY: event.clientY })
    window.addEventListener('pointermove', follow)
    window.addEventListener('pointerup', up)
    window.addEventListener('keydown', escape, true)
    return true
  }

  /** Starts dragging a new component of `type` (or a ready-made version of it) from the Components tab. */
  function startNew(event: PointerEvent, type: string, preset = '') {
    const definition = builder.types.get(type)
    if (!definition || !builder.canAdd(definition)) return
    event.preventDefault()
    begin(event, { mode: 'new', type, preset, w: definition.width || builder.catalog.columns, h: definition.height || 5 })
  }

  /** Starts moving a component; a click without moving just selects it. */
  function startMove(event: PointerEvent, component: PageComponent, element: HTMLElement) {
    const at = builder.locate(component.id)
    if (!at || at.layout === null) return
    event.preventDefault()
    const layout = component.layout ?? { x: 0, y: 0, w: builder.catalog.columns, h: builder.types.get(component.type)?.height ?? 5 }
    let grabCol = 0, grabRow = 0
    if (at.layout === 'Grid') {
      const rect = element.getBoundingClientRect()
      grabCol = Math.floor((event.clientX - rect.left) / (rect.width / layout.w))
      grabRow = element.parentElement ? Math.max(0, Math.floor(rowAt(element.parentElement, event.clientY) - layout.y)) : 0
    }
    begin(event, { mode: 'move', id: component.id, type: component.type, w: at.layout === 'Grid' ? layout.w : builder.types.get(component.type)?.width || layout.w, h: layout.h, grabCol, grabRow })
  }

  /** Starts resizing a component on a grid by one of its edges. */
  function startResize(event: PointerEvent, component: PageComponent, edge: typeof drag.edge) {
    if (!component.layout) return
    event.preventDefault()
    event.stopPropagation()
    if (begin(event, { mode: 'resize', id: component.id, type: component.type, edge, start: { ...component.layout }, w: component.layout.w, h: component.layout.h }))
      drag.active = true
  }

  function resizeTo(event: PointerEvent) {
    const at = builder.locate(drag.id)
    const surface = at && document.querySelector<HTMLElement>(`[data-component-id="${drag.id}"]`)?.parentElement
    if (!at || !surface || !drag.start) return
    const { column } = metrics(surface)
    const dx = Math.round((event.clientX - drag.startX) / column)
    const start = drag.start
    const columns = builder.catalog.columns
    let { x, w, h } = start
    if (drag.edge.includes('e')) w = Math.max(1, Math.min(columns - start.x, start.w + dx))
    if (drag.edge.includes('w')) {
      x = Math.max(0, Math.min(start.x + start.w - 1, start.x + dx))
      w = start.w - (x - start.x)
    }
    // The bottom edge goes to the row boundary nearest the pointer.
    if (drag.edge.includes('s')) h = Math.max(1, Math.min(2000, Math.round(rowAt(surface, event.clientY)) - start.y))
    const layout = { x, y: start.y, w, h }
    drag.target = { owner: at.owner?.id ?? PAGE, slot: at.slot, layout: 'Grid', x, y: start.y, index: at.index }
    drag.preview = settle(at.list.filter(c => c.layout).map(c => ({ id: c.id, layout: c.layout! })), drag.id, layout)
  }

  return { startNew, startMove, startResize, cancel: () => finish(false) }
}

export type Dragging = ReturnType<typeof useDragging>
export const draggingKey: import('vue').InjectionKey<Dragging> = Symbol('page-builder-dragging')
