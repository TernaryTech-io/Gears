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
    <div v-for="component in shown" :key="component.id" :class="['rt-stack-item', { flush: runtime.prop(component, 'margin') === 'none' }]" :data-component-id="component.id"
      :style="{ width: stackWidth(component.layout?.w), '--rows': `calc(${component.layout?.h ?? 5} * var(--page-row))` }">
      <PageItem :component="component" />
    </div>
  </div>
</template>

<style scoped>
/* Its components carry the gutter around them, so it reaches past its edges by as much (as the grid does). */
.rt-stack { display: flex; min-height: 100%; margin: calc(-1 * var(--page-gutter)); }
.rt-stack-item { flex: 0 1 auto; min-width: 0; padding: var(--page-gutter); }
.rt-stack-item.flush { padding: 0; }
/* On a phone a row becomes a column, and every component takes the whole width. */
@container page (max-width: 767.98px) {
  .rt-stack.row { flex-direction: column !important; }
  .rt-stack > .rt-stack-item { width: 100% !important; }
}
</style>
