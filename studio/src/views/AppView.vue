<script setup lang="ts">
// The app runtime (/projects/{id}/app/{environment}/{page}): the pages built in the view builder,
// rendered against an environment's app with its models and views at that environment's commit.
// Its own frame, like an end-user app: the pages in the menu, the environment to switch to, and
// a way back to the Studio.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import type { NavigationMenuItem } from '@nuxt/ui'
import { api, errorText, type EnvironmentInfo, type EnvironmentSlug, type PageView, type Project, type Runtime } from '../api'
import RuntimePage from '../components/runtime/RuntimePage.vue'
import { initials } from '../format'
import { runtimeContext } from '../runtime'
import { session } from '../session'

const props = defineProps<{ id: string; environment?: string; page?: string }>()
const router = useRouter()

const environment = computed<EnvironmentSlug>(() => props.environment?.toLowerCase() || 'development')
const environments = ref<EnvironmentInfo[]>([])
const environmentName = computed(() => environments.value.find(e => e.slug === environment.value)?.name ?? environment.value)
const isDevelopment = computed(() => environment.value === 'development')
const project = ref<Project | null>(null)
const runtime = ref<Runtime | null>(null)
const error = ref('')
const starting = ref(false)

const context = computed(() => runtime.value ? runtimeContext(props.id, runtime.value) : null)
// The pages in the menu's order (sub-pages after their parent), without hidden ones; pages the
// menu doesn't name follow, by their own order.
const pages = computed(() => {
  const all = (runtime.value?.views.filter((v): v is PageView => v.kind === 'page') ?? [])
    .slice().sort((a, b) => a.order - b.order || a.name.localeCompare(b.name))
  const navigation = runtime.value?.builder?.navigation
  if (!navigation) return all
  const named = navigation.menu.flatMap(item => [item.name, ...item.children.map(c => c.name)])
  const ordered = [...named.map(n => all.find(p => p.name === n)).filter((p): p is PageView => !!p), ...all.filter(p => !named.includes(p.name))]
  return ordered.filter(p => !navigation.hidden.includes(p.name))
})
const current = computed(() => pages.value.find(p => p.name === props.page) ?? pages.value[0] ?? null)
const isBuilder = computed(() => !!runtime.value && ['Builder', 'Developer', 'Owner'].includes(runtime.value.role))
const running = computed(() => runtime.value?.app.status === 'Running')

const nav = computed<NavigationMenuItem[]>(() => pages.value.map(p => ({
  label: p.title || p.name,
  icon: p.icon || 'i-lucide-file-text',
  to: { name: 'app', params: { id: props.id, environment: environment.value.toLowerCase(), page: p.name } },
  active: current.value?.name === p.name
})))
const environmentItems = computed(() => environments.value.map(e => ({ label: e.name, value: e.slug })))

let timer: ReturnType<typeof setTimeout> | undefined
async function load() {
  clearTimeout(timer)
  try {
    const [p, r, list] = await Promise.all([project.value?.id === props.id ? project.value : api.project(props.id), api.runtime(props.id, environment.value),
      environments.value.length ? environments.value : api.environments(props.id)])
    project.value = p
    runtime.value = r
    environments.value = list
    error.value = ''
  } catch (e) {
    error.value = errorText(e, 'The app could not be loaded.')
  }
  // While the app starts, check again.
  if (runtime.value?.app.status === 'Starting') timer = setTimeout(load, 3000)
}
watch(() => [props.id, environment.value], load, { immediate: true })
onBeforeUnmount(() => clearTimeout(timer))

function switchEnvironment(kind: EnvironmentSlug) {
  router.push({ name: 'app', params: { id: props.id, environment: kind.toLowerCase(), page: current.value?.name } })
}

async function start() {
  starting.value = true
  try {
    await api.startApp(props.id, environment.value)
    await new Promise(r => setTimeout(r, 1000))
    await load()
    timer = setTimeout(load, 3000)
  } catch (e) {
    error.value = errorText(e, 'The app could not start.')
  } finally {
    starting.value = false
  }
}

const issues = computed(() => runtime.value?.issues.filter(i => current.value && (i.view === current.value.name || current.value.items.some(item => item.view === i.view))) ?? [])
</script>

<template>
  <UDashboardGroup unit="rem" storage="local" storage-key="gears-app">
    <UDashboardSidebar id="app" collapsible :default-size="15" :min-size="13" :max-size="20"
      :ui="{ header: 'border-b border-default', footer: 'border-t border-default py-3', body: 'gap-4 py-4' }">
      <template #header="{ collapsed }">
        <div class="flex min-w-0 items-center gap-2.5" :class="{ 'mx-auto': collapsed }">
          <span class="flex size-8 shrink-0 items-center justify-center rounded-lg bg-primary text-sm font-bold text-inverted">{{ initials(project?.name ?? '') }}</span>
          <span v-if="!collapsed" class="min-w-0 leading-tight">
            <span class="block truncate font-semibold text-highlighted">{{ project?.name ?? 'App' }}</span>
            <span class="block text-[10px] font-medium tracking-[0.18em] text-muted uppercase">{{ environmentName }}</span>
          </span>
        </div>
      </template>

      <template #default="{ collapsed }">
        <USelect v-if="!collapsed" :model-value="environment" :items="environmentItems" size="sm" class="w-full" aria-label="Environment"
          @update:model-value="switchEnvironment($event as EnvironmentSlug)" />
        <UNavigationMenu :collapsed="collapsed" :items="nav" orientation="vertical" tooltip :ui="{ link: 'py-2' }" />
        <p v-if="!collapsed && runtime && !pages.length" class="px-2 text-xs text-muted">No pages yet.</p>
      </template>

      <template #footer="{ collapsed }">
        <div class="flex w-full items-center gap-2" :class="{ 'flex-col': collapsed }">
          <UAvatar :text="initials(session.user?.name ?? '')" size="sm" class="shrink-0 bg-primary/15 text-primary" />
          <span v-if="!collapsed" class="min-w-0 flex-1 leading-tight">
            <span class="block truncate text-sm font-medium text-highlighted">{{ session.user?.name }}</span>
            <span class="block truncate text-xs text-muted">{{ runtime?.role }}</span>
          </span>
          <UTooltip text="Back to the Studio">
            <UButton icon="i-lucide-log-out" color="neutral" variant="ghost" aria-label="Back to the Studio" :to="`/projects/${id}/pages`" />
          </UTooltip>
        </div>
      </template>
    </UDashboardSidebar>

    <UDashboardPanel :ui="{ body: 'gap-4' }">
      <template #header>
        <UDashboardNavbar :title="current?.title || current?.name || project?.name || 'App'" :ui="{ root: 'bg-default', right: 'gap-2' }">
          <template #right>
            <UBadge :color="isDevelopment ? 'neutral' : 'warning'" variant="subtle">{{ environmentName }}</UBadge>
            <UColorModeButton />
          </template>
        </UDashboardNavbar>
      </template>

      <template #body>
        <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" />

        <template v-if="runtime && context">
          <UCard v-if="!runtime.commit" :ui="{ body: 'py-10' }">
            <div class="flex flex-col items-center gap-2 text-center">
              <UIcon name="i-lucide-package-open" class="size-8 text-muted" />
              <p class="font-medium text-highlighted">Nothing is deployed to {{ environmentName }} yet.</p>
              <p class="text-sm text-muted">{{ isDevelopment ? 'Save the model first.' : 'A Builder promotes to it from its Overview page.' }}</p>
            </div>
          </UCard>

          <UCard v-else-if="!running" :ui="{ body: 'py-10' }">
            <div class="flex flex-col items-center gap-3 text-center">
              <UIcon :name="runtime.app.status === 'Starting' ? 'i-lucide-loader-circle' : 'i-lucide-power'" :class="['size-8 text-muted', runtime.app.status === 'Starting' ? 'animate-spin' : '']" />
              <p class="font-medium text-highlighted">{{ runtime.app.status === 'Starting' ? `The ${environmentName} app is starting…` : `The ${environmentName} app isn't running.` }}</p>
              <p v-if="runtime.app.status === 'Failed' && runtime.app.message" class="max-w-lg text-sm text-error">{{ runtime.app.message }}</p>
              <UButton v-if="isBuilder && runtime.app.status !== 'Starting'" icon="i-lucide-play" :loading="starting" @click="start">Start it</UButton>
              <p v-else-if="runtime.app.status !== 'Starting'" class="text-sm text-muted">Ask a Builder to start it.</p>
            </div>
          </UCard>

          <UCard v-else-if="!current" :ui="{ body: 'py-10' }">
            <div class="flex flex-col items-center gap-2 text-center">
              <UIcon name="i-lucide-layout-dashboard" class="size-8 text-muted" />
              <p class="font-medium text-highlighted">This app has no pages yet.</p>
              <UButton v-if="isBuilder" :to="`/projects/${id}/pages`" color="neutral" variant="outline" icon="i-lucide-layout-dashboard">Open the Page Builder</UButton>
            </div>
          </UCard>

          <template v-else>
            <UAlert v-for="issue in issues" :key="issue.view + issue.path" color="warning" variant="subtle" icon="i-lucide-triangle-alert"
              :title="`${issue.view}: ${issue.message}`" />
            <RuntimePage :key="`${environment}-${current.name}`" :context="context" :page="current" />
          </template>
        </template>
      </template>
    </UDashboardPanel>
  </UDashboardGroup>
</template>
