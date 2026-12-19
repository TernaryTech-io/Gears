<script setup lang="ts">
// The Studio frame, in the compact density: the sidebar (dark in both themes), the Ctrl+K search,
// toasts, and the current page. Sign-in, setup and password pages render bare. The sidebar has two
// containers (Project-Dashboard-Plan step 1): the project's (its entry, then its menu groups) at the
// top while a project is open, and Gears' own (Administration), which is at the top without a
// project and at the bottom, above Account, with one.
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useCommandPalette, type CommandGroup, type NavItem } from '@ternarytech-io/gears-ui'
import TFileViewer from '@ternarytech-io/gears-ui/components/TFileViewer.vue'
import { api, type Project } from './api'
import { fileViewer, type StudioFile } from './fileViewer'
import SharePanel from './components/SharePanel.vue'
import { initials } from './format'
import { sectionGroups } from './projectSections'
import { session, signOut } from './session'

const route = useRoute()
const router = useRouter()

const bare = computed(() => route.meta.bare === true)
const projects = ref<Project[]>([])

const licenseWarning = computed(() => {
  const license = session.license
  if (!license) return null
  if (license.readOnly) return 'Expired: read-only'
  if (license.state === 'Expired' || license.state === 'Invalid') return 'Expired'
  if (license.state === 'Warning') return 'Check-ins failing'
  return null
})

// The project open now, from the route; its name comes from the project page once it's loaded.
const projectId = computed(() => route.name === 'project' ? String(route.params.id) : null)
// The Page Builder and the automation canvases need the room: the sidebar folds while one is open (not remembered).
const pageBuilderOpen = computed(() => route.name === 'project' && ['pages', 'pipelines', 'workflows'].includes(String(route.params.section)))

// Inside a project, its entry (its name, to its dashboard), then its menu groups; a group of one
// section is a plain link. The App Builder shows only when the project has an Application.
const projectNav = computed<NavItem[]>(() => {
  const id = projectId.value
  if (!id) return []
  const link = (section: { id: string; label: string; icon: string }) => ({ label: section.label, icon: section.icon, to: `/projects/${id}/${section.id}` })
  const name = session.project?.id === id ? session.project.name : 'Project'
  return [
    { label: name, icon: 'box', to: `/projects/${id}`, exact: true },
    ...sectionGroups
      .filter(g => !g.application || session.hasApplication)
      .map(g => g.sections.length === 1 ? link(g.sections[0]) : { label: g.label, icon: g.icon, children: g.sections.map(link) })
  ]
})

// All projects isn't in the menu (the project switcher in the top bar has it), but the search
// still goes there.
const allProjects: NavItem = { label: 'All projects', icon: 'packages', to: '/projects' }
const gearsNav = computed<NavItem[]>(() => [
  {
    label: 'Administration',
    icon: 'shield',
    badge: licenseWarning.value ? '!' : undefined,
    children: [
      ...(session.user?.isAdmin ? [{ label: 'Users', icon: 'users', to: '/users' }, { label: 'Sign-in', icon: 'login', to: '/sign-in-settings' }, { label: 'Export and import', icon: 'transfer', to: '/export-import' }, { label: 'Package feeds', icon: 'packages', to: '/package-feeds' }, { label: 'Connectors', icon: 'plug', to: '/connectors' }, { label: 'AI', icon: 'sparkles', to: '/ai' }] : []),
      { label: 'License', icon: 'license', to: '/license', badge: licenseWarning.value ? '!' : undefined }
    ]
  }
])
const account: NavItem[] = [{ label: 'Account', icon: 'user-circle', to: '/account' }]
// Without a project, Gears' container is the sidebar's top; with one, it goes down to the footer.
// Someone given apps but on no project (AU11): their apps, and Account.
const appsNav: NavItem[] = [{ label: 'Apps', icon: 'apps', to: '/apps' }]
const nav = computed<NavItem[]>(() => session.studio === false ? appsNav : projectNav.value.length ? projectNav.value : gearsNav.value)
const footerNav = computed<NavItem[]>(() => session.studio !== false && projectNav.value.length ? [...gearsNav.value, ...account] : account)

const searchGroups = computed<CommandGroup[]>(() => [
  {
    id: 'pages',
    label: 'Go to',
    items: (session.studio === false ? [...appsNav, ...account] : [allProjects, ...projectNav.value, ...gearsNav.value, ...account])
      .flatMap(item => [item, ...(item.children ?? [])])
      .filter(item => item.to).map(item => ({ label: item.label, icon: item.icon, to: item.to }))
  },
  {
    id: 'projects',
    label: 'Projects',
    items: projects.value.map(p => ({ label: p.name, suffix: p.rootNamespace, icon: 'box', to: `/projects/${p.id}` }))
  }
])

// The project list for the search is loaded when it opens, so it's never stale.
const { open: searchOpen } = useCommandPalette()
watch(searchOpen, async open => {
  if (open) projects.value = await api.projects().catch(() => projects.value)
})

async function logout() {
  await signOut()
  router.push({ name: 'login' })
}
</script>

<template>
    <RouterView v-if="bare" />
    <TShell v-else :nav="nav" :footer-nav="footerNav" brand="Gears" tagline="Studio" logo="/gears-logo.png" :brand-to="session.studio === false ? '/apps' : '/projects'"
      storage-key="gears-studio" :fold="pageBuilderOpen" :class="{ 'studio-in-project': projectNav.length }" data-t-density="compact">
      <template #sidebar-footer="{ folded }">
        <div v-if="session.user" :class="['d-flex align-items-center gap-2 px-3 pt-2', { 'flex-column': folded }]">
          <RouterLink to="/account" class="d-flex align-items-center gap-2 min-w-0 flex-fill text-reset text-decoration-none" :title="session.user.email">
            <TAvatar :text="initials(session.user.name)" size="sm" />
            <span v-if="!folded" class="min-w-0 lh-sm">
              <span class="d-block text-truncate fw-medium">{{ session.user.name }}</span>
              <span class="d-block text-truncate small text-secondary">{{ session.user.isAdmin ? 'Admin' : session.user.email }}</span>
            </span>
          </RouterLink>
          <TTooltip text="Sign out">
            <TButton icon="logout" color="neutral" variant="ghost" size="sm" aria-label="Sign out" @click="logout" />
          </TTooltip>
        </div>
      </template>

      <RouterView />
    </TShell>
    <TCommandPalette :groups="searchGroups" placeholder="Search pages and projects…" />
    <TToaster />
    <TFileViewer v-model="fileViewer.index" v-model:panel="fileViewer.panel" :files="fileViewer.files" :share="f => !!(f as StudioFile).share">
      <template #panel="{ file, close }">
        <SharePanel :target="(file as StudioFile).share!" :file-name="file.name" @close="close" />
      </template>
    </TFileViewer>
</template>

<style>
/* The project's entry heads its container: its name, set apart from the menu groups below. */
/* Each container scrolls on its own (Tabler scrolls them together): the menus at the top, and the
   footer (Administration, Account), which keeps its place. Not when folded, whose groups open as
   flyouts outside the sidebar, nor on small screens, where the sidebar is a top bar. */
@media (min-width: 992px) {
  .t-shell > .navbar-vertical:not(.navbar-folded) .navbar-collapse { overflow: hidden; }
  .t-shell > .navbar-vertical:not(.navbar-folded) .navbar-collapse > .navbar-nav { flex: 1 1 auto; min-height: 0; overflow-y: auto; scrollbar-width: thin; }
  .t-shell > .navbar-vertical:not(.navbar-folded) .navbar-footer { flex-shrink: 0; max-height: 50%; overflow-y: auto; scrollbar-width: thin; }
}
.studio-in-project .navbar-collapse > .navbar-nav > .nav-item:first-child .nav-link-title { font-weight: 600; }
</style>
