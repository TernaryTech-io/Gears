<script setup lang="ts">
// A Studio page: the top bar (search, the page's actions, theme, user menu), then the page's
// title and body. `fill` pages (work surfaces such as the model designer) take the whole height
// and scroll inside instead.
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import type { DropdownMenuItem } from '@nuxt/ui'
import { initials } from '../format'
import { session, signOut } from '../session'

// `wide` pages use the whole width; others are capped (`narrow` for forms such as wizards).
defineProps<{ title?: string; description?: string; fill?: boolean; wide?: boolean; narrow?: boolean }>()

const router = useRouter()

const userMenu = computed<DropdownMenuItem[][]>(() => [
  [{ type: 'label', label: session.user?.name, description: session.user?.email }],
  [{ label: 'Account', icon: 'i-lucide-circle-user', to: '/account' }],
  [{
    label: 'Sign out', icon: 'i-lucide-log-out',
    onSelect: async () => {
      await signOut()
      router.push({ name: 'login' })
    }
  }]
])
</script>

<template>
  <UDashboardPanel :ui="{ body: fill ? 'overflow-hidden gap-4 sm:gap-4' : 'gap-6' }">
    <template #header>
      <UDashboardNavbar :ui="{ root: 'bg-default', right: 'gap-2' }">
        <template #left>
          <UDashboardSearchButton class="hidden w-full max-w-72 justify-start sm:flex" :ui="{ trailing: 'ms-auto' }" />
          <UDashboardSearchButton collapsed class="sm:hidden" />
        </template>
        <template #right>
          <slot name="actions" />
          <USeparator v-if="$slots.actions" orientation="vertical" class="mx-1 h-6" />
          <UColorModeButton />
          <UDropdownMenu :items="userMenu" :content="{ align: 'end' }">
            <UButton color="neutral" variant="ghost" square aria-label="User menu">
              <UAvatar :text="initials(session.user?.name ?? '')" size="sm" class="bg-primary/15 text-primary" />
            </UButton>
          </UDropdownMenu>
        </template>
      </UDashboardNavbar>
    </template>

    <template #body>
      <div :class="['flex w-full flex-col gap-6', fill ? 'min-h-0 flex-1' : '', narrow ? 'mx-auto max-w-3xl' : fill || wide ? '' : 'mx-auto max-w-7xl']">
        <div v-if="title || $slots.header" class="flex flex-wrap items-end justify-between gap-4">
          <slot name="header">
            <div class="min-w-0">
              <h1 class="text-2xl font-bold text-highlighted">{{ title }}</h1>
              <p v-if="description" class="mt-1 text-muted">{{ description }}</p>
            </div>
          </slot>
        </div>
        <slot />
      </div>
    </template>
  </UDashboardPanel>
</template>
