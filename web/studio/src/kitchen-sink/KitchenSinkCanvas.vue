<script setup lang="ts">
// The kitchen sink on the Page Builder's canvas (?builder=1): the same page, drawn by the builder
// as a Builder sees it, so the tests can hold it against the app.
import { computed, provide } from 'vue'
import type { ComponentCatalog, PageDocument } from '../api'
import type { FullTheme } from '../appTheme'
import { builderKey, createBuilder } from '../components/pages/builder'
import { draggingKey, useDragging } from '../components/pages/dragging'
import { createPageData, dataScopeKey, pageDataKey, visibleItems } from '../components/pages/pageData'
import BuilderCanvas from '../components/pages/BuilderCanvas.vue'

const props = defineProps<{ page: PageDocument; catalog: ComponentCatalog; theme: FullTheme; device?: 'desktop' | 'tablet' | 'phone' }>()
const builder = createBuilder(props.catalog, computed(() => true))
builder.load(props.page)
builder.device.value = props.device ?? 'desktop'
provide(builderKey, builder)
provide(draggingKey, useDragging(builder))
provide(pageDataKey, createPageData('kitchen-sink'))
provide(dataScopeKey, {
  visible: computed(() => visibleItems(builder.page.value)), pageItems: computed(() => builder.page.value.data ?? []), page: computed(() => null)
})
</script>

<template>
  <div class="kitchen-sink-canvas">
    <BuilderCanvas :theme="theme" />
  </div>
</template>

<style scoped>
.kitchen-sink-canvas { height: 100vh; }
</style>
