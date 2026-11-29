<script setup lang="ts">
// The dashboard's Workers card (Project-Dashboard-Plan step 3): how many of the environment's Workers
// run, then a row per Worker with its status and commit, and play or stop for the ones Gears runs.
// A Worker that runs elsewhere counts as running while it reports in. Adding and changing them stays
// on the Environment page (WorkerCard), which the card links to. Shown only for projects with a Worker.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type AppStatus, type BuildRun, type EnvironmentSlug, type WorkerInfo, type WorkerInstance } from '../../api'
import BuildLog from '../BuildLog.vue'

const props = defineProps<{ projectId: string; kind: EnvironmentSlug; canBuild: boolean }>()
const toast = useToast()

const worker = ref<WorkerInfo | null>(null)
// The start's build, to follow its log; it goes when the start succeeds, and stays when it fails.
const run = ref<string | null>(null)
const error = ref('')

// Polled, as the app is: starts take a while, and builds and promotions restart a running Worker.
let timer: ReturnType<typeof setTimeout> | undefined
let unmounted = false
async function load() {
  clearTimeout(timer)
  const asked = props.kind
  try {
    const info = await api.worker(props.projectId, asked)
    if (asked === props.kind) worker.value = info
  } catch {
    // Keep polling through brief errors.
  }
  if (!unmounted) timer = setTimeout(load, 3000)
}
onBeforeUnmount(() => { unmounted = true; clearTimeout(timer) })
watch(() => props.kind, () => { worker.value = null; run.value = null; error.value = ''; load() }, { immediate: true })

const color: Record<AppStatus, 'success' | 'warning' | 'neutral' | 'error'> = { Running: 'success', Starting: 'warning', Stopped: 'neutral', Failed: 'error' }
const dot: Record<AppStatus, string> = { Running: 'bg-success', Starting: 'bg-warning status-dot-animated', Failed: 'bg-danger', Stopped: 'bg-secondary' }

const reporting = (w: WorkerInstance) => w.reports.some(r => Date.now() - new Date(r.lastSeen).getTime() < 2 * 60_000)
const running = (w: WorkerInstance) => w.runBy === 'Gears' ? w.status === 'Running' : reporting(w)
const instances = computed(() => worker.value?.instances ?? [])
const summary = computed(() => {
  const count = instances.value.length
  return `${count} Worker${count === 1 ? '' : 's'}, ${instances.value.filter(running).length} running`
})

async function start(w: WorkerInstance) {
  error.value = ''
  try {
    run.value = (await api.startWorkerInstance(props.projectId, props.kind, w.id)).run.id
    await load()
  } catch (e) {
    error.value = errorText(e, `The Worker ${w.id} could not start.`)
  }
}
function started(result: BuildRun) {
  if (result.status === 'Succeeded') run.value = null
  load()
}
async function stop(w: WorkerInstance) {
  error.value = ''
  try {
    worker.value = await api.stopWorkerInstance(props.projectId, props.kind, w.id)
    run.value = null
    toast.add({ title: `Stopped the Worker ${w.id}.`, color: 'neutral', icon: 'player-stop' })
  } catch (e) {
    error.value = errorText(e, `The Worker ${w.id} could not be stopped.`)
  }
}
</script>

<template>
  <!-- Its own column of the dashboard's grid, so a project without a Worker leaves no gap. -->
  <div v-if="worker?.hasWorker" class="col-lg-6">
  <TCard class="h-100 mb-0" data-testid="dashboard-workers">
    <template #header>
      <div class="d-flex align-items-center gap-2">
        <TIcon name="cpu" class="text-secondary" />
        <h3 class="card-title">Workers</h3>
        <span class="text-secondary small">{{ summary }}</span>
      </div>
    </template>
    <template #actions>
      <TButton :to="`/projects/${projectId}/environments`" size="sm" color="neutral" variant="ghost" icon="settings" label="Manage" />
    </template>

    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-3" @close="error = ''" />
    <p v-if="!instances.length" class="text-secondary mb-0">No Workers in this environment.</p>
    <div v-else class="list-group list-group-flush">
      <div v-for="w in instances" :key="w.id" class="list-group-item px-0 py-2" :data-testid="`worker-${w.id}`">
        <div class="d-flex align-items-center gap-2">
          <span :class="['status-dot', w.runBy === 'Gears' ? dot[w.status] : reporting(w) ? 'bg-success' : 'bg-secondary']" />
          <strong class="flex-shrink-0">{{ w.id }}</strong>
          <TBadge v-if="w.runBy === 'Gears'" :color="color[w.status]" :label="w.status" />
          <TBadge v-else :color="reporting(w) ? 'success' : 'neutral'" :label="reporting(w) ? 'Reporting' : 'Not reporting'" />
          <TBadge v-if="!w.enabled" color="neutral" label="Off" />
          <span class="small text-secondary text-truncate flex-fill min-w-0">
            <template v-if="w.runBy === 'Gears' && w.commit && w.status !== 'Stopped'">
              <code>{{ w.commit.slice(0, 7) }}</code><template v-if="w.started"> since {{ formatDate(w.started) }}</template>
            </template>
            <template v-else-if="w.runBy !== 'Gears'">Runs elsewhere</template>
          </span>
          <div v-if="canBuild && w.runBy === 'Gears'" class="d-flex gap-1 flex-shrink-0">
            <TButton v-if="w.status === 'Running'" size="sm" color="neutral" icon="rotate-clockwise" label="Restart" :aria-label="`Restart the Worker ${w.id}`"
              :disabled="!worker.environmentCommit" @click="start(w)" />
            <TButton v-else size="sm" icon="player-play" label="Start" :aria-label="`Start the Worker ${w.id}`" :loading="w.status === 'Starting'"
              :disabled="!worker.environmentCommit" @click="start(w)" />
            <TButton v-if="w.wanted || w.status === 'Running'" size="sm" color="neutral" variant="ghost" icon="player-stop" label="Stop"
              :aria-label="`Stop the Worker ${w.id}`" @click="stop(w)" />
          </div>
        </div>
        <div v-if="w.runBy === 'Gears' && w.message" :class="['small mt-1', w.status === 'Failed' ? 'text-danger' : 'text-secondary']">{{ w.message }}</div>
      </div>
    </div>

    <BuildLog v-if="run" :key="run" class="mt-3" :project-id="projectId" :run-id="run" @finished="started" />
  </TCard>
  </div>
</template>
