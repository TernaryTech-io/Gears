<script setup lang="ts">
// A project: the section the route names (/projects/{id}/{section}), in the environment selected in
// the top bar. The sidebar and the top bar's switchers navigate between sections, projects and
// environments. Sections the back end can't serve yet show what's planned.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { useToast, type TableColumn } from '@ternarytech-io/gears-ui'
import {
  api, errorText, projectRoles,
  type DirectoryUser, type Member, type Project, type ProjectRole
} from '../api'
import CodePanel from '../components/CodePanel.vue'
import DatabasePanel from '../components/DatabasePanel.vue'
import DataSourcesPanel from '../components/DataSourcesPanel.vue'
import FileStoragePanel from '../components/FileStoragePanel.vue'
import FilesPanel from '../components/FilesPanel.vue'
import VaultPanel from '../components/VaultPanel.vue'
import EnvironmentsPanel from '../components/EnvironmentsPanel.vue'
import HistoryPanel from '../components/HistoryPanel.vue'
import ModelDesigner from '../components/ModelDesigner.vue'
import NavigationBuilder from '../components/NavigationBuilder.vue'
import PageBuilder from '../components/PageBuilder.vue'
import PlannedSection from '../components/PlannedSection.vue'
import QueryPanel from '../components/QueryPanel.vue'
import StudioPage from '../components/StudioPage.vue'
import ThemeDesigner from '../components/ThemeDesigner.vue'
import ViewBuilder from '../components/ViewBuilder.vue'
import { initials } from '../format'
import { sectionOf } from '../projectSections'
import { loadEnvironments, loadLicense, session, setHasApplication } from '../session'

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

async function load() {
  try {
    project.value = await api.project(props.id)
    session.project = project.value
    await loadEnvironments(props.id)
    edit.value = { name: project.value.name, description: project.value.description ?? '' }
    members.value = await api.members(props.id)
    if (isOwner.value) directory.value = await api.directory()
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
const setRole = (member: Member, role: ProjectRole) => run(() => api.setMember(props.id, member.userId, role))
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
  <StudioPage :flush="current.workspace" :title="current.workspace ? undefined : current.label" :description="current.workspace ? undefined : current.description">
    <!-- The work sections put their actions here (the model builder's save and build). -->
    <template #actions>
      <div v-if="current.workspace" id="project-actions" class="d-flex align-items-center gap-2" />
      <TButton v-if="session.hasApplication" :href="launchHref" target="_blank" color="neutral" icon="external-link" label="Launch" />
    </template>

    <TAlert v-if="error" color="error" :title="error" class="mb-0 flex-shrink-0" />

    <template v-if="project">
      <ModelDesigner v-if="current.id === 'model'" :key="`model-${id}`" :project-id="id" @saved="load" />

      <ModelDesigner v-else-if="current.id === 'datasets'" :key="`datasets-${id}`" mode="datasets" :project-id="id" @saved="load" />

      <QueryPanel v-else-if="current.id === 'data'" :key="`data-${id}`" :project-id="id" />

      <PageBuilder v-else-if="current.id === 'pages'" :key="`pages-${id}`" :project="project" />

      <ViewBuilder v-else-if="current.id === 'views'" :key="`views-${id}`" :project="project" />

      <NavigationBuilder v-else-if="current.id === 'navigation'" :key="`navigation-${id}`" :project="project" />

      <ThemeDesigner v-else-if="current.id === 'theme'" :key="`theme-${id}`" :project="project" />

      <DataSourcesPanel v-else-if="current.id === 'sources'" :key="`sources-${id}`" :project-id="id" :can-edit="isBuilder" />

      <FileStoragePanel v-else-if="current.id === 'storage'" :key="`storage-${id}`" :project-id="id" />

      <FilesPanel v-else-if="current.id === 'files'" :key="`files-${id}`" :project-id="id" :can-edit="isEditor" :can-purge="isBuilder" />

      <VaultPanel v-else-if="current.id === 'vault'" :key="`vault-${id}`" :project-id="id" :can-edit="isBuilder" />

      <PlannedSection v-else-if="current.planned" :section="current" />

      <CodePanel v-else-if="current.id === 'code'" :key="`code-${id}`" :project-id="id" />

      <EnvironmentsPanel v-else-if="current.id === 'environments'" :key="`env-${id}`" :project="project" @changed="load" />

      <DatabasePanel v-else-if="current.id === 'database'" :key="`database-${id}`" :project="project" />

      <HistoryPanel v-else-if="current.id === 'history'" :key="`history-${id}`" :project-id="id" @changed="load" />

      <TCard v-else-if="current.id === 'members'" title="Members" class="mb-0"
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
            <TSelect v-if="isOwner" :model-value="row.role" :items="roleItems" size="sm" style="width: 14rem" :aria-label="`Role of ${row.name}`"
              @update:model-value="v => v && setRole(row, v as ProjectRole)" />
            <TBadge v-else color="neutral" :label="row.role" />
          </template>
          <template #actions-cell="{ row }">
            <TButton size="sm" color="error" variant="ghost" icon="user-minus" label="Remove" @click="remove(row)" />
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

        <TCard title="Options" class="mb-0">
          <TSwitch :model-value="session.hasApplication" :disabled="!isOwner" label="Has Application"
            description="The project has a front-end Application. When it's off, the App Builder is hidden. Saved with the project's files, so it's promoted like them."
            class="mb-0" @update:model-value="v => run(() => setHasApplication(v), v ? 'The Application is on.' : 'The Application is off.')" />
          <TSeparator class="my-3" />
          <div class="d-flex align-items-start justify-content-between gap-3">
            <div>
              <div class="fw-medium">API keys <TBadge color="neutral" label="Coming soon" class="ms-1" /></div>
              <div class="small text-secondary">Keys for services that call the project's API, with Read, Write and Delete access per model.</div>
            </div>
            <TButton color="neutral" variant="outline" icon="key" label="New API key" disabled />
          </div>
        </TCard>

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
