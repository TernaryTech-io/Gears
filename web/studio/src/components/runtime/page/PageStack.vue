<script setup lang="ts">
// A container laid out as a stack, in the app: a column or a row, with its distribution,
// alignment, gap and wrapping (look.ts). Each component takes its width in columns of 12 and its
// height in rows. On a phone a row becomes a column. Hidden components aren't shown.
import { computed } from 'vue'
import type { PageComponent } from '../../../api'
import { stackWidth } from '../../pages/look'
import { usePageRuntime } from './pageRuntime'
import PageItem from './PageItem.vue'

const props = defineProps<{ list: PageComponent[]; stackStyle: Record<string, string>; row: boolean }>()
const runtime = usePageRuntime()
const shown = computed(() => props.list.filter(c => !runtime.hidden(c)))
</script>

<template>
  <div :class="['rt-stack', { row }]" :style="stackStyle">
    <div v-for="component in shown" :key="component.id" :class="['rt-stack-item', { flush: runtime.prop(component, 'margin') === 'none' }]"
      :style="{ width: stackWidth(component.layout?.w), '--rows': `${(component.layout?.h ?? 5) * runtime.catalog.rowHeight}px` }">
      <PageItem :component="component" />
    </div>
  </div>
</template>

<style scoped>
.rt-stack { display: flex; min-height: 100%; }
.rt-stack-item { flex: 0 1 auto; min-width: 0; padding: 4px; } /* size-ok: the canvas's gutter (phase 4) */
.rt-stack-item.flush { padding: 0; }
@media (max-width: 767.98px) {
  .rt-stack.row { flex-direction: column !important; }
  .rt-stack.row > .rt-stack-item { width: 100% !important; }
}
</style>
