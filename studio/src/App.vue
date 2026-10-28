<script setup lang="ts">
import { computed } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Icon from './components/Icon.vue'
import { cycleTheme, preferences, session, signOut, toggleSidebar } from './session'

const route = useRoute()
const router = useRouter()

const bare = computed(() => route.meta.bare === true)
const nav = computed(() => [
  { to: '/projects', label: 'Projects', icon: 'projects' },
  ...(session.user?.isAdmin ? [{ to: '/users', label: 'Users', icon: 'users' }] : []),
  { to: '/license', label: 'License', icon: 'license' }
])
const themeLabel = computed(() => ({ system: 'System theme', light: 'Light theme', dark: 'Dark theme' })[preferences.theme])
const licenseWarning = computed(() => {
  const license = session.license
  if (!license) return null
  if (license.readOnly) return 'License expired: read-only'
  if (license.state === 'Expired' || license.state === 'Invalid') return 'License expired'
  if (license.state === 'Warning') return 'License check-ins failing'
  return null
})

async function logout() {
  await signOut()
  router.push({ name: 'login' })
}
</script>

<template>
  <RouterView v-if="bare" />
  <div v-else class="shell" :class="{ collapsed: preferences.collapsed }">
    <aside class="sidebar">
      <div class="brand">
        <img src="/gears-logo.png" alt="" width="28" height="28" />
        <span class="label">Gears</span>
      </div>
      <nav>
        <RouterLink v-for="item in nav" :key="item.to" :to="item.to" class="nav-item" :title="item.label">
          <Icon :name="item.icon" />
          <span class="label">{{ item.label }}</span>
        </RouterLink>
      </nav>
      <div class="sidebar-foot">
        <RouterLink to="/account" class="nav-item" :title="`Account: ${session.user?.email ?? ''}`">
          <Icon name="user" />
          <span class="label">Account<br /><small class="muted">{{ session.user?.name }}</small></span>
        </RouterLink>
        <RouterLink v-if="licenseWarning" to="/license" class="nav-item warn" :title="licenseWarning">
          <Icon name="warning" />
          <span class="label">{{ licenseWarning }}</span>
        </RouterLink>
        <button class="nav-item" type="button" :title="themeLabel" @click="cycleTheme">
          <Icon :name="preferences.theme === 'dark' ? 'moon' : preferences.theme === 'light' ? 'sun' : 'monitor'" />
          <span class="label">{{ themeLabel }}</span>
        </button>
        <button class="nav-item" type="button" title="Sign out" @click="logout">
          <Icon name="logout" />
          <span class="label">Sign out</span>
        </button>
        <button class="nav-item" type="button" :title="preferences.collapsed ? 'Expand menu' : 'Collapse menu'"
          :aria-expanded="!preferences.collapsed" @click="toggleSidebar">
          <Icon :name="preferences.collapsed ? 'expand' : 'collapse'" />
          <span class="label">Collapse</span>
        </button>
      </div>
    </aside>
    <main class="content" :class="{ wide: route.meta.wide === true }">
      <RouterView />
    </main>
  </div>
</template>

<style scoped>
.shell { display: grid; grid-template-columns: var(--sidebar) 1fr; min-height: 100vh; transition: grid-template-columns 0.15s ease; }
.shell.collapsed { grid-template-columns: var(--sidebar-collapsed) 1fr; }
.sidebar {
  position: sticky; top: 0; height: 100vh; display: flex; flex-direction: column; gap: 8px;
  background: var(--surface); border-right: 1px solid var(--border); padding: 14px 10px; overflow: hidden;
}
.brand { display: flex; align-items: center; gap: 10px; padding: 4px 8px 14px; font-weight: 700; font-size: 17px; }
nav { display: flex; flex-direction: column; gap: 2px; }
.sidebar-foot { margin-top: auto; display: flex; flex-direction: column; gap: 2px; border-top: 1px solid var(--border); padding-top: 8px; }
.nav-item {
  display: flex; align-items: center; gap: 12px; width: 100%; min-height: 38px; padding: 6px 10px;
  border: 0; border-radius: 6px; background: none; color: var(--text-muted); font: inherit; text-align: left;
  text-decoration: none; cursor: pointer; white-space: nowrap;
}
.nav-item:hover { background: var(--surface-2); color: var(--text); }
.nav-item.router-link-active { background: var(--primary-soft); color: var(--primary); font-weight: 600; }
.nav-item.warn { color: var(--warning); }
.nav-item small { font-size: 11px; }
.collapsed .label { display: none; }
.collapsed .brand { padding-left: 9px; }
.content { padding: 28px 32px; min-width: 0; max-width: 1200px; }
/* Work surfaces (the project page) use the whole width and height. */
.content.wide { max-width: none; height: 100vh; padding: 20px 24px; display: flex; flex-direction: column; overflow: hidden; }

@media (max-width: 720px) {
  .shell, .shell.collapsed { grid-template-columns: var(--sidebar-collapsed) 1fr; }
  .label { display: none; }
  .content { padding: 20px 16px; }
}
</style>
