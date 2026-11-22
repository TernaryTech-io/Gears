<script setup lang="ts">
// An environment's Workers, on its Environment page (Project-Build-Plan step 5): processes of the
// project's Worker, each with an id, the pools it runs (every pool when it names none) and how it
// runs each, kept in the environment's database. Gears starts and stops the ones it runs (with
// their output); one that runs elsewhere (another machine, Azure) is started there with its id,
// and shows here once it reports in. Settings apply when a Worker next starts.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type AppStatus, type EnvironmentSlug, type PoolSettings, type WorkerInfo, type WorkerInstance, type WorkerRunBy } from '../api'
import AppLog from './AppLog.vue'
import BuildLog from './BuildLog.vue'

const props = defineProps<{ projectId: string; kind: EnvironmentSlug; environmentName: string; canBuild: boolean; isDevelopment: boolean }>()
const toast = useToast()

const worker = ref<WorkerInfo | null>(null)
const run = ref<string | null>(null)
const error = ref('')
const output = ref<string | null>(null)

const color: Record<AppStatus, 'success' | 'warning' | 'neutral' | 'error'> = { Running: 'success', Starting: 'warning', Stopped: 'neutral', Failed: 'error' }

// Polled, as the app is: starts take a while, and builds and promotions restart a running Worker.
let timer: ReturnType<typeof setTimeout> | undefined
let unmounted = false
async function load() {
  try {
    worker.value = await api.worker(props.projectId, props.kind)
  } catch {
    // Keep polling through brief errors.
  }
  clearTimeout(timer)
  if (!unmounted) timer = setTimeout(load, 3000)
}
onMounted(load)
onBeforeUnmount(() => { unmounted = true; clearTimeout(timer) })
watch(() => props.kind, () => { worker.value = null; run.value = null; output.value = null; load() })

const pools = computed(() => worker.value?.workers ?? [])
const nodesOf = (pool: string) => pools.value.find(p => p.name === pool)?.nodes ?? []

// A Worker that runs elsewhere reports in with each pool's heartbeat; recent means it runs.
const reporting = (w: WorkerInstance) => w.reports.some(r => Date.now() - new Date(r.lastSeen).getTime() < 2 * 60_000)
const runsLabel = (w: WorkerInstance) => !w.enabled ? 'Off' : w.pools.length ? w.pools.join(', ') : 'Every pool'

async function start(w: WorkerInstance) {
  error.value = ''
  try {
    run.value = (await api.startWorkerInstance(props.projectId, props.kind, w.id)).run.id
    await load()
  } catch (e) {
    error.value = errorText(e, `The Worker ${w.id} could not start.`)
  }
}

async function stop(w: WorkerInstance) {
  error.value = ''
  try {
    worker.value = await api.stopWorkerInstance(props.projectId, props.kind, w.id)
    toast.add({ title: `Stopped the Worker ${w.id}.`, color: 'neutral', icon: 'player-stop' })
  } catch (e) {
    error.value = errorText(e, `The Worker ${w.id} could not be stopped.`)
  }
}

async function remove(w: WorkerInstance) {
  error.value = ''
  try {
    worker.value = await api.deleteWorker(props.projectId, props.kind, w.id)
    toast.add({ title: `Removed the Worker ${w.id}.`, color: 'neutral', icon: 'trash' })
  } catch (e) {
    error.value = errorText(e, `The Worker ${w.id} could not be removed.`)
  }
}

// Adding or changing a Worker.
interface Draft { id: string; runBy: WorkerRunBy; enabled: boolean; allPools: boolean; pools: string[]; settings: Record<string, PoolSettings> }
const editing = ref<Draft | null>(null)
const adding = ref(false)
const saving = ref(false)
const formError = ref('')
const defaults = (): PoolSettings => ({ enabled: true, concurrency: 4, batchSize: 2000 })
function openEditor(w?: WorkerInstance) {
  formError.value = ''
  adding.value = !w
  const settings: Record<string, PoolSettings> = {}
  for (const p of pools.value) settings[p.name] = { ...defaults(), ...(w?.settings[p.name] ?? {}) }
  editing.value = w
    ? { id: w.id, runBy: w.runBy, enabled: w.enabled, allPools: !w.pools.length, pools: [...w.pools], settings }
    : { id: '', runBy: 'Gears', enabled: true, allPools: true, pools: [], settings }
}
const editorOpen = computed({ get: () => !!editing.value, set: v => { if (!v) editing.value = null } })
const shownPools = computed(() => editing.value ? pools.value.filter(p => editing.value!.allPools || editing.value!.pools.includes(p.name)) : [])
function togglePool(name: string, on: boolean) {
  const d = editing.value!
  d.pools = on ? [...d.pools, name] : d.pools.filter(p => p !== name)
}
async function saveEditor() {
  const d = editing.value!
  saving.value = true
  formError.value = ''
  try {
    worker.value = await api.saveWorker(props.projectId, props.kind, d.id.trim(), {
      runBy: d.runBy, enabled: d.enabled, pools: d.allPools ? [] : d.pools, settings: d.settings
    })
    toast.add({
      title: adding.value ? `Added the Worker ${d.id}.` : `Saved the Worker ${d.id}.`,
      description: d.runBy === 'Gears' ? 'It applies when the Worker next starts.' : `Start it where it runs, with --worker-id ${d.id}.`,
      color: 'success', icon: 'check'
    })
    editing.value = null
  } catch (e) {
    formError.value = errorText(e, 'The Worker could not be saved.')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <TCard class="mb-0">
    <template #header>
      <div class="d-flex align-items-center gap-2">
        <h3 class="card-title">Workers</h3>
        <TBadge v-if="worker?.hasWorker" color="neutral" :label="String(worker.instances.length)" />
      </div>
    </template>
    <template v-if="canBuild && worker?.hasWorker" #actions>
      <TButton size="sm" color="neutral" variant="outline" icon="plus" label="Add a Worker" :disabled="!worker.environmentCommit" @click="openEditor()" />
    </template>

    <p v-if="worker && !worker.hasWorker" class="text-secondary mb-0">
      The Worker runs the project's pipelines. The project has one once its model has been saved.
    </p>

    <template v-else-if="worker">
      <TAlert v-if="error" color="error" :title="error" dismissible class="mb-3" @close="error = ''" />
      <TAlert v-for="file in worker.unreadable" :key="file" color="warning" :title="`A pipeline couldn't be read: ${file}`" class="mb-3" />

      <div class="details mb-3">
        <div class="text-secondary">Pipelines</div>
        <div>
          <span v-if="!worker.pipelines.length" class="text-secondary">None yet: pipelines are saved in <code>.gears/pipelines</code>.</span>
          <span v-for="name in worker.pipelines" :key="name" class="me-2"><TBadge color="neutral" :label="name" /></span>
        </div>
        <div class="text-secondary">Pools</div>
        <div>
          <span v-if="!pools.length" class="text-secondary">None yet: a node's Worker setting names its pool (default unless set).</span>
          <div v-for="p in pools" :key="p.name" class="small">
            <strong>{{ p.name }}</strong> <span class="text-secondary">· {{ p.nodes.length }} node{{ p.nodes.length === 1 ? '' : 's' }}: {{ p.nodes.join(', ') }}</span>
          </div>
        </div>
      </div>

      <div class="list-group list-group-flush border-top">
        <div v-for="w in worker.instances" :key="w.id" class="list-group-item px-0">
          <div class="d-flex flex-wrap align-items-start gap-2">
            <div class="flex-fill" style="min-width: 0">
              <div class="d-flex flex-wrap align-items-center gap-2">
                <strong>{{ w.id }}</strong>
                <TBadge v-if="w.runBy === 'Gears'" :color="color[w.status]" :label="w.status" />
                <TBadge v-else :color="reporting(w) ? 'success' : 'neutral'" :label="reporting(w) ? 'Reporting' : 'Not reporting'" />
                <span class="small text-secondary">{{ w.runBy === 'Gears' ? 'Gears runs it' : 'Runs elsewhere' }} · {{ runsLabel(w) }}</span>
              </div>
              <div v-if="w.runBy === 'Gears'" class="small text-secondary">
                <template v-if="w.commit && w.status !== 'Stopped'">Runs <code>{{ w.commit.slice(0, 7) }}</code><template v-if="w.started"> since {{ formatDate(w.started) }}</template>. </template>
                {{ w.wanted ? `Restarts ${isDevelopment ? 'on each Build' : 'on each promotion'}, and when Gears restarts.` : 'Runs only when started.' }}
              </div>
              <div v-else class="small text-secondary">
                Start it from the Worker's build (<code>build/build-script.ps1</code> publishes it to <code>artifacts/worker</code>):
                <code>dotnet *.Worker.dll --worker-id {{ w.id }}</code>, with {{ environmentName }}'s database in
                <code>TernaryData__DataSources__Database__Provider</code> and <code>__ConnectionString</code>.
              </div>
              <div v-for="r in w.reports" :key="`${r.machine}-${r.processId}`" class="small text-secondary">
                <TIcon name="server" /> {{ r.machine }} (process {{ r.processId }}) · {{ r.pools.join(', ') }} · last seen {{ formatDate(r.lastSeen) }}
              </div>
              <TAlert v-if="w.runBy === 'Gears' && w.status === 'Failed' && w.message" color="error" :title="w.message" class="mt-2 mb-0" />
              <TAlert v-else-if="w.runBy === 'Gears' && w.status === 'Running' && w.message" color="warning" icon="history" :title="w.message"
                description="Fix the problem in the build's log, then build again." class="mt-2 mb-0" />
            </div>
            <div v-if="canBuild" class="d-flex flex-wrap gap-1">
              <template v-if="w.runBy === 'Gears'">
                <TButton v-if="w.status === 'Running'" size="sm" color="neutral" icon="rotate-clockwise" label="Restart" :disabled="!worker.environmentCommit" @click="start(w)" />
                <TButton v-else size="sm" icon="player-play" label="Start" :loading="w.status === 'Starting'" :disabled="!worker.environmentCommit" @click="start(w)" />
                <TButton v-if="w.wanted || w.status === 'Running'" size="sm" color="neutral" variant="ghost" icon="player-stop" label="Stop" @click="stop(w)" />
                <TButton size="sm" color="neutral" variant="ghost" :icon="output === w.id ? 'chevron-up' : 'terminal-2'" :label="output === w.id ? 'Hide output' : 'Output'"
                  @click="output = output === w.id ? null : w.id" />
              </template>
              <TButton size="sm" color="neutral" variant="ghost" icon="pencil" label="Edit" :aria-label="`Edit the Worker ${w.id}`" @click="openEditor(w)" />
              <TButton v-if="w.id !== 'main'" size="sm" color="error" variant="ghost" icon="trash" :aria-label="`Remove the Worker ${w.id}`"
                :disabled="w.wanted || w.status === 'Running'" @click="remove(w)" />
            </div>
          </div>
          <div v-if="output === w.id" class="worker-output mt-2">
            <AppLog :project-id="projectId" :kind="kind" part="worker" :worker-id="w.id" />
          </div>
        </div>
      </div>

      <BuildLog v-if="run" :key="run" class="mt-3" :project-id="projectId" :run-id="run" @finished="load" />
    </template>
  </TCard>

  <TModal v-model:open="editorOpen" :title="adding ? 'Add a Worker' : `Worker ${editing?.id}`" size="lg">
    <div v-if="editing" class="vstack gap-3">
      <TAlert v-if="formError" color="error" :title="formError" class="mb-0" />
      <TFormField v-if="adding" label="Id" required description="Lower case letters, digits and dashes. A Worker is started with it (--worker-id).">
        <TInput v-model="editing.id" placeholder="west-2" />
      </TFormField>
      <TRadioGroup v-model="editing.runBy" legend="Who runs it" variant="cards" :items="[
        { value: 'Gears', label: 'Gears', description: `Gears starts it beside ${environmentName}'s app, and restarts it on each ${isDevelopment ? 'Build' : 'promotion'}.` },
        { value: 'Elsewhere', label: 'Elsewhere', description: 'Another machine, or Azure: started there with its id. It shows here once it reports in.' }]" />
      <TSwitch v-model="editing.enabled" label="It runs" description="Off, it starts but runs no pool." class="mb-0" />
      <div>
        <TSwitch v-model="editing.allPools" label="Every pool" description="Every pool the pipelines name, now and later. Off, only the ones chosen below." class="mb-2" />
        <div v-if="!editing.allPools" class="d-flex flex-wrap gap-3">
          <span v-if="!pools.length" class="small text-secondary">No pools yet.</span>
          <TCheckbox v-for="p in pools" :key="p.name" :model-value="editing.pools.includes(p.name)" :label="p.name" class="mb-0"
            @update:model-value="v => togglePool(p.name, !!v)" />
        </div>
      </div>
      <div v-if="shownPools.length" class="table-responsive">
        <table class="table table-vcenter mb-0">
          <thead><tr><th>Pool</th><th>Runs</th><th>At once</th><th>Claimed at once</th></tr></thead>
          <tbody>
            <tr v-for="p in shownPools" :key="p.name">
              <td><div class="fw-medium">{{ p.name }}</div><div class="small text-secondary">{{ nodesOf(p.name).join(', ') }}</div></td>
              <td><TSwitch v-model="editing.settings[p.name].enabled" :aria-label="`${editing.id || 'It'} runs ${p.name}`" class="mb-0" /></td>
              <td><TInputNumber v-model="editing.settings[p.name].concurrency" size="sm" :min="1" :max="64" :disabled="!editing.settings[p.name].enabled" style="width: 7rem"
                :aria-label="`Items of ${p.name} at once`" /></td>
              <td><TInputNumber v-model="editing.settings[p.name].batchSize" size="sm" :min="1" :max="100000" :disabled="!editing.settings[p.name].enabled" style="width: 8rem"
                :aria-label="`Items of ${p.name} claimed at once`" /></td>
            </tr>
          </tbody>
        </table>
      </div>
    </div>
    <template #footer>
      <TButton color="neutral" variant="ghost" label="Cancel" @click="editing = null" />
      <TButton icon="device-floppy" :label="adding ? 'Add' : 'Save'" :loading="saving" :disabled="!editing?.id.trim()" @click="saveEditor" />
    </template>
  </TModal>
</template>

<style scoped>
.details { display: grid; grid-template-columns: 8rem minmax(0, 1fr); gap: 0.75rem 1rem; }
.worker-output { height: 20rem; display: flex; }
</style>
