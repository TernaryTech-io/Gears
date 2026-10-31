<script setup lang="ts">
// The Environments section: Development → Testing → Production listed in the side panel, the one
// selected filling the work area: its app (start, stop, output), database, deployed commit and
// what promoting would bring. Saves land on Development; Builders promote a commit to the next
// environment, and start and stop the apps Gears runs for each.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useToast } from '@gears/ui'
import {
  api, environmentKinds, errorText, formatDate,
  type AppInfo, type AppStatus, type EnvironmentInfo, type EnvironmentKind, type Project, type PromotionPlan
} from '../api'
import AppLog from './AppLog.vue'
import BuildLog from './BuildLog.vue'
import PromoteDialog from './PromoteDialog.vue'

const props = defineProps<{ project: Project }>()
const emit = defineEmits<{ changed: [] }>()
const route = useRoute()
const router = useRouter()
const toast = useToast()

const environments = ref<EnvironmentInfo[]>([])
const plans = ref<Partial<Record<EnvironmentKind, PromotionPlan>>>({})
const error = ref('')
const editing = ref(false)
const connection = ref('')
const promoteOpen = ref(false)
const updateRun = ref<string | null>(null)
const apps = ref<Partial<Record<EnvironmentKind, AppInfo>>>({})
const appRun = ref<{ kind: EnvironmentKind; id: string } | null>(null)

// The selected environment is in the address (?env=Testing), so it survives a reload.
const selected = computed<EnvironmentKind>(() =>
  environmentKinds.find(k => k.toLowerCase() === String(route.query.env ?? '').toLowerCase()) ?? 'Development')
function select(kind: EnvironmentKind) {
  router.replace({ query: { ...route.query, env: kind.toLowerCase() } })
}
watch(selected, () => { editing.value = false })

const isOwner = computed(() => props.project.role === 'Owner')
const canBuild = computed(() => ['Builder', 'Developer', 'Owner'].includes(props.project.role))
const fileProvider = computed(() => ['SqlLite', 'LiteDb'].includes(props.project.provider))
const icons: Record<EnvironmentKind, string> = { Development: 'code', Testing: 'flask', Production: 'rocket' }
const blurbs: Record<EnvironmentKind, string> = {
  Development: 'Studio saves and CLI pushes land here, and its database is migrated with each one.',
  Testing: 'Promoted from Development. Check changes here with real-looking data.',
  Production: 'Promoted from Testing. What your users work with.'
}

async function load() {
  error.value = ''
  try {
    const [list, testing, production] = await Promise.all([
      api.environments(props.project.id),
      api.promotion(props.project.id, 'Testing'),
      api.promotion(props.project.id, 'Production')
    ])
    environments.value = list
    plans.value = { Testing: testing, Production: production }
  } catch (e) {
    error.value = errorText(e, 'The environments could not be loaded.')
  }
}
onMounted(load)

// The apps' status, polled: starts take a while, and saves and promotions restart running apps.
let appTimer: ReturnType<typeof setTimeout> | undefined
let unmounted = false
async function loadApps() {
  try {
    const list = await Promise.all(environmentKinds.map(k => api.app(props.project.id, k)))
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
    toast.add({ title: `Stopped the ${selected.value} app.`, color: 'neutral', icon: 'player-stop' })
    clearTimeout(appTimer)
    await loadApps()
  } catch (e) {
    error.value = errorText(e, 'The app could not be stopped.')
  }
}

function info(kind: EnvironmentKind) { return environments.value.find(e => e.kind === kind) }
const env = computed(() => info(selected.value))
const plan = computed(() => selected.value === 'Development' ? undefined : plans.value[selected.value])

function status(kind: EnvironmentKind): { label: string; color: 'success' | 'warning' | 'neutral' } {
  if (!info(kind)?.appliedCommit) return { label: 'Not deployed', color: 'neutral' }
  if (kind === 'Development') return { label: 'Current', color: 'success' }
  const p = plans.value[kind]
  if (!p || p.upToDate) return { label: 'Up to date', color: 'success' }
  return { label: `${p.commits.length} commit${p.commits.length === 1 ? '' : 's'} behind`, color: 'warning' }
}

function edit() {
  // Passwords come back masked, so only a connection without one starts from what's stored.
  const current = env.value?.connectionString ?? ''
  connection.value = env.value?.isDefault || current.includes('****') ? '' : current
  editing.value = true
}

async function saveConnection() {
  try {
    await api.setConnection(props.project.id, selected.value, connection.value.trim() || null)
    editing.value = false
    toast.add({ title: `Saved the ${selected.value} database connection.`, color: 'success', icon: 'check' })
    await load()
  } catch (e) {
    error.value = errorText(e, 'The connection could not be saved.')
  }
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
        <button v-for="kind in environmentKinds" :key="kind" type="button" :class="['t-panel-list-item', { active: kind === selected }]"
          :aria-current="kind === selected || undefined" @click="select(kind)">
          <TIcon :name="icons[kind]" class="t-panel-list-icon" />
          <span class="text-truncate flex-fill">{{ kind }}</span>
          <span v-if="apps[kind] && apps[kind]!.status !== 'Stopped'" :class="['status-dot', appDot[apps[kind]!.status]]"
            :title="`App: ${apps[kind]!.status.toLowerCase()}`" />
          <TBadge :color="status(kind).color" :label="status(kind).label" />
        </button>
      </div>
    </template>

    <div class="env-work">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />

      <div class="d-flex flex-wrap align-items-start justify-content-between gap-3">
        <div class="d-flex align-items-center gap-3">
          <span class="avatar bg-primary-lt"><TIcon :name="icons[selected]" /></span>
          <div>
            <div class="d-flex align-items-center gap-2">
              <h2 class="mb-0">{{ selected }}</h2>
              <TBadge :color="status(selected).color" :label="status(selected).label" />
            </div>
            <div class="text-secondary">{{ blurbs[selected] }}</div>
          </div>
        </div>
        <div class="d-flex flex-wrap gap-2">
          <TTooltip v-if="selected === 'Development' && canBuild" text="Brings the Gears files and Ternary.Data up to date, builds, and migrates the database">
            <TButton color="neutral" icon="database-cog" label="Update database" :disabled="!env?.configured" @click="updateDevelopment" />
          </TTooltip>
          <TButton v-if="plan && canBuild" icon="rocket" :label="`Promote from ${plan.source}`" :disabled="!plan.commit || plan.upToDate" @click="promoteOpen = true" />
        </div>
      </div>

      <BuildLog v-if="selected === 'Development' && updateRun" :key="updateRun" :project-id="project.id" :run-id="updateRun" @finished="load" />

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
        <div class="details">
          <div class="text-secondary">Address</div>
          <div class="min-w-0">
            <div class="d-flex align-items-center gap-1">
              <code class="text-truncate">{{ appAddress }}</code>
              <TCopyButton :text="appAddress" size="sm" variant="ghost" icon-only label="Copy the address" />
            </div>
            <div class="small text-secondary mt-1">
              Add <code>api/{category}/{model}</code>, such as <code>api/online-shop/product</code>. Gears signs requests in as you:
              Viewers can read, Editors and up can also write.
            </div>
          </div>
          <div class="text-secondary">Runs</div>
          <div>
            <template v-if="app?.commit && app.status !== 'Stopped'"><code>{{ app.commit.slice(0, 7) }}</code>
              <span v-if="app.started" class="ms-1 small text-secondary">since {{ formatDate(app.started) }}</span></template>
            <span v-else class="text-secondary">{{ env?.appliedCommit ? 'Not running' : `Nothing deployed to ${selected} yet` }}</span>
          </div>
          <div class="text-secondary">Restarts</div>
          <div class="text-secondary">{{ app?.wanted ? `On each new commit ${selected === 'Development' ? 'saved' : 'promoted'}, and when Gears restarts.` : 'Only when started.' }}</div>
        </div>

        <BuildLog v-if="appRun?.kind === selected" :key="appRun.id" class="mt-3" :project-id="project.id" :run-id="appRun.id" @finished="loadApps" />
      </TCard>

      <TCard title="Database" class="mb-0">
        <template v-if="!editing" #actions>
          <TCopyButton v-if="env?.connectionString" :text="env.connectionString" size="sm" variant="ghost" />
          <TButton v-if="isOwner" size="sm" color="neutral" icon="pencil" label="Edit" @click="edit" />
        </template>

        <form v-if="editing" class="d-flex flex-column gap-2" @submit.prevent="saveConnection">
          <TTextarea v-model="connection" autocomplete="off" autoresize :rows="2" class="font-monospace" aria-label="Connection string"
            :placeholder="project.provider === 'PgSql' ? `Host=…;Database=shop_${selected.toLowerCase()};Username=…;Password=…` : 'Connection string'" />
          <div class="small text-secondary">Stored encrypted. Leave it empty to clear it{{ fileProvider ? ' and use the default file' : '' }}.</div>
          <div class="d-flex gap-2">
            <TButton type="submit" size="sm" label="Save" />
            <TButton size="sm" color="neutral" variant="ghost" label="Cancel" @click="editing = false" />
          </div>
        </form>
        <div v-else class="details">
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

      <TCard v-if="plan" :title="`Waiting in ${plan.source}`" subtitle="What promoting would bring" flush class="mb-0">
        <p v-if="!plan.commit" class="card-body text-secondary mb-0">{{ plan.source }} has nothing deployed yet.</p>
        <p v-else-if="plan.upToDate" class="card-body text-secondary mb-0">{{ selected }} has everything {{ plan.source }} has.</p>
        <div v-else class="list-group list-group-flush">
          <div v-for="c in plan.commits" :key="c.commit" class="list-group-item d-flex align-items-center gap-3 py-2">
            <code class="small flex-shrink-0">{{ c.commit.slice(0, 7) }}</code>
            <span class="text-truncate flex-fill" :title="c.subject">{{ c.subject }}</span>
            <span class="small text-secondary flex-shrink-0">{{ c.author }} · {{ formatDate(c.date) }}</span>
          </div>
        </div>
      </TCard>

      <TCard v-if="canBuild" title="Output" :subtitle="`What the ${selected} app writes while it runs: requests, SQL warnings, errors.`"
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
/* The output fills a fixed height, scrolling inside. */
.output { height: 32rem; }
.output :deep(.card-body) { display: flex; flex-direction: column; min-height: 0; }
</style>
