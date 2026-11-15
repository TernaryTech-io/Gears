<script setup lang="ts">
// A 12-column grid in the app: the page's canvas, a split panel's or a container's body. Each
// component takes its columns and rows (the density's row, --page-row: 8 px when comfortable); a row grows when what's in it needs more room
// (a long text), pushing the rows below down. A hidden component, or a folded collapsible
// container, gives back the rows it doesn't use: what was below it moves up, keeping its gap to
// what's above it (and staying put if something else above holds it there). On a phone,
// components stack top to bottom in the order they're laid out.
import { computed } from 'vue'
import type { GridLayout, PageComponent } from '../../../api'
import { usePageRuntime } from './pageRuntime'
import PageItem from './PageItem.vue'

const props = defineProps<{ list: PageComponent[] }>()
const runtime = usePageRuntime()
const columns = runtime.catalog.columns
/** The rows a folded collapsible container keeps: its header. */
const foldedRows = 7

const placed = computed(() => {
  const items = props.list.filter(c => c.layout).sort((a, b) => a.layout!.y - b.layout!.y || a.layout!.x - b.layout!.x)
  const height = (c: PageComponent) => runtime.hidden(c) ? 0
    : c.type === 'collapsibleContainer' && runtime.collapsed(c) ? Math.min(foldedRows, c.layout!.h) : c.layout!.h
  const moved = new Map<string, GridLayout>()
  for (const item of items) {
    const at = item.layout!
    let y = at.y
    const above = items.filter(other => other !== item && moved.has(other.id)
      && other.layout!.y + other.layout!.h <= at.y && other.layout!.x < at.x + at.w && at.x < other.layout!.x + other.layout!.w)
    // Below the lowest of them as they are now, with the gap it had to the nearest one above.
    if (above.length) {
      const gap = at.y - Math.max(...above.map(a => a.layout!.y + a.layout!.h))
      y = Math.max(...above.map(a => moved.get(a.id)!.y + height(a))) + gap
    }
    moved.set(item.id, { x: at.x, y, w: at.w, h: height(item) })
  }
  return items.filter(c => !runtime.hidden(c)).map(c => ({ component: c, layout: moved.get(c.id)! }))
})

const place = (l: GridLayout, original: GridLayout) =>
  ({ '--x': l.x + 1, '--w': l.w, '--y': l.y + 1, '--h': Math.max(1, l.h), '--order': original.y * columns + original.x, '--rows': `calc(${l.h} * var(--page-row))` })
</script>

<template>
  <div class="rt-grid" :style="{ '--columns': columns }">
    <div v-for="{ component, layout } in placed" :key="component.id" :class="['rt-cell', { flush: runtime.prop(component, 'margin') === 'none' }]" :data-component-id="component.id"
      :style="place(layout, component.layout!)">
      <PageItem :component="component" />
    </div>
  </div>
</template>

<style scoped>
/* The density's rows, and the space around each component (its cell's padding), the grid reaching past its edges by as much. */
.rt-grid { display: grid; grid-template-columns: repeat(var(--columns), minmax(0, 1fr)); grid-auto-rows: minmax(var(--page-row), auto); margin: calc(-1 * var(--page-gutter)); }
.rt-cell { grid-column: var(--x) / span var(--w); grid-row: var(--y) / span var(--h); padding: var(--page-gutter); min-width: 0; }
.rt-cell.flush { padding: 0; }
@container page (max-width: 767.98px) {
  .rt-grid { display: flex; flex-direction: column; }
  .rt-cell { order: var(--order); min-height: var(--rows); }
}
</style>
