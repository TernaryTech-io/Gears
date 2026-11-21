<script setup lang="ts">
// The History section: the build runs (saves, database updates, promotions, app starts) in the
// side panel, newest first, and the selected run's log filling the work area. "Commits" shows
// the repository's history instead, and "Automation" what people did to the environment's
// pipeline runs (started, cancelled, decided, reran, rolled back).
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, errorText, formatDate, type BuildRun, type Commit, type EnvironmentRunEventInfo } from '../api'
import { environmentName, session } from '../session'
import BuildLog from './BuildLog.vue'

const props = defineProps<{ projectId: string }>()
const emit = defineEmits<{ changed: [] }>()
const route = useRoute()
const router = useRouter()

const runs = ref<BuildRun[]>([])
const commits = ref<Commit[]>([])
const search = ref('')
const error = ref('')

// The selection is in the address (?run=…, or ?run=commits), so a log can be linked to.
const selected = computed(() => String(route.query.run ?? runs.value[0]?.id ?? 'commits'))
function select(id: string) {
  router.replace({ query: { ...route.query, run: id } })
}
const shown = computed(() => {
  const term = search.value.trim().toLowerCase()
  return term ? runs.value.filter(r => r.title.toLowerCase().includes(term) || r.commit?.startsWith(term)) : runs.value
})

// ---- Automation: what people did to the environment's pipeline runs ----
const automation = ref<EnvironmentRunEventInfo[]>([])
const automationError = ref('')
async function loadAutomation() {
  try {
    automation.value = await api.environmentRunHistory(props.projectId, session.environment)
    automationError.value = ''
  } catch (e) {
    automationError.value = errorText(e, 'What was done to the runs could not be read.')
  }
}
watch([() => session.environment, () => selected.value === 'automation'], ([, shown]) => { if (shown) loadAutomation() }, { immediate: true })
/** What an event says: "rolled back 2 items at map", "started it". */
function eventText(e: EnvironmentRunEventInfo) {
  const action = e.action.toLowerCase()
  if (e.action === 'Started') return `started a run of ${e.pipeline}`
  if (e.action === 'Cancelled') return `cancelled a run of ${e.pipeline} (${e.count} ${e.count === 1 ? 'item' : 'items'} stopped)`
  return `${action} ${e.count} ${e.count === 1 ? 'item' : 'items'}${e.nodeId ? ` at ${e.nodeId}` : ''} in ${e.pipeline}`
}

let timer: ReturnType<typeof setTimeout> | undefined
let unmounted = false
async function load() {
  try {
    ;[runs.value, commits.value] = await Promise.all([api.builds(props.projectId), api.commits(props.projectId)])
    error.value = ''
  } catch (e) {
    error.value = errorText(e, 'The history could not be loaded.')
  }
  // While something runs, keep the list current.
  if (!unmounted && runs.value.some(r => r.status === 'Running' || r.status === 'Queued'))
    timer = setTimeout(load, 3000)
}
onMounted(load)
onBeforeUnmount(() => { unmounted = true; clearTimeout(timer) })

// A run that was going has ended: refresh the list (and the project, for its new commit).
// A run's state as a dot: Tabler's status dots, pulsing while it runs.
const dot: Record<BuildRun['status'], string> = {
  Queued: 'bg-secondary', Running: 'bg-primary status-dot-animated', Succeeded: 'bg-success', Warning: 'bg-warning', Failed: 'bg-danger'
}

async function finished(run: BuildRun) {
  if (runs.value.find(r => r.id === run.id)?.status === run.status) return
  clearTimeout(timer)
  await load()
  emit('changed')
}
</script>

<template>
  <TSectionLayout title="History">
    <template #panel-header>
      <div class="p-3 border-bottom">
        <TInput v-model="search" icon="search" size="sm" placeholder="Search runs…" aria-label="Search runs" />
      </div>
    </template>
    <template #panel>
      <div class="t-panel-list">
        <button type="button" :class="['t-panel-list-item', { active: selected === 'commits' }]" @click="select('commits')">
          <TIcon name="git-commit" class="t-panel-list-icon" />
          <span class="flex-fill">Commits</span>
          <span class="t-panel-list-trailing">{{ commits.length }}</span>
        </button>
        <button type="button" :class="['t-panel-list-item', { active: selected === 'automation' }]" @click="select('automation')">
          <TIcon name="route-2" class="t-panel-list-icon" />
          <span class="flex-fill">Automation</span>
        </button>
      </div>
      <div class="t-panel-list">
        <div class="t-panel-list-heading">Runs</div>
        <p v-if="!shown.length" class="t-panel-list-empty">{{ runs.length ? 'No run matches.' : 'No runs yet. Saving the model starts one.' }}</p>
        <button v-for="r in shown" :key="r.id" type="button" :class="['t-panel-list-item align-items-start', { active: r.id === selected }]"
          :aria-current="r.id === selected || undefined" @click="select(r.id)">
          <span :class="['status-dot mt-2 flex-shrink-0', dot[r.status]]" :title="r.status" />
          <span class="flex-fill" style="min-width: 0">
            <span class="d-block text-truncate">{{ r.title }}</span>
            <span class="d-block text-truncate small text-secondary">{{ formatDate(r.started) }}</span>
          </span>
        </button>
      </div>
    </template>

    <TAlert v-if="error" color="error" :title="error" class="mb-0 flex-shrink-0" />

    <TCard v-if="selected === 'commits'" title="Commits" subtitle="The repository's history on Development: saves, pushes and Gears' own updates."
      flush class="flex-fill mb-0 d-flex flex-column" style="min-height: 0">
      <p v-if="!commits.length" class="card-body text-secondary mb-0">The repository is created by the first save.</p>
      <div v-else class="list-group list-group-flush overflow-auto">
        <div v-for="c in commits" :key="c.commit" class="list-group-item d-flex align-items-center gap-3 py-2">
          <code class="small flex-shrink-0">{{ c.commit.slice(0, 10) }}</code>
          <span class="text-truncate flex-fill" :title="c.subject">{{ c.subject }}</span>
          <span class="small text-secondary flex-shrink-0">{{ c.author }} · {{ formatDate(c.date) }}</span>
        </div>
      </div>
    </TCard>

    <TCard v-else-if="selected === 'automation'" title="Automation" :subtitle="`What people did to ${environmentName(session.environment)}'s pipeline runs, newest first.`"
      flush class="flex-fill mb-0 d-flex flex-column" style="min-height: 0">
      <TAlert v-if="automationError" color="error" :title="automationError" class="m-3 mb-0" />
      <p v-else-if="!automation.length" class="card-body text-secondary mb-0">Nothing yet: runs started, decided, rerun or rolled back show here.</p>
      <div v-else class="list-group list-group-flush overflow-auto">
        <div v-for="(e, i) in automation" :key="i" class="list-group-item py-2">
          <div class="d-flex align-items-center gap-3">
            <span class="text-truncate flex-fill"><strong>{{ e.by }}</strong> {{ eventText(e) }}</span>
            <code class="small flex-shrink-0" :title="e.runId">run {{ e.runId.slice(0, 8) }}</code>
            <span class="small text-secondary flex-shrink-0">{{ formatDate(e.at) }}</span>
          </div>
          <div v-if="e.details" class="small text-secondary text-truncate" :title="e.details">{{ e.details }}</div>
        </div>
      </div>
    </TCard>

    <TCard v-else class="flex-fill mb-0 d-flex flex-column run-card" style="min-height: 0">
      <BuildLog :key="selected" fill :project-id="projectId" :run-id="selected" @finished="finished" />
    </TCard>
  </TSectionLayout>
</template>

<style scoped>
.run-card :deep(.card-body) { display: flex; flex-direction: column; min-height: 0; }
</style>
