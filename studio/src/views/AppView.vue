<script setup lang="ts">
// The app runtime (/projects/{id}/app/{environment}/{page}): the pages built in the Page Builder,
// rendered against an environment's app with its models and views at that environment's commit.
// It's the Application as the App Builder made it: the theme (accent, font, base, radius, density,
// navigation and container), the logo, and the menu (its order, sub-pages and hidden pages), all at
// the environment's commit. Its own frame, like an end-user app: the menu, the environment to
// switch to, and a way back to the Studio.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import type { DropdownItem, NavItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type EnvironmentInfo, type EnvironmentSlug, type PageView, type Project, type Runtime } from '../api'
import { withDefaults as themeWithDefaults } from '../appTheme'
import { arrange, type MenuNode } from '../appNavigation'
import RuntimePage from '../components/runtime/RuntimePage.vue'
import { initials } from '../format'
import { runtimeContext } from '../runtime'
import { session } from '../session'
import { pageIcon } from '../viewIcons'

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
const builder = computed(() => runtime.value?.builder ?? null)
const theme = computed(() => themeWithDefaults(builder.value?.theme ?? {}))
const logo = computed(() => builder.value?.logo ? api.logoUrl(props.id, runtime.value?.commit, environment.value) : null)

const allPages = computed(() => runtime.value?.views.filter((v): v is PageView => v.kind === 'page') ?? [])
const hidden = computed(() => new Set(builder.value?.navigation.hidden ?? []))
// The menu as the Navigation Builder saved it, for the pages there are now, without hidden ones.
const menu = computed(() => {
  const show = (nodes: MenuNode[]): MenuNode[] => nodes.filter(n => !hidden.value.has(n.name)).map(n => ({ ...n, children: show(n.children) }))
  return show(arrange(allPages.value, builder.value?.navigation.menu ?? []))
})
// The pages in menu order, sub-pages after their parent.
const pages = computed(() => menu.value.flatMap(n => [n, ...n.children])
  .map(n => allPages.value.find(p => p.name === n.name)).filter((p): p is PageView => !!p))
const current = computed(() => pages.value.find(p => p.name === props.page)
  ?? allPages.value.find(p => p.name === props.page) ?? pages.value[0] ?? null)
const isBuilder = computed(() => !!runtime.value && ['Builder', 'Developer', 'Owner'].includes(runtime.value.role))
const running = computed(() => runtime.value?.app.status === 'Running')

function pageLink(name: string) {
  return { name: 'app', params: { id: props.id, environment: environment.value, page: name } }
}
function navItem(node: MenuNode): NavItem {
  const page = allPages.value.find(p => p.name === node.name)
  return { label: page?.title || node.name, icon: pageIcon(page?.icon), to: pageLink(node.name), exact: true }
}
// A page with sub-pages is a group: the page itself first, then its sub-pages.
const nav = computed<NavItem[]>(() => menu.value.map(node => node.children.length
  ? { ...navItem(node), to: undefined, children: [navItem(node), ...node.children.map(navItem)] }
  : navItem(node)))

// The menu folds to icons, remembered per project.
const foldKey = computed(() => `gears-app-folded-${props.id}`)
const folded = ref(false)
watch(foldKey, key => {
  try { folded.value = localStorage.getItem(key) === 'true' } catch { folded.value = false }
}, { immediate: true })
watch(folded, value => {
  try { localStorage.setItem(foldKey.value, String(value)) } catch { /* storage blocked */ }
})

const environmentItems = computed<DropdownItem[][]>(() => [
  [{ type: 'label', label: 'Environment' }, ...environments.value.map(e => ({
    label: e.name, icon: e.slug === environment.value ? 'check' : 'point', onSelect: () => switchEnvironment(e.slug)
  }))]
])
const userItems = computed<DropdownItem[][]>(() => [
  [{ type: 'label', label: session.user?.name ?? '', description: runtime.value?.role }],
  [{ label: 'Back to the Studio', icon: 'arrow-back-up', to: `/projects/${props.id}/pages` }]
])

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

// The browser tab names the app and the page.
watch(() => [project.value?.name, current.value], () => {
  const page = current.value ? current.value.title || current.value.name : null
  document.title = [page, project.value?.name ?? 'App'].filter(Boolean).join(' · ')
}, { immediate: true })
onBeforeUnmount(() => { document.title = 'Gears Studio' })

function switchEnvironment(slug: EnvironmentSlug) {
  router.push({ name: 'app', params: { id: props.id, environment: slug, page: current.value?.name } })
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
  <TThemeScope :theme="theme" class="app-root">
    <TAppLayout v-model:folded="folded" :theme="theme" :items="nav">
      <template #brand="{ folded: isFolded }">
        <img v-if="logo" :src="logo" alt="" class="t-app-logo">
        <span v-else class="avatar avatar-sm bg-primary text-white">{{ initials(project?.name ?? '') }}</span>
        <span v-if="!isFolded" class="text-truncate">{{ project?.name ?? 'App' }}</span>
      </template>

      <template #actions>
        <div class="d-flex align-items-center gap-1" :class="{ 'flex-column': theme.nav === 'left' && folded }">
          <TDropdown :items="environmentItems" :label="theme.nav === 'left' && folded ? undefined : environmentName" icon="stack-2"
            :color="isDevelopment ? 'neutral' : 'warning'" variant="ghost" size="sm" :aria-label="`Environment: ${environmentName}`" />
          <TColorModeButton />
          <TDropdown :items="userItems" align="end" variant="ghost" size="sm" :aria-label="session.user?.name ?? 'Account'">
            <button type="button" class="btn btn-ghost-secondary btn-icon btn-sm rounded-circle p-0" :aria-label="session.user?.name ?? 'Account'">
              <TAvatar :text="initials(session.user?.name ?? '')" size="sm" />
            </button>
          </TDropdown>
        </div>
      </template>

      <div class="d-flex flex-column app-gap">
        <div class="page-header m-0">
          <div class="page-pretitle">{{ environmentName }}</div>
          <h2 class="page-title">{{ current?.title || current?.name || project?.name || 'App' }}</h2>
        </div>

        <TAlert v-if="error" color="error" :title="error" class="mb-0" />

        <template v-if="runtime && context">
          <TEmpty v-if="!runtime.commit" icon="package" :title="`Nothing is deployed to ${environmentName} yet.`"
            :description="isDevelopment ? 'Save the model first.' : 'A Builder promotes to it from the Environment section.'" />

          <TCard v-else-if="!running" class="mb-0">
            <div class="d-flex flex-column align-items-center gap-3 py-4 text-center">
              <TSpinner v-if="runtime.app.status === 'Starting'" />
              <TIcon v-else name="power" class="icon-lg text-secondary" />
              <div class="fw-medium">{{ runtime.app.status === 'Starting' ? `The ${environmentName} app is starting…` : `The ${environmentName} app isn't running.` }}</div>
              <p v-if="runtime.app.status === 'Failed' && runtime.app.message" class="text-danger small mb-0" style="max-width: 36rem">{{ runtime.app.message }}</p>
              <TButton v-if="isBuilder && runtime.app.status !== 'Starting'" icon="player-play" :loading="starting" label="Start it" @click="start" />
              <p v-else-if="runtime.app.status !== 'Starting'" class="text-secondary small mb-0">Ask a Builder to start it.</p>
            </div>
          </TCard>

          <TEmpty v-else-if="!current" icon="layout-dashboard" title="This app has no pages yet.">
            <TButton v-if="isBuilder" :to="`/projects/${id}/pages`" color="neutral" icon="layout-dashboard" label="Open the Page Builder" />
          </TEmpty>

          <template v-else>
            <TAlert v-for="issue in issues" :key="issue.view + issue.path" color="warning" :title="`${issue.view}: ${issue.message}`" class="mb-0" />
            <RuntimePage :key="`${environment}-${current.name}`" :context="context" :page="current" />
          </template>
        </template>
        <TSkeleton v-else-if="!error" :lines="6" />
      </div>
    </TAppLayout>
  </TThemeScope>
</template>

<style scoped>
.app-root { min-height: 100vh; display: flex; flex-direction: column; }
.app-root > :deep(.t-app) { flex: 1; }
/* The page's gaps follow the theme's density. */
.app-gap { gap: var(--t-gap, 1rem); }
</style>
