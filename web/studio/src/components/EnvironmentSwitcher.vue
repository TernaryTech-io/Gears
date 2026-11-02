<script setup lang="ts">
// The top bar's environment switcher, beside the project switcher: the project's environments (the
// selection is shared by every section), and "New environment", which opens the wizard. A project
// has at most five.
import { computed, ref } from 'vue'
import type { DropdownItem } from '@ternarytech-io/gears-ui'
import NewEnvironmentWizard from './NewEnvironmentWizard.vue'
import { environmentIcon, environmentName, selectEnvironment, session } from '../session'

const maxEnvironments = 5

const wizardOpen = ref(false)
const full = computed(() => session.environments.length >= maxEnvironments)
const isOwner = computed(() => session.project?.role === 'Owner')

const items = computed<DropdownItem[][]>(() => [
  [{ type: 'label', label: 'Environments' }],
  session.environments.map(e => ({
    label: e.name,
    icon: environmentIcon(e.slug),
    description: e.appliedCommit ? `At ${e.appliedCommit.slice(0, 7)}` : e.order === 0 ? 'The working copy' : 'Nothing promoted yet',
    trailingIcon: e.slug === session.environment ? 'check' : undefined,
    onSelect: () => selectEnvironment(e.slug)
  })),
  [{
    label: 'New environment',
    icon: 'plus',
    description: !isOwner.value ? 'Project owners add environments.' : full.value ? `A project has at most ${maxEnvironments}.` : undefined,
    disabled: full.value || !isOwner.value,
    onSelect: () => { wizardOpen.value = true }
  }]
])
</script>

<template>
  <TDropdown :items="items" menu-class="t-project-menu">
    <TButton color="neutral" variant="ghost" trailing-icon="selector" class="text-truncate" style="max-width: 14rem"
      :icon="environmentIcon(session.environment)" aria-label="Switch environment" :label="environmentName(session.environment)" />
  </TDropdown>
  <NewEnvironmentWizard v-model:open="wizardOpen" :existing="session.environments.map(e => e.name)" />
</template>
