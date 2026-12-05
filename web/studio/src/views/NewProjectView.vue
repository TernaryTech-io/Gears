<script setup lang="ts">
// Creating a project, as a wizard: details, database, review.
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import type { StepItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type Provider, type ProviderInfo } from '../api'
import DatabaseConnectionForm from '../components/DatabaseConnectionForm.vue'
import StudioPage from '../components/StudioPage.vue'
import { maskConnection } from '../connectionStrings'
import { loadLicense } from '../session'

const router = useRouter()

const steps: StepItem[] = [
  { title: 'Project details' },
  { title: 'Database' },
  { title: 'Review' }
]
const step = ref(0)
const providers = ref<ProviderInfo[]>([])
const form = ref({ name: '', description: '', provider: 'PgSql' as Provider, connectionString: '' })
const error = ref('')
const busy = ref(false)

const selected = computed(() => providers.value.find(p => p.provider === form.value.provider))
// SQLite and LiteDB can leave the file to Gears (no connection string); server databases need one,
// so the first save can create the database.
const databaseReady = ref(false)

const providerNames: Record<Provider, string> = {
  PgSql: 'PostgreSQL', MsSql: 'SQL Server', MySql: 'MySQL', SqlLite: 'SQLite', MongoDb: 'MongoDB', LiteDb: 'LiteDB'
}
function capabilities(p: ProviderInfo) {
  if (p.navigations) return 'Relations between records, and schema migrations.'
  if (p.references) return 'References between records (no joins or cascade delete); owned values.'
  return 'Owned values only: no relations between records.'
}
const providerItems = computed(() => providers.value.map(p => ({
  value: p.provider, label: providerNames[p.provider] + (p.isDefault ? ' (recommended)' : ''), description: capabilities(p)
})))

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
    const project = await api.createProject({ name: form.value.name, description: form.value.description || null, provider: form.value.provider,
      connectionString: form.value.connectionString.trim() || null })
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
    <TCard>
      <TSteps v-model="step" :items="steps" />
    </TCard>

    <TCard>
      <TAlert v-if="error" color="error" :title="error" class="mb-4" />

      <form v-if="step === 0" class="vstack gap-3" @submit.prevent="step = 1">
        <div>
          <h3 class="mb-1">Project details</h3>
          <p class="text-secondary mb-0">Tell us about your project.</p>
        </div>
        <TFormField label="Project name" description="Also becomes the root namespace of the generated code." required>
          <TInput v-model="form.name" placeholder="Online Shop" required autofocus />
        </TFormField>
        <TFormField label="Description">
          <TTextarea v-model="form.description" placeholder="Describe what this project is about…" :rows="4" />
        </TFormField>
        <div class="d-flex justify-content-end">
          <TButton type="submit" trailing-icon="arrow-right" :disabled="!form.name.trim()" label="Next" />
        </div>
      </form>

      <div v-else-if="step === 1" class="vstack gap-3">
        <div>
          <h3 class="mb-1">Database</h3>
          <p class="text-secondary mb-0">Every environment of the project uses this database type.</p>
        </div>
        <TRadioGroup v-model="form.provider" :items="providerItems" variant="cards" legend="Database type" />
        <DatabaseConnectionForm v-model="form.connectionString" v-model:valid="databaseReady" :provider="form.provider" :database="form.name"
          label="Development connection"
          description="Gears creates the database when the model is first saved, if it doesn't exist yet. Stored encrypted." />
        <div class="d-flex justify-content-between">
          <TButton color="neutral" icon="arrow-left" label="Back" @click="step = 0" />
          <TButton trailing-icon="arrow-right" label="Next" :disabled="!databaseReady" @click="step = 2" />
        </div>
      </div>

      <div v-else class="vstack gap-3">
        <div>
          <h3 class="mb-1">Review</h3>
          <p class="text-secondary mb-0">The repository is created with the first model save.</p>
        </div>
        <div class="datagrid">
          <div class="datagrid-item"><div class="datagrid-title">Name</div><div class="datagrid-content">{{ form.name }}</div></div>
          <div class="datagrid-item"><div class="datagrid-title">Description</div><div class="datagrid-content">{{ form.description || '—' }}</div></div>
          <div class="datagrid-item"><div class="datagrid-title">Database</div><div class="datagrid-content">{{ providerNames[form.provider] }}</div></div>
          <div class="datagrid-item"><div class="datagrid-title">Development connection</div>
            <div class="datagrid-content font-monospace text-break small">{{ maskConnection(form.connectionString.trim()) || 'A file Gears keeps in the project\'s data folder' }}</div></div>
          <div v-if="selected" class="datagrid-item"><div class="datagrid-title">Supports</div><div class="datagrid-content">{{ capabilities(selected) }}</div></div>
        </div>
        <div class="d-flex justify-content-between">
          <TButton color="neutral" icon="arrow-left" label="Back" @click="step = 1" />
          <TButton icon="check" :loading="busy" :disabled="!databaseReady" label="Create project" @click="create" />
        </div>
      </div>
    </TCard>
  </StudioPage>
</template>
