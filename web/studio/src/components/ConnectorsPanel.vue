<script setup lang="ts">
// The connectors of the environment selected in the top bar (Connectors C5): the ones shipped with
// Gears, the ones installed for the install that this environment uses, and the project's own (its
// nodes/ projects and the packages it keeps), with what each provides. The server runs the shipped
// and installed ones itself (credential tests, pickers, storages in the File Explorer, database
// kinds); a project's own run in its Worker. Builders add an installed connector in Development:
// its package is kept in .gears/nodes as a commit, so the version is pinned and promoted with it.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type ConnectorInfo, type InstalledConnectorView } from '../api'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; canEdit: boolean }>()
const toast = useToast()

const connectors = ref<ConnectorInfo[]>([])
const loading = ref(false)
const error = ref('')
const inDevelopment = computed(() => session.environment === 'development')

async function load() {
  loading.value = true
  error.value = ''
  try {
    connectors.value = (await api.connectors(props.projectId, session.environment)).connectors
  } catch (e) {
    error.value = errorText(e, 'The connectors couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => session.environment, load, { immediate: true })

/** Where a connector comes from, and where it runs. */
function source(connector: ConnectorInfo) {
  if (connector.shipped) return { label: 'Shipped', color: 'neutral' as const, title: 'Ships with Gears: the server runs it.' }
  if (connector.installed) return { label: 'Installed', color: 'info' as const, title: 'Installed for this Gears by an administrator: the server runs it.' }
  return { label: 'Project', color: 'primary' as const, title: 'The project\'s own: it runs in the environment\'s Worker.' }
}

/** What a connector provides, as short labels. */
function provides(connector: ConnectorInfo) {
  const parts: string[] = []
  if (connector.credentials.length) parts.push(connector.credentials.length === 1 ? 'Credentials' : `${connector.credentials.length} credential shapes`)
  for (const storage of connector.storages) parts.push(`Storage: ${storage.name}`)
  for (const database of connector.databases ?? []) parts.push(`Database: ${database.name} (${database.provider})`)
  if (connector.nodeTypes.length) parts.push(`${connector.nodeTypes.length} ${connector.nodeTypes.length === 1 ? 'node' : 'nodes'}`)
  if (connector.options.length) parts.push(`${connector.options.length} ${connector.options.length === 1 ? 'picker' : 'pickers'}`)
  return parts
}

// ---- Add an installed connector (Development) ----
const addOpen = ref(false)
const installed = ref<InstalledConnectorView[]>([])
const choice = ref('')
const adding = ref(false)
const addError = ref('')

async function openAdd() {
  addOpen.value = true
  addError.value = ''
  choice.value = ''
  try {
    installed.value = (await api.installedConnectors()).filter(i => i.connector)
  } catch (e) {
    addError.value = errorText(e, 'The installed connectors couldn\'t be read.')
  }
}
const choices = computed(() => installed.value.map(i => ({
  label: `${i.connector?.name ?? i.package.name} ${i.package.version}`,
  value: `${i.package.id}@${i.package.version}`,
  description: `${i.package.id}${i.package.authors ? `, by ${i.package.authors}` : ''}`
})))
const chosen = computed(() => installed.value.find(i => `${i.package.id}@${i.package.version}` === choice.value) ?? null)

async function add() {
  if (!chosen.value) return
  adding.value = true
  addError.value = ''
  try {
    const added = await api.addInstalledConnector(props.projectId, chosen.value.package.id, chosen.value.package.version)
    toast.add({
      title: `Added ${added.id} ${added.version}.`,
      description: 'The server runs it now; the Worker and the app build with it next time.', color: 'success', icon: 'check'
    })
    addOpen.value = false
    await load()
  } catch (e) {
    addError.value = errorText(e, 'It couldn\'t be added.')
  } finally {
    adding.value = false
  }
}
</script>

<template>
  <div class="vstack gap-3">
    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0" @close="error = ''" />

    <TCard flush class="mb-0">
      <div class="d-flex flex-wrap align-items-center gap-2 p-3 border-bottom">
        <span class="small text-secondary">{{ connectors.length }} {{ connectors.length === 1 ? 'connector' : 'connectors' }} in {{ environmentName(session.environment) }}</span>
        <TButton v-if="canEdit && inDevelopment" class="ms-auto" icon="plus" label="Add an installed connector" @click="openAdd" />
        <span v-else-if="canEdit" class="ms-auto small text-secondary">Connectors are added in Development, and promoted here.</span>
      </div>
      <div v-if="loading && !connectors.length" class="p-3 small text-secondary">Reading the connectors…</div>
      <div v-for="connector in connectors" :key="connector.key" class="d-flex align-items-start gap-3 p-3 border-bottom">
        <TIcon :name="connector.icon || 'plug'" class="mt-1 text-secondary" />
        <div class="flex-grow-1 min-w-0">
          <div class="text-break">
            <span class="fw-medium">{{ connector.name }}</span>
            <span v-if="connector.version" class="small text-secondary ms-1">{{ connector.version }}</span>
            <TBadge :color="source(connector).color" variant="soft" class="ms-1" :label="source(connector).label" :title="source(connector).title" />
          </div>
          <div v-if="connector.description" class="small text-secondary">{{ connector.description }}</div>
          <div class="small text-secondary"><code>{{ connector.assembly }}</code></div>
          <div class="d-flex flex-wrap gap-1 mt-1">
            <TBadge v-for="part in provides(connector)" :key="part" color="neutral" variant="outline" :label="part" />
          </div>
        </div>
        <a v-if="connector.docsUrl" :href="connector.docsUrl" target="_blank" rel="noopener" class="btn btn-sm btn-ghost-secondary">Docs</a>
      </div>
      <div class="p-3 small text-secondary">
        A project's own connector is made with <code>gears connectors new</code> in its <code>nodes/</code> folder, and runs in its Worker.
        Connectors installed for this Gears are added here; an administrator installs them in Administration › Connectors.
      </div>
    </TCard>

    <TModal v-model:open="addOpen" title="Add an installed connector" size="sm"
      description="Its package is kept in .gears/nodes as a commit: the version is pinned, and promoted with the project.">
      <TAlert v-if="addError" color="error" :title="addError" class="mb-3" />
      <p v-if="!installed.length && !addError" class="text-secondary small mb-0">
        No connectors are installed for this Gears yet: an administrator installs them in Administration › Connectors.
      </p>
      <template v-else>
        <TFormField label="Connector" required>
          <TSelect v-model="choice" :items="choices" placeholder="Choose one" aria-label="Connector" />
        </TFormField>
        <div v-if="chosen?.connector" class="small text-secondary">
          <div v-if="chosen.connector.description">{{ chosen.connector.description }}</div>
          <div class="d-flex flex-wrap gap-1 mt-1">
            <TBadge v-for="part in provides(chosen.connector)" :key="part" color="neutral" variant="outline" :label="part" />
          </div>
        </div>
      </template>
      <template #footer="{ close }">
        <TButton color="neutral" label="Cancel" @click="close" />
        <TButton icon="plug" label="Add" :loading="adding" :disabled="!chosen" @click="add" />
      </template>
    </TModal>
  </div>
</template>

<style scoped>
.min-w-0 { min-width: 0; }
</style>
