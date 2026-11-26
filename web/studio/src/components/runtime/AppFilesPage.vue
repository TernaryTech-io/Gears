<script setup lang="ts">
// The app's built-in Files page (File-Storage-Plan S7 step 6): the File Explorer over the app's own
// storage routes (Ternary.Data.Api's storage/… and files, through the proxy), so what someone sees
// and may do is the app's catalog's rules for them: their role and the categories' grants. It needs
// the app running; drives, folders, uploads, renames, moves and deletes are the explorer's own.
import { computed, ref, watch } from 'vue'
import type { ExplorerItem, ExplorerLocation, ExplorerProvider } from '@ternarytech-io/gears-ui'
import { appAddress, type EnvironmentSlug } from '../../api'
import { appExplorerProvider } from '../../explorerProvider'

const props = defineProps<{ projectId: string; environment: EnvironmentSlug; api: string; title: string; running: boolean; environmentName: string }>()

const address = ref<string | null>(null)
watch(() => [props.projectId, props.environment], async () => {
  address.value = null
  address.value = await appAddress(props.projectId, props.environment)
}, { immediate: true })
const provider = computed<ExplorerProvider | null>(() => address.value ? appExplorerProvider(props.projectId, props.environment, props.api, address.value) : null)
const location = ref<ExplorerLocation | null>(null)
const selection = ref<string[]>([])
watch(() => props.environment, () => { location.value = null; selection.value = [] })

function open(item: ExplorerItem) {
  if (address.value) window.open(`${address.value}${props.api}/files/${encodeURIComponent(item.id)}`, '_blank', 'noopener')
}
</script>

<template>
  <TEmpty v-if="!running" icon="player-pause" :title="`The app isn't running in ${environmentName}.`"
    description="Files are read through the running app. A Builder starts it from the Environment section." />
  <div v-else-if="provider" class="app-files">
    <TFileExplorer :key="`${environment}-${address}`" v-model:location="location" v-model:selection="selection" :provider="provider"
      :storage-key="`app-files-${projectId}`" :label="title" @open="open" />
  </div>
  <TSkeleton v-else :lines="6" />
</template>

<style scoped>
.app-files { height: calc(100vh - 12rem); min-height: 28rem; }
</style>
