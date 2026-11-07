<script setup lang="ts">
// A component on a grid or in a stack, in the builder: what it looks like, its outline and name
// when it's selected or pointed at, and its edges to resize it on a grid. Pressing on it starts
// moving it; a click without moving selects it.
import { computed, inject, ref } from 'vue'
import type { PageComponent, SlotLayout } from '../../api'
import { useBuilder } from './builder'
import { draggingKey } from './dragging'
import ComponentView from './ComponentView.vue'

const props = defineProps<{ component: PageComponent; layout: SlotLayout }>()
const builder = useBuilder()
const dragging = inject(draggingKey)!
const { drag } = builder
const element = ref<HTMLElement | null>(null)

const selected = computed(() => builder.selected.value === props.component.id)
const moving = computed(() => drag.active && drag.mode === 'move' && drag.id === props.component.id)
const resizing = computed(() => drag.active && drag.mode === 'resize' && drag.id === props.component.id)
const hidden = computed(() => builder.prop(props.component, 'hidden') === true)
const edges = computed(() => props.layout === 'Grid' && selected.value && builder.canEdit.value ? (['e', 'w', 's', 'se', 'sw'] as const) : [])
const height = computed(() => props.layout === 'Stack' && props.component.type === 'container' ? `${(props.component.layout?.h ?? 30) * builder.catalog.rowHeight}px` : undefined)

function press(event: PointerEvent) {
  // Inner components and edges handle their own presses.
  event.stopPropagation()
  if ((event.target as HTMLElement).closest('input, textarea, select')) return
  dragging.startMove(event, props.component, element.value!)
}
</script>

<template>
  <div ref="element" :class="['builder-item', `in-${layout.toLowerCase()}`, { selected, moving, resizing, hidden }]" :data-component-id="component.id"
    :style="{ height }" @pointerdown="press" @click.stop="builder.select(component.id)">
    <div class="builder-item-body">
      <ComponentView :component="component" />
    </div>
    <span v-if="selected" class="builder-item-name">
      <TIcon v-if="hidden" name="eye-off" />{{ component.name }}
    </span>
    <span v-for="edge in edges" :key="edge" :class="['builder-edge', `edge-${edge}`]" @pointerdown="e => dragging.startResize(e, component, edge)" />
  </div>
</template>

<style scoped>
.builder-item { position: relative; touch-action: none; user-select: none; cursor: grab; }
.builder-item.in-grid { position: absolute; padding: 4px; }
.builder-item.in-stack { flex-shrink: 0; }
.builder-item-body { position: relative; height: 100%; border-radius: var(--tblr-border-radius); outline: 1px solid transparent; outline-offset: 1px; }
.builder-item:hover > .builder-item-body { outline-color: color-mix(in srgb, var(--tblr-primary) 45%, transparent); }
.builder-item.selected > .builder-item-body { outline: 2px solid var(--tblr-primary); }
.builder-item.moving { opacity: 0.35; }
.builder-item.resizing { z-index: 4; }
.builder-item.hidden > .builder-item-body { opacity: 0.5; background: repeating-linear-gradient(-45deg, transparent 0 6px, color-mix(in srgb, var(--tblr-secondary) 12%, transparent) 6px 7px); }
.builder-item-name {
  position: absolute; z-index: 5; left: 4px; top: -0.95rem; display: inline-flex; align-items: center; gap: 0.2rem;
  padding: 0 0.35rem; border-radius: 3px; font-size: 0.6875rem; line-height: 1.1rem; white-space: nowrap; pointer-events: none;
  background: var(--tblr-primary); color: var(--tblr-primary-fg, #fff);
}
.in-stack > .builder-item-name { top: 0; left: 0; }
.builder-edge { position: absolute; z-index: 6; }
.edge-e, .edge-w { top: 12px; bottom: 12px; width: 8px; cursor: ew-resize; }
.edge-e { right: 0; }
.edge-w { left: 0; }
.edge-s { left: 12px; right: 12px; bottom: 0; height: 8px; cursor: ns-resize; }
.edge-se, .edge-sw { bottom: 0; width: 12px; height: 12px; }
.edge-se { right: 0; cursor: nwse-resize; }
.edge-sw { left: 0; cursor: nesw-resize; }
.edge-e::after, .edge-w::after, .edge-s::after, .edge-se::after, .edge-sw::after {
  content: ''; position: absolute; background: var(--tblr-bg-surface); border: 2px solid var(--tblr-primary); border-radius: 2px;
}
.edge-e::after, .edge-w::after { top: 50%; left: 1px; width: 6px; height: 16px; margin-top: -8px; }
.edge-s::after { left: 50%; top: 1px; width: 16px; height: 6px; margin-left: -8px; }
.edge-se::after, .edge-sw::after { width: 8px; height: 8px; top: 1px; left: 2px; }
</style>
