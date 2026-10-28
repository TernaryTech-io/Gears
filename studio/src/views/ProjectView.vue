<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import type { TableColumn, TabsItem } from '@nuxt/ui'
import { useToast } from '@nuxt/ui/composables'
import {
  api, buildColor, errorText, formatDate, projectRoles,
  type BuildRun, type Commit, type DirectoryUser, type EnvironmentInfo, type Member, type Project, type ProjectRole
} from '../api'
import BuildLog from '../components/BuildLog.vue'
import CodePanel from '../components/CodePanel.vue'
import ModelDesigner from '../components/ModelDesigner.vue'
import QueryPanel from '../components/QueryPanel.vue'
import StudioPage from '../components/StudioPage.vue'
import { loadLicense } from '../session'

const props = defineProps<{ id: string }>()
const route = useRoute()
const router = useRouter()
const toast = useToast()

const tabs: TabsItem[] = [
  { label: 'Model', value: 'model', icon: 'i-lucide-shapes' },
  { label: 'Data', value: 'data', icon: 'i-lucide-table-2' },
  { label: 'Code', value: 'code', icon: 'i-lucide-code-xml' },
  { label: 'History', value: 'history', icon: 'i-lucide-history' },
  { label: 'Members', value: 'members', icon: 'i-lucide-users' },
  { label: 'Settings', value: 'settings', icon: 'i-lucide-settings' }
]
const tab = ref<string>(tabs.some(t => t.value === route.query.tab) ? route.query.tab as string : 'model')
watch(tab, value => router.replace({ query: { ...route.query, tab: value } }))

const project = ref<Project | null>(null)
const members = ref<Member[]>([])
const directory = ref<DirectoryUser[]>([])
const builds = ref<BuildRun[]>([])
const commits = ref<Commit[]>([])
const development = ref<EnvironmentInfo | null>(null)
const connection = ref('')
const openRun = ref<string | null>(null)
const error = ref('')
const edit = ref({ name: '', description: '' })
const adding = ref({ userId: undefined as string | undefined, role: 'Viewer' as ProjectRole })

const isOwner = computed(() => project.value?.role === 'Owner')
const canBuild = computed(() => ['Builder', 'Developer', 'Owner'].includes(project.value?.role ?? ''))
const candidates = computed(() => directory.value
  .filter(u => !members.value.some(m => m.userId === u.id))
  .map(u => ({ label: u.name, description: u.email, value: u.id })))
const seatNote: Record<ProjectRole, string> = {
  Viewer: 'no seat', Editor: 'editor seat', Builder: 'builder seat', Developer: 'builder seat', Owner: 'builder seat'
}
const roleItems = projectRoles.map(role => ({ label: `${role} (${seatNote[role]})`, value: role }))

const buildColumns: TableColumn<BuildRun>[] = [
  { accessorKey: 'title', header: 'What' },
  { accessorKey: 'status', header: 'Status' },
  { accessorKey: 'started', header: 'Started' },
  { accessorKey: 'commit', header: 'Commit' },
  { id: 'actions', header: '' }
]
const memberColumns = computed<TableColumn<Member>[]>(() => [
  { accessorKey: 'name', header: 'Name' },
  { accessorKey: 'email', header: 'Email' },
  { accessorKey: 'role', header: 'Role' },
  ...(isOwner.value ? [{ id: 'actions', header: '' }] : [])
])

async function load() {
  try {
    project.value = await api.project(props.id)
    edit.value = { name: project.value.name, description: project.value.description ?? '' }
    ;[members.value, builds.value, commits.value, development.value] = await Promise.all([
      api.members(props.id), api.builds(props.id), api.commits(props.id), api.development(props.id)
    ])
    if (isOwner.value) directory.value = await api.directory()
  } catch (e) {
    error.value = errorText(e, 'The project could not be loaded.')
  }
}
onMounted(load)

async function run(action: () => Promise<unknown>, success?: string) {
  error.value = ''
  try {
    await action()
    if (success) toast.add({ title: success, color: 'success', icon: 'i-lucide-check' })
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
const saveConnection = () => run(async () => {
  await api.setDevelopment(props.id, connection.value.trim() || null)
  connection.value = ''
}, 'Saved the Development database connection.')
const updateDatabase = () => run(async () => {
  const result = await api.updateDevelopment(props.id)
  openRun.value = result.run.id
})

async function destroy() {
  if (!project.value || !confirm(`Delete ${project.value.name}? Its repository is archived on the server; this can't be undone here.`)) return
  await run(() => api.deleteProject(props.id))
  if (!error.value) router.push({ name: 'projects' })
}
</script>

<template>
  <StudioPage wide :fill="['model', 'data', 'code'].includes(tab)">
    <template #header>
      <div class="flex w-full flex-wrap items-center justify-between gap-4">
        <div class="min-w-0">
          <UBreadcrumb :items="[{ label: 'Projects', icon: 'i-lucide-boxes', to: '/projects' }, { label: project?.name ?? '…' }]" class="mb-1" />
          <h1 class="text-2xl font-bold text-highlighted">{{ project?.name ?? 'Project' }}</h1>
          <p v-if="project" class="mt-1 flex flex-wrap items-center gap-x-2 text-sm text-muted">
            <span>{{ project.description || 'No description.' }}</span>
            <span>·</span><span class="font-mono">{{ project.rootNamespace }}</span>
            <span>·</span><span>{{ project.provider }}</span>
            <UBadge variant="subtle" size="sm">{{ project.role }}</UBadge>
          </p>
        </div>
        <!-- The model designer puts its save actions here. -->
        <div id="project-actions" class="flex items-center gap-2" />
      </div>
    </template>

    <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" class="shrink-0" />

    <template v-if="project">
      <UTabs v-model="tab" :items="tabs" :content="false" variant="link" class="w-full shrink-0" />

      <ModelDesigner v-if="tab === 'model'" class="min-h-0 flex-1" :project-id="id" @saved="load" />

      <QueryPanel v-else-if="tab === 'data'" class="min-h-0 flex-1" :project-id="id" />

      <CodePanel v-else-if="tab === 'code'" class="min-h-0 flex-1" :project-id="id" />

      <div v-else-if="tab === 'history'" class="flex w-full max-w-5xl flex-col gap-6">
        <UCard :ui="{ body: 'p-0 sm:p-0' }">
          <template #header>
            <h2 class="font-semibold text-highlighted">Builds</h2>
            <p class="text-sm text-muted">Each save generates, builds, migrates and commits.</p>
          </template>
          <UTable :data="builds" :columns="buildColumns" empty="No builds yet. Saving the model starts one.">
            <template #status-cell="{ row }">
              <UBadge :color="buildColor[(row.original as BuildRun).status]" variant="subtle">{{ row.original.status }}</UBadge>
            </template>
            <template #started-cell="{ row }">{{ formatDate(row.original.started) }}</template>
            <template #commit-cell="{ row }"><code class="text-muted">{{ row.original.commit?.slice(0, 10) ?? '—' }}</code></template>
            <template #actions-cell="{ row }">
              <div class="text-right">
                <UButton size="xs" color="neutral" variant="outline" :icon="openRun === row.original.id ? 'i-lucide-chevron-up' : 'i-lucide-scroll-text'"
                  @click="openRun = openRun === row.original.id ? null : row.original.id">
                  {{ openRun === row.original.id ? 'Hide log' : 'Log' }}
                </UButton>
              </div>
            </template>
          </UTable>
          <template v-if="openRun" #footer>
            <BuildLog :key="openRun" :project-id="id" :run-id="openRun" @finished="load" />
          </template>
        </UCard>

        <UCard>
          <template #header>
            <h2 class="font-semibold text-highlighted">Commits</h2>
          </template>
          <p v-if="!commits.length" class="text-sm text-muted">The repository is created by the first save.</p>
          <ul v-else class="flex flex-col divide-y divide-default text-sm">
            <li v-for="c in commits" :key="c.commit" class="flex flex-wrap items-baseline gap-x-3 py-2 first:pt-0 last:pb-0">
              <code class="text-xs text-muted">{{ c.commit.slice(0, 10) }}</code>
              <span class="text-highlighted">{{ c.subject }}</span>
              <span class="text-muted">{{ c.author }} · {{ formatDate(c.date) }}</span>
            </li>
          </ul>
        </UCard>
      </div>

      <UCard v-else-if="tab === 'members'" class="w-full max-w-5xl" :ui="{ body: 'p-0 sm:p-0' }">
        <template #header>
          <h2 class="font-semibold text-highlighted">Members</h2>
          <p class="text-sm text-muted">Viewers are free. Editors take an editor seat; Builders, Developers and Owners take a builder seat.</p>
        </template>
        <UTable :data="members" :columns="memberColumns">
          <template #name-cell="{ row }"><span class="font-medium text-highlighted">{{ row.original.name }}</span></template>
          <template #role-cell="{ row }">
            <USelect v-if="isOwner" :model-value="row.original.role" :items="roleItems" class="w-56" :aria-label="`Role of ${row.original.name}`"
              @update:model-value="setRole(row.original, $event as ProjectRole)" />
            <span v-else>{{ row.original.role }}</span>
          </template>
          <template #actions-cell="{ row }">
            <div class="text-right">
              <UButton size="xs" color="error" variant="ghost" icon="i-lucide-user-minus" @click="remove(row.original)">Remove</UButton>
            </div>
          </template>
        </UTable>
        <template v-if="isOwner" #footer>
          <form class="flex flex-wrap items-center gap-2" @submit.prevent="add">
            <USelectMenu v-model="adding.userId" :items="candidates" value-key="value" placeholder="Add a user…" class="min-w-64 flex-1"
              :search-input="{ placeholder: 'Search users…' }" aria-label="User to add" />
            <USelect v-model="adding.role" :items="roleItems" class="w-56" aria-label="Role" />
            <UButton type="submit" icon="i-lucide-user-plus" :disabled="!adding.userId">Add</UButton>
          </form>
        </template>
      </UCard>

      <div v-else class="flex w-full max-w-5xl flex-col gap-6">
        <UCard>
          <template #header>
            <h2 class="font-semibold text-highlighted">Development database</h2>
            <p class="text-sm text-muted">Model changes are migrated into this database when you save.</p>
          </template>
          <div class="flex flex-col gap-5">
            <dl v-if="development" class="grid grid-cols-[10rem_1fr] gap-x-4 gap-y-2 text-sm">
              <dt class="text-muted">Connection</dt>
              <dd class="font-mono break-all">
                {{ development.connectionString ?? 'Not configured' }}
                <UBadge v-if="development.isDefault" color="neutral" variant="subtle" size="sm" class="ms-1">default file</UBadge>
              </dd>
              <dt class="text-muted">Up to date with</dt>
              <dd><code>{{ development.appliedCommit?.slice(0, 10) ?? '—' }}</code> <span class="text-muted">{{ formatDate(development.appliedAt) }}</span></dd>
            </dl>
            <form v-if="isOwner" class="flex flex-col gap-2" @submit.prevent="saveConnection">
              <UFormField label="Connection string"
                :help="`Stored encrypted. Leave it empty and save to clear it${['SqlLite', 'LiteDb'].includes(project.provider) ? ' and use the default file' : ''}.`">
                <div class="flex flex-wrap gap-2">
                  <UInput v-model="connection" autocomplete="off" class="min-w-72 flex-1" :ui="{ base: 'font-mono' }"
                    :placeholder="project.provider === 'PgSql' ? 'Host=localhost;Database=shop_dev;Username=…;Password=…' : 'Connection string'" />
                  <UButton type="submit">Save connection</UButton>
                </div>
              </UFormField>
            </form>
            <div v-if="canBuild">
              <UButton color="neutral" variant="outline" icon="i-lucide-database-zap" :disabled="!development?.configured" @click="updateDatabase">
                Update database now
              </UButton>
            </div>
            <BuildLog v-if="openRun" :key="openRun" :project-id="id" :run-id="openRun" @finished="load" />
          </div>
        </UCard>

        <UCard v-if="isOwner">
          <template #header>
            <h2 class="font-semibold text-highlighted">Project</h2>
          </template>
          <form class="flex flex-col gap-4" @submit.prevent="save">
            <UFormField label="Name" required><UInput v-model="edit.name" required class="w-full" /></UFormField>
            <UFormField label="Description"><UInput v-model="edit.description" class="w-full" /></UFormField>
            <div class="flex justify-between">
              <UButton type="submit">Save</UButton>
              <UButton color="error" variant="outline" icon="i-lucide-trash-2" @click="destroy">Delete project</UButton>
            </div>
          </form>
        </UCard>
      </div>
    </template>
  </StudioPage>
</template>
