<script setup lang="ts">
// Administration › Export and import (Project-Export-Plan step 4). Export: a project's design as
// one JSON file, to download. Import: a wizard that makes a new project from such a file: the
// file, the project's name and database, a review of what it holds (and, on another provider, what
// may need changing), then it's made and saved, and last what it needs in Development: each
// credential, secret and storage's location, mail, and the User Groups its pages are limited to.
import { computed, onMounted, ref } from 'vue'
import type { StepItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type ExportNeeds, type GearsExportDocument, type ImportPlan, type Project, type Provider, type ProviderInfo, type StorageView } from '../api'
import StudioPage from '../components/StudioPage.vue'
import CredentialModal from '../components/CredentialModal.vue'
import StorageLocationModal from '../components/StorageLocationModal.vue'
import { loadLicense, session } from '../session'

// ---- Export ----
const projects = ref<Project[]>([])
const exporting = ref<string | null>(null)
const projectItems = computed(() => projects.value.map(p => ({ label: p.name, value: p.id, description: p.description ?? undefined })))

onMounted(async () => {
  // The wizard's modals work on the environment in the top bar: an import's needs are Development's.
  session.environment = 'development'
  try {
    const [list, kinds] = await Promise.all([api.projects(), api.providers()])
    projects.value = list
    providers.value = kinds
  } catch (e) {
    error.value = errorText(e, 'The projects couldn\'t be read.')
  }
})

// ---- Import: the wizard ----
const steps: StepItem[] = [{ title: 'Export file' }, { title: 'Project' }, { title: 'Review' }, { title: 'What it needs' }]
const step = ref(0)
const error = ref('')
const busy = ref(false)
const input = ref<HTMLInputElement | null>(null)
const file = ref<{ name: string; document: GearsExportDocument } | null>(null)

async function choose(event: Event) {
  const chosen = (event.target as HTMLInputElement).files?.[0]
  if (input.value) input.value.value = ''
  if (!chosen) return
  error.value = ''
  try {
    const document = JSON.parse(await chosen.text()) as GearsExportDocument
    if (typeof document?.format !== 'string' || !document.format.startsWith('gears-export/'))
      throw new Error('It isn\'t a Gears export.')
    file.value = { name: chosen.name, document }
    form.value.name = document.name || ''
    const designed = providers.value.find(p => p.provider === document.provider)?.provider
    if (designed) form.value.provider = designed
    plan.value = null
  } catch (e) {
    error.value = e instanceof SyntaxError ? `${chosen.name} isn't JSON.` : errorText(e, 'The file couldn\'t be read.')
    file.value = null
  }
}

// The project: its name and Development's database.
const providers = ref<ProviderInfo[]>([])
const form = ref({ name: '', provider: 'PgSql' as Provider, connectionString: '' })
const providerNames: Record<Provider, string> = { PgSql: 'PostgreSQL', MsSql: 'SQL Server', MySql: 'MySQL', SqlLite: 'SQLite', MongoDb: 'MongoDB', LiteDb: 'LiteDB' }
const providerItems = computed(() => providers.value.map(p => ({ value: p.provider, label: providerNames[p.provider] + (p.provider === file.value?.document.provider ? ' (as designed)' : '') })))
const fileProvider = computed(() => ['SqlLite', 'LiteDb'].includes(form.value.provider))
const projectReady = computed(() => !!form.value.name.trim() && (fileProvider.value || !!form.value.connectionString.trim()))

// The review: what it holds, by kind, and what may need changing.
const plan = ref<ImportPlan | null>(null)
async function review() {
  if (!file.value) return
  busy.value = true
  error.value = ''
  try {
    plan.value = await api.planNewImport(file.value.document, form.value.provider)
    step.value = 2
  } catch (e) {
    error.value = errorText(e, 'The export couldn\'t be read.')
  } finally {
    busy.value = false
  }
}
const kindNames: Record<string, string> = {
  model: 'Models', fileType: 'File types', shape: 'Shapes', dataset: 'Datasets', dataSource: 'Data sources', page: 'Pages', module: 'Modules', view: 'Views',
  pipeline: 'Pipelines', workflow: 'Workflows', storage: 'Storages', converter: 'Converters', fileCategory: 'File categories', query: 'Saved queries',
  pageFile: 'Page files', logo: 'Logo', theme: 'Theme', navigation: 'Menu', footer: 'Footer', api: 'API settings', application: 'Application',
  modelAccess: 'Model access', automationGroups: 'Automation groups', file: 'Other files'
}
const contents = computed(() => {
  const groups = new Map<string, string[]>()
  for (const item of plan.value?.items ?? []) groups.set(item.kind, [...(groups.get(item.kind) ?? []), item.name])
  return [...groups.entries()].map(([kind, names]) => ({ kind: kindNames[kind] ?? kind, names }))
})
const needs = computed<ExportNeeds | null>(() => plan.value?.needs ?? null)
const needCount = computed(() => !needs.value ? 0
  : needs.value.credentials.length + needs.value.secrets.length + needs.value.storages.length + (needs.value.mail ? 1 : 0) + needs.value.groups.length)

// Made: the new project, and its save's run.
const project = ref<string | null>(null)
const runLog = ref('')
async function create() {
  if (!file.value) return
  busy.value = true
  error.value = ''
  try {
    const started = await api.importProject(file.value.document, form.value.name.trim(), form.value.provider, fileProvider.value ? null : form.value.connectionString.trim())
    project.value = started.project
    await loadLicense()
    if (started.run) {
      let run = started.run
      while (run.status === 'Running' || run.status === 'Queued') {
        await new Promise(resolve => setTimeout(resolve, 1000))
        run = await api.build(started.project, run.id)
      }
      if (run.status !== 'Succeeded') {
        runLog.value = run.log ?? ''
        throw new Error('The project was made, but saving its design failed. Its log is below.')
      }
    }
    step.value = 3
    await loadDone()
  } catch (e) {
    error.value = errorText(e, 'The project couldn\'t be made.')
  } finally {
    busy.value = false
  }
}

// ---- What it needs, in the new project's Development ----
const done = ref(new Set<string>())
const storages = ref<StorageView[]>([])
async function loadDone() {
  if (!project.value) return
  try {
    const [vault, list, groups] = await Promise.all([api.vault(project.value, 'development'), api.storages(project.value, 'development'), api.groups(project.value, 'development')])
    storages.value = list.storages
    for (const secret of vault.secrets.filter(s => s.hasValue))
      done.value.add(`${secret.shape ? 'credential' : 'secret'}:${secret.name}`)
    for (const s of list.storages) if (s.locationSet) done.value.add(`storage:${s.storage.name}`)
    for (const g of groups) done.value.add(`group:${g.name.toLowerCase()}`)
  } catch {
    // What's set shows as it's set, here.
  }
}
const credentialOpen = ref(false)
const credential = ref<{ name: string; shape?: string | null } | null>(null)
function setCredential(c: { name: string; shape: string | null }) {
  credential.value = { name: c.name, shape: c.shape }
  credentialOpen.value = true
}
const secretValues = ref<Record<string, string>>({})
async function setSecret(name: string) {
  if (!project.value || !secretValues.value[name]) return
  try {
    await api.setSecret(project.value, 'development', name, null, secretValues.value[name])
    done.value.add(`secret:${name}`)
    secretValues.value[name] = ''
  } catch (e) {
    error.value = errorText(e, `${name} couldn't be saved.`)
  }
}
const locationOpen = ref(false)
const locating = ref<StorageView | null>(null)
function setLocation(name: string) {
  locating.value = storages.value.find(s => s.storage.name.toLowerCase() === name.toLowerCase()) ?? null
  locationOpen.value = !!locating.value
}
async function makeGroups() {
  if (!project.value || !needs.value) return
  try {
    for (const group of needs.value.groups.filter(g => !done.value.has(`group:${g.toLowerCase()}`))) {
      await api.addGroup(project.value, 'development', group, null)
      done.value.add(`group:${group.toLowerCase()}`)
    }
  } catch (e) {
    error.value = errorText(e, 'The groups couldn\'t be made.')
  }
}

function restart() {
  step.value = 0
  file.value = null
  plan.value = null
  project.value = null
  runLog.value = ''
  done.value = new Set()
  error.value = ''
}
</script>

<template>
  <StudioPage narrow title="Export and import" description="A project's design as one file: to keep, to share, or to start a new project from.">
    <TCard title="Export a project">
      <p class="text-secondary small">
        Its model, pages, modules, automations, storages and settings, its logo and page files, and its shared saved queries, as of Development.
        Records, files and secrets don't go: the file names the credentials, secrets and locations it needs, for whoever imports it.
      </p>
      <div class="d-flex gap-2 align-items-end">
        <TFormField label="Project" class="flex-fill mb-0">
          <TSelect v-model="exporting" :items="projectItems" placeholder="Choose a project" aria-label="Project to export" />
        </TFormField>
        <TButton icon="download" label="Download" :disabled="!exporting" :href="exporting ? api.exportUrl(exporting) : undefined" />
      </div>
    </TCard>

    <TCard title="Import a project">
      <TSteps v-model="step" :items="steps" />
    </TCard>

    <TCard>
      <TAlert v-if="error" color="error" :title="error" class="mb-3" />
      <pre v-if="runLog" class="small bg-body-tertiary p-2 rounded mb-3 import-log">{{ runLog }}</pre>

      <!-- The file. -->
      <template v-if="step === 0">
        <p class="text-secondary small">Choose a Gears export (a <code>.gears.json</code> file). A new project is made from it.</p>
        <input ref="input" type="file" accept=".json,application/json" class="d-none" @change="choose" />
        <div class="d-flex align-items-center gap-2">
          <TButton variant="outline" icon="file-upload" :label="file ? 'Choose another' : 'Choose a file'" @click="input?.click()" />
          <span v-if="file" class="small"><strong>{{ file.document.name }}</strong> · {{ file.name }}</span>
        </div>
        <dl v-if="file" class="row small mt-3 mb-0">
          <dt class="col-4 text-secondary fw-normal">It holds</dt><dd class="col-8">{{ file.document.kind === 'Piece' ? 'Part of a project' : 'A whole project' }}</dd>
          <dt class="col-4 text-secondary fw-normal">Designed on</dt><dd class="col-8">{{ file.document.provider ? providerNames[file.document.provider as Provider] ?? file.document.provider : 'Not said' }}</dd>
          <dt class="col-4 text-secondary fw-normal">Exported</dt><dd class="col-8">{{ new Date(file.document.exportedAt).toLocaleString() }}<template v-if="file.document.gearsVersion"> · Gears {{ file.document.gearsVersion }}</template></dd>
        </dl>
        <div class="d-flex justify-content-end mt-3">
          <TButton label="Next" trailing-icon="arrow-right" :disabled="!file" @click="step = 1" />
        </div>
      </template>

      <!-- The project. -->
      <template v-else-if="step === 1">
        <TFormField label="Name" required>
          <TInput v-model="form.name" :maxlength="100" aria-label="The new project's name" />
        </TFormField>
        <TFormField label="Database" description="Development's database. Another provider than it was designed on works too: its models are built for it.">
          <TSelect v-model="form.provider" :items="providerItems" aria-label="Database provider" />
        </TFormField>
        <TFormField v-if="!fileProvider" label="Connection string" required description="The first save makes the database there.">
          <TInput v-model="form.connectionString" class="font-monospace" aria-label="Connection string" />
        </TFormField>
        <p v-else class="small text-secondary">{{ providerNames[form.provider] }} keeps each environment's database in a file of its own.</p>
        <div class="d-flex justify-content-between mt-3">
          <TButton variant="ghost" color="neutral" icon="arrow-left" label="Back" @click="step = 0" />
          <TButton label="Review" trailing-icon="arrow-right" :disabled="!projectReady" :loading="busy" @click="review" />
        </div>
      </template>

      <!-- The review. -->
      <template v-else-if="step === 2 && plan">
        <TAlert v-for="w in plan.warnings" :key="w" color="warning" :title="w" class="mb-2" />
        <h4 class="h5">What it holds</h4>
        <dl class="row small">
          <template v-for="c in contents" :key="c.kind">
            <dt class="col-4 text-secondary fw-normal">{{ c.kind }}</dt><dd class="col-8">{{ c.names.join(', ') }}</dd>
          </template>
        </dl>
        <h4 class="h5">What it needs</h4>
        <p class="small text-secondary">{{ needCount ? `${needCount} thing${needCount === 1 ? '' : 's'} to set in Development once it's made: the next step asks for each.` : 'Nothing: it signs in to nothing and keeps no files elsewhere.' }}</p>
        <p v-if="needs?.nodePackages.length" class="small text-secondary">
          Node packages: {{ needs.nodePackages.map(p => `${p.id} ${p.version}`).join(', ') }}. Add them in Automations › Node packages until feeds can fetch them.
        </p>
        <div class="d-flex justify-content-between mt-3">
          <TButton variant="ghost" color="neutral" icon="arrow-left" label="Back" @click="step = 1" />
          <TButton icon="package-import" :label="`Make ${form.name.trim()}`" :loading="busy" @click="create" />
        </div>
      </template>

      <!-- What it needs. -->
      <template v-else-if="step === 3 && project && needs">
        <TAlert color="success" :title="`${form.name.trim()} is made, with its design saved to Development.`" class="mb-3"
          description="Build it from Models when you're ready. Set what it needs first, here or later in the project." />
        <TEmpty v-if="!needCount" icon="check" title="It needs nothing else." />
        <div v-else class="vstack gap-3">
          <section v-if="needs.credentials.length">
            <h4 class="h5">Credentials</h4>
            <div v-for="c in needs.credentials" :key="c.name" class="d-flex align-items-center gap-2 py-1 border-bottom">
              <TIcon :name="done.has(`credential:${c.name}`) ? 'circle-check' : 'key'" :class="done.has(`credential:${c.name}`) ? 'text-success' : 'text-secondary'" />
              <div class="flex-fill"><div class="fw-medium">{{ c.name }}</div><div class="small text-secondary">{{ c.usedBy.join(', ') }}</div></div>
              <TButton size="sm" variant="outline" :label="done.has(`credential:${c.name}`) ? 'Change' : 'Set'" @click="setCredential(c)" />
            </div>
          </section>
          <section v-if="needs.secrets.length">
            <h4 class="h5">Secrets</h4>
            <div v-for="s in needs.secrets" :key="s.name" class="d-flex align-items-center gap-2 py-1 border-bottom">
              <TIcon :name="done.has(`secret:${s.name}`) ? 'circle-check' : 'lock'" :class="done.has(`secret:${s.name}`) ? 'text-success' : 'text-secondary'" />
              <div class="flex-fill"><div class="fw-medium">{{ s.name }}</div><div class="small text-secondary">{{ s.usedBy.join(', ') }}</div></div>
              <TInput v-model="secretValues[s.name]" type="password" size="sm" placeholder="Its value" :aria-label="`${s.name}'s value`" class="secret-input" />
              <TButton size="sm" variant="outline" label="Save" :disabled="!secretValues[s.name]" @click="setSecret(s.name)" />
            </div>
          </section>
          <section v-if="needs.storages.length">
            <h4 class="h5">Storages' locations</h4>
            <div v-for="s in needs.storages" :key="s.name" class="d-flex align-items-center gap-2 py-1 border-bottom">
              <TIcon :name="done.has(`storage:${s.name}`) ? 'circle-check' : 'database'" :class="done.has(`storage:${s.name}`) ? 'text-success' : 'text-secondary'" />
              <div class="flex-fill"><div class="fw-medium">{{ s.name }}</div><div class="small text-secondary">{{ s.kind }}<template v-if="s.settings.length"> · {{ s.settings.join(', ') }}</template></div></div>
              <TButton size="sm" variant="outline" :label="done.has(`storage:${s.name}`) ? 'Change' : 'Set'" @click="setLocation(s.name)" />
            </div>
          </section>
          <section v-if="needs.groups.length">
            <h4 class="h5">User Groups</h4>
            <div class="d-flex align-items-center gap-2">
              <span class="flex-fill small">Pages are limited to {{ needs.groups.join(', ') }}. Make them in Development; add people to them in Members.</span>
              <TButton size="sm" variant="outline" label="Make them" :disabled="needs.groups.every(g => done.has(`group:${g.toLowerCase()}`))" @click="makeGroups" />
            </div>
          </section>
          <section v-if="needs.mail">
            <h4 class="h5">Mail</h4>
            <div class="d-flex align-items-center gap-2">
              <span class="flex-fill small">A workflow sends email: set Development's mail server.</span>
              <TButton size="sm" variant="outline" label="Open Mail" :to="`/projects/${project}/mail`" />
            </div>
          </section>
        </div>
        <div class="d-flex justify-content-between mt-4">
          <TButton variant="ghost" color="neutral" icon="plus" label="Import another" @click="restart" />
          <TButton icon="arrow-right" label="Open the project" :to="`/projects/${project}`" />
        </div>
      </template>
    </TCard>

    <CredentialModal v-if="project" v-model:open="credentialOpen" :project-id="project" :name="null" :suggested="credential"
      @saved="name => done.add(`credential:${credential?.name ?? name}`)" />
    <StorageLocationModal v-if="project" v-model:open="locationOpen" :project-id="project" :storage="locating"
      @saved="() => locating && done.add(`storage:${locating.storage.name}`)" />
  </StudioPage>
</template>

<style scoped>
.secret-input { max-width: 12rem; }
.import-log { max-height: 16rem; overflow: auto; white-space: pre-wrap; }
</style>
