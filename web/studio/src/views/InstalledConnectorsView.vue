<script setup lang="ts">
// Administration › Connectors (Connectors C5): connector packages installed for the whole install,
// from the package feeds. An installed connector runs inside the Gears server (its storages in the
// File Explorer, its database kinds, credential tests and pickers) for the projects that add it, so
// only an administrator installs one: the page shows each package's id, version, authors and feed.
// Several versions of one package can be installed side by side; a project pins the one it adds.
// A version a project uses can't be removed.
import { computed, onMounted, ref } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type ConnectorInfo, type InstalledConnectorView, type PackageFeed } from '../api'
import StudioPage from '../components/StudioPage.vue'

const toast = useToast()
const installed = ref<InstalledConnectorView[]>([])
const feeds = ref<PackageFeed[]>([])
const error = ref('')
const loading = ref(false)

async function load() {
  loading.value = true
  try {
    installed.value = await api.installedConnectors()
  } catch (e) {
    error.value = errorText(e, 'The installed connectors couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
onMounted(async () => {
  await load()
  feeds.value = await api.packageFeeds().catch(() => [])
})

// ---- Install ----
const form = ref({ id: '', version: '', feed: '' })
const installing = ref(false)
const installError = ref('')
const feedItems = computed(() => [{ label: 'The first that has it', value: '' }, ...feeds.value.map(f => ({ label: f.name, value: f.name, description: f.source }))])

async function install() {
  installing.value = true
  installError.value = ''
  try {
    const view = await api.installConnector(form.value.id.trim(), form.value.version.trim() || null, form.value.feed || null)
    toast.add({ title: `Installed ${view.package.id} ${view.package.version}.`, description: 'Builders can add it to their projects now.', color: 'success', icon: 'check' })
    form.value = { id: '', version: '', feed: '' }
    await load()
  } catch (e) {
    installError.value = errorText(e, 'It couldn\'t be installed.')
  } finally {
    installing.value = false
  }
}

// ---- Remove ----
const removing = ref<string | null>(null)
async function remove(view: InstalledConnectorView) {
  if (!confirm(`Remove ${view.package.id} ${view.package.version}? Projects can't add it any more, and the server stops running it. Its files go once the server no longer holds them.`)) return
  removing.value = `${view.package.id}@${view.package.version}`
  try {
    await api.removeInstalledConnector(view.package.id, view.package.version)
    toast.add({ title: `Removed ${view.package.id} ${view.package.version}.`, color: 'success', icon: 'check' })
    await load()
  } catch (e) {
    error.value = errorText(e, 'It couldn\'t be removed.')
  } finally {
    removing.value = null
  }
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
</script>

<template>
  <StudioPage narrow title="Connectors"
    description="Connector packages installed for this Gears. They run inside the Gears server for the projects that add them, so install only packages you trust.">
    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-3" @close="error = ''" />

    <TCard title="Install from a feed" class="mb-3">
      <TAlert v-if="installError" color="error" :title="installError" class="mb-3" />
      <div class="d-flex flex-wrap gap-2 align-items-end">
        <TFormField label="Package id" class="mb-0 flex-fill">
          <TInput v-model="form.id" placeholder="Ternary.Gears.Connectors.GoogleDrive" aria-label="Package id" @keydown.enter="form.id.trim() && install()" />
        </TFormField>
        <TFormField label="Version" class="mb-0 version">
          <TInput v-model="form.version" placeholder="Newest stable" aria-label="Version" />
        </TFormField>
        <TFormField label="Feed" class="mb-0 feed">
          <TSelect v-model="form.feed" :items="feedItems" aria-label="Feed" />
        </TFormField>
        <TButton icon="download" label="Install" :loading="installing" :disabled="!form.id.trim()" @click="install" />
      </div>
      <div class="small text-secondary mt-2">
        It's restored with its dependencies and checked: it must be a connector built for this Gears or an older one. Feeds are set in Administration › Package feeds.
      </div>
    </TCard>

    <TCard flush>
      <div v-if="loading && !installed.length" class="p-3 small text-secondary">Reading the installed connectors…</div>
      <div v-else-if="!installed.length" class="p-3 small text-secondary">No connectors are installed yet.</div>
      <div v-for="view in installed" :key="`${view.package.id}@${view.package.version}`" class="d-flex align-items-start gap-3 p-3 border-bottom installed-row">
        <TIcon :name="view.connector?.icon || 'plug'" class="mt-1 text-secondary" />
        <div class="flex-grow-1 min-w-0">
          <div class="text-break">
            <span class="fw-medium">{{ view.connector?.name ?? view.package.name }}</span>
            <span class="small text-secondary ms-1">{{ view.package.id }} {{ view.package.version }}</span>
          </div>
          <div v-if="view.package.description" class="small text-secondary">{{ view.package.description }}</div>
          <div class="small text-secondary">
            <template v-if="view.package.authors">By {{ view.package.authors }}. </template>From {{ view.package.feed }}; installed by {{ view.package.installedBy }}, {{ formatDate(view.package.installed) }}.
          </div>
          <TAlert v-if="view.problem" color="warning" icon="alert-triangle" :title="view.problem" class="mt-2 mb-0" />
          <div v-if="view.connector" class="d-flex flex-wrap gap-1 mt-1">
            <TBadge v-for="part in provides(view.connector)" :key="part" color="neutral" variant="outline" :label="part" />
          </div>
          <div class="small text-secondary mt-1">
            {{ view.projects.length ? `Used by ${view.projects.join(', ')}.` : 'No project uses it.' }}
          </div>
        </div>
        <TButton size="sm" variant="ghost" color="error" icon="trash" square :aria-label="`Remove ${view.package.id} ${view.package.version}`"
          :disabled="view.projects.length > 0" :title="view.projects.length ? 'Projects use it: remove it from them first.' : 'Remove'"
          :loading="removing === `${view.package.id}@${view.package.version}`" @click="remove(view)" />
      </div>
    </TCard>

  </StudioPage>
</template>

<style scoped>
.installed-row:last-child { border-bottom: 0 !important; }
.min-w-0 { min-width: 0; }
.version { width: 9rem; }
.feed { width: 12rem; }
</style>
