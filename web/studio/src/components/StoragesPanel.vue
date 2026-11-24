<script setup lang="ts">
// The project's drives in the environment selected in the top bar: App files (the Project
// Database's own File Storage, always there), then each storage in .gears/storage.json, with
// whether its location is set here. Storages are added and saved in Development (a commit, no
// build) and promoted like the rest; each environment sets its own location, tests it, and makes
// a managed one's folder or bucket. Their files come with the File Explorer.
import { computed, ref, watch } from 'vue'
import { RouterLink } from 'vue-router'
import { useToast, type TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type StorageKind, type StorageScanView, type StorageView } from '../api'
import StorageModal from './StorageModal.vue'
import StorageLocationModal from './StorageLocationModal.vue'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; canEdit: boolean }>()
const toast = useToast()

const storages = ref<StorageView[]>([])
const scans = ref<Record<string, StorageScanView>>({})
const kinds = ref<StorageKind[]>([])
const loading = ref(false)
const error = ref('')
const busy = ref<string | null>(null)
const inDevelopment = computed(() => session.environment === 'development')

async function load() {
  loading.value = true
  error.value = ''
  try {
    const [list, scanned] = await Promise.all([
      api.storages(props.projectId, session.environment),
      api.storageScans(props.projectId, session.environment).catch(() => [] as StorageScanView[])
    ])
    storages.value = list.storages
    kinds.value = list.kinds
    scans.value = Object.fromEntries(scanned.map(s => [s.storage.toLowerCase(), s]))
  } catch (e) {
    error.value = errorText(e, 'The storages couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => session.environment, load, { immediate: true })

const unset = computed(() => storages.value.filter(s => !s.locationSet).length)
const columns: TableColumn<StorageView>[] = [
  { key: 'name', label: 'Storage' },
  { key: 'kind', label: 'Kind' },
  { key: 'location', label: `In ${environmentName(session.environment)}` },
  { key: 'scan', label: 'Last scan' },
  { key: 'actions', label: '', align: 'end' }
]

// ---- Add, edit, remove (Development) ----
const editorOpen = ref(false)
const editing = ref<StorageView | null>(null)
function add() {
  editing.value = null
  editorOpen.value = true
}
function edit(view: StorageView) {
  editing.value = view
  editorOpen.value = true
}
async function saved(view: StorageView, added: boolean) {
  await load()
  // A new storage's next step: where it is here.
  if (added)
    locate(storages.value.find(s => s.storage.name === view.storage.name) ?? view)
}
async function remove(view: StorageView) {
  const name = view.storage.name
  const index = scanOf(view)?.pipeline
  if (!confirm(`Remove ${name} from Development? Other environments keep it until promoted. Its locations stay in each environment's vault.`
    + (index ? ` Its Index pipeline, ${index}, stays: delete it on the Pipelines page if it's no longer wanted.` : ''))) return
  busy.value = name
  try {
    await api.deleteStorage(props.projectId, name)
    await load()
  } catch (e) {
    error.value = errorText(e, `${name} couldn't be removed.`)
  } finally {
    busy.value = null
  }
}

// ---- Scans (connected storages): the last one here, and Scan now ----
const scanOf = (view: StorageView) => scans.value[view.storage.name.toLowerCase()] ?? null
async function scanNow(view: StorageView) {
  const name = view.storage.name
  busy.value = name
  try {
    const started = await api.scanStorage(props.projectId, session.environment, name)
    toast.add({ title: `Scanning ${name}.`, description: `${started.pipeline} is running in the Worker: its counts show here when it's done.`, color: 'success', icon: 'refresh' })
  } catch (e) {
    error.value = errorText(e, `${name} couldn't be scanned.`)
  } finally {
    busy.value = null
  }
}

// ---- Location, Test (this environment) ----
const locationOpen = ref(false)
const locating = ref<StorageView | null>(null)
function locate(view: StorageView) {
  locating.value = view
  locationOpen.value = true
}
async function test(view: StorageView) {
  const name = view.storage.name
  busy.value = name
  try {
    const result = await api.testStorage(props.projectId, session.environment, name)
    toast.add({
      title: result.succeeded ? `${name} works.` : `${name} doesn't work.`, description: result.message,
      color: result.succeeded ? 'success' : 'warning', icon: result.succeeded ? 'circle-check' : 'alert-triangle'
    })
  } catch (e) {
    error.value = errorText(e, `${name} couldn't be tested.`)
  } finally {
    busy.value = null
  }
}
</script>

<template>
  <div class="vstack gap-3">
    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0" @close="error = ''" />
    <TAlert v-if="unset" color="warning" icon="alert-triangle" class="mb-0"
      :title="`${unset} ${unset === 1 ? 'storage has' : 'storages have'} no location in ${environmentName(session.environment)}.`"
      :description="canEdit ? 'Set where each is here: a folder, or a bucket. Until then the app can\'t use it here.' : 'A Builder sets where each is here.'" />

    <TCard flush class="mb-0">
      <div class="d-flex flex-wrap align-items-center gap-2 p-3">
        <span class="small text-secondary">{{ storages.length + 1 }} {{ storages.length ? 'drives' : 'drive' }}</span>
        <TButton v-if="canEdit && inDevelopment" class="ms-auto" icon="plus" label="Add storage" @click="add" />
        <span v-else-if="canEdit" class="ms-auto small text-secondary">Storages are added in Development, and promoted here.</span>
      </div>
      <div class="d-flex align-items-start gap-3 px-3 pb-3 border-bottom">
        <TIcon name="database" class="mt-1 text-secondary" />
        <div class="flex-grow-1">
          <div class="fw-medium">App files</div>
          <div class="small text-secondary">The Project Database's own File Storage: where File properties keep files until they're given a storage. Always there.</div>
        </div>
        <RouterLink :to="`/projects/${projectId}/files`" class="btn btn-sm btn-ghost-secondary">Files</RouterLink>
        <RouterLink :to="`/projects/${projectId}/storage`" class="btn btn-sm btn-ghost-secondary">Usage</RouterLink>
      </div>
      <div class="table-responsive">
        <TTable :rows="storages" :columns="columns" :row-key="r => r.storage.name" :loading="loading" class="mb-0"
          :empty="inDevelopment ? 'No storages yet: add a folder, a share or a bucket.' : `${environmentName(session.environment)} has no storages yet: they come with promotion.`">
          <template #name-cell="{ row }">
            <div class="text-break"><span class="fw-medium">{{ row.storage.name }}</span>
              <TBadge :color="row.storage.managed ? 'primary' : 'neutral'" variant="soft" class="ms-1"
                :label="row.storage.managed ? 'Managed' : 'Connected'"
                :title="row.storage.managed ? 'Only Gears and the app write it' : 'Managed elsewhere'" />
              <TBadge v-if="row.storage.readOnly" color="neutral" variant="outline" icon="lock" label="Read-only" class="ms-1" />
            </div>
            <div v-if="row.storage.description" class="small text-secondary">{{ row.storage.description }}</div>
            <div class="small text-secondary">
              <template v-if="row.storage.credential">Signs in with <code>{{ row.storage.credential }}</code>. </template>
              <template v-if="row.storage.maxUploadMb">Uploads up to {{ row.storage.maxUploadMb.toLocaleString() }} MB.</template>
            </div>
          </template>
          <template #kind-cell="{ row }">
            <template v-if="row.kind">
              <div>{{ row.kind.name }}</div>
              <div v-if="row.kind.integration" class="small text-secondary"><TIcon name="plug-connected" size="sm" /> {{ row.kind.integration }}</div>
            </template>
            <TBadge v-else color="warning" icon="alert-triangle" :label="row.storage.kind" title="This environment doesn't know this kind: is its integration added and built?" />
          </template>
          <template #location-cell="{ row }">
            <TBadge v-if="row.locationSet" color="success" variant="soft" icon="map-pin" label="Location set" />
            <TBadge v-else color="warning" label="No location" />
          </template>
          <template #scan-cell="{ row }">
            <span v-if="row.storage.managed" class="small text-secondary">Not scanned: only Gears writes it.</span>
            <template v-else-if="scanOf(row)?.unavailable"><span class="small text-secondary">{{ scanOf(row)!.unavailable }}</span></template>
            <template v-else-if="scanOf(row)?.lastFinishedAt || scanOf(row)?.startedAt">
              <div class="small text-nowrap">
                <template v-if="scanOf(row)!.startedAt && !scanOf(row)!.finishedAt && !scanOf(row)!.error"><TIcon name="loader-2" /> Running since {{ formatDate(scanOf(row)!.startedAt!) }}</template>
                <template v-else-if="scanOf(row)!.lastFinishedAt">{{ formatDate(scanOf(row)!.lastFinishedAt!) }}</template>
              </div>
              <div v-if="scanOf(row)!.lastFinishedAt" class="small text-secondary">
                {{ scanOf(row)!.seen.toLocaleString() }} seen · {{ scanOf(row)!.added.toLocaleString() }} new · {{ scanOf(row)!.changed.toLocaleString() }} changed · {{ scanOf(row)!.removed.toLocaleString() }} gone
              </div>
              <div v-if="scanOf(row)!.error" class="small text-danger" :title="scanOf(row)!.error!"><TIcon name="alert-triangle" /> Failed: {{ scanOf(row)!.error }}</div>
            </template>
            <span v-else class="small text-secondary">Not scanned yet{{ scanOf(row)?.pipeline ? '' : ': it has no Index pipeline' }}.</span>
          </template>
          <template #actions-cell="{ row }">
            <div v-if="canEdit" class="d-flex justify-content-end gap-1">
              <TButton v-if="!row.storage.managed && row.locationSet && scanOf(row)?.pipeline" size="sm" variant="ghost" color="neutral" icon="refresh" square
                :loading="busy === row.storage.name" :aria-label="`Scan ${row.storage.name} now`"
                :title="`Scan now: ${scanOf(row)!.pipeline} in the Worker`" @click="scanNow(row)" />
              <TButton v-if="row.locationSet" size="sm" variant="ghost" color="neutral" icon="plug-connected" square :loading="busy === row.storage.name"
                :aria-label="`Test ${row.storage.name}`" title="Test: open it and list its top" @click="test(row)" />
              <TButton size="sm" variant="ghost" color="neutral" icon="map-pin" square :disabled="!row.kind"
                :aria-label="`Location of ${row.storage.name}`" :title="`Where it is in ${environmentName(session.environment)}`" @click="locate(row)" />
              <template v-if="inDevelopment">
                <TButton size="sm" variant="ghost" color="neutral" icon="pencil" square :aria-label="`Edit ${row.storage.name}`" title="Edit" @click="edit(row)" />
                <TButton size="sm" variant="ghost" color="error" icon="trash" square :disabled="busy === row.storage.name"
                  :aria-label="`Remove ${row.storage.name}`" title="Remove" @click="remove(row)" />
              </template>
            </div>
          </template>
        </TTable>
      </div>
    </TCard>

    <StorageModal v-model:open="editorOpen" :project-id="projectId" :storage="editing" :kinds="kinds" @saved="saved" />
    <StorageLocationModal v-model:open="locationOpen" :project-id="projectId" :storage="locating" @saved="load" />
  </div>
</template>
