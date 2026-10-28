<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import {
  api, ApiError, formatDate, projectRoles,
  type BuildRun, type Commit, type DirectoryUser, type EnvironmentInfo, type Member, type Project, type ProjectRole
} from '../api'
import BuildLog from '../components/BuildLog.vue'
import Icon from '../components/Icon.vue'
import ModelDesigner from '../components/ModelDesigner.vue'
import { loadLicense } from '../session'

const props = defineProps<{ id: string }>()
const route = useRoute()
const router = useRouter()

type Tab = 'model' | 'history' | 'members' | 'settings'
const tabs: { id: Tab; label: string }[] = [
  { id: 'model', label: 'Model' }, { id: 'history', label: 'History' }, { id: 'members', label: 'Members' }, { id: 'settings', label: 'Settings' }
]
const tab = ref<Tab>((tabs.find(t => t.id === route.query.tab)?.id) ?? 'model')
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
const notice = ref('')
const edit = ref({ name: '', description: '' })
const adding = ref({ userId: '', role: 'Viewer' as ProjectRole })

const isOwner = computed(() => project.value?.role === 'Owner')
const canBuild = computed(() => ['Builder', 'Developer', 'Owner'].includes(project.value?.role ?? ''))
const candidates = computed(() => directory.value.filter(u => !members.value.some(m => m.userId === u.id)))
const seatNote: Record<ProjectRole, string> = {
  Viewer: 'no seat', Editor: 'editor seat', Builder: 'builder seat', Developer: 'builder seat', Owner: 'builder seat'
}
const statusClass = { Queued: '', Running: 'primary', Succeeded: 'success', Warning: 'warning', Failed: 'danger' } as const

async function load() {
  try {
    project.value = await api.project(props.id)
    edit.value = { name: project.value.name, description: project.value.description ?? '' }
    ;[members.value, builds.value, commits.value, development.value] = await Promise.all([
      api.members(props.id), api.builds(props.id), api.commits(props.id), api.development(props.id)
    ])
    if (isOwner.value) directory.value = await api.directory()
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'The project could not be loaded.'
  }
}
onMounted(load)

async function run(action: () => Promise<unknown>, success?: string) {
  error.value = ''
  notice.value = ''
  try {
    await action()
    if (success) notice.value = success
    await load()
    await loadLicense()
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'That didn’t work.'
  }
}

const save = () => run(() => api.updateProject(props.id, edit.value), 'Saved.')
const setRole = (member: Member, role: ProjectRole) => run(() => api.setMember(props.id, member.userId, role))
const remove = (member: Member) => run(() => api.removeMember(props.id, member.userId))
const add = () => run(async () => {
  await api.setMember(props.id, adding.value.userId, adding.value.role)
  adding.value = { userId: '', role: 'Viewer' }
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
  <div class="project-page">
  <RouterLink to="/projects" class="back muted"><Icon name="back" /> Projects</RouterLink>
  <div v-if="error" class="alert error" role="alert">{{ error }}</div>
  <div v-if="notice" class="alert success" role="status">{{ notice }}</div>

  <template v-if="project">
    <div class="page-header head">
      <div>
        <h1>{{ project.name }}</h1>
        <p class="muted">{{ project.description || 'No description.' }} · <span class="mono">{{ project.rootNamespace }}</span> · {{ project.provider }}</p>
      </div>
      <!-- The model designer puts its save actions here. -->
      <div id="project-actions" class="row"></div>
    </div>

    <div class="tabs" role="tablist">
      <button v-for="t in tabs" :key="t.id" type="button" role="tab" class="tab" :class="{ active: tab === t.id }"
        :aria-selected="tab === t.id" @click="tab = t.id">{{ t.label }}</button>
    </div>

    <ModelDesigner v-if="tab === 'model'" class="fill" :project-id="id" @saved="load" />

    <div v-else class="scroll">
    <div v-if="tab === 'history'" class="stack">
      <section class="card">
        <h2>Builds</h2>
        <p v-if="!builds.length" class="muted">No builds yet. Saving the model starts one.</p>
        <div v-else class="table-wrap">
          <table>
            <thead><tr><th>What</th><th>Status</th><th>Started</th><th>Commit</th><th></th></tr></thead>
            <tbody>
              <tr v-for="b in builds" :key="b.id">
                <td>{{ b.title }}</td>
                <td><span class="badge" :class="statusClass[b.status]">{{ b.status }}</span></td>
                <td>{{ formatDate(b.started) }}</td>
                <td class="mono muted">{{ b.commit?.slice(0, 10) ?? '—' }}</td>
                <td><button class="btn small" type="button" @click="openRun = openRun === b.id ? null : b.id">{{ openRun === b.id ? 'Hide log' : 'Log' }}</button></td>
              </tr>
            </tbody>
          </table>
        </div>
        <BuildLog v-if="openRun" :key="openRun" :project-id="id" :run-id="openRun" @finished="load" />
      </section>
      <section class="card">
        <h2>Commits</h2>
        <p v-if="!commits.length" class="muted">The repository is created by the first save.</p>
        <ul v-else class="commits">
          <li v-for="c in commits" :key="c.commit">
            <code class="muted">{{ c.commit.slice(0, 10) }}</code> {{ c.subject }}
            <span class="muted">· {{ c.author }} · {{ formatDate(c.date) }}</span>
          </li>
        </ul>
      </section>
    </div>

    <section v-else-if="tab === 'members'" class="card">
      <p class="muted">Your role: <span class="badge primary">{{ project.role }}</span></p>
      <div class="table-wrap">
        <table>
          <thead><tr><th>Name</th><th>Email</th><th>Role</th><th v-if="isOwner"></th></tr></thead>
          <tbody>
            <tr v-for="member in members" :key="member.userId">
              <td>{{ member.name }}</td>
              <td class="muted">{{ member.email }}</td>
              <td>
                <select v-if="isOwner" :value="member.role" :aria-label="`Role of ${member.name}`"
                  @change="setRole(member, ($event.target as HTMLSelectElement).value as ProjectRole)">
                  <option v-for="role in projectRoles" :key="role" :value="role">{{ role }} ({{ seatNote[role] }})</option>
                </select>
                <span v-else>{{ member.role }}</span>
              </td>
              <td v-if="isOwner"><button class="btn small danger" type="button" @click="remove(member)">Remove</button></td>
            </tr>
          </tbody>
        </table>
      </div>
      <form v-if="isOwner" class="row add" @submit.prevent="add">
        <select v-model="adding.userId" required aria-label="User to add">
          <option value="" disabled>Add a user…</option>
          <option v-for="user in candidates" :key="user.id" :value="user.id">{{ user.name }} ({{ user.email }})</option>
        </select>
        <select v-model="adding.role" aria-label="Role">
          <option v-for="role in projectRoles" :key="role" :value="role">{{ role }} ({{ seatNote[role] }})</option>
        </select>
        <button class="btn primary" type="submit" :disabled="!adding.userId">Add</button>
      </form>
      <p class="hint">Viewers are free. Editors take an editor seat; Builders, Developers and Owners take a builder seat.</p>
    </section>

    <div v-else class="stack">
      <section class="card stack">
        <h2>Development database</h2>
        <p class="muted">Model changes are migrated into this database when you save.</p>
        <dl v-if="development" class="details">
          <dt>Connection</dt>
          <dd class="mono">{{ development.connectionString ?? 'Not configured' }} <span v-if="development.isDefault" class="badge">default file</span></dd>
          <dt>Up to date with</dt>
          <dd><code>{{ development.appliedCommit?.slice(0, 10) ?? '—' }}</code> <span class="muted">{{ formatDate(development.appliedAt) }}</span></dd>
        </dl>
        <form v-if="isOwner" class="row add" @submit.prevent="saveConnection">
          <input v-model="connection" class="mono grow" autocomplete="off"
            :placeholder="project.provider === 'PgSql' ? 'Host=localhost;Database=shop_dev;Username=…;Password=…' : 'Connection string'"
            aria-label="Connection string" />
          <button class="btn primary" type="submit">Save connection</button>
        </form>
        <p v-if="isOwner" class="hint">Stored encrypted. Leave it empty and save to clear it{{ ['SqlLite', 'LiteDb'].includes(project.provider) ? ' and use the default file' : '' }}.</p>
        <div v-if="canBuild"><button class="btn" type="button" :disabled="!development?.configured" @click="updateDatabase">Update database now</button></div>
        <BuildLog v-if="openRun && tab === 'settings'" :key="openRun" :project-id="id" :run-id="openRun" @finished="load" />
      </section>

      <section v-if="isOwner" class="card">
        <h2>Project</h2>
        <form class="stack" @submit.prevent="save">
          <label class="field"><span>Name</span><input v-model="edit.name" required /></label>
          <label class="field"><span>Description</span><input v-model="edit.description" /></label>
          <div class="row">
            <button class="btn primary" type="submit">Save</button>
            <button class="btn danger" type="button" @click="destroy">Delete project</button>
          </div>
        </form>
      </section>
    </div>
    </div>
  </template>
  </div>
</template>

<style scoped>
/* The page fills the content area; the active tab's body takes the rest of the height. */
.project-page { display: flex; flex-direction: column; flex: 1; min-height: 0; }
.back { display: inline-flex; align-items: center; gap: 4px; margin-bottom: 8px; text-decoration: none; align-self: flex-start; }
.head { margin-bottom: 12px; align-items: center; }
.head h1 { margin: 0; }
.head p { margin: 0; }
.tabs { display: flex; gap: 4px; border-bottom: 1px solid var(--border); margin-bottom: 16px; overflow-x: auto; overflow-y: hidden; scrollbar-width: none; flex: none; }
.tabs::-webkit-scrollbar { display: none; }
.tab { border: 0; background: none; color: var(--text-muted); font: inherit; font-weight: 500; padding: 8px 14px; cursor: pointer; white-space: nowrap; }
.tab:hover { color: var(--text); }
.tab.active { color: var(--primary); box-shadow: inset 0 -2px 0 var(--primary); }
.fill { flex: 1; min-height: 0; }
.scroll { flex: 1; min-height: 0; overflow: auto; padding-bottom: 8px; }
.details { display: grid; grid-template-columns: 160px 1fr; gap: 6px 16px; margin: 0; }
.details dt { color: var(--text-muted); }
.details dd { margin: 0; word-break: break-all; }
.add { margin-top: 12px; }
.add select { width: auto; flex: 1 1 200px; }
.add select + select { flex: 0 1 220px; }
.grow { flex: 1 1 320px; }
td select { width: auto; }
.commits { list-style: none; margin: 0; padding: 0; display: grid; gap: 6px; }
</style>
