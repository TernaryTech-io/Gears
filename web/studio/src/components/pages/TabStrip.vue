<script setup lang="ts">
// A tabbed container's tabs, in the builder and the app: across the top, or down the side
// (`vertical`), each with its icon and label, or only one of them (`display`; an icon alone has
// its label as a tooltip). Choosing a tab selects it (the builder edits it; the app shows it).
import type { ContainerStep } from '../../api'

defineProps<{ tabs: (ContainerStep & { icon?: string | null })[]; current: number; vertical: boolean; display: string }>()
const emit = defineEmits<{ select: [index: number] }>()
</script>

<template>
  <div :class="['nav tab-strip', vertical ? 'nav-pills flex-column vertical' : 'nav-tabs']" role="tablist"
    :aria-orientation="vertical ? 'vertical' : 'horizontal'">
    <button v-for="(tab, index) in tabs" :key="tab.id" type="button" role="tab" :aria-selected="index === current" :class="['nav-link', { active: index === current }]"
      :title="display === 'icon' ? tab.label : undefined" :aria-label="display === 'icon' && tab.icon ? tab.label : undefined" @click.stop="emit('select', index)">
      <TIcon v-if="display !== 'label' && tab.icon" :name="tab.icon" :class="{ 't-me-2': display === 'both' }" />
      <span v-if="display !== 'icon' || !tab.icon">{{ tab.label }}</span>
    </button>
  </div>
</template>

<style scoped>
.tab-strip:not(.vertical) { flex-wrap: nowrap; overflow-x: auto; overflow-y: hidden; border-bottom: 0; margin-bottom: -1px; } /* size-ok: over the header's border */
.tab-strip .nav-link { white-space: nowrap; }
.tab-strip.vertical { gap: calc(var(--t-space-1) / 2); padding: var(--t-space-2); }
.tab-strip.vertical .nav-link { justify-content: flex-start; text-align: start; }
</style>
