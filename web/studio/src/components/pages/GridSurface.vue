<script setup lang="ts">
// A 12-column grid of 8 px rows in the builder: the page's canvas, a split panel's or a
// container's body. Its components are placed by column and row; while something is dragged over
// it, the place it would land shows, and the components it would push down move out of the way.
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

// Room for what's on it and the place being dragged to. The page's canvas and split panels also
// keep some rows below to drop into; a container's grid (`fill`) fills the container instead, and
// grows (scrolling inside it) only when what's on it needs more.
const used = computed(() => {
  const placed = props.list.reduce((max, c) => { const l = layoutOf(c); return Math.max(max, l.y + l.h) }, 0)
  return Math.max(placed, ghost.value ? ghost.value.y + ghost.value.h : 0)
})
const minHeight = computed(() => props.fill
  ? `max(100%, ${used.value * catalog.rowHeight}px)`
  : `${Math.max(props.minRows, used.value + (builder.canEdit.value ? 6 : 0)) * catalog.rowHeight}px`)

const place = (layout: GridLayout) => ({
  left: `${(layout.x / catalog.columns) * 100}%`,
  width: `${(layout.w / catalog.columns) * 100}%`,
  top: `${layout.y * catalog.rowHeight}px`,
  height: `${layout.h * catalog.rowHeight}px`
})
</script>

<template>
  <div :class="['grid-surface', { targeted, fill, grow }]" :style="{ minHeight, '--row': `${catalog.rowHeight}px` }"
    data-surface-layout="Grid" :data-surface-owner="owner" :data-surface-slot="slotName">
    <BuilderItem v-for="component in list" :key="component.id" :component="component" layout="Grid" :style="place(layoutOf(component))" />
    <div v-if="ghost" class="grid-ghost" :style="place(ghost)" />
    <div v-if="!list.length && !ghost" class="grid-empty">
      <span>{{ builder.canEdit.value ? 'Drag components here' : 'Nothing here yet' }}</span>
    </div>
  </div>
</template>

<style scoped>
.grid-surface {
  position: relative;
  /* Faint column guides and row dots, stronger while something is dragged here. */
  background-image: radial-gradient(circle, color-mix(in srgb, var(--tblr-border-color) 90%, transparent) 1px, transparent 1.2px);
  background-size: calc(100% / 12) calc(var(--row) * 2);
  background-position: 0 0;

}
.grid-surface.fill { height: auto; }
.grid-surface.grow { flex: 1 1 auto; }
.grid-surface.targeted { background-color: color-mix(in srgb, var(--tblr-primary) 4%, transparent); outline: 1px dashed color-mix(in srgb, var(--tblr-primary) 50%, transparent); outline-offset: -1px; }
.grid-ghost {
  position: absolute; z-index: 3; padding: 4px; pointer-events: none;
}
.grid-ghost::before {
  content: ''; display: block; height: 100%; border-radius: var(--tblr-border-radius);
  background: color-mix(in srgb, var(--tblr-primary) 14%, transparent); border: 1px dashed var(--tblr-primary);
}
.grid-empty {
  position: absolute; inset: 0; display: grid; place-items: center; pointer-events: none;
  color: var(--tblr-secondary); font-size: 0.8125rem;
}
</style>
