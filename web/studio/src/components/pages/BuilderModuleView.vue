<script setup lang="ts">
// A Module component on the builder's canvas: its module's components as they're laid out, drawn
// read-only (they're edited in the Module Builder), under a tag naming the module. One whose module
// isn't there says so.
import { computed, provide } from 'vue'
import type { PageComponent } from '../../api'
import { useBuilder } from './builder'
import ComponentView from './ComponentView.vue'
import { asPage } from './modules'
import { dataScopeKey, visibleItems } from './pageData'

const props = defineProps<{ component: PageComponent }>()
const builder = useBuilder()
const module = computed(() => builder.moduleNamed(props.component.props?.module))
// Its components read its own data items (sent as they are, from Development).
const modulePage = computed(() => (module.value ? asPage(module.value) : null))
provide(dataScopeKey, {
  visible: computed(() => (modulePage.value ? visibleItems(modulePage.value) : new Map())), pageItems: computed(() => modulePage.value?.data ?? []),
  page: computed(() => null)
})
const rowHeight = builder.catalog.rowHeight
const bottom = computed(() => Math.max(1, ...(module.value?.components ?? []).map(c => (c.layout ? c.layout.y + c.layout.h : 0))))
const place = (c: PageComponent) => (c.layout ? { gridColumn: `${c.layout.x + 1} / span ${c.layout.w}`, gridRow: `${c.layout.y + 1} / span ${c.layout.h}` } : {})
</script>

<template>
  <div class="builder-module">
    <span class="builder-module-tag"><TIcon name="packages" />{{ module?.name ?? 'No module' }}</span>
    <div v-if="module" class="builder-module-grid" :style="{ gridTemplateRows: `repeat(${bottom}, minmax(${rowHeight}px, auto))` }">
      <div v-for="c in module.components" :key="c.id" :style="place(c)" class="builder-module-cell"><ComponentView :component="c" /></div>
    </div>
    <div v-else class="builder-module-missing small text-secondary">
      {{ component.props?.module ? `There's no module named ${component.props.module}.` : 'Choose its module in its properties.' }}
    </div>
  </div>
</template>

<style scoped>
.builder-module { position: relative; height: 100%; overflow: hidden; border: 1px dashed var(--tblr-border-color); border-radius: var(--tblr-border-radius); pointer-events: none; }
.builder-module-tag {
  position: absolute; top: 0.2rem; right: 0.3rem; z-index: 2; display: inline-flex; align-items: center; gap: 0.25rem; padding: 0 0.35rem; border-radius: 3px;
  font-size: 0.6875rem; background: var(--tblr-bg-surface-secondary); color: var(--tblr-secondary);
}
.builder-module-grid { display: grid; grid-template-columns: repeat(12, minmax(0, 1fr)); column-gap: 8px; padding: 4px; }
.builder-module-cell { min-width: 0; padding: 4px 0; }
.builder-module-missing { height: 100%; display: grid; place-items: center; padding: 1rem; text-align: center; }
</style>
