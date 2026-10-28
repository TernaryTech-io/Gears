<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { api, ApiError, type Project, type Provider, type ProviderInfo } from '../api'
import Icon from '../components/Icon.vue'
import { loadLicense, session } from '../session'

const router = useRouter()
const projects = ref<Project[] | null>(null)
const providers = ref<ProviderInfo[]>([])
const error = ref('')
const dialog = ref<HTMLDialogElement>()
const form = ref({ name: '', description: '', provider: 'PgSql' as Provider })
const formError = ref('')
const busy = ref(false)

const selected = computed(() => providers.value.find(p => p.provider === form.value.provider))
const atLimit = computed(() => {
  const license = session.license
  const max = license?.limits?.maxProjects ?? -1
  return license?.growthBlocked || (max !== -1 && (license?.usage.projects ?? 0) >= max)
})

onMounted(async () => {
  try {
    ;[projects.value, providers.value] = await Promise.all([api.projects(), api.providers()])
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'Projects could not be loaded.'
  }
})

function open() {
  form.value = { name: '', description: '', provider: 'PgSql' }
  formError.value = ''
  dialog.value?.showModal()
}

async function create() {
  formError.value = ''
  busy.value = true
  try {
    const project = await api.createProject({ name: form.value.name, description: form.value.description || null, provider: form.value.provider })
    dialog.value?.close()
    await loadLicense()
    router.push({ name: 'project', params: { id: project.id } })
  } catch (e) {
    formError.value = e instanceof ApiError ? e.message : 'The project could not be created.'
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="page-header">
    <div>
      <h1>Projects</h1>
      <p class="muted">Each project is a model library, its git repository and its environments.</p>
    </div>
    <button class="btn primary" type="button" :disabled="atLimit" :title="atLimit ? 'The license allows no more projects.' : undefined" @click="open">
      <Icon name="plus" /> New project
    </button>
  </div>

  <div v-if="error" class="alert error" role="alert">{{ error }}</div>
  <p v-else-if="projects === null" class="muted">Loading…</p>
  <div v-else-if="projects.length === 0" class="card empty">
    <h2>No projects yet</h2>
    <p class="muted">Create a project to start designing its data models.</p>
    <button class="btn primary" type="button" :disabled="atLimit" @click="open">Create a project</button>
  </div>
  <div v-else class="grid">
    <RouterLink v-for="project in projects" :key="project.id" :to="{ name: 'project', params: { id: project.id } }" class="card project">
      <div class="row between">
        <h2>{{ project.name }}</h2>
        <span class="badge primary">{{ project.role }}</span>
      </div>
      <p class="muted desc">{{ project.description || 'No description.' }}</p>
      <div class="row small muted"><span class="mono">{{ project.rootNamespace }}</span><span>·</span><span>{{ project.provider }}</span></div>
    </RouterLink>
  </div>

  <dialog ref="dialog" aria-labelledby="new-project-title">
    <form class="stack" @submit.prevent="create">
      <h2 id="new-project-title">New project</h2>
      <div v-if="formError" class="alert error" role="alert">{{ formError }}</div>
      <label class="field"><span>Name</span><input v-model="form.name" required autofocus /></label>
      <label class="field"><span>Description</span><input v-model="form.description" /></label>
      <label class="field">
        <span>Database</span>
        <select v-model="form.provider">
          <option v-for="p in providers" :key="p.provider" :value="p.provider">{{ p.provider }}{{ p.isDefault ? ' (recommended)' : '' }}</option>
        </select>
        <div v-if="selected" class="hint">
          <template v-if="selected.navigations">Relations between records, and schema migrations.</template>
          <template v-else-if="selected.references">References between records (no joins or cascade delete); owned values.</template>
          <template v-else>Owned values only: no relations between records.</template>
        </div>
      </label>
      <div class="row">
        <button class="btn primary" type="submit" :disabled="busy">Create</button>
        <button class="btn" type="button" @click="dialog?.close()">Cancel</button>
      </div>
    </form>
  </dialog>
</template>

<style scoped>
.project { display: block; text-decoration: none; color: inherit; transition: border-color 0.12s; }
.project:hover { border-color: var(--primary); }
.project h2 { margin: 0; }
.between { justify-content: space-between; }
.desc { margin: 8px 0; min-height: 21px; }
.small { font-size: 12px; gap: 6px; }
.empty { text-align: center; padding: 40px 20px; }
</style>
