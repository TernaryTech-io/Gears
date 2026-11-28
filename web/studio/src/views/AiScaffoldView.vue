<script setup lang="ts">
// "What do you want to build?" (AI-Studio-Plan step 6). The builder chooses the database first, so the
// plan fits it (AI-Build-Quality-Plan step 5), and describes an app; the AI asks what it needs as
// multiple-choice cards, then proposes a plan (its models, pick lists, pages, workflows, and sample data)
// that the builder changes here or by chatting, then approves. Gears makes the project, the AI builds
// all of it with Gears' own tools as one change, and Gears builds it (making the tables and loading the
// sample data) and opens it.
import { computed, nextTick, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, errorText, type AiBuildView, type AiChatMessage, type AiEvent, type AiPlan, type AiPlanItem, type BuildRun, type Provider, type ProviderInfo } from '../api'
import StudioPage from '../components/StudioPage.vue'
import AiBuildSteps from '../components/ai/AiBuildSteps.vue'
import AiQuestionsCard from '../components/ai/AiQuestionsCard.vue'
import AiReply from '../components/ai/AiReply.vue'
import { applyEvent, replyEntry, userEntry, type AiEntry } from '../components/ai/aiEntries'
import { useAiStatus } from '../components/ai/aiStatus'
import { loadLicense } from '../session'

const route = useRoute()
const router = useRouter()
const aiStatus = useAiStatus()

// ---- Planning, by chat ----
const entries = ref<AiEntry[]>([])
const draft = ref('')
const running = ref(false)
const list = ref<HTMLElement>()
let stop: AbortController | null = null

async function scrollDown() {
  await nextTick()
  list.value?.scrollTo({ top: list.value.scrollHeight })
}

async function send(text = draft.value) {
  const message = text.trim()
  if (!message || running.value) return
  const history: AiChatMessage[] = entries.value.filter(e => e.text.trim()).map(e => ({ role: e.role, text: e.text }))
  // The plan as it is now, changed or not, so "make it smaller" means this one.
  if (plan.value) history.push({ role: 'user', text: `The plan as it is now: ${JSON.stringify(plan.value)}` })
  entries.value.push(userEntry(message))
  entries.value.push(replyEntry())
  const entry = entries.value[entries.value.length - 1]!
  draft.value = ''
  running.value = true
  stop = new AbortController()
  await scrollDown()
  try {
    await api.aiPlan({ history, message, provider: provider.value }, event => {
      if (event.type === 'plan' && event.text) {
        plan.value = normalize(JSON.parse(event.text) as AiPlan)
        name.value = plan.value.name
      } else applyEvent(entry, event)
      void scrollDown()
    }, stop.signal)
  } catch (e) {
    entry.error = e instanceof DOMException && e.name === 'AbortError' ? 'Stopped.' : errorText(e, 'The AI couldn\'t be reached.')
  } finally {
    entry.working = false
    running.value = false
    stop = null
  }
}
function keydown(event: KeyboardEvent) {
  if (event.key === 'Enter' && !event.shiftKey) {
    event.preventDefault()
    void send()
  }
}

// ---- The plan, to change and approve ----
const plan = ref<AiPlan | null>(null)
const name = ref('')
const normalize = (p: AiPlan): AiPlan => ({
  name: p.name ?? '', description: p.description ?? null, sampleData: p.sampleData !== false,
  ...Object.fromEntries((['models', 'pickLists', 'pages', 'workflows'] as const).map(k => [k, (p[k] ?? []).map(i => ({ name: i.name ?? '', description: i.description ?? null, details: [...(i.details ?? [])] }))]))
} as AiPlan)
const sections: { key: 'models' | 'pickLists' | 'pages' | 'workflows'; title: string; noun: string; details: string }[] = [
  { key: 'models', title: 'Models', noun: 'model', details: 'Its fields, one a line' },
  { key: 'pickLists', title: 'Pick lists', noun: 'pick list', details: 'Its values, one a line' },
  { key: 'pages', title: 'Pages', noun: 'page', details: 'What it shows, one a line' },
  { key: 'workflows', title: 'Workflows', noun: 'workflow', details: 'What it does, one a line' }
]
const detailsText = (item: AiPlanItem) => item.details.join('\n')
const setDetails = (item: AiPlanItem, text: string) => { item.details = text.split('\n').map(l => l.trim()).filter(Boolean) }
const add = (key: typeof sections[number]['key']) => plan.value![key].push({ name: '', description: null, details: [] })

// The database: SQLite unless they choose another (which needs its connection string).
const providers = ref<ProviderInfo[]>([])
const provider = ref<Provider>('SqlLite')
const connectionString = ref('')
const build = ref(true)
const providerNames: Record<Provider, string> = { PgSql: 'PostgreSQL', MsSql: 'SQL Server', MySql: 'MySQL', SqlLite: 'SQLite', MongoDb: 'MongoDB', LiteDb: 'LiteDB' }
const providerItems = computed(() => providers.value.map(p => ({ value: p.provider, label: providerNames[p.provider] + (p.provider === 'SqlLite' ? ' (a file Gears keeps)' : '') })))
const fileProvider = computed(() => ['SqlLite', 'LiteDb'].includes(provider.value))
const ready = computed(() => !!plan.value && !!name.value.trim() && plan.value.models.some(m => m.name.trim()) && (fileProvider.value || !!connectionString.value.trim()))
// The database is chosen before the first message, and kept: the plan is made for it.
const started = computed(() => entries.value.length > 0)
const canSend = computed(() => !!draft.value.trim() && (fileProvider.value || !!connectionString.value.trim()))

// ---- Making it ----
const phase = ref<'plan' | 'making' | 'building' | 'done'>('plan')
// Both cards fold; the plan folds away once it's being made, so the feed is in view.
const planOpen = ref(true)
const makingOpen = ref(true)
// The feed of what it's doing scrolls within itself, following the newest step unless scrolled up to read.
const feed = ref<HTMLElement>()
async function followFeed() {
  const el = feed.value
  if (!el) return
  const atEnd = el.scrollHeight - el.scrollTop - el.clientHeight < 48
  await nextTick()
  if (atEnd) el.scrollTo({ top: el.scrollHeight })
}
const making = ref<AiEntry>(replyEntry())
const projectId = ref<string | null>(null)
const run = ref<BuildRun | null>(null)
const error = ref('')

// The staged build (AI-Build-Quality-Plan step 6): its steps, each with what it's doing, and which runs now.
const staged = ref<AiBuildView | null>(null)
const stepEntries = ref<Record<string, AiEntry>>({})
const buildRunning = ref(false)
let currentStep: string | null = null
let buildId: string | null = null
function onBuildEvent(event: AiEvent) {
  if (event.type === 'project') projectId.value = event.text ?? null
  else if (event.type === 'build') buildId = event.text ?? null
  else if (event.type === 'staged' && event.text) staged.value = JSON.parse(event.text) as AiBuildView
  else if (event.type === 'step' && event.text) {
    const step = JSON.parse(event.text) as AiBuildView['steps'][number]
    if (staged.value) staged.value.steps = staged.value.steps.map(s => (s.id === step.id ? step : s))
    if (step.state === 'Running') {
      currentStep = step.id
      stepEntries.value[step.id] = replyEntry()
    } else if (stepEntries.value[step.id]) stepEntries.value[step.id]!.working = false
    if (staged.value && (step.state === 'Failed' || step.state === 'Stopped')) staged.value.state = 'Paused'
  } else applyEvent(currentStep && stepEntries.value[currentStep] ? stepEntries.value[currentStep]! : making.value, event)
  void followFeed()
}
/** Runs the build (made, or carried on), then follows Gears' build if one started. */
async function runBuild(go: () => Promise<void>) {
  phase.value = 'making'
  makingOpen.value = true
  error.value = ''
  buildId = null
  buildRunning.value = true
  try {
    await go()
    await loadLicense()
  } catch (e) {
    making.value.error = errorText(e, 'The project couldn\'t be made.')
  } finally {
    making.value.working = false
    buildRunning.value = false
    currentStep = null
    Object.values(stepEntries.value).forEach(e => { e.working = false })
  }
  if (buildId && projectId.value) {
    phase.value = 'building'
    await follow(projectId.value, buildId)
  }
  phase.value = 'done'
}

async function make() {
  if (!plan.value || !ready.value) return
  planOpen.value = false
  making.value = replyEntry()
  const approved: AiPlan = { ...plan.value, name: name.value.trim(),
    ...Object.fromEntries(sections.map(s => [s.key, plan.value![s.key].filter(i => i.name.trim())])) } as AiPlan
  await runBuild(() => api.aiScaffold({ name: approved.name, description: approved.description, provider: provider.value,
    connectionString: connectionString.value.trim() || null, plan: approved, build: build.value }, onBuildEvent))
}

/** A paused build carried on: a step retried, skipped or changed, or what's left run. */
async function act(action: 'retry' | 'skip' | 'change' | 'continue', step?: string, instructions?: string) {
  if (!projectId.value || !staged.value || buildRunning.value) return
  making.value = replyEntry()
  await runBuild(() => api.aiBuildRun(projectId.value!, staged.value!.id, { action, step, instructions, build: build.value }, onBuildEvent))
}

/** Waits for the build, reading it every two seconds. */
async function follow(id: string, buildId: string) {
  for (;;) {
    try {
      run.value = await api.build(id, buildId)
    } catch (e) {
      error.value = errorText(e, 'The build couldn\'t be read.')
      return
    }
    if (!['Queued', 'Running'].includes(run.value.status)) return
    await new Promise(r => setTimeout(r, 2000))
  }
}
const built = computed(() => run.value && ['Succeeded', 'Warning'].includes(run.value.status))
const paused = computed(() => staged.value && staged.value.state !== 'Done')
const open = () => projectId.value && router.push({ name: 'project', params: { id: projectId.value } })

// Opened for a project (?project=): its staged build, to see or carry on.
const resumed = ref(false)
onMounted(async () => {
  if (typeof route.query.project === 'string') {
    resumed.value = true
    projectId.value = route.query.project
    try {
      staged.value = await api.aiLatestBuild(route.query.project)
      phase.value = 'done'
      if (!staged.value) error.value = 'This project wasn\'t built from a plan.'
    } catch (e) {
      error.value = errorText(e, 'The build couldn\'t be read.')
    }
    return
  }
  providers.value = await api.providers().catch(() => [])
  // From the Projects page: what they described waits here, for the database to be chosen first.
  if (typeof route.query.q === 'string' && route.query.q.trim()) draft.value = route.query.q
})
</script>

<template>
  <StudioPage title="What do you want to build?" description="Describe the app in your own words. The AI proposes a plan you can change; once you approve it, it builds the project in Gears.">
    <TAlert v-if="aiStatus && !aiStatus.available" color="info" :title="aiStatus.reason ?? 'AI isn\'t available.'" />
    <div v-else class="row g-3">
      <div v-if="!resumed" :class="plan ? 'col-lg-5' : 'col-lg-8 mx-auto'">
        <TCard title="Plan it together" class="h-100">
          <div ref="list" class="ai-plan-chat vstack gap-3 mb-3" aria-live="polite">
            <p v-if="!entries.length" class="text-secondary mb-0">
              Say what it's for, who uses it, and what it keeps track of. For example: "A field service desk: customers, jobs with a status and a technician, and an email to the customer when a job is done."
            </p>
            <div v-for="(entry, at) in entries" :key="at">
              <div v-if="entry.role === 'user'" class="ai-bubble ms-auto">{{ entry.text }}</div>
              <template v-else>
                <AiReply :entry="entry" />
                <AiQuestionsCard v-if="entry.questions?.length" :questions="entry.questions" :disabled="running || phase !== 'plan'" class="mt-2"
                  @answer="send" />
              </template>
            </div>
          </div>
          <div v-if="!started" class="row g-2 mb-3" data-testid="plan-database">
            <TFormField label="Database" description="The plan is made for it: what it can and can't store." class="col-sm-6">
              <TSelect v-model="provider" :items="providerItems" aria-label="Database" />
            </TFormField>
            <TFormField v-if="!fileProvider" label="Development connection string" required class="col-12">
              <TTextarea v-model="connectionString" :rows="2" autoresize class="font-monospace" autocomplete="off" aria-label="Development connection string" />
            </TFormField>
          </div>
          <div v-else class="small text-secondary mb-2">Database: {{ providerNames[provider] }}</div>
          <div v-if="phase === 'plan'" class="d-flex gap-2 align-items-end">
            <TTextarea v-model="draft" class="flex-fill" :rows="2" autoresize :placeholder="plan ? 'Change the plan: “No workflows yet”, “Add invoices”…' : 'What do you want to build?'"
              aria-label="Message" :disabled="running" @keydown="keydown" />
            <TButton v-if="running" color="neutral" icon="player-stop" label="Stop" @click="stop?.abort()" />
            <TButton v-else icon="send" label="Send" :disabled="!canSend" @click="send()" />
          </div>
        </TCard>
      </div>

      <div v-if="plan || resumed" :class="plan ? 'col-lg-7' : 'col-lg-8 mx-auto'">
        <TCard v-if="plan" title="The plan" :subtitle="phase === 'plan' ? 'Change anything here, or ask in the chat.' : undefined" flush>
          <template #actions>
            <TButton size="sm" variant="ghost" color="neutral" square :icon="planOpen ? 'chevron-up' : 'chevron-down'" :aria-label="planOpen ? 'Hide the plan' : 'Show the plan'"
              :aria-expanded="planOpen" @click="planOpen = !planOpen" />
          </template>
          <div v-show="planOpen" class="card-body">
          <fieldset :disabled="phase !== 'plan'" class="vstack gap-3">
            <TFormField label="Project name">
              <TInput v-model="name" aria-label="Project name" />
            </TFormField>
            <TFormField label="What it's for">
              <TTextarea v-model="plan.description" :rows="2" autoresize aria-label="What it's for" />
            </TFormField>
            <div v-for="section in sections" :key="section.key">
              <div class="d-flex align-items-center justify-content-between mb-2">
                <h4 class="mb-0">{{ section.title }}</h4>
                <TButton size="sm" variant="ghost" color="neutral" icon="plus" :label="`Add a ${section.noun}`" @click="add(section.key)" />
              </div>
              <p v-if="!plan[section.key].length" class="small text-secondary mb-0">None.</p>
              <div v-for="(item, at) in plan[section.key]" :key="at" class="plan-item">
                <div class="d-flex gap-2">
                  <TInput v-model="item.name" size="sm" class="plan-name" :aria-label="`${section.noun} ${at + 1}'s name`" />
                  <TInput :model-value="item.description ?? ''" size="sm" class="flex-fill" placeholder="What it's for" :aria-label="`${section.noun} ${at + 1}'s description`"
                    @update:model-value="v => item.description = String(v ?? '') || null" />
                  <TButton size="sm" variant="ghost" color="error" icon="trash" square :aria-label="`Remove ${item.name || `${section.noun} ${at + 1}`}`" @click="plan[section.key].splice(at, 1)" />
                </div>
                <TTextarea :model-value="detailsText(item)" :rows="1" autoresize class="small mt-1" :placeholder="section.details" :aria-label="`${item.name || section.noun}'s details`"
                  @update:model-value="v => setDetails(item, String(v ?? ''))" />
              </div>
            </div>
            <TCheckbox v-model="plan.sampleData" label="Start with sample data" description="Realistic records to try it with, in Development only." />
            <div class="small text-secondary">Database: {{ providerNames[provider] }}, chosen before planning; every environment of the project uses it.</div>
            <TCheckbox v-model="build" label="Build it once it's made" description="Makes the tables and loads the sample data, so it's ready to try." />
          </fieldset>
          <div v-if="phase === 'plan'" class="d-flex justify-content-end mt-3">
            <TButton icon="sparkles" label="Make the project" :disabled="!ready || running" @click="make" />
          </div>
          </div>
        </TCard>

        <TCard v-if="phase !== 'plan'" :title="resumed && staged ? `Making ${staged.name}` : 'Making it'" :class="{ 'mt-3': !!plan }" flush>
          <template #actions>
            <TButton size="sm" variant="ghost" color="neutral" square :icon="makingOpen ? 'chevron-up' : 'chevron-down'"
              :aria-label="makingOpen ? 'Hide what it\'s doing' : 'Show what it\'s doing'" :aria-expanded="makingOpen" @click="makingOpen = !makingOpen" />
          </template>
          <div class="card-body">
          <div v-show="makingOpen" ref="feed" class="ai-feed" data-testid="making-feed" aria-live="polite">
            <AiBuildSteps v-if="staged" :build="staged" :entries="stepEntries" :running="buildRunning" @act="act" />
            <AiReply v-if="!staged || making.text || making.error || making.steps.length" :entry="making" saved-note="Saved as the project's first change." />
          </div>
          <div v-if="phase === 'building' || run" class="mt-3 small">
            <TSpinner v-if="phase === 'building'" size="sm" /> {{ phase === 'building' ? 'Building: the tables, and the sample data…' : built ? 'Built.' : 'The build didn\'t finish: open the project to see why.' }}
          </div>
          <TAlert v-if="error" color="error" :title="error" class="mt-3" />
          <div v-if="phase === 'done' && paused && !buildRunning" class="small text-secondary mt-3">
            The build is paused: retry, skip or change the step that stopped, or carry on later from the project.
          </div>
          <div v-if="phase === 'done' && projectId" class="d-flex justify-content-end mt-3">
            <TButton icon="arrow-right" label="Open the project" @click="open" />
          </div>
          </div>
        </TCard>
      </div>
    </div>
  </StudioPage>
</template>

<style scoped>
.ai-plan-chat { max-height: 60vh; overflow: auto; }
.ai-feed { max-height: 32rem; overflow: auto; overscroll-behavior: contain; }
.ai-bubble { max-width: 85%; padding: .5rem .75rem; border-radius: var(--tblr-border-radius-lg); background: var(--tblr-primary-lt); white-space: pre-wrap; width: fit-content; }
.plan-item { padding: .5rem 0; border-bottom: 1px solid var(--tblr-border-color); }
.plan-name { width: 12rem; }
</style>
