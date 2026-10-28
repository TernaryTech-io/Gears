<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { api, errorText, type Project } from '../api'
import StatCard from '../components/StatCard.vue'
import StudioPage from '../components/StudioPage.vue'
import { session } from '../session'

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
      <UButton icon="i-lucide-plus" to="/projects/new" :disabled="atLimit">New project</UButton>
    </template>

    <div v-if="license?.usage" class="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
      <StatCard label="Projects" :value="license.usage.projects" :detail="limit(license.limits?.maxProjects)" icon="i-lucide-boxes" />
      <StatCard label="Builder seats" :value="license.usage.builderSeats" detail="Builder roles and admins" icon="i-lucide-hammer" color="info" />
      <StatCard label="Editor seats" :value="license.usage.editorSeats" :detail="`${license.usage.seats} seat${license.usage.seats === 1 ? '' : 's'} ${limit(license.limits?.maxSeats)}`" icon="i-lucide-pencil" color="success" />
      <StatCard label="Viewers" :value="license.usage.viewers" :detail="limit(license.limits?.maxViewers)" icon="i-lucide-eye" color="warning" />
    </div>

    <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" />
    <div v-else-if="projects === null" class="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
      <USkeleton v-for="i in 3" :key="i" class="h-36 rounded-xl" />
    </div>
    <UCard v-else-if="projects.length === 0">
      <UEmpty icon="i-lucide-boxes" title="No projects yet" description="Create a project to start designing its data models."
        :actions="[{ label: 'Create a project', icon: 'i-lucide-plus', to: '/projects/new', disabled: atLimit }]" />
    </UCard>
    <div v-else class="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
      <RouterLink v-for="project in projects" :key="project.id" :to="{ name: 'project', params: { id: project.id } }"
        class="group rounded-xl focus-visible:outline-2 focus-visible:outline-primary">
        <UCard class="h-full transition group-hover:ring-primary/60">
          <div class="flex items-start justify-between gap-3">
            <div class="flex min-w-0 items-center gap-3">
              <div class="grid size-10 shrink-0 place-items-center rounded-lg bg-primary/10 text-primary">
                <UIcon name="i-lucide-box" class="size-5" />
              </div>
              <div class="min-w-0">
                <h2 class="truncate font-semibold text-highlighted">{{ project.name }}</h2>
                <p class="truncate font-mono text-xs text-muted">{{ project.rootNamespace }}</p>
              </div>
            </div>
            <UBadge variant="subtle">{{ project.role }}</UBadge>
          </div>
          <p class="mt-4 line-clamp-2 min-h-10 text-sm text-muted">{{ project.description || 'No description.' }}</p>
          <div class="mt-4 flex items-center gap-1.5 text-xs text-muted">
            <UIcon name="i-lucide-database" class="size-3.5" /> {{ project.provider }}
          </div>
        </UCard>
      </RouterLink>
    </div>
  </StudioPage>
</template>
