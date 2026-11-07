<script setup lang="ts">
// One column of components, top to bottom, each full width: a side or modal panel's body. While
// something is dragged over it, a line shows where it would go.
import { computed } from 'vue'
import type { PageComponent } from '../../api'
import { useBuilder } from './builder'
import BuilderItem from './BuilderItem.vue'

const props = withDefaults(defineProps<{ owner: string; slotName?: string; list: PageComponent[] }>(), { slotName: 'body' })
const builder = useBuilder()
const { drag } = builder

const targeted = computed(() => drag.active && drag.mode !== 'resize' && drag.target?.owner === props.owner && drag.target.slot === props.slotName && drag.target.layout === 'Stack')
// The components, without the one being moved, with the drop line's place.
const shown = computed(() => props.list.filter(c => !(targeted.value && drag.mode === 'move' && c.id === drag.id)))
</script>

<template>
  <div :class="['stack-surface', { targeted }]" data-surface-layout="Stack" :data-surface-owner="owner" :data-surface-slot="slotName">
    <template v-for="(component, index) in shown" :key="component.id">
      <div v-if="targeted && drag.target!.index === index" class="stack-line" />
      <BuilderItem :component="component" layout="Stack" />
    </template>
    <div v-if="targeted && drag.target!.index >= shown.length" class="stack-line" />
    <div v-if="!list.length && !targeted" class="stack-empty">{{ builder.canEdit.value ? 'Drag components here' : 'Nothing here yet' }}</div>
  </div>
</template>

<style scoped>
.stack-surface { display: flex; flex-direction: column; gap: 0.25rem; min-height: 8rem; height: 100%; padding: 0.25rem; }
.stack-surface.targeted { background-color: color-mix(in srgb, var(--tblr-primary) 4%, transparent); outline: 1px dashed color-mix(in srgb, var(--tblr-primary) 50%, transparent); outline-offset: -1px; }
.stack-line { height: 3px; border-radius: 2px; background: var(--tblr-primary); flex-shrink: 0; }
.stack-empty {
  flex: 1; display: grid; place-items: center; min-height: 6rem; pointer-events: none;
  color: var(--tblr-secondary); font-size: 0.8125rem; border: 1px dashed var(--tblr-border-color); border-radius: var(--tblr-border-radius);
}
</style>
