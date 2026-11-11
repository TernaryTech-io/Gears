<script setup lang="ts">
// The App Builder's Page Builder, laid out like Retool's editor: components on the left, the
// page's 12-column canvas in the middle, the selection's properties on the right. Pages are saved
// to .gears/pages/ and promoted with the project (PageEndpoints). This loads the component types;
// the builder itself is BuilderWorkspace.
import { onMounted, ref } from 'vue'
import { api, errorText, type ComponentCatalog, type Project } from '../api'
import BuilderWorkspace from './pages/BuilderWorkspace.vue'

defineProps<{ project: Project; kind?: 'page' | 'module' }>()
const catalog = ref<ComponentCatalog | null>(null)
const error = ref('')

onMounted(async () => {
  try {
    catalog.value = await api.componentCatalog()
  } catch (e) {
    error.value = errorText(e, 'The Page Builder could not be loaded.')
  }
})
</script>

<template>
  <BuilderWorkspace v-if="catalog" :project="project" :catalog="catalog" :kind="kind ?? 'page'" />
  <div v-else class="p-3">
    <TAlert v-if="error" color="error" :title="error" class="mb-0" />
    <TSkeleton v-else class="w-100" style="height: 20rem" />
  </div>
</template>
