<script setup lang="ts">
// A component on a grid or in a stack, in the builder: the app's own component (PageItem, under the
// canvas's design host), with its outline and name when it's selected or pointed at, and its edges
// to resize it on a grid. What's inside takes no clicks, but for the surfaces of what it holds and
// the parts that choose what's edited (a container's steps and tabs: data-design-live). Pressing
// on it starts moving it; a click without moving selects it.
import { computed, inject, ref } from 'vue'
import type { PageComponent, SlotLayout } from '../../api'
import { useBuilder } from './builder'
import { draggingKey } from './dragging'
import PageItem from '../runtime/page/PageItem.vue'
import { stackWidth } from './look'

// `stacked`: in a side or modal panel, where (as in the app) a component may take its own height.
const props = defineProps<{ component: PageComponent; layout: SlotLayout; stacked?: boolean }>()
const builder = useBuilder()
const dragging = inject(draggingKey)!
const { drag } = builder
const element = ref<HTMLElement | null>(null)

const selected = computed(() => builder.selected.value === props.component.id)
const moving = computed(() => drag.active && drag.mode === 'move' && drag.id === props.component.id)
const resizing = computed(() => drag.active && drag.mode === 'resize' && drag.id === props.component.id)
const hidden = computed(() => builder.shown(props.component, 'hidden') === true)
// A hero is always the whole width: only its height changes.
const edges = computed(() => !(props.layout === 'Grid' && selected.value && builder.canEdit.value) ? []
  : builder.types.get(props.component.type)?.wholeWidth ? (['s'] as const) : (['e', 'w', 's', 'se', 'sw'] as const))
// In a stack a component takes its width in columns of 12; on a grid the grid places it. Margin
// None drops the space around it.
const stackStyle = computed(() => {
  if (props.layout !== 'Stack') return {}
  // In a side or modal panel, as the app's: the panel's width, and its own height.
  if (props.stacked) return { width: '100%' }
  // Its height is the component's own (PageItem: its place's rows, at least or exactly), as in the app's stack.
  return { width: stackWidth(props.component.layout?.w) }
})
const flush = computed(() => builder.prop(props.component, 'margin') === 'none')

function press(event: PointerEvent) {
  // Inner components and edges handle their own presses.
  event.stopPropagation()
  if ((event.target as HTMLElement).closest('input, textarea, select, [data-design-live]')) return
  dragging.startMove(event, props.component, element.value!)
}
</script>

<template>
  <div ref="element" :class="['builder-item', `in-${layout.toLowerCase()}`, { selected, moving, resizing, hidden, flush, 'in-panel': stacked }]" :data-component-id="component.id"
    :style="stackStyle" @pointerdown="press" @click.stop="builder.select(component.id)">
    <div class="builder-item-body">
      <PageItem :component="component" :stacked="stacked" />
    </div>
    <span v-if="selected" class="builder-item-name">
      <TIcon v-if="hidden" name="eye-off" />{{ component.name }}
    </span>
    <span v-for="edge in edges" :key="edge" :class="['builder-edge', `edge-${edge}`]" @pointerdown="e => dragging.startResize(e, component, edge)" />
  </div>
</template>

<style scoped>
/* The outline is drawn at the edge of the component's place, a few pixels outside the component
   itself (each place has 4 px of padding), so it never sits on the text or the button. */
/* The app cell's gutter around it (--page-gutter, the density's). */
.builder-item { position: relative; touch-action: none; user-select: none; cursor: grab; padding: var(--page-gutter); }
.builder-item.in-grid { min-width: 0; }
.builder-item.in-stack { flex: 0 1 auto; min-width: 0; }
/* On a phone (as in the app's stack) every component takes the whole width. */
@container page (max-width: 767.98px) {
  .builder-item.in-stack { width: 100% !important; }
}
.builder-item.flush, .builder-item.in-panel { padding: 0; }
/* In a panel the component has no place around it: its outline sits just outside it. */
.builder-item.in-panel::before { inset: -4px; }
.builder-item::before {
  content: ''; position: absolute; inset: 0; z-index: 3; pointer-events: none;
  border-radius: calc(var(--tblr-border-radius) + 3px); outline: 1px solid transparent; outline-offset: -1px;
}
/* As the app's cell: at least its place, holding its content's margins (a slider's), so its rows grow as the app's do. */
.builder-item-body { position: relative; display: flow-root; border-radius: var(--tblr-border-radius); pointer-events: none; }
.builder-item-body :deep([data-surface-layout]), .builder-item-body :deep([data-design-live]) { pointer-events: auto; }
.builder-item:hover::before { outline-color: color-mix(in srgb, var(--tblr-primary) 45%, transparent); }
.builder-item.selected::before { outline: 2px solid var(--tblr-primary); outline-offset: -2px; }
.builder-item.moving { opacity: 0.35; }
.builder-item.resizing { z-index: 4; }
.builder-item.hidden > .builder-item-body { opacity: 0.5; background: repeating-linear-gradient(-45deg, transparent 0 6px, color-mix(in srgb, var(--tblr-secondary) 12%, transparent) 6px 7px); }
.builder-item-name {
  position: absolute; z-index: 5; left: 6px; top: -0.6rem; display: inline-flex; align-items: center; gap: 0.2rem;
  padding: 0 0.35rem; border-radius: 3px; font-size: 0.6875rem; line-height: 1.1rem; white-space: nowrap; pointer-events: none;
  background: var(--tblr-primary); color: var(--tblr-primary-fg, #fff);
}
/* Resize handles, centred on the outline: pills on the sides, circles at the corners. */
.builder-edge { position: absolute; z-index: 6; }
.edge-e, .edge-w { top: 10px; bottom: 10px; width: 10px; cursor: ew-resize; }
.edge-e { right: -4px; }
.edge-w { left: -4px; }
.edge-s { left: 10px; right: 10px; bottom: -4px; height: 10px; cursor: ns-resize; }
.edge-se, .edge-sw { bottom: -5px; width: 12px; height: 12px; }
.edge-se { right: -5px; cursor: nwse-resize; }
.edge-sw { left: -5px; cursor: nesw-resize; }
.edge-e::after, .edge-w::after, .edge-s::after, .edge-se::after, .edge-sw::after {
  content: ''; position: absolute; background: var(--tblr-bg-surface); border: 2px solid var(--tblr-primary);
}
.edge-e::after, .edge-w::after { top: 50%; left: 2px; width: 6px; height: 16px; margin-top: -8px; border-radius: 3px; }
.edge-s::after { left: 50%; top: 2px; width: 16px; height: 6px; margin-left: -8px; border-radius: 3px; }
.edge-se::after, .edge-sw::after { inset: 1px; border-radius: 50%; }
</style>
