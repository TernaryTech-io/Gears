<script setup lang="ts">
// The Environment section's overview: the project's environments in promote order in the side
// panel (Development first, then each one promoted from the one before), the one selected (in the
// top bar or the panel) filling the work area: its app (start, stop, output; its version and its
// address, /apps/{environment}/{stub}/, whose stub Owners name), its Worker (WorkerCard), database, releases and what
// promoting would bring. Saves land on Development; Builders promote a commit to the next
// environment, and start and stop the apps Gears runs for each. A release is numbered each time
// an environment's database is brought to a commit: its newest is the environment's version.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useToast } from '@ternarytech-io/gears-ui'
import {
  api, errorText, formatDate,
  type AppInfo, type AppStatus, type AppStub, type EnvironmentInfo, type EnvironmentSlug, type Project, type PromotionPlan, type ReleaseInfo
} from '../api'
import AppLog from './AppLog.vue'
import BuildLog from './BuildLog.vue'
import PromoteDialog from './PromoteDialog.vue'
import WorkerCard from './WorkerCard.vue'
import { environmentIcon, selectEnvironment, session } from '../session'

const props = defineProps<{ project: Project }>()
const emit = defineEmits<{ changed: [] }>()
const route = useRoute()
const router = useRouter()
const toast = useToast()

const environments = ref<EnvironmentInfo[]>([])
const plans = ref<Partial<Record<EnvironmentSlug, PromotionPlan>>>({})
const error = ref('')
const promoteOpen = ref(false)
const updateRun = ref<string | null>(null)
const apps = ref<Partial<Record<EnvironmentSlug, AppInfo>>>({})
const appRun = ref<{ kind: EnvironmentSlug; id: string } | null>(null)

// The environment selected in the top bar; the side panel selects too. Old links with ?env= still
// select theirs.
const selected = computed<EnvironmentSlug>(() => session.environment)
const select = selectEnvironment
const linked = String(route.query.env ?? '').toLowerCase()
if (linked && session.environments.some(e => e.slug === linked)) {
  selectEnvironment(linked)
  router.replace({ query: { ...route.query, env: undefined } })
}

const canBuild = computed(() => ['Builder', 'Developer', 'Owner'].includes(props.project.role))
const isOwner = computed(() => props.project.role === 'Owner')
// What an environment is for: its description, else what promoting it means.
function blurb(slug: EnvironmentSlug) {
  const e = info(slug)
  if (e?.description) return e.description
  if (!e || e.order === 0) return 'Studio saves and CLI pushes land here, and its database is migrated with each one.'
  const source = environments.value.find(o => o.order < e.order && !environments.value.some(m => m.order > o.order && m.order < e.order))
  return `Promoted from ${source?.name ?? 'the environment before it'}.`
}

async function load() {
  error.value = ''
  try {
    const list = await api.environments(props.project.id)
    environments.value = list
    // Every environment after Development is promoted to; one plan failing leaves the others.
    const promoted = await Promise.allSettled(list.filter(e => e.order > 0).map(e => api.promotion(props.project.id, e.slug)))
    plans.value = Object.fromEntries(promoted.flatMap(r => r.status === 'fulfilled' ? [[r.value.target, r.value]] : []))
  } catch (e) {
    error.value = errorText(e, 'The environments could not be loaded.')
  }
  await loadReleases()
}
onMounted(load)

// ---- Releases: the selected environment's, newest first; the newest is its version ----
const releases = ref<ReleaseInfo[]>([])
const releasesShown = 10
async function loadReleases() {
  try {
    releases.value = await api.releases(props.project.id, selected.value)
  } catch {
    releases.value = []
  }
}
watch(selected, loadReleases)
const version = computed(() => releases.value[0] ?? null)
/** The running app's commit, when it's past the version's (pages saved on Development since). */
const changedSince = computed(() => !!(version.value && app.value?.commit && app.value.status !== 'Stopped' && app.value.commit !== version.value.commit))

// ---- The app's address name (Owners) ----
const stub = ref<AppStub | null>(null)
const editingStub = ref(false)
const stubDraft = ref('')
const stubError = ref('')
const stubSaving = ref(false)
onMounted(async () => {
  try { stub.value = await api.appStub(props.project.id) } catch { stub.value = null }
})
function editStub() {
  stubDraft.value = stub.value?.stub ?? ''
  stubError.value = ''
  editingStub.value = true
}
async function saveStub(value: string) {
  stubSaving.value = true
  stubError.value = ''
  try {
    stub.value = await api.setAppStub(props.project.id, value)
    editingStub.value = false
    clearTimeout(appTimer)
    await loadApps()
  } catch (e) {
    stubError.value = errorText(e, 'The address name could not be saved.')
  } finally {
    stubSaving.value = false
  }
}
// A new environment (made from the top bar's switcher) joins the list.
watch(() => session.environments.length, load)

// The apps' status, polled: starts take a while, and saves and promotions restart running apps.
let appTimer: ReturnType<typeof setTimeout> | undefined
let unmounted = false
async function loadApps() {
  try {
    const slugs = (environments.value.length ? environments.value : session.environments).map(e => e.slug)
    const list = await Promise.all(slugs.map(slug => api.app(props.project.id, slug)))
    apps.value = Object.fromEntries(list.map(a => [a.kind, a]))
  } catch {
    // Keep polling through brief errors.
  }
  if (!unmounted) appTimer = setTimeout(loadApps, 3000)
}
onMounted(loadApps)
onBeforeUnmount(() => { unmounted = true; clearTimeout(appTimer) })

const app = computed(() => apps.value[selected.value])
const appColor: Record<AppStatus, 'success' | 'warning' | 'neutral' | 'error'> = {
  Running: 'success', Starting: 'warning', Stopped: 'neutral', Failed: 'error'
}
const appDot: Record<AppStatus, string> = { Running: 'bg-success', Starting: 'bg-warning status-dot-animated', Failed: 'bg-danger', Stopped: '' }
const appAddress = computed(() => app.value ? `${location.origin}${app.value.address}` : '')

async function startApp() {
  error.value = ''
  try {
    const kind = selected.value
    appRun.value = { kind, id: (await api.startApp(props.project.id, kind)).run.id }
    clearTimeout(appTimer)
    await loadApps()
  } catch (e) {
    error.value = errorText(e, 'The app could not start.')
  }
}

async function stopApp() {
  error.value = ''
  try {
    await api.stopApp(props.project.id, selected.value)
    toast.add({ title: `Stopped the ${env.value?.name ?? selected.value} app.`, color: 'neutral', icon: 'player-stop' })
    clearTimeout(appTimer)
    await loadApps()
  } catch (e) {
    error.value = errorText(e, 'The app could not be stopped.')
  }
}

function info(slug: EnvironmentSlug) { return environments.value.find(e => e.slug === slug) }
const env = computed(() => info(selected.value))
const isDevelopment = computed(() => env.value ? env.value.order === 0 : selected.value === 'development')
const plan = computed(() => isDevelopment.value ? undefined : plans.value[selected.value])
const sourceName = computed(() => plan.value ? info(plan.value.source)?.name ?? plan.value.source : '')

function status(kind: EnvironmentSlug): { label: string; color: 'success' | 'warning' | 'neutral' } {
  if (!info(kind)?.appliedCommit) return { label: 'Not deployed', color: 'neutral' }
  if (info(kind)?.order === 0) return { label: 'Current', color: 'success' }
  const p = plans.value[kind]
  if (!p || p.upToDate) return { label: 'Up to date', color: 'success' }
  return { label: `${p.commits.length} commit${p.commits.length === 1 ? '' : 's'} behind`, color: 'warning' }
}

async function updateDevelopment() {
  try {
    updateRun.value = (await api.updateDevelopment(props.project.id)).run.id
  } catch (e) {
    error.value = errorText(e, 'The update could not start.')
  }
}

async function promoted() {
  toast.add({ title: `Promoted to ${selected.value}.`, color: 'success', icon: 'rocket' })
  await load()
  emit('changed')
}
</script>

<template>
  <TSectionLayout title="Environments">
    <template #panel>
      <div class="t-panel-list">
        <button v-for="e in environments" :key="e.slug" type="button" :class="['t-panel-list-item', { active: e.slug === selected }]"
          :aria-current="e.slug === selected || undefined" @click="select(e.slug)">
          <TIcon :name="environmentIcon(e.slug)" class="t-panel-list-icon" />
          <span class="text-truncate flex-fill">{{ e.name }}</span>
          <span v-if="apps[e.slug] && apps[e.slug]!.status !== 'Stopped'" :class="['status-dot', appDot[apps[e.slug]!.status]]"
            :title="`App: ${apps[e.slug]!.status.toLowerCase()}`" />
          <TBadge :color="status(e.slug).color" :label="status(e.slug).label" />
        </button>
      </div>
    </template>

    <div class="env-work">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />

      <div class="d-flex flex-wrap align-items-start justify-content-between gap-3">
        <div class="d-flex align-items-center gap-3">
          <span class="avatar bg-primary-lt"><TIcon :name="environmentIcon(selected)" /></span>
          <div>
            <div class="d-flex align-items-center gap-2">
              <h2 class="mb-0">{{ env?.name ?? selected }}</h2>
              <TBadge :color="status(selected).color" :label="status(selected).label" />
            </div>
            <div class="text-secondary">{{ blurb(selected) }}</div>
          </div>
        </div>
        <div class="d-flex flex-wrap gap-2">
          <TTooltip v-if="isDevelopment && canBuild" text="Brings the Gears files and Ternary.Data up to date, builds, and migrates the database">
            <TButton color="neutral" icon="database-cog" label="Update database" :disabled="!env?.configured" @click="updateDevelopment" />
          </TTooltip>
          <TButton v-if="plan && canBuild" icon="rocket" :label="`Promote from ${sourceName}`" :disabled="!plan.commit || plan.upToDate" @click="promoteOpen = true" />
        </div>
      </div>

      <BuildLog v-if="isDevelopment && updateRun" :key="updateRun" :project-id="project.id" :run-id="updateRun" @finished="load" />

      <TCard class="mb-0">
        <template #header>
          <div class="d-flex align-items-center gap-2">
            <h3 class="card-title">App</h3>
            <TBadge v-if="app" :color="appColor[app.status]" :label="app.status" />
          </div>
        </template>
        <template v-if="canBuild && app" #actions>
          <TButton v-if="app.status === 'Running'" size="sm" color="neutral" icon="rotate-clockwise" label="Restart" :disabled="!env?.appliedCommit" @click="startApp" />
          <TButton v-else size="sm" icon="player-play" label="Start" :loading="app.status === 'Starting'" :disabled="!env?.appliedCommit" @click="startApp" />
          <TButton v-if="app.wanted || app.status === 'Running'" size="sm" color="neutral" variant="ghost" icon="player-stop" label="Stop" @click="stopApp" />
        </template>

        <TAlert v-if="app?.status === 'Failed' && app.message" color="error" :title="app.message" class="mb-3" />
        <TAlert v-else-if="app?.status === 'Running' && app.message" color="warning" icon="history" :title="app.message"
          description="Fix the problem in the build's log, then build again." class="mb-3" />
        <div class="details">
          <div class="text-secondary">Version</div>
          <div>
            <template v-if="version">
              <span class="fw-medium">v{{ version.number }}</span>
              <code class="ms-2">{{ version.commit.slice(0, 7) }}</code>
              <span class="ms-1 small text-secondary">{{ version.what }} · {{ version.by }} · {{ formatDate(version.at) }}</span>
              <div v-if="changedSince" class="small text-secondary mt-1">
                Running <code>{{ app!.commit!.slice(0, 7) }}</code>: changes saved since v{{ version.number }} that needed no database update (pages, theme, menu).
              </div>
            </template>
            <span v-else class="text-secondary">{{ env?.appliedCommit ? 'Not numbered yet: the next database update or promotion is v1.' : 'Nothing released yet' }}</span>
          </div>
          <div class="text-secondary">Address</div>
          <div class="min-w-0">
            <div v-if="!editingStub" class="d-flex align-items-center gap-1">
              <code class="text-truncate">{{ appAddress }}</code>
              <TCopyButton :text="appAddress" size="sm" variant="ghost" icon-only label="Copy the address" />
              <TButton v-if="isOwner" size="sm" variant="ghost" color="neutral" icon="pencil" label="Rename" @click="editStub" />
            </div>
            <div v-else class="vstack gap-2">
              <div class="d-flex align-items-center gap-2 flex-wrap">
                <span class="small text-secondary font-monospace">/apps/{{ selected }}/</span>
                <TInput v-model="stubDraft" size="sm" :invalid="!!stubError" aria-label="The app's address name" style="max-width: 16rem"
                  @keydown.enter="saveStub(stubDraft)" />
                <TButton size="sm" label="Save" :loading="stubSaving" :disabled="!stubDraft.trim()" @click="saveStub(stubDraft)" />
                <TButton size="sm" variant="ghost" color="neutral" label="Cancel" :disabled="stubSaving" @click="editingStub = false" />
              </div>
              <div v-if="stubError" class="small text-danger">{{ stubError }}</div>
              <div class="small text-secondary">
                Lowercase letters, digits and dashes, for every environment's address. Addresses with the old name stop working; ones with the project's id still redirect.
                <template v-if="stub && !stub.isDefault"> The default is <code>{{ stub.default }}</code>:
                  <a href="#" @click.prevent="saveStub('')">use it</a>.</template>
              </div>
            </div>
            <div class="small text-secondary mt-1">
              Add <code>api/{project}/{model}</code>, such as <code>api/online-shop/product</code>. Gears signs requests in as you:
              Viewers can read, Editors and up can also write.
            </div>
          </div>
          <div class="text-secondary">Runs</div>
          <div>
            <template v-if="app?.commit && app.status !== 'Stopped'"><code>{{ app.commit.slice(0, 7) }}</code>
              <span v-if="app.started" class="ms-1 small text-secondary">since {{ formatDate(app.started) }}</span></template>
            <span v-else class="text-secondary">{{ env?.appliedCommit ? 'Not running' : `Nothing deployed to ${env?.name ?? selected} yet` }}</span>
          </div>
          <div class="text-secondary">Restarts</div>
          <div class="text-secondary">{{ app?.wanted ? `${isDevelopment ? 'On each Build' : 'On each promotion'}, and when Gears restarts.` : 'Only when started.' }}</div>
        </div>

        <BuildLog v-if="appRun?.kind === selected" :key="appRun.id" class="mt-3" :project-id="project.id" :run-id="appRun.id" @finished="loadApps" />
      </TCard>

      <WorkerCard :project-id="project.id" :kind="selected" :environment-name="env?.name ?? selected" :can-build="canBuild" :is-development="isDevelopment" />

      <TCard title="Database" class="mb-0">
        <template #actions>
          <TCopyButton v-if="env?.connectionString" :text="env.connectionString" size="sm" variant="ghost" />
          <TButton size="sm" color="neutral" icon="database" label="Manage" :to="`/projects/${project.id}/database`" />
        </template>

        <div class="details">
          <div class="text-secondary">Provider</div>
          <div>{{ project.provider }}</div>
          <div class="text-secondary">Connection</div>
          <div class="min-w-0">
            <div v-if="env?.connectionString" class="connection">{{ env.connectionString }}</div>
            <span v-else class="text-secondary">Not configured</span>
            <div v-if="env?.isDefault" class="small text-secondary mt-1">The default file. Set a connection to use another database.</div>
            <div v-else-if="env?.connectionString?.includes('****')" class="small text-secondary mt-1">Passwords are hidden.</div>
          </div>
        </div>
      </TCard>

      <TCard title="Deployed commit" class="mb-0">
        <div class="details">
          <div class="text-secondary">Commit</div>
          <div class="min-w-0 text-break">
            <code v-if="env?.appliedCommit">{{ env.appliedCommit }}</code>
            <span v-else class="text-secondary">Nothing deployed yet</span>
          </div>
          <div class="text-secondary">Applied</div>
          <div>{{ env?.appliedAt ? formatDate(env.appliedAt) : '—' }}</div>
        </div>
      </TCard>

      <TCard title="Releases" :subtitle="`Each time the ${env?.name ?? selected} database was brought to a commit; the newest is its version.`" flush class="mb-0">
        <p v-if="!releases.length" class="card-body text-secondary mb-0">
          None yet. {{ isDevelopment ? 'A model save or Update database' : 'A promotion' }} makes the first, v1.
        </p>
        <div v-else class="list-group list-group-flush">
          <div v-for="r in releases.slice(0, releasesShown)" :key="r.number" class="list-group-item d-flex align-items-center gap-3 py-2">
            <span class="fw-medium flex-shrink-0 release-number">v{{ r.number }}</span>
            <code class="small flex-shrink-0">{{ r.commit.slice(0, 7) }}</code>
            <span class="text-truncate flex-fill" :title="r.what">{{ r.what }}</span>
            <span class="small text-secondary flex-shrink-0">{{ r.by }} · {{ formatDate(r.at) }}</span>
          </div>
          <div v-if="releases.length > releasesShown" class="list-group-item small text-secondary py-2">
            And {{ releases.length - releasesShown }} earlier.
          </div>
        </div>
      </TCard>

      <TCard v-if="plan" :title="`Waiting in ${sourceName}`" subtitle="What promoting would bring" flush class="mb-0">
        <p v-if="!plan.commit" class="card-body text-secondary mb-0">{{ sourceName }} has nothing deployed yet.</p>
        <p v-else-if="plan.upToDate" class="card-body text-secondary mb-0">{{ env?.name ?? selected }} has everything {{ sourceName }} has.</p>
        <div v-else class="list-group list-group-flush">
          <div v-for="c in plan.commits" :key="c.commit" class="list-group-item d-flex align-items-center gap-3 py-2">
            <code class="small flex-shrink-0">{{ c.commit.slice(0, 7) }}</code>
            <span class="text-truncate flex-fill" :title="c.subject">{{ c.subject }}</span>
            <span class="small text-secondary flex-shrink-0">{{ c.author }} · {{ formatDate(c.date) }}</span>
          </div>
        </div>
      </TCard>

      <TCard v-if="canBuild" title="Output" :subtitle="`What the ${env?.name ?? selected} app writes while it runs: requests, SQL warnings, errors.`"
        class="mb-0 output">
        <AppLog :project-id="project.id" :kind="selected" />
      </TCard>
    </div>

    <PromoteDialog v-if="plan" v-model:open="promoteOpen" :project-id="project.id" :target="selected" @promoted="promoted" />
  </TSectionLayout>
</template>

<style scoped>
.env-work { display: flex; flex: 1 1 auto; flex-direction: column; gap: 1rem; min-height: 0; overflow-y: auto; }
.env-work > * { flex-shrink: 0; }
/* Labels and values, side by side. */
.details { display: grid; grid-template-columns: 8rem minmax(0, 1fr); gap: 0.75rem 1rem; }
.connection {
  padding: 0.5rem 0.75rem;
  font-family: var(--tblr-font-monospace);
  font-size: 0.75rem;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
  background: var(--tblr-bg-surface-secondary);
  border: var(--tblr-border-width) solid var(--tblr-border-color);
  border-radius: var(--tblr-border-radius);
}
.release-number { min-width: 2.5rem; }
/* The output fills a fixed height, scrolling inside. */
.output { height: 32rem; }
.output :deep(.card-body) { display: flex; flex-direction: column; min-height: 0; }
</style>
