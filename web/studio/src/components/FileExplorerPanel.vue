<script setup lang="ts">
// File Storage › Files (File-Storage-Plan S7 step 5): the File Explorer across every drive of the
// environment in the top bar (App files and the storages), on the Gears server's explorer routes
// and the caller's rules; its info panel (ExplorerInfo) has a file's details, file type and fields,
// tags, linked records and history. Browse is the explorer; Lists keeps the flat views (data
// sources' files, orphaned, missing, deleted ones to restore or purge).
import { computed, ref, watch } from 'vue'
import { useToast, type ContextMenuItem, type ExplorerItem, type ExplorerLocation } from '@ternarytech-io/gears-ui'
import { api, type ExplorerActionView, type RecordModel } from '../api'
import { gearsExplorerProvider } from '../explorerProvider'
import { actionMenu, runAction } from '../explorerActions'
import { viewExplorerFile } from '../fileViewer'
import { environmentName, session } from '../session'
import ExplorerInfo from './ExplorerInfo.vue'
import FilesPanel from './FilesPanel.vue'

const props = defineProps<{ projectId: string; canEdit: boolean; canPurge: boolean }>()

const view = ref<'browse' | 'lists'>('browse')
const views = [{ value: 'browse', label: 'Browse' }, { value: 'lists', label: 'Lists' }]
const provider = gearsExplorerProvider(props.projectId, () => session.environment)
const location = ref<ExplorerLocation | null>(null)
const selection = ref<string[]>([])
const infoTab = ref<'details' | 'metadata' | 'tags' | 'links' | 'history'>('details')
const explorerKey = ref(0)

// The file type models (for Set file type…) and every model (for Link to record…).
const types = ref<RecordModel[]>([])
const models = ref<string[]>([])
watch(() => props.projectId, async () => {
  const model = await api.model(props.projectId).catch(() => null)
  types.value = (model?.document.models ?? []).filter(m => m.fileType && m.name).sort((a, b) => a.name.localeCompare(b.name))
  models.value = (model?.document.models ?? []).filter(m => m.name && !m.shape && !m.embedded).map(m => m.name).sort()
}, { immediate: true })
// Another environment: its own drives, from the top, and its Explorer actions (Run workflow…).
const actions = ref<ExplorerActionView[]>([])
watch(() => session.environment, async (now, before) => {
  if (before !== undefined) {
    location.value = null
    selection.value = []
    explorerKey.value++
  }
  actions.value = await api.explorerActions(props.projectId, now).catch(() => [])
}, { immediate: true })
const toast = useToast()
async function run(action: ExplorerActionView, items: ExplorerItem[]) {
  const outcome = await runAction(props.projectId, session.environment, action, items)
  toast.add({ ...outcome, icon: outcome.color === 'success' ? 'check' : 'alert-triangle' })
  explorerKey.value++
}

// The menu's own: a file's type, tags and links open the info panel's tab.
const menu = (items: ExplorerItem[]): ContextMenuItem[][] => [
  ...(items.length === 1 && !items[0]!.folder
    ? [[
        { label: 'Set file type…', icon: 'file-description', onSelect: () => { infoTab.value = 'metadata' } },
        { label: 'Tags…', icon: 'tags', onSelect: () => { infoTab.value = 'tags' } },
        { label: 'Link to record…', icon: 'link', onSelect: () => { infoTab.value = 'links' } }
      ]]
    : []),
  ...actionMenu(actions.value, items, run)
]
// A file opens in the viewer, beside the others in its folder.
const open = (item: ExplorerItem, at: ExplorerLocation) => viewExplorerFile(provider, item, at)
const title = computed(() => `${environmentName(session.environment)}'s files`)
</script>

<template>
  <div class="vstack gap-3">
    <div class="d-flex align-items-center gap-3">
      <TTabs v-model="view" :items="views" />
      <span class="small text-secondary ms-auto">{{ title }}</span>
    </div>
    <div v-if="view === 'browse'" class="file-explorer-page">
      <TFileExplorer :key="explorerKey" v-model:location="location" v-model:selection="selection" :provider="provider" :menu="menu"
        storage-key="studio-files" :label="title" @open="open">
        <template #info="{ items }">
          <ExplorerInfo v-model:tab="infoTab" :project-id="projectId" :environment="session.environment" :items="items" :types="types" :models="models"
            :can-edit="canEdit" @changed="explorerKey++" />
        </template>
      </TFileExplorer>
    </div>
    <FilesPanel v-else :project-id="projectId" :can-edit="canEdit" :can-purge="canPurge" />
  </div>
</template>

<style scoped>
.file-explorer-page { height: calc(100vh - 13rem); min-height: 28rem; }
</style>
