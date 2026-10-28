<script setup lang="ts">
// The Studio frame: the sidebar (dark in both themes), the ⌘K search, and the current page.
// Sign-in, setup and password pages render bare.
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import type { CommandPaletteGroup, CommandPaletteItem, NavigationMenuItem } from '@nuxt/ui'
import { api, type Project } from './api'
import { initials } from './format'
import { session, signOut } from './session'

const route = useRoute()
const router = useRouter()

const bare = computed(() => route.meta.bare === true)
const menuOpen = ref(false)
const searchOpen = ref(false)
const projects = ref<Project[]>([])

const licenseWarning = computed(() => {
  const license = session.license
  if (!license) return null
  if (license.readOnly) return 'Expired: read-only'
  if (license.state === 'Expired' || license.state === 'Invalid') return 'Expired'
  if (license.state === 'Warning') return 'Check-ins failing'
  return null
})

const nav = computed<NavigationMenuItem[][]>(() => [[
  { label: 'Workspace', type: 'label' },
  { label: 'Projects', icon: 'i-lucide-boxes', to: '/projects' },
  { label: 'Administration', type: 'label', class: 'mt-4' },
  ...(session.user?.isAdmin ? [{ label: 'Users', icon: 'i-lucide-users', to: '/users' }] : []),
  {
    label: 'License', icon: 'i-lucide-badge-check', to: '/license',
    badge: licenseWarning.value ? { label: '!', color: 'warning' as const, variant: 'subtle' as const } : undefined,
    tooltip: licenseWarning.value ? { text: `License: ${licenseWarning.value}` } : undefined
  }
], [
  { label: 'Account', icon: 'i-lucide-circle-user', to: '/account' }
]])

const searchGroups = computed<CommandPaletteGroup<CommandPaletteItem>[]>(() => [
  {
    id: 'pages',
    label: 'Go to',
    items: nav.value.flat().filter(item => item.to).map(item => ({ label: item.label, icon: item.icon, to: item.to }))
  },
  {
    id: 'projects',
    label: 'Projects',
    items: projects.value.map(p => ({ label: p.name, suffix: p.rootNamespace, icon: 'i-lucide-box', to: `/projects/${p.id}` }))
  }
])

// The project list for the search is loaded when it opens, so it's never stale.
watch(searchOpen, async open => {
  if (open) projects.value = await api.projects().catch(() => projects.value)
})

async function logout() {
  await signOut()
  router.push({ name: 'login' })
}
</script>

<template>
  <UApp :tooltip="{ delayDuration: 150 }">
    <RouterView v-if="bare" />
    <UDashboardGroup v-else unit="rem" storage="local" storage-key="gears-studio">
      <UDashboardSidebar id="studio" v-model:open="menuOpen" collapsible :default-size="16" :min-size="14" :max-size="20"
        class="dark bg-default text-default border-default"
        :ui="{ header: 'border-b border-default', footer: 'border-t border-default py-3', body: 'gap-6 py-4' }">
        <template #header="{ collapsed, collapse }">
          <RouterLink to="/projects" class="flex min-w-0 items-center gap-2.5" :class="{ 'mx-auto': collapsed }">
            <img src="/gears-logo.png" alt="" class="size-8 shrink-0">
            <span v-if="!collapsed" class="min-w-0 leading-tight">
              <span class="block font-semibold text-highlighted">Gears</span>
              <span class="block text-[10px] font-medium tracking-[0.18em] text-muted uppercase">Studio</span>
            </span>
          </RouterLink>
          <!-- The round toggle on the sidebar's edge, as in the Apex layout. -->
          <UButton :icon="collapsed ? 'i-lucide-chevron-right' : 'i-lucide-chevron-left'" color="neutral" variant="outline" size="xs"
            class="absolute top-[4.6rem] -right-3 z-10 hidden rounded-full bg-default shadow-sm lg:flex"
            :aria-label="collapsed ? 'Expand menu' : 'Collapse menu'" @click="collapse(!collapsed)" />
        </template>

        <template #default="{ collapsed }">
          <UNavigationMenu :collapsed="collapsed" :items="nav[0]" orientation="vertical" tooltip
            :ui="{ label: 'text-[11px] font-semibold tracking-wider text-dimmed uppercase', link: 'py-2' }" />
          <UNavigationMenu :collapsed="collapsed" :items="nav[1]" orientation="vertical" tooltip class="mt-auto"
            :ui="{ link: 'py-2' }" />
        </template>

        <template #footer="{ collapsed }">
          <div v-if="session.user" class="flex w-full items-center gap-2.5" :class="{ 'flex-col': collapsed }">
            <RouterLink to="/account" class="flex min-w-0 flex-1 items-center gap-2.5" :title="session.user.email">
              <UAvatar :text="initials(session.user.name)" size="md" class="shrink-0 bg-primary/20 text-primary" />
              <span v-if="!collapsed" class="min-w-0 leading-tight">
                <span class="block truncate text-sm font-medium text-highlighted">{{ session.user.name }}</span>
                <span class="block truncate text-xs text-muted">{{ session.user.isAdmin ? 'Admin' : session.user.email }}</span>
              </span>
            </RouterLink>
            <UTooltip text="Sign out">
              <UButton icon="i-lucide-log-out" color="neutral" variant="ghost" aria-label="Sign out" @click="logout" />
            </UTooltip>
          </div>
        </template>
      </UDashboardSidebar>

      <UDashboardSearch v-model:open="searchOpen" :groups="searchGroups" placeholder="Search pages and projects…" />

      <RouterView />
    </UDashboardGroup>
  </UApp>
</template>
