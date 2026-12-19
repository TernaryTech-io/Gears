<script setup lang="ts">
// A project: the section the route names (/projects/{id}/{section}), in the environment selected in
// the top bar. The sidebar and the top bar's switchers navigate between sections, projects and
// environments. Sections the back end can't serve yet show what's planned.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { useToast, type TableColumn } from '@ternarytech-io/gears-ui'
import {
  api, errorText, projectRoles,
  type DirectoryUser, type Member, type Project, type ProjectRole, type ProjectWorkerInfo,
  type AiBuildView
} from '../api'
import CodePanel from '../components/CodePanel.vue'
import DatabasePanel from '../components/DatabasePanel.vue'
import DataSourcesPanel from '../components/DataSourcesPanel.vue'
import FileStoragePanel from '../components/FileStoragePanel.vue'
import StoragesPanel from '../components/StoragesPanel.vue'
import FileExplorerPanel from '../components/FileExplorerPanel.vue'
import VaultPanel from '../components/VaultPanel.vue'
import ConnectorsPanel from '../components/ConnectorsPanel.vue'
import MailPanel from '../components/MailPanel.vue'
import SchedulesPanel from '../components/SchedulesPanel.vue'
import EnvironmentsPanel from '../components/EnvironmentsPanel.vue'
import GroupsPanel from '../components/GroupsPanel.vue'
import GroupRolesPanel from '../components/GroupRolesPanel.vue'
import AppGrantsPanel from '../components/AppGrantsPanel.vue'
import HistoryPanel from '../components/HistoryPanel.vue'
import ModelDesigner from '../components/ModelDesigner.vue'
import ProjectDashboard from '../components/dashboard/ProjectDashboard.vue'
import NavigationBuilder from '../components/NavigationBuilder.vue'
import PageBuilder from '../components/PageBuilder.vue'
import PipelinesPanel from '../components/PipelinesPanel.vue'
import PlannedSection from '../components/PlannedSection.vue'
import ApiEndpointsPanel from '../components/ApiEndpointsPanel.vue'
import ConvertersPanel from '../components/ConvertersPanel.vue'
import FileCategoriesPanel from '../components/FileCategoriesPanel.vue'
import ApiKeysPanel from '../components/ApiKeysPanel.vue'
import ApiDocsPanel from '../components/ApiDocsPanel.vue'
import AppDocsPanel from '../components/AppDocsPanel.vue'
import QueryPanel from '../components/QueryPanel.vue'
import StudioPage from '../components/StudioPage.vue'
import ThemeDesigner from '../components/ThemeDesigner.vue'
import { initials } from '../format'
import { sectionOf } from '../projectSections'
import { loadEnvironments, loadLicense, session, setHasApplication } from '../session'
import AiNotesCard from '../components/ai/AiNotesCard.vue'
import SharingCard from '../components/SharingCard.vue'
import { useAiStatus } from '../components/ai/aiStatus'

// What the AI remembers about the project (AI-Studio-Plan step 7), for its Builders while AI is on.
const aiStatus = useAiStatus()

const props = defineProps<{ id: string; section?: string }>()
const router = useRouter()
const toast = useToast()

const current = computed(() => sectionOf(props.section))
// An earlier section id (such as views) moves to the current one, so the menu shows it.
watch(() => props.section, section => {
  if (section && current.value.id !== section && current.value !== sectionOf(undefined)) router.replace(`/projects/${props.id}/${current.value.id}`)
}, { immediate: true })

const project = ref<Project | null>(null)
const members = ref<Member[]>([])
const directory = ref<DirectoryUser[]>([])
const error = ref('')
const edit = ref({ name: '', description: '' })
const adding = ref({ userId: undefined as string | undefined, role: 'Viewer' as ProjectRole })

const isOwner = computed(() => project.value?.role === 'Owner')
const isBuilder = computed(() => ['Owner', 'Builder', 'Developer'].includes(project.value?.role ?? ''))
const isEditor = computed(() => isBuilder.value || project.value?.role === 'Editor')
// "Launch" opens the selected environment's Application in a new tab (for now, the Studio's preview
// of it).
const launchHref = computed(() => router.resolve({ name: 'app', params: { id: props.id, environment: session.environment.toLowerCase() } }).href)
const candidates = computed(() => directory.value
  .filter(u => !members.value.some(m => m.userId === u.id))
  .map(u => ({ label: u.name, description: u.email, value: u.id })))
const seatNote: Record<ProjectRole, string> = {
  Viewer: 'no seat', Editor: 'editor seat', Builder: 'builder seat', Developer: 'builder seat', Owner: 'builder seat'
}
const roleItems = projectRoles.map(role => ({ label: `${role} (${seatNote[role]})`, value: role }))

const memberColumns = computed<TableColumn<Member>[]>(() => [
  { key: 'name', label: 'Name' },
  { key: 'email', label: 'Email' },
  { key: 'role', label: 'Role' },
  ...(isOwner.value ? [{ key: 'actions', label: '', align: 'end' as const }] : [])
])

const stoppedBuild = ref<AiBuildView | null>(null)
const stoppedAt = computed(() => stoppedBuild.value?.steps.find(s => s.state !== 'Done' && s.state !== 'Skipped')?.title ?? null)
const stoppedTitle = computed(() => (stoppedAt.value ? `The AI's build of this project stopped at: ${stoppedAt.value}.` : "The AI's build of this project isn't finished."))
async function load() {
  try {
    project.value = await api.project(props.id)
    session.project = project.value
    await loadEnvironments(props.id)
    edit.value = { name: project.value.name, description: project.value.description ?? '' }
    members.value = await api.members(props.id)
    if (isOwner.value) directory.value = await api.directory()
    const settings = await api.appBuilder(props.id).catch(() => null)
    frameDomains.value = settings?.frameDomains ?? null
    makeForms.value = settings?.makeForms ?? false
    scripts.value = settings?.scripts ?? true
    scriptSeconds.value = settings?.scriptSeconds ?? 5
    domainsDraft.value = [...(settings?.frameDomains ?? [])]
    projectWorker.value = await api.projectWorker(props.id).catch(() => null)
    // A staged build the AI didn't finish (AI-Build-Quality-Plan step 6): said, to carry on.
    stoppedBuild.value = isBuilder.value ? await api.aiLatestBuild(props.id).then(b => (b && Array.isArray(b.steps) && b.state !== 'Done' ? b : null)).catch(() => null) : null
  } catch (e) {
    error.value = errorText(e, 'The project could not be loaded.')
  }
}
// Opening another project reuses this page.
watch(() => props.id, load, { immediate: true })
onBeforeUnmount(() => { session.project = null })

async function run(action: () => Promise<unknown>, success?: string) {
  error.value = ''
  try {
    await action()
    if (success) toast.add({ title: success, color: 'success', icon: 'check' })
    await load()
    await loadLicense()
  } catch (e) {
    error.value = errorText(e, 'That didn’t work.')
  }
}

const save = () => run(() => api.updateProject(props.id, edit.value), 'Saved.')

// The Worker in the repository (null until known): what it builds with.
const projectWorker = ref<ProjectWorkerInfo | null>(null)

// Whether pages' scripts run, and how long one may (Owners).
const scripts = ref(true)
const scriptSeconds = ref(5)
const setScripts = (on: boolean, seconds = scriptSeconds.value) => run(() => api.setScripts(props.id, on, seconds),
  on ? `Scripts run, for ${seconds} seconds at most.` : 'Scripts are off: Run script handlers don\'t run, and pages with them can\'t be saved.')

// Whether Gears makes a form and a details module for each model (Owners).
const makeForms = ref(false)
const setMakeForms = (on: boolean) => run(() => api.setMakeForms(props.id, on),
  on ? 'Forms are made for models (the existing ones have theirs now).' : 'Forms are no longer made for new models.')

// The sites a page's iframes may show (null: any); Owners set them, and pages are checked on save.
const frameDomains = ref<string[] | null>(null)
const domainsDraft = ref<string[]>([])
const domainsChanged = computed(() => JSON.stringify([...domainsDraft.value].sort()) !== JSON.stringify([...(frameDomains.value ?? [])].sort()))
const limitFrames = (on: boolean) => run(() => api.setFrameDomains(props.id, on ? domainsDraft.value : null),
  on ? 'Iframes now show only the allowed sites.' : 'Iframes can show any site.')
const saveDomains = () => run(() => api.setFrameDomains(props.id, domainsDraft.value), 'Saved the allowed sites.')
const setRole = (member: Member, role: ProjectRole) => run(() => api.setMember(props.id, member.userId, role))
// The groups that give a member a role (AU12), said as "Builder through Ops".
const viaText = (member: Member) => (member.via ?? []).map(v => `${v.role} through ${v.name}`).join(', ')
const remove = (member: Member) => run(() => api.removeMember(props.id, member.userId))
const add = () => run(async () => {
  if (!adding.value.userId) return
  await api.setMember(props.id, adding.value.userId, adding.value.role)
  adding.value = { userId: undefined, role: 'Viewer' }
})

async function destroy() {
  if (!project.value || !confirm(`Delete ${project.value.name}? Its repository is archived on the server; this can't be undone here.`)) return
  await run(() => api.deleteProject(props.id))
  if (!error.value) router.push({ name: 'projects' })
}
</script>

<template>
  <!-- The dashboard brings its own heading: the environment's name. -->
  <StudioPage :flush="current.workspace" :title="current.workspace || current.id === 'overview' ? undefined : current.label"
    :description="current.workspace || current.id === 'overview' ? undefined : current.description">
    <!-- The work sections put their actions here (the model builder's save and build). -->
    <template #actions>
      <div v-if="current.workspace" id="project-actions" class="d-flex align-items-center gap-2" />
      <TButton v-if="session.hasApplication" :href="launchHref" target="_blank" color="neutral" icon="external-link" label="Launch" />
    </template>

    <TAlert v-if="error" color="error" :title="error" class="mb-0 flex-shrink-0" />
    <TAlert v-if="stoppedBuild" color="info" icon="sparkles" class="mb-0 flex-shrink-0" data-testid="stopped-build"
      :title="stoppedTitle"
      description="Retry, skip or change that step, and it carries on.">
      <TButton size="sm" icon="player-play" label="Carry on" :to="{ name: 'ai-scaffold', query: { project: id } }" class="mt-2" />
    </TAlert>

    <template v-if="project">
      <ProjectDashboard v-if="current.id === 'overview'" :key="`overview-${id}`" :project-id="id" :can-build="isBuilder" />
      <ModelDesigner v-else-if="current.id === 'model'" :key="`model-${id}`" :project-id="id" @saved="load" />

      <ModelDesigner v-else-if="current.id === 'datasets'" :key="`datasets-${id}`" mode="datasets" :project-id="id" @saved="load" />

      <QueryPanel v-else-if="current.id === 'data'" :key="`data-${id}`" :project-id="id" />

      <PageBuilder v-else-if="current.id === 'pages'" :key="`pages-${id}`" :project="project" />

      <PageBuilder v-else-if="current.id === 'modules'" :key="`modules-${id}`" :project="project" kind="module" />

      <NavigationBuilder v-else-if="current.id === 'navigation'" :key="`navigation-${id}`" :project="project" />

      <ThemeDesigner v-else-if="current.id === 'theme'" :key="`theme-${id}`" :project="project" />

      <DataSourcesPanel v-else-if="current.id === 'sources'" :key="`sources-${id}`" :project-id="id" :can-edit="isBuilder" />

      <StoragesPanel v-else-if="current.id === 'storages'" :key="`storages-${id}`" :project-id="id" :can-edit="isBuilder" />

      <FileStoragePanel v-else-if="current.id === 'storage'" :key="`storage-${id}`" :project-id="id" />

      <FileExplorerPanel v-else-if="current.id === 'files'" :key="`files-${id}`" :project-id="id" :can-edit="isEditor" :can-purge="isBuilder" />

      <VaultPanel v-else-if="current.id === 'vault'" :key="`vault-${id}`" :project-id="id" :can-edit="isBuilder" />
      <ConnectorsPanel v-else-if="current.id === 'connectors'" :key="`connectors-${id}`" :project-id="id" :can-edit="isBuilder" />
      <MailPanel v-else-if="current.id === 'mail'" :key="`mail-${id}`" :project-id="id" :can-edit="isBuilder" />
      <SchedulesPanel v-else-if="current.id === 'schedules'" :key="`schedules-${id}`" :project-id="id" :can-edit="isBuilder" />

      <ConvertersPanel v-else-if="current.id === 'converters'" :key="`converters-${id}`" :project-id="id" :can-edit="isBuilder" />
      <FileCategoriesPanel v-else-if="current.id === 'file-categories'" :key="`file-categories-${id}`" :project-id="id" :can-edit="isBuilder" :is-owner="isOwner" />

      <ApiEndpointsPanel v-else-if="current.id === 'api-endpoints'" :key="`api-${id}`" :project-id="id" :can-edit="isBuilder" />

      <ApiKeysPanel v-else-if="current.id === 'api-keys'" :key="`api-keys-${id}`" :project-id="id" :can-build="isBuilder" :is-owner="isOwner" />

      <ApiDocsPanel v-else-if="current.id === 'api-docs'" :key="`api-docs-${id}`" :project-id="id" />

      <AppDocsPanel v-else-if="current.id === 'app-docs'" :key="`app-docs-${id}`" />

      <PipelinesPanel v-else-if="current.id === 'pipelines'" :key="`pipelines-${id}`" :project-id="id" :can-edit="isBuilder" />
      <PipelinesPanel v-else-if="current.id === 'workflows'" :key="`workflows-${id}`" kind="workflow" :project-id="id" :can-edit="isBuilder" />

      <PlannedSection v-else-if="current.planned" :section="current" />

      <CodePanel v-else-if="current.id === 'code'" :key="`code-${id}`" :project-id="id" />

      <EnvironmentsPanel v-else-if="current.id === 'environments'" :key="`env-${id}`" :project="project" @changed="load" />

      <DatabasePanel v-else-if="current.id === 'database'" :key="`database-${id}`" :project="project" />

      <HistoryPanel v-else-if="current.id === 'history'" :key="`history-${id}`" :project-id="id" @changed="load" />

      <div v-else-if="current.id === 'members'" class="vstack gap-3">
      <TCard title="Members" class="mb-0"
        subtitle="Viewers are free. Editors take an editor seat; Builders, Developers and Owners take a builder seat." flush>
        <TTable card :rows="members" :columns="memberColumns" row-key="userId">
          <template #name-cell="{ row }">
            <div class="d-flex align-items-center gap-2">
              <TAvatar :text="initials(row.name)" size="sm" />
              <span class="fw-medium">{{ row.name }}</span>
            </div>
          </template>
          <template #email-cell="{ row }"><span class="text-secondary">{{ row.email }}</span></template>
          <template #role-cell="{ row }">
            <TSelect v-if="isOwner" :model-value="row.direct ?? undefined" :items="roleItems" size="sm" style="width: 14rem" placeholder="None by hand"
              :aria-label="`Role of ${row.name}`" @update:model-value="v => v && setRole(row, v as ProjectRole)" />
            <TBadge v-else color="neutral" :label="row.role" />
            <div v-if="row.via?.length" class="small text-secondary mt-1">{{ viaText(row) }}</div>
          </template>
          <template #actions-cell="{ row }">
            <TButton v-if="row.direct" size="sm" color="error" variant="ghost" icon="user-minus" label="Remove"
              :title="row.via?.length ? 'Takes away the role given by hand; their groups still give theirs.' : undefined" @click="remove(row)" />
          </template>
        </TTable>
        <template v-if="isOwner" #footer>
          <form class="d-flex flex-wrap align-items-center gap-2" @submit.prevent="add">
            <div class="flex-fill" style="min-width: 16rem">
              <TSelectMenu v-model="adding.userId" :items="candidates" placeholder="Add a user…" search-placeholder="Search users…" aria-label="User to add" />
            </div>
            <TSelect v-model="adding.role" :items="roleItems" style="width: 14rem" aria-label="Role" />
            <TButton type="submit" icon="user-plus" label="Add" :disabled="!adding.userId" />
          </form>
        </template>
      </TCard>
      <GroupRolesPanel :project-id="id" :is-owner="isOwner" :role-items="roleItems" @changed="load" />
      <AppGrantsPanel :project-id="id" :is-owner="isOwner" />
      <GroupsPanel :project-id="id" :members="members" :is-owner="isOwner" />
      </div>

      <template v-else>
        <TCard title="About" class="mb-0">
          <div class="datagrid">
            <div class="datagrid-item">
              <div class="datagrid-title">Description</div>
              <div class="datagrid-content">{{ project.description || 'No description.' }}</div>
            </div>
            <div class="datagrid-item">
              <div class="datagrid-title">Root namespace</div>
              <div class="datagrid-content font-monospace">{{ project.rootNamespace }}</div>
            </div>
            <div class="datagrid-item">
              <div class="datagrid-title">Database</div>
              <div class="datagrid-content">{{ project.provider }}</div>
            </div>
            <div class="datagrid-item">
              <div class="datagrid-title">Your role</div>
              <div class="datagrid-content"><TBadge :label="project.role" /></div>
            </div>
          </div>
        </TCard>

        <AiNotesCard v-if="aiStatus?.available && isBuilder" :project-id="id" />

        <TCard title="Options" class="mb-0">
          <TSwitch :model-value="session.hasApplication" :disabled="!isOwner" label="Has Application"
            description="The project has a front-end Application. When it's off, the App Builder is hidden. Saved with the project's files, so it's promoted like them."
            class="mb-0" @update:model-value="v => run(() => setHasApplication(v), v ? 'The Application is on.' : 'The Application is off.')" />
          <TSeparator class="my-3" />
          <TSwitch :model-value="scripts" :disabled="!isOwner" label="Scripts"
            description="Run script handlers: JavaScript in a sandbox with no access to the app, its session or the network, stopped at a time limit."
            class="mb-0" @update:model-value="v => setScripts(!!v)" />
          <div v-if="scripts" class="d-flex align-items-center gap-2 mt-2">
            <span class="small text-secondary">Time limit</span>
            <TInputNumber :model-value="scriptSeconds" size="sm" :min="1" :max="30" :disabled="!isOwner" style="width: 8rem" aria-label="Time limit in seconds"
              @update:model-value="v => v != null && v !== scriptSeconds && setScripts(true, Math.max(1, Math.min(30, Math.round(v))))" />
            <span class="small text-secondary">seconds (1 to 30)</span>
          </div>
          <TSeparator class="my-3" />
          <TSwitch :model-value="makeForms" :disabled="!isOwner" label="Make forms for models"
            description="Gears makes a form (create and edit) and a details module for each model, in the Module Builder's Made from models. They follow the model until they're edited. Turning it on makes them for the models there are."
            class="mb-0" @update:model-value="setMakeForms" />
          <TSeparator class="my-3" />
          <TSwitch :model-value="frameDomains !== null" :disabled="!isOwner" label="Allowed sites for iframes"
            description="When it's on, a page's iframes can only show these sites (and the sites under them) or paths on the app; pages are checked when they're saved. Saved with the project's files."
            class="mb-0" @update:model-value="limitFrames" />
          <div v-if="frameDomains !== null" class="d-flex gap-2 align-items-start mt-2">
            <TInputTags v-model="domainsDraft" placeholder="example.com" :disabled="!isOwner" class="flex-fill" aria-label="Allowed sites" />
            <TButton v-if="isOwner" label="Save" :disabled="!domainsChanged" @click="saveDomains" />
          </div>
          <TSeparator class="my-3" />
          <div>
            <div class="fw-medium">Worker</div>
            <div class="small text-secondary">
              The host that runs the project's pipelines (bulk work such as conversions and migrations), beside each environment's app.
              It's in the project's code<template v-if="projectWorker?.hasWorker"> at <code>{{ projectWorker.folder }}</code></template>, and Gears keeps its files current.
              Start it, and set how its workers run, on the Environment page. Your own node types are node projects in <code>nodes/</code>
              (<code>gears nodes new</code> in a clone, then <code>gears push</code>).
            </div>
            <div v-if="projectWorker?.nodeProjects.length || projectWorker?.packages.length" class="small mt-2 vstack gap-1">
              <div v-for="p in projectWorker.nodeProjects" :key="p" class="d-flex align-items-center gap-2">
                <TIcon name="folder-code" class="text-secondary" /><code>{{ p }}</code>
              </div>
              <div v-for="p in projectWorker.packages" :key="p" class="d-flex align-items-center gap-2">
                <TIcon name="package" class="text-secondary" /><span>{{ p }}</span><span class="text-secondary">· a package in <code>.gears/nodes</code></span>
              </div>
            </div>
            <div v-else-if="projectWorker?.hasWorker" class="small text-secondary mt-2">No node projects yet: the Worker has Gears' own node types.</div>
          </div>
          <TSeparator class="my-3" />
          <div class="d-flex align-items-start justify-content-between gap-3">
            <div>
              <div class="fw-medium">API keys <TBadge color="neutral" label="Coming soon" class="ms-1" /></div>
              <div class="small text-secondary">Keys for services that call the project's API, with Read, Write and Delete access per model.</div>
            </div>
            <TButton color="neutral" variant="outline" icon="key" label="New API key" disabled />
          </div>
        </TCard>

        <SharingCard :project-id="id" :is-builder="isBuilder" />

        <TCard v-if="isOwner" title="Project" class="mb-0">
          <form class="vstack gap-3" @submit.prevent="save">
            <TFormField label="Name" required><TInput v-model="edit.name" required /></TFormField>
            <TFormField label="Description"><TInput v-model="edit.description" /></TFormField>
            <div class="d-flex justify-content-between">
              <TButton type="submit" label="Save" />
              <TButton color="error" variant="outline" icon="trash" label="Delete project" @click="destroy" />
            </div>
          </form>
        </TCard>
      </template>
    </template>
  </StudioPage>
</template>
