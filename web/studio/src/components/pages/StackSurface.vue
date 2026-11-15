<script setup lang="ts">
// A stack in the builder: a side or modal panel's body (a column), or a container laid out as a
// stack (a column or a row, with its distribution, alignment, gap and wrapping). Each component
// takes its width in columns of 12 and its height in rows. While something is dragged over it, a
// line shows where it would go.
import { computed } from 'vue'
import type { PageComponent } from '../../api'
import { useBuilder } from './builder'
import BuilderItem from './BuilderItem.vue'

const props = withDefaults(defineProps<{ owner: string; slotName?: string; list: PageComponent[]; stackStyle?: Record<string, string>; row?: boolean; fill?: boolean }>(),
  { slotName: 'body', stackStyle: () => ({}), row: false })
const builder = useBuilder()
const { drag } = builder

// A side or modal panel's body: its components stack as the app's panel does (PagePanel).
const inPanel = computed(() => (builder.page.value.frames ?? []).some(f => f.id === props.owner && (f.type === 'sidePanel' || f.type === 'modalPanel')))
const targeted = computed(() => drag.active && drag.mode !== 'resize' && drag.target?.owner === props.owner && drag.target.slot === props.slotName && drag.target.layout === 'Stack')
// The components, without the one being moved, with the drop line's place.
const shown = computed(() => props.list.filter(c => !(targeted.value && drag.mode === 'move' && c.id === drag.id)))
</script>

<template>
  <div :class="['stack-surface', { targeted, row, fill, panel: inPanel, empty: !list.length }]" :style="stackStyle" data-surface-layout="Stack" :data-surface-owner="owner" :data-surface-slot="slotName"
    :data-surface-direction="row ? 'row' : 'column'">
    <template v-for="(component, index) in shown" :key="component.id">
      <div v-if="targeted && drag.target!.index === index" class="stack-line" />
      <BuilderItem :component="component" layout="Stack" :stacked="inPanel" />
    </template>
    <div v-if="targeted && drag.target!.index >= shown.length" class="stack-line" />
    <div v-if="!list.length && !targeted" class="stack-empty">{{ builder.canEdit.value ? 'Drag components here' : 'Nothing here yet' }}</div>
  </div>
</template>

<style scoped>
/* The app's stack (PageStack): its components carry the gutter around them, and it reaches past its edges by as much. An empty one keeps room to drop into. */
.stack-surface { display: flex; flex-direction: column; height: 100%; margin: calc(-1 * var(--page-gutter)); }
.stack-surface.empty { min-height: 6rem; padding: var(--page-gutter); }
.stack-surface.fill { min-height: 100%; height: auto; }
/* A panel's body, as the app's: one under another, the density's gap apart. */
.stack-surface.panel { gap: var(--t-gap); margin: 0; }
/* On a phone (as in the app's stack) a row becomes a column. */
@container page (max-width: 767.98px) {
  .stack-surface.row { flex-direction: column !important; }
}
.stack-surface.targeted { background-color: color-mix(in srgb, var(--tblr-primary) 4%, transparent); outline: 1px dashed color-mix(in srgb, var(--tblr-primary) 50%, transparent); outline-offset: -1px; }
.stack-line { flex-shrink: 0; border-radius: 2px; background: var(--tblr-primary); height: 3px; align-self: stretch; }
.stack-surface.row > .stack-line { width: 3px; height: auto; min-height: 2rem; }
.stack-empty {
  flex: 1; align-self: stretch; display: grid; place-items: center; min-height: 6rem; pointer-events: none;
  color: var(--tblr-secondary); font-size: 0.8125rem; border: 1px dashed var(--tblr-border-color); border-radius: var(--tblr-border-radius);
}
</style>
