// Menus that open under a field (name suggestions, the icon picker, a column chooser) and must be seen
// whole. Placed inside their field, a panel that scrolls (the inspector) cuts off whatever reaches past
// its edges, and more so where fonts are wider (a Linux desktop). These directives place such a menu
// against the window instead: under its field, or above it when there's more room there, and moved
// in from the window's edges. It follows the field while open (scrolling, resizing, its own content).
import type { Directive } from 'vue'

export type FloatAlign = 'start' | 'end'

const Gap = 2
const Margin = 8

/** Keeps `panel` placed by `anchor` until the returned function is called. */
export function floatPanel(panel: HTMLElement, anchor: HTMLElement, align: FloatAlign = 'start'): () => void {
  Object.assign(panel.style, { position: 'fixed', inset: 'auto', left: '0px', top: '0px', margin: '0', maxWidth: `calc(100vw - ${2 * Margin}px)` })
  // Fixed is against the window unless something around it makes its own frame (a transform): then
  // what 0,0 turns out to be is taken off.
  const origin = panel.getBoundingClientRect()
  const offsetX = origin.left
  const offsetY = origin.top
  let last = ''
  let frame = 0

  function place() {
    frame = requestAnimationFrame(place)
    if (!anchor.isConnected) return
    const a = anchor.getBoundingClientRect()
    const width = panel.offsetWidth
    const height = panel.offsetHeight
    const viewWidth = document.documentElement.clientWidth
    const viewHeight = window.innerHeight
    let left = align === 'end' ? a.right - width : a.left
    left = Math.max(Margin, Math.min(left, viewWidth - Margin - width))
    const below = viewHeight - a.bottom - Gap - Margin
    const above = a.top - Gap - Margin
    const top = height <= below || below >= above ? a.bottom + Gap : Math.max(Margin, a.top - Gap - height)
    const at = `${Math.round(left - offsetX)},${Math.round(top - offsetY)}`
    if (at === last) return
    last = at
    const [x, y] = at.split(',')
    panel.style.left = `${x}px`
    panel.style.top = `${y}px`
  }
  place()
  return () => cancelAnimationFrame(frame)
}

const stops = new WeakMap<HTMLElement, () => void>()

/**
 * On a menu shown with v-if: places it against the window, by its parent (the field it opens under).
 * The value lines it up with the field's start (the default) or its end.
 */
export const vFloating: Directive<HTMLElement, FloatAlign | undefined> = {
  mounted(el, binding) {
    if (el.parentElement) stops.set(el, floatPanel(el, el.parentElement, binding.value ?? 'start'))
  },
  beforeUnmount(el) {
    stops.get(el)?.()
    stops.delete(el)
  }
}

const watchers = new WeakMap<HTMLElement, { observer: MutationObserver; floating: Map<HTMLElement, () => void> }>()

/**
 * On a component whose own menu we can't mark (Gears UI's icon picker): places each panel matching
 * the selector against the window while it's shown, by its parent.
 */
export const vFloatingPanels: Directive<HTMLElement, string> = {
  mounted(el, binding) {
    const floating = new Map<HTMLElement, () => void>()
    const scan = () => {
      for (const [panel, stop] of floating) {
        if (!panel.isConnected) {
          stop()
          floating.delete(panel)
        }
      }
      el.querySelectorAll<HTMLElement>(binding.value).forEach(panel => {
        if (!floating.has(panel) && panel.parentElement) floating.set(panel, floatPanel(panel, panel.parentElement))
      })
    }
    const observer = new MutationObserver(scan)
    observer.observe(el, { childList: true, subtree: true })
    watchers.set(el, { observer, floating })
    scan()
  },
  beforeUnmount(el) {
    const watcher = watchers.get(el)
    watcher?.observer.disconnect()
    watcher?.floating.forEach(stop => stop())
    watchers.delete(el)
  }
}
