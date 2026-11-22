<script setup lang="ts">
// A 12-column grid in the builder: the page's canvas, a split panel's or a container's body. It's
// the app's grid (PageGrid), its rows and gutter the density's (--page-row, --page-gutter): each component takes its columns and rows, and
// a row grows when what's in it needs more room (a component that hugs its content or holds
// others), pushing the rows below down. While something is dragged over it, the place it would
// land shows, and the components it would push down move out of the way. Dragging maps the
// pointer to rows through the rows' sizes as drawn (dragging.ts).
import { computed } from 'vue'
import type { GridLayout, PageComponent } from '../../api'
import { GHOST, useBuilder } from './builder'
import BuilderItem from './BuilderItem.vue'

// `grow`: in a column (the page's sheet, a split panel), it takes the height left, its dots and drop area to the bottom.
const props = withDefaults(defineProps<{ owner: string; slotName?: string; list: PageComponent[]; minRows?: number; fill?: boolean; grow?: boolean }>(),
  { slotName: 'body', minRows: 12 })
const builder = useBuilder()
const { drag, catalog } = builder

const targeted = computed(() => drag.active && drag.target?.owner === props.owner && drag.target.slot === props.slotName && drag.target.layout === 'Grid')
// While dragging, the others move to where they'd be after the drop, except containers: they
// stay put so the pointer can reach their own grid (one pushed away as it's approached could
// never be dropped into). A container moves down only when the drop is above it.
const holds = (component: PageComponent) => (builder.types.get(component.type)?.slots.length ?? 0) > 0
const layoutOf = (component: PageComponent): GridLayout => {
  const preview = targeted.value ? drag.preview?.[component.id] : undefined
  const frozen = preview && drag.mode !== 'resize' && component.id !== drag.id && holds(component)
  return (!frozen && preview) || component.layout || { x: 0, y: 0, w: catalog.columns, h: 5 }
}
const ghost = computed(() => targeted.value && drag.mode !== 'resize' ? drag.preview?.[drag.mode === 'new' ? GHOST : drag.id] ?? null : null)

// Rows for what's on it and the place being dragged to. The page's canvas and split panels also
// keep some rows below to drop into; a container's grid (`fill`) fills the container instead.
const used = computed(() => {
  const placed = props.list.reduce((max, c) => { const l = layoutOf(c); return Math.max(max, l.y + l.h) }, 0)
  return Math.max(placed, ghost.value ? ghost.value.y + ghost.value.h : 0)
})
// An empty container's keeps a few rows, to drop into.
const rows = computed(() => props.fill ? (props.list.length || ghost.value ? used.value : 6) : Math.max(props.minRows, used.value + (builder.canEdit.value ? 6 : 0)))

// A container that fits its content (Height Fit content): a drop below its components goes just
// after them (at the top of an empty one), not where the pointer is (dragging.ts).
const fits = computed(() => {
  const owner = props.fill ? builder.locate(props.owner)?.component : null
  return !!owner && builder.prop(owner, 'height') !== 'fixed'
})

// On a phone (as in the app) the grid's components go one under another, in its order, each at least its rows high.
const place = (layout: GridLayout) => ({
  gridColumn: `${layout.x + 1} / span ${layout.w}`, gridRow: `${layout.y + 1} / span ${Math.max(1, layout.h)}`,
  '--order': layout.y * catalog.columns + layout.x, '--rows': `calc(${layout.h} * var(--page-row))`
})
</script>

<template>
  <!-- The grid in a plain box, which takes the drops: it fills the container's body (or the page's
       sheet), below the grid's rows too. A grid that's itself stretched (a flex item) would size its
       rows apart from the app's. -->
  <div :class="['grid-frame', { fill, grow, targeted }]"
    data-surface-layout="Grid" :data-surface-owner="owner" :data-surface-slot="slotName" :data-surface-fit="fits ? 'true' : undefined">
    <div class="grid-surface" :style="{ '--columns': catalog.columns, '--rows': rows }">
      <BuilderItem v-for="component in list" :key="component.id" :component="component" layout="Grid" :style="place(layoutOf(component))" />
      <div v-if="ghost" class="grid-ghost" :style="place(ghost)" />
    </div>
    <div v-if="!list.length && !ghost" class="grid-empty">
      <span>{{ builder.canEdit.value ? 'Drag components here' : 'Nothing here yet' }}</span>
    </div>
  </div>
</template>

<style scoped>
/* The app's grid (PageGrid): 12 columns, rows of at least the density's row that grow with their
   content, and the gutter around each component (its cell's padding), the grid reaching past its
   edges by as much. */
.grid-surface {
  position: relative; display: grid; margin: calc(-1 * var(--page-gutter));
  grid-template-columns: repeat(var(--columns), minmax(0, 1fr));
  grid-template-rows: repeat(var(--rows), minmax(var(--page-row), auto));
  grid-auto-rows: minmax(var(--page-row), auto);
}
/* A container's (fill) or the page's (grow): its box fills the body or the sheet, and the grid
   fills its box, so the space below its components is still a place to drop; its rows at the top. */
.grid-frame {
  position: relative; display: flow-root;
  /* Faint column guides and row dots over the whole place, stronger while something is dragged here. */
  background-image: radial-gradient(circle, color-mix(in srgb, var(--tblr-border-color) 90%, transparent) 1px, transparent 1.2px);
  background-size: calc((100% + 2 * var(--page-gutter)) / 12) calc(var(--page-row) * 2);
  background-position: calc(-1 * var(--page-gutter)) 0;
}
.grid-frame.fill, .grid-frame.grow { flex: 1 1 auto; }
.grid-frame.fill > .grid-surface, .grid-frame.grow > .grid-surface { min-height: calc(100% + 2 * var(--page-gutter)); }
.grid-surface { align-content: start; }
.grid-frame.targeted { background-color: color-mix(in srgb, var(--tblr-primary) 4%, transparent); outline: 1px dashed color-mix(in srgb, var(--tblr-primary) 50%, transparent); outline-offset: -1px; }
.grid-ghost { position: relative; z-index: 3; padding: var(--page-gutter); pointer-events: none; }
.grid-ghost::before {
  content: ''; display: block; height: 100%; border-radius: var(--tblr-border-radius);
  background: color-mix(in srgb, var(--tblr-primary) 14%, transparent); border: 1px dashed var(--tblr-primary);
}
@container page (max-width: 767.98px) {
  .grid-surface { display: flex; flex-direction: column; }
  .grid-surface > .builder-item { order: var(--order); min-height: var(--rows); }
}
.grid-empty {
  position: absolute; inset: 0; display: grid; place-items: center; pointer-events: none; min-height: calc(var(--page-row) * 6);
  color: var(--tblr-secondary); font-size: 0.8125rem;
}
</style>
