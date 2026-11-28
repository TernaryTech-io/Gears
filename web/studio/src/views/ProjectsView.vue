<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { api, errorText, type Project } from '../api'
import StudioPage from '../components/StudioPage.vue'
import { useAiStatus } from '../components/ai/aiStatus'
import { session } from '../session'

// "What do you want to build?" (AI-Studio-Plan step 6): with AI on, it starts a project from a description.
const router = useRouter()
const aiStatus = useAiStatus()
const idea = ref('')
function start() {
  if (idea.value.trim()) router.push({ name: 'ai-scaffold', query: { q: idea.value.trim() } })
}
function ideaKeydown(event: KeyboardEvent) {
  if (event.key === 'Enter' && !event.shiftKey) {
    event.preventDefault()
    start()
  }
}

const projects = ref<Project[] | null>(null)
const error = ref('')

const license = computed(() => session.license)
const atLimit = computed(() => {
  const max = license.value?.limits?.maxProjects ?? -1
  return license.value?.growthBlocked || (max !== -1 && (license.value?.usage.projects ?? 0) >= max)
})
const limit = (max: number | undefined) => max === undefined || max === -1 ? 'unlimited' : `of ${max}`

onMounted(async () => {
  try {
    projects.value = await api.projects()
  } catch (e) {
    error.value = errorText(e, 'Projects could not be loaded.')
  }
})
</script>

<template>
  <StudioPage title="Projects" description="Each project is a model library, its git repository and its environments.">
    <template #actions>
      <TButton icon="plus" to="/projects/new" :disabled="atLimit" label="New project" />
    </template>

    <div v-if="license?.usage" class="row row-cards">
      <div class="col-sm-6 col-xl-3">
        <TStatCard label="Projects" :value="license.usage.projects" :detail="limit(license.limits?.maxProjects)" icon="packages" />
      </div>
      <div class="col-sm-6 col-xl-3">
        <TStatCard label="Builder seats" :value="license.usage.builderSeats" detail="Builder roles and admins" icon="hammer" color="info" />
      </div>
      <div class="col-sm-6 col-xl-3">
        <TStatCard label="Editor seats" :value="license.usage.editorSeats"
          :detail="`${license.usage.seats} seat${license.usage.seats === 1 ? '' : 's'} ${limit(license.limits?.maxSeats)}`" icon="pencil" color="success" />
      </div>
      <div class="col-sm-6 col-xl-3">
        <TStatCard label="Viewers" :value="license.usage.viewers" :detail="limit(license.limits?.maxViewers)" icon="eye" color="warning" />
      </div>
    </div>

    <TCard v-if="aiStatus?.available && !atLimit" class="ai-start">
      <h3 class="mb-1">What do you want to build?</h3>
      <p class="text-secondary mb-3">Describe it in your own words. The AI proposes a plan you can change, then builds the project in Gears.</p>
      <div class="d-flex gap-2 align-items-end">
        <TTextarea v-model="idea" class="flex-fill" :rows="2" autoresize aria-label="What do you want to build?"
          placeholder="A field service desk: customers, jobs with a status and a technician, and an email when a job is done." @keydown="ideaKeydown" />
        <TButton icon="sparkles" label="Plan it" :disabled="!idea.trim()" @click="start" />
      </div>
    </TCard>

    <TAlert v-if="error" color="error" :title="error" class="mb-0" />
    <div v-else-if="projects === null" class="row row-cards">
      <div v-for="i in 3" :key="i" class="col-md-6 col-xl-4">
        <TCard><TSkeleton avatar :lines="3" /></TCard>
      </div>
    </div>
    <TCard v-else-if="projects.length === 0">
      <TEmpty icon="packages" title="No projects yet" description="Create a project to start designing its data models.">
        <TButton icon="plus" to="/projects/new" :disabled="atLimit" label="Create a project" />
      </TEmpty>
    </TCard>
    <div v-else class="row row-cards">
      <div v-for="project in projects" :key="project.id" class="col-md-6 col-xl-4">
        <RouterLink :to="{ name: 'project', params: { id: project.id } }" class="card card-link h-100 text-reset text-decoration-none">
          <div class="card-body">
            <div class="d-flex align-items-start justify-content-between gap-3">
              <div class="d-flex align-items-center gap-3 min-w-0">
                <span class="t-stat-icon bg-primary-lt"><TIcon name="box" /></span>
                <div class="min-w-0">
                  <h3 class="card-title text-truncate mb-0">{{ project.name }}</h3>
                  <div class="font-monospace small text-secondary text-truncate">{{ project.rootNamespace }}</div>
                </div>
              </div>
              <TBadge :label="project.role" />
            </div>
            <p class="text-secondary mt-3 mb-3" style="min-height: 2.5rem">{{ project.description || 'No description.' }}</p>
            <div class="d-flex align-items-center gap-1 small text-secondary">
              <TIcon name="database" /> {{ project.provider }}
            </div>
          </div>
        </RouterLink>
      </div>
    </div>
  </StudioPage>
</template>
