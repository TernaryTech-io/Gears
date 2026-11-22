<script setup lang="ts">
// An environment's Worker, on its Environment page: the process Gears runs beside the app to run
// the project's pipelines (start, stop, output), the pipelines at the environment's commit, and
// the workers they name, with how each runs in this environment (on or off, how many items at
// once, how many claimed at once). Settings apply when the Worker next starts.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type AppStatus, type EnvironmentSlug, type WorkerChange, type WorkerInfo } from '../api'
import AppLog from './AppLog.vue'
import BuildLog from './BuildLog.vue'

const props = defineProps<{ projectId: string; kind: EnvironmentSlug; environmentName: string; canBuild: boolean; isDevelopment: boolean }>()
const toast = useToast()

const worker = ref<WorkerInfo | null>(null)
const run = ref<string | null>(null)
const error = ref('')
const drafts = ref<WorkerChange[]>([])
const saving = ref(false)
const showOutput = ref(false)

const color: Record<AppStatus, 'success' | 'warning' | 'neutral' | 'error'> = { Running: 'success', Starting: 'warning', Stopped: 'neutral', Failed: 'error' }

// Polled, as the app is: starts take a while, and saves and promotions restart a running Worker.
let timer: ReturnType<typeof setTimeout> | undefined
let unmounted = false
async function load() {
  try {
    const fresh = await api.worker(props.projectId, props.kind)
    // Keep what's being edited; take the rest.
    if (!changed.value) drafts.value = fresh.workers.map(({ name, enabled, concurrency, batchSize }) => ({ name, enabled, concurrency, batchSize }))
    worker.value = fresh
  } catch {
    // Keep polling through brief errors.
  }
  clearTimeout(timer)
  if (!unmounted) timer = setTimeout(load, 3000)
}
onMounted(load)
onBeforeUnmount(() => { unmounted = true; clearTimeout(timer) })
watch(() => props.kind, () => { worker.value = null; drafts.value = []; run.value = null; load() })

const changed = computed(() => !!worker.value && drafts.value.some(d => {
  const w = worker.value!.workers.find(x => x.name === d.name)
  return !w || w.enabled !== d.enabled || w.concurrency !== d.concurrency || w.batchSize !== d.batchSize
}))
const nodesOf = (name: string) => worker.value?.workers.find(w => w.name === name)?.nodes ?? []

async function start() {
  error.value = ''
  try {
    run.value = (await api.startWorker(props.projectId, props.kind)).run.id
    await load()
  } catch (e) {
    error.value = errorText(e, 'The Worker could not start.')
  }
}

async function stop() {
  error.value = ''
  try {
    worker.value = await api.stopWorker(props.projectId, props.kind)
    toast.add({ title: `Stopped the ${props.environmentName} Worker.`, color: 'neutral', icon: 'player-stop' })
  } catch (e) {
    error.value = errorText(e, 'The Worker could not be stopped.')
  }
}

async function save() {
  saving.value = true
  error.value = ''
  try {
    worker.value = await api.saveWorkerSettings(props.projectId, props.kind, drafts.value)
    drafts.value = worker.value.workers.map(({ name, enabled, concurrency, batchSize }) => ({ name, enabled, concurrency, batchSize }))
    toast.add({
      title: 'Saved the workers\' settings.',
      description: worker.value.status === 'Running' ? 'Restart the Worker to use them.' : 'They apply when the Worker starts.',
      color: 'success', icon: 'check'
    })
  } catch (e) {
    error.value = errorText(e, 'The settings could not be saved.')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <TCard class="mb-0">
    <template #header>
      <div class="d-flex align-items-center gap-2">
        <h3 class="card-title">Worker</h3>
        <TBadge v-if="worker?.hasWorker" :color="color[worker.status]" :label="worker.status" />
      </div>
    </template>
    <template v-if="canBuild && worker?.hasWorker" #actions>
      <TButton v-if="worker.status === 'Running'" size="sm" color="neutral" icon="rotate-clockwise" label="Restart" :disabled="!worker.environmentCommit" @click="start" />
      <TButton v-else size="sm" icon="player-play" label="Start" :loading="worker.status === 'Starting'" :disabled="!worker.environmentCommit" @click="start" />
      <TButton v-if="worker.wanted || worker.status === 'Running'" size="sm" color="neutral" variant="ghost" icon="player-stop" label="Stop" @click="stop" />
    </template>

    <p v-if="worker && !worker.hasWorker" class="text-secondary mb-0">
      The Worker runs the project's pipelines. Gears makes it once the project's model has been saved.
    </p>

    <template v-else-if="worker">
      <TAlert v-if="error" color="error" :title="error" class="mb-3" />
      <TAlert v-if="worker.status === 'Failed' && worker.message" color="error" :title="worker.message" class="mb-3" />
      <TAlert v-else-if="worker.status === 'Running' && worker.message" color="warning" icon="history" :title="worker.message"
        description="Fix the problem in the build's log, then build again." class="mb-3" />
      <TAlert v-for="file in worker.unreadable" :key="file" color="warning" :title="`A pipeline couldn't be read: ${file}`" class="mb-3" />

      <div class="details mb-3">
        <div class="text-secondary">Runs</div>
        <div>
          <template v-if="worker.commit && worker.status !== 'Stopped'"><code>{{ worker.commit.slice(0, 7) }}</code>
            <span v-if="worker.started" class="ms-1 small text-secondary">since {{ formatDate(worker.started) }}</span></template>
          <span v-else class="text-secondary">{{ worker.environmentCommit ? 'Not running' : `Nothing deployed to ${environmentName} yet` }}</span>
        </div>
        <div class="text-secondary">Pipelines</div>
        <div>
          <span v-if="!worker.pipelines.length" class="text-secondary">None yet: pipelines are saved in <code>.gears/pipelines</code>.</span>
          <span v-for="name in worker.pipelines" :key="name" class="me-2"><TBadge color="neutral" :label="name" /></span>
        </div>
        <div class="text-secondary">Restarts</div>
        <div class="text-secondary">{{ worker.wanted ? `${isDevelopment ? 'On each Build' : 'On each promotion'}, and when Gears restarts.` : 'Only when started.' }}</div>
      </div>

      <template v-if="worker.workers.length">
        <div class="fw-medium mb-1">Workers in {{ environmentName }}</div>
        <div class="small text-secondary mb-2">
          The pools the pipelines' nodes name. Each environment sets its own: Production can run more at once than Development.
        </div>
        <div class="table-responsive">
          <table class="table table-vcenter mb-2">
            <thead>
              <tr><th>Worker</th><th>Runs here</th><th>At once</th><th>Claimed at once</th></tr>
            </thead>
            <tbody>
              <tr v-for="draft in drafts" :key="draft.name">
                <td>
                  <div class="fw-medium">{{ draft.name }}</div>
                  <div class="small text-secondary">{{ nodesOf(draft.name).length }} node{{ nodesOf(draft.name).length === 1 ? '' : 's' }}: {{ nodesOf(draft.name).join(', ') }}</div>
                </td>
                <td><TSwitch v-model="draft.enabled" :disabled="!canBuild" :aria-label="`${draft.name} runs in ${environmentName}`" class="mb-0" /></td>
                <td><TInputNumber v-model="draft.concurrency" size="sm" :min="1" :max="256" :disabled="!canBuild || !draft.enabled" style="width: 7rem"
                  :aria-label="`Items ${draft.name} runs at once`" /></td>
                <td><TInputNumber v-model="draft.batchSize" size="sm" :min="1" :max="100000" :disabled="!canBuild || !draft.enabled" style="width: 8rem"
                  :aria-label="`Items ${draft.name} claims at once`" /></td>
              </tr>
            </tbody>
          </table>
        </div>
        <div v-if="canBuild" class="d-flex justify-content-end">
          <TButton size="sm" label="Save" :loading="saving" :disabled="!changed" @click="save" />
        </div>
      </template>

      <BuildLog v-if="run" :key="run" class="mt-3" :project-id="projectId" :run-id="run" @finished="load" />

      <template v-if="canBuild">
        <TButton size="sm" variant="ghost" color="neutral" :icon="showOutput ? 'chevron-up' : 'chevron-down'"
          :label="showOutput ? 'Hide its output' : 'Show its output'" class="mt-2" @click="showOutput = !showOutput" />
        <div v-if="showOutput" class="worker-output mt-2">
          <AppLog :project-id="projectId" :kind="kind" part="worker" />
        </div>
      </template>
    </template>
  </TCard>
</template>

<style scoped>
.details { display: grid; grid-template-columns: 8rem minmax(0, 1fr); gap: 0.75rem 1rem; }
.worker-output { height: 20rem; display: flex; }
</style>
