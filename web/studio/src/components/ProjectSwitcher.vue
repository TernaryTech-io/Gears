<script setup lang="ts">
// The top bar's project switcher: the project open now, the others (opened at the same section),
// all projects and a new one.
import { computed, ref } from 'vue'
import { useRoute } from 'vue-router'
import type { DropdownItem } from '@ternarytech-io/gears-ui'
import { api, type Project } from '../api'
import { session } from '../session'

const route = useRoute()
const projects = ref<Project[]>([])

const current = computed(() => route.name === 'project' ? session.project : null)
// Another project opens at the same section, or at its dashboard from this one's.
const section = computed(() => route.name === 'project' && route.params.section ? String(route.params.section) : null)

const items = computed<DropdownItem[][]>(() => [
  [{ type: 'label', label: 'Projects' }],
  projects.value.map(p => ({
    label: p.name,
    icon: 'box',
    to: section.value ? `/projects/${p.id}/${section.value}` : `/projects/${p.id}`,
    trailingIcon: p.id === current.value?.id ? 'check' : undefined
  })),
  [
    { label: 'All projects', icon: 'packages', to: '/projects' },
    { label: 'New project', icon: 'plus', to: '/projects/new' }
  ]
])

async function load(open: boolean) {
  if (open) projects.value = await api.projects().catch(() => projects.value)
}
</script>

<template>
  <TDropdown :items="items" menu-class="t-project-menu" @update:open="load">
    <TButton color="neutral" variant="ghost" trailing-icon="selector" class="fw-semibold text-truncate" style="max-width: 18rem"
      :icon="current ? 'box' : 'packages'" aria-label="Switch project" :label="current?.name ?? 'All projects'" />
  </TDropdown>
</template>
