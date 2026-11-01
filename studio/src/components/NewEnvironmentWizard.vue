<script setup lang="ts">
// The new-environment wizard: a name and description for now. The vault and repository steps come
// with those features. The new environment goes last in the promote order, and is selected.
import { computed, ref, watch } from 'vue'
import { useToast, type StepItem } from '@ternarytech-io/gears-ui'
import { api, errorText } from '../api'
import { loadEnvironments, selectEnvironment, session } from '../session'

const props = defineProps<{ existing: string[] }>()
const open = defineModel<boolean>('open', { default: false })
const toast = useToast()

const steps: StepItem[] = [
  { title: 'Details', description: 'Name and description' },
  { title: 'Vault', description: 'Coming later' },
  { title: 'Repository', description: 'Coming later' }
]

const name = ref('')
const description = ref('')
const busy = ref(false)
const error = ref('')
watch(open, value => { if (value) { name.value = ''; description.value = ''; error.value = '' } })

const nameError = computed(() => {
  const value = name.value.trim()
  if (!value) return ''
  if (value.length > 40) return 'At most 40 characters.'
  if (props.existing.some(e => e.toLowerCase() === value.toLowerCase())) return 'The project already has an environment with that name.'
  return ''
})
const valid = computed(() => !!name.value.trim() && !nameError.value)

async function create() {
  if (!valid.value || !session.project) return
  busy.value = true
  error.value = ''
  try {
    const created = await api.createEnvironment(session.project.id, name.value.trim(), description.value.trim() || null)
    await loadEnvironments(session.project.id)
    selectEnvironment(created.slug)
    toast.add({ title: `${created.name} created.`, description: 'Set its database connection on its Overview.', color: 'success', icon: 'check' })
    open.value = false
  } catch (e) {
    error.value = errorText(e, 'The environment could not be created.')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" title="New environment" description="Each environment has its own database, API and members. Promote moves changes through them in order.">
    <form id="new-environment" class="vstack gap-3" @submit.prevent="create">
      <TSteps :items="steps" :model-value="0" />
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TFormField label="Name" required :error="nameError" description="Shown in the environment switcher, such as Staging or UAT.">
        <TInput v-model="name" required autofocus maxlength="40" />
      </TFormField>
      <TFormField label="Description">
        <TTextarea v-model="description" :rows="2" placeholder="What the environment is for" />
      </TFormField>
      <p class="small text-secondary mb-0">New environments come after the last one in the promote order.</p>
    </form>
    <template #footer>
      <TButton color="neutral" variant="ghost" label="Cancel" @click="open = false" />
      <TButton type="submit" form="new-environment" icon="plus" label="Create environment" :disabled="!valid" :loading="busy" />
    </template>
  </TModal>
</template>
