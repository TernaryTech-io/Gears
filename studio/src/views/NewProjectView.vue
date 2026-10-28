<script setup lang="ts">
// Creating a project, as a wizard: details, database, review.
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import type { StepperItem } from '@nuxt/ui'
import { api, errorText, type Provider, type ProviderInfo } from '../api'
import StudioPage from '../components/StudioPage.vue'
import { loadLicense } from '../session'

const router = useRouter()

const steps: StepperItem[] = [
  { title: 'Project details', icon: 'i-lucide-file-text' },
  { title: 'Database', icon: 'i-lucide-database' },
  { title: 'Review', icon: 'i-lucide-check' }
]
const step = ref(0)
const providers = ref<ProviderInfo[]>([])
const form = ref({ name: '', description: '', provider: 'PgSql' as Provider })
const error = ref('')
const busy = ref(false)

const selected = computed(() => providers.value.find(p => p.provider === form.value.provider))

const providerNames: Record<Provider, string> = {
  PgSql: 'PostgreSQL', MsSql: 'SQL Server', MySql: 'MySQL', SqlLite: 'SQLite', MongoDb: 'MongoDB', LiteDb: 'LiteDB'
}
function capabilities(p: ProviderInfo) {
  if (p.navigations) return 'Relations between records, and schema migrations.'
  if (p.references) return 'References between records (no joins or cascade delete); owned values.'
  return 'Owned values only: no relations between records.'
}

onMounted(async () => {
  try {
    providers.value = await api.providers()
    form.value.provider = providers.value.find(p => p.isDefault)?.provider ?? form.value.provider
  } catch (e) {
    error.value = errorText(e, 'The database providers could not be loaded.')
  }
})

async function create() {
  error.value = ''
  busy.value = true
  try {
    const project = await api.createProject({ name: form.value.name, description: form.value.description || null, provider: form.value.provider })
    await loadLicense()
    router.push({ name: 'project', params: { id: project.id } })
  } catch (e) {
    error.value = errorText(e, 'The project could not be created.')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <StudioPage narrow title="New project" description="Create a project in a few steps.">
    <UCard>
      <UStepper v-model="step" :items="steps" disabled class="w-full" />
    </UCard>

    <UCard>
      <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" class="mb-5" />

      <form v-if="step === 0" class="flex flex-col gap-5" @submit.prevent="step = 1">
        <div>
          <h2 class="text-lg font-semibold text-highlighted">Project details</h2>
          <p class="text-sm text-muted">Tell us about your project.</p>
        </div>
        <UFormField label="Project name" help="Also becomes the root namespace of the generated code." required>
          <UInput v-model="form.name" placeholder="Online Shop" required autofocus class="w-full" />
        </UFormField>
        <UFormField label="Description">
          <UTextarea v-model="form.description" placeholder="Describe what this project is about…" :rows="4" class="w-full" />
        </UFormField>
        <div class="flex justify-end">
          <UButton type="submit" trailing-icon="i-lucide-arrow-right" :disabled="!form.name.trim()">Next</UButton>
        </div>
      </form>

      <div v-else-if="step === 1" class="flex flex-col gap-5">
        <div>
          <h2 class="text-lg font-semibold text-highlighted">Database</h2>
          <p class="text-sm text-muted">Every environment of the project uses this database type.</p>
        </div>
        <URadioGroup v-model="form.provider" variant="card" value-key="provider" :items="providers.map(p => ({
          provider: p.provider, label: providerNames[p.provider] + (p.isDefault ? ' (recommended)' : ''), description: capabilities(p)
        }))" :ui="{ fieldset: 'grid gap-3 sm:grid-cols-2' }" />
        <div class="flex justify-between">
          <UButton color="neutral" variant="outline" icon="i-lucide-arrow-left" @click="step = 0">Back</UButton>
          <UButton trailing-icon="i-lucide-arrow-right" @click="step = 2">Next</UButton>
        </div>
      </div>

      <div v-else class="flex flex-col gap-5">
        <div>
          <h2 class="text-lg font-semibold text-highlighted">Review</h2>
          <p class="text-sm text-muted">The repository is created with the first model save.</p>
        </div>
        <dl class="grid grid-cols-[8rem_1fr] gap-x-4 gap-y-2 text-sm">
          <dt class="text-muted">Name</dt><dd class="text-highlighted">{{ form.name }}</dd>
          <dt class="text-muted">Description</dt><dd>{{ form.description || '—' }}</dd>
          <dt class="text-muted">Database</dt><dd>{{ providerNames[form.provider] }}</dd>
          <dt v-if="selected" class="text-muted">Supports</dt><dd v-if="selected">{{ capabilities(selected) }}</dd>
        </dl>
        <div class="flex justify-between">
          <UButton color="neutral" variant="outline" icon="i-lucide-arrow-left" @click="step = 1">Back</UButton>
          <UButton icon="i-lucide-check" :loading="busy" @click="create">Create project</UButton>
        </div>
      </div>
    </UCard>
  </StudioPage>
</template>
