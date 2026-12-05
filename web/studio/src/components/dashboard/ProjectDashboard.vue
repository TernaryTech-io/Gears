<script setup lang="ts">
// The project's dashboard (Project-Dashboard-Plan): where opening a project lands. A summary of the
// environment selected in the top bar, not a control center. Its name heads the page with its
// version; the app (with a project that has an Application) can be started and stopped from here.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type AppInfo, type AppStatus, type BuildRun, type ReleaseInfo } from '../../api'
import BuildLog from '../BuildLog.vue'
import { useAiStatus } from '../ai/aiStatus'
import DashboardAiPrompt from './DashboardAiPrompt.vue'
import DashboardChanges from './DashboardChanges.vue'
import DashboardVersions from './DashboardVersions.vue'
import DashboardWorkers from './DashboardWorkers.vue'
import { environmentIcon, session } from '../../session'

const props = defineProps<{ projectId: string; canBuild: boolean }>()
const router = useRouter()
const toast = useToast()

const kind = computed(() => session.environment)
const env = computed(() => session.environments.find(e => e.slug === kind.value) ?? null)
const error = ref('')

// ---- Ask AI about the models: Development's, for builders, when AI is available ----
const aiStatus = useAiStatus()
const isDevelopment = computed(() => env.value ? env.value.order === 0 : kind.value === 'development')
const showAi = computed(() => props.canBuild && isDevelopment.value && !!aiStatus.value?.available)
// A save by the AI is a new change, not built yet: the cards that show those read again.
const refreshed = ref(0)

// ---- The environment's version: its newest release ----
const releases = ref<ReleaseInfo[]>([])
const version = computed(() => releases.value[0] ?? null)
async function loadReleases() {
  try { releases.value = await api.releases(props.projectId, kind.value) } catch { releases.value = [] }
}

// ---- The app, polled: starts take a while, and saves and promotions restart it ----
const app = ref<AppInfo | null>(null)
// The start's build, to follow its log; it goes when the start succeeds, and stays when it fails.
const appRun = ref<string | null>(null)
let appTimer: ReturnType<typeof setTimeout> | undefined
let unmounted = false
async function loadApp() {
  clearTimeout(appTimer)
  if (session.hasApplication) {
    const asked = kind.value
    try {
      const info = await api.app(props.projectId, asked)
      if (asked === kind.value) app.value = info
    } catch {
      // Keep polling through brief errors.
    }
  }
  if (!unmounted) appTimer = setTimeout(loadApp, 3000)
}
onBeforeUnmount(() => { unmounted = true; clearTimeout(appTimer) })

watch(kind, () => {
  app.value = null
  appRun.value = null
  error.value = ''
  loadReleases()
  loadApp()
}, { immediate: true })

const appColor: Record<AppStatus, 'success' | 'warning' | 'neutral' | 'error'> = {
  Running: 'success', Starting: 'warning', Stopped: 'neutral', Failed: 'error'
}
const appDot: Record<AppStatus, string> = { Running: 'bg-success', Starting: 'bg-warning status-dot-animated', Failed: 'bg-danger', Stopped: 'bg-secondary' }
const openHref = computed(() => router.resolve({ name: 'app', params: { id: props.projectId, environment: kind.value } }).href)

function started(run: BuildRun) {
  if (run.status === 'Succeeded') appRun.value = null
  loadApp()
}
async function startApp() {
  error.value = ''
  try {
    appRun.value = (await api.startApp(props.projectId, kind.value)).run.id
    await loadApp()
  } catch (e) {
    error.value = errorText(e, 'The app could not start.')
  }
}
async function stopApp() {
  error.value = ''
  try {
    await api.stopApp(props.projectId, kind.value)
    appRun.value = null
    toast.add({ title: `Stopped the ${env.value?.name ?? kind.value} app.`, color: 'neutral', icon: 'player-stop' })
    await loadApp()
  } catch (e) {
    error.value = errorText(e, 'The app could not be stopped.')
  }
}
</script>

<template>
  <div class="vstack gap-4">
    <div class="d-flex align-items-center gap-3" data-testid="dashboard-heading">
      <span class="avatar avatar-lg bg-primary-lt fs-2"><TIcon :name="environmentIcon(kind)" /></span>
      <div class="min-w-0">
        <div class="d-flex align-items-center gap-2 flex-wrap">
          <h1 class="mb-0 dashboard-environment">{{ env?.name ?? kind }}</h1>
          <TBadge v-if="version" color="primary" :label="`v${version.number}`" />
        </div>
        <div class="text-secondary">
          <template v-if="env?.description">{{ env.description }} · </template>
          <template v-if="env?.appliedCommit">
            At <code>{{ env.appliedCommit.slice(0, 7) }}</code><template v-if="env.appliedAt">, since {{ formatDate(env.appliedAt) }}</template>
          </template>
          <template v-else>Nothing deployed here yet</template>
        </div>
      </div>
    </div>

    <TAlert v-if="error" color="error" :title="error" class="mb-0" />

    <DashboardAiPrompt v-if="showAi" :project-id="projectId" @saved="refreshed++" />

    <div class="row row-cards">
      <div v-if="session.hasApplication" class="col-lg-6">
        <TCard class="h-100 mb-0" data-testid="dashboard-app">
          <template #header>
            <div class="d-flex align-items-center gap-2">
              <TIcon name="app-window" class="text-secondary" />
              <h3 class="card-title">App</h3>
              <TBadge v-if="app" :color="appColor[app.status]" :label="app.status" />
            </div>
          </template>
          <template v-if="app" #actions>
            <TButton v-if="app.status === 'Running'" :href="openHref" target="_blank" size="sm" color="neutral" variant="ghost" icon="external-link" label="Open" />
            <template v-if="canBuild">
              <TButton v-if="app.status === 'Running'" size="sm" color="neutral" icon="rotate-clockwise" label="Restart" @click="startApp" />
              <TButton v-else size="sm" icon="player-play" label="Start" :loading="app.status === 'Starting'" :disabled="!env?.appliedCommit" @click="startApp" />
              <TButton v-if="app.wanted || app.status === 'Running'" size="sm" color="neutral" variant="ghost" icon="player-stop" label="Stop" @click="stopApp" />
            </template>
          </template>

          <div v-if="!app" class="text-secondary">Loading…</div>
          <template v-else>
            <div class="d-flex align-items-center gap-2">
              <span :class="['status-dot', appDot[app.status]]" />
              <span v-if="app.status === 'Running' && app.commit">
                Running <code>{{ app.commit.slice(0, 7) }}</code><span v-if="app.started" class="text-secondary"> since {{ formatDate(app.started) }}</span>
              </span>
              <span v-else-if="app.status === 'Starting'">Starting…</span>
              <span v-else-if="app.status === 'Failed'" class="text-danger">Failed</span>
              <span v-else class="text-secondary">{{ env?.appliedCommit ? 'Not running' : `Nothing deployed to ${env?.name ?? kind} yet` }}</span>
            </div>
            <div v-if="app.message" :class="['small mt-2', app.status === 'Failed' ? 'text-danger' : 'text-secondary']">{{ app.message }}</div>
            <div class="small text-secondary mt-2">{{ app.wanted ? 'Restarts on each build or promotion, and when Gears restarts.' : 'Runs only when started.' }}</div>
          </template>

          <BuildLog v-if="appRun" :key="appRun" class="mt-3" :project-id="projectId" :run-id="appRun" @finished="started" />
        </TCard>
      </div>
      <DashboardWorkers :project-id="projectId" :kind="kind" :can-build="canBuild" />
      <div class="col-lg-6">
        <DashboardVersions :key="`versions-${refreshed}`" :project-id="projectId" :kind="kind" :can-build="canBuild" />
      </div>
      <div class="col-lg-6">
        <DashboardChanges :key="`changes-${refreshed}`" :project-id="projectId" :kind="kind" />
      </div>
    </div>
  </div>
</template>

<style scoped>
.dashboard-environment { font-size: 1.75rem; line-height: 1.2; }
</style>
