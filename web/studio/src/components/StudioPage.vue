<script setup lang="ts">
// A Studio page: the top bar (the project switcher and, inside a project, the environment
// switcher; then search, the page's actions, theme and
// user menu on the right), then the page's title and body. `fill` pages take the whole height and
// scroll inside instead; `flush` pages (project work sections) also drop the title and padding,
// since they bring their own panel.
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import type { DropdownItem } from '@ternarytech-io/gears-ui'
import { initials } from '../format'
import EnvironmentSwitcher from './EnvironmentSwitcher.vue'
import ProjectSwitcher from './ProjectSwitcher.vue'
import { session, signOut } from '../session'

// `wide` pages use the whole width; others are capped (`narrow` for forms such as wizards).
defineProps<{ title?: string; description?: string; fill?: boolean; flush?: boolean; wide?: boolean; narrow?: boolean }>()

const router = useRouter()

const userMenu = computed<DropdownItem[][]>(() => [
  [{ type: 'label', label: session.user?.name, description: session.user?.email }],
  [{ label: 'Account', icon: 'user-circle', to: '/account' }],
  [{
    label: 'Sign out', icon: 'logout',
    onSelect: async () => {
      await signOut()
      router.push({ name: 'login' })
    }
  }]
])
</script>

<template>
  <TTopbar>
    <template #left>
      <ProjectSwitcher />
      <template v-if="session.project">
        <TIcon name="chevron-right" class="text-secondary" />
        <EnvironmentSwitcher />
      </template>
    </template>
    <template #right>
      <!-- Inside a project the switchers and the section's actions need the room: search is an icon. -->
      <TSearchButton v-if="!session.project" label="Search…" class="d-none d-lg-inline-flex" />
      <TSearchButton collapsed :class="{ 'd-lg-none': !session.project }" />
      <slot name="actions" />
      <TSeparator v-if="$slots.actions" orientation="vertical" class="mx-1" />
      <TColorModeButton />
      <TDropdown :items="userMenu" align="end">
        <TButton color="neutral" variant="ghost" square aria-label="User menu">
          <TAvatar :text="initials(session.user?.name ?? '')" size="sm" />
        </TButton>
      </TDropdown>
    </template>
  </TTopbar>
  <TPage :title="title" :description="description" :fill="fill" :flush="flush" :wide="wide" :narrow="narrow">
    <template v-if="$slots.header" #header>
      <slot name="header" />
    </template>
    <div v-if="!flush" :class="['vstack gap-4', { 't-fill': fill }]">
      <slot />
    </div>
    <slot v-else />
  </TPage>
</template>
