<script setup lang="ts">
// The Components tab: the component types by group, with a search. Drag one onto the canvas (or
// into a container or panel), or click it to add it: frames to the page, the rest into the
// selected container or panel, or at the bottom of the canvas.
import { computed, inject, ref } from 'vue'
import type { ComponentType } from '../../api'
import { useBuilder } from './builder'
import { draggingKey } from './dragging'

const builder = useBuilder()
const dragging = inject(draggingKey)!
const search = ref('')

const groups = computed(() => {
  const term = search.value.trim().toLowerCase()
  const matches = (t: ComponentType) => !term || t.label.toLowerCase().includes(term) || t.description.toLowerCase().includes(term)
  return builder.catalog.groups
    .map(group => ({ group, types: builder.catalog.types.filter(t => t.group === group && t.placement !== 'Page' && matches(t)) }))
    .filter(g => g.types.length)
})

function why(type: ComponentType) {
  if (!builder.canEdit.value) return 'Builders add components.'
  if (!builder.canAdd(type)) return 'A page has one split panel on each side at most.'
  return type.description
}
</script>

<template>
  <div class="components-tab">
    <TInput v-model="search" icon="search" size="sm" placeholder="Search components" aria-label="Search components" />
    <section v-for="{ group, types } in groups" :key="group">
      <h4 class="components-group">{{ group }}</h4>
      <div class="components-grid">
        <button v-for="type in types" :key="type.type" type="button" class="component-tile" :disabled="!builder.canAdd(type)" :title="why(type)"
          @pointerdown="e => dragging.startNew(e, type.type)" @click="builder.add(type.type)">
          <span class="component-tile-icon"><TIcon :name="type.icon" /></span>
          <span class="component-tile-label">{{ type.label }}</span>
        </button>
      </div>
    </section>
    <p v-if="!groups.length" class="small text-secondary text-center mt-3">No components match.</p>
  </div>
</template>

<style scoped>
.components-tab { display: flex; flex-direction: column; gap: 1rem; padding: 0.75rem; }
.components-group { font-size: 0.8125rem; font-weight: 600; margin-bottom: 0.5rem; }
.components-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(4.5rem, 1fr)); gap: 0.5rem; }
.component-tile {
  display: flex; flex-direction: column; align-items: center; gap: 0.3rem; padding: 0; border: 0; background: none;
  color: var(--tblr-body-color); cursor: grab; touch-action: none; user-select: none;
}
.component-tile:disabled { cursor: not-allowed; opacity: 0.45; }
.component-tile-icon {
  display: grid; place-items: center; width: 100%; aspect-ratio: 1; font-size: 1.5rem; color: var(--tblr-secondary);
  border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); background: var(--tblr-bg-surface);
  transition: border-color 0.15s, color 0.15s;
}
.component-tile:not(:disabled):hover .component-tile-icon { border-color: var(--tblr-primary); color: var(--tblr-primary); }
.component-tile-label { font-size: 0.75rem; line-height: 1.15; text-align: center; color: var(--tblr-secondary); }
</style>
