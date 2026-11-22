<script setup lang="ts">
// A Columns component, in the app and on the Page Builder's canvas: its columns side by side, each
// a stack of components (on the canvas, the builder's surface to drop into). Each column's width
// is its span on a desktop, its tablet width on a tablet and its phone width (full, unless set)
// on a phone, going by the page's width (a container query on the page, so the canvas's device
// switch shows them as the device would): twelfths, auto (as wide as its content) or fill (the
// rest of the row). Columns too wide for a row go on to the next. Gap is the space between them (and
// between rows of them); Stretch makes each column, and the last component in it, as tall as the row.
import { computed } from 'vue'
import type { PageComponent } from '../../../api'
import { columnGaps, columnsOf, flexOf } from '../../pages/columns'
import { useDesign } from './design'
import { usePageRuntime } from './pageRuntime'
import PageStack from './PageStack.vue'

const props = defineProps<{ component: PageComponent }>()
const runtime = usePageRuntime()
const design = useDesign()
const columns = computed(() => columnsOf(runtime.prop(props.component, 'columns')))
const align = computed(() => ({ start: 'flex-start', center: 'center', end: 'flex-end', stretch: 'stretch' } as Record<string, string>)[String(runtime.prop(props.component, 'align') ?? 'start')] ?? 'flex-start')
const gap = computed(() => columnGaps[String(runtime.prop(props.component, 'gap') ?? 'theme')] ?? columnGaps.theme)
const stretch = computed(() => align.value === 'stretch')
const column = { flexDirection: 'column' }
const styleOf = (c: ReturnType<typeof columnsOf>[number]) => ({ '--desktop': flexOf(c.span), '--tablet': flexOf(c.tablet ?? c.span), '--phone': flexOf(c.phone ?? 12) })
</script>

<template>
  <div :class="['rt-columns', { stretch }]" :style="{ alignItems: align, '--rt-gap': gap }">
    <div v-for="c in columns" :key="c.id" class="rt-column" :style="styleOf(c)" :data-column="c.id">
      <component :is="design.Stack" v-if="design?.editable" :owner="component.id" :slot-name="c.id" :list="component.slots?.[c.id] ?? []"
        :stack-style="column" :row="false" fill />
      <PageStack v-else :list="component.slots?.[c.id] ?? []" :stack-style="column" :row="false" />
    </div>
  </div>
</template>

<style scoped>
/* Its columns are stacks, which reach past their edges by the gutter their components carry; the row itself doesn't. */
.rt-columns { display: flex; flex-wrap: wrap; gap: var(--rt-gap); }
/* Stretch: the column's stack fills its height, and its last component grows into the rest, down to its own root (a card). */
.rt-columns.stretch > .rt-column > :deep(.rt-stack) { flex: 1 1 auto; }
.rt-columns.stretch > .rt-column > :deep(.rt-stack) > .rt-stack-item:last-child { flex-grow: 1; display: flex; flex-direction: column; }
.rt-columns.stretch > .rt-column > :deep(.rt-stack) > .rt-stack-item:last-child > * { flex: 1 1 auto; }
.rt-column { flex: var(--desktop); min-width: 0; display: flex; flex-direction: column; }
@container page (max-width: 1199.98px) {
  .rt-column { flex: var(--tablet); }
}
@container page (max-width: 767.98px) {
  .rt-column { flex: var(--phone); }
}
</style>
