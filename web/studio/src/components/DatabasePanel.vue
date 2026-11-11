<script setup lang="ts">
// The Environment section's Database page, for the environment selected in the top bar: its
// connection (Owners edit it), its result limit (the most rows a page's table reads at once, without
// pages or for a download; Owners set it), and recreating it: dropping it, when it exists, and
// creating it again, empty, with the schema of the environment's commit. More database controls will
// join these.
import { computed, onMounted, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type BuildRun, type EnvironmentInfo, type Project } from '../api'
import BuildLog from './BuildLog.vue'
import { session } from '../session'

const props = defineProps<{ project: Project }>()
const toast = useToast()

const env = ref<EnvironmentInfo | null>(null)
const error = ref('')
const editing = ref(false)
const connection = ref('')
const confirmOpen = ref(false)
const typed = ref('')
const runId = ref<string | null>(null)
const running = ref(false)
const limit = ref<number | null>(null)
const savingLimit = ref(false)
const limitChanged = computed(() => !!env.value && limit.value !== env.value.resultLimit)
const limitValid = computed(() => limit.value != null && limit.value >= 100 && limit.value <= 10000)
watch(env, value => { limit.value = value?.resultLimit ?? 2000 })

async function saveLimit() {
  if (!limitValid.value) return
  savingLimit.value = true
  error.value = ''
  try {
    env.value = await api.setResultLimit(props.project.id, session.environment, Math.round(limit.value!))
    toast.add({ title: `${name.value}'s result limit is ${env.value.resultLimit.toLocaleString()} rows.`, color: 'success', icon: 'check' })
  } catch (e) {
    error.value = errorText(e, 'The result limit could not be saved.')
  } finally {
    savingLimit.value = false
  }
}

const isOwner = computed(() => props.project.role === 'Owner')
const fileProvider = computed(() => ['SqlLite', 'LiteDb'].includes(props.project.provider))
const isDevelopment = computed(() => env.value ? env.value.order === 0 : session.environment === 'development')
const name = computed(() => env.value?.name ?? session.environment)
// Why recreating can't start, if it can't.
const blocked = computed(() => {
  if (!env.value?.configured) return 'Set the connection string first.'
  if (!isDevelopment.value && !env.value.appliedCommit) return `${name.value} has nothing deployed yet. Promoting to it creates its database.`
  return ''
})

async function load() {
  error.value = ''
  try {
    env.value = await api.environment(props.project.id, session.environment)
  } catch (e) {
    error.value = errorText(e, 'The database could not be loaded.')
  }
}
onMounted(load)
watch(() => session.environment, () => {
  editing.value = false
  runId.value = null
  load()
})

function edit() {
  // Passwords come back masked, so only a connection without one starts from what's stored.
  const current = env.value?.connectionString ?? ''
  connection.value = env.value?.isDefault || current.includes('****') ? '' : current
  editing.value = true
}

async function saveConnection() {
  error.value = ''
  try {
    env.value = await api.setConnection(props.project.id, session.environment, connection.value.trim() || null)
    editing.value = false
    toast.add({ title: `Saved the ${name.value} database connection.`, color: 'success', icon: 'check' })
  } catch (e) {
    error.value = errorText(e, 'The connection could not be saved.')
  }
}

function askRecreate() {
  typed.value = ''
  confirmOpen.value = true
}

async function recreate() {
  error.value = ''
  try {
    runId.value = (await api.recreateDatabase(props.project.id, session.environment)).run.id
    running.value = true
    confirmOpen.value = false
  } catch (e) {
    confirmOpen.value = false
    error.value = errorText(e, 'Recreating the database could not start.')
  }
}

async function finished(run: BuildRun) {
  running.value = false
  if (run.status === 'Succeeded') toast.add({ title: `Recreated the ${name.value} database.`, color: 'success', icon: 'database' })
  await load()
}
</script>

<template>
  <TAlert v-if="error" color="error" :title="error" class="mb-0" />

  <TCard title="Connection" class="mb-0">
    <template v-if="!editing" #actions>
      <TCopyButton v-if="env?.connectionString" :text="env.connectionString" size="sm" variant="ghost" />
      <TButton v-if="isOwner" size="sm" color="neutral" icon="pencil" label="Edit" @click="edit" />
    </template>

    <form v-if="editing" class="d-flex flex-column gap-2" @submit.prevent="saveConnection">
      <TTextarea v-model="connection" autocomplete="off" autoresize :rows="2" class="font-monospace" aria-label="Connection string"
        :placeholder="project.provider === 'PgSql' ? `Host=…;Database=${project.slug.replace(/-/g, '_')}_${session.environment.replace(/-/g, '_')};Username=…;Password=…` : 'Connection string'" />
      <div class="small text-secondary">Stored encrypted. Leave it empty to clear it{{ fileProvider ? ' and use the default file' : '' }}.</div>
      <div class="d-flex gap-2">
        <TButton type="submit" size="sm" label="Save" />
        <TButton size="sm" color="neutral" variant="ghost" label="Cancel" @click="editing = false" />
      </div>
    </form>
    <div v-else class="details">
      <div class="text-secondary">Environment</div>
      <div>{{ name }}</div>
      <div class="text-secondary">Provider</div>
      <div>{{ project.provider }}</div>
      <div class="text-secondary">Connection</div>
      <div class="min-w-0">
        <div v-if="env?.connectionString" class="connection">{{ env.connectionString }}</div>
        <span v-else class="text-secondary">Not configured</span>
        <div v-if="env?.isDefault" class="small text-secondary mt-1">The default file. Set a connection to use another database.</div>
        <div v-else-if="env?.connectionString?.includes('****')" class="small text-secondary mt-1">Passwords are hidden.</div>
      </div>
      <div class="text-secondary">Schema</div>
      <div>
        <template v-if="env?.appliedCommit"><code>{{ env.appliedCommit.slice(0, 7) }}</code>
          <span v-if="env.appliedAt" class="ms-1 small text-secondary">applied {{ formatDate(env.appliedAt) }}</span></template>
        <span v-else class="text-secondary">Not created yet</span>
      </div>
    </div>
  </TCard>

  <TCard title="Result limit" class="mb-0">
    <div class="d-flex flex-wrap align-items-start justify-content-between gap-3">
      <div class="text-secondary" style="max-width: 40rem">
        The most rows a page's table reads at once: a table without pages, or a CSV download. Paging still reaches every row,
        a page at a time. 2,000 by default; at most 10,000.
        <div v-if="!isOwner" class="small mt-2">Only Owners can change it.</div>
      </div>
      <form class="d-flex align-items-center gap-2" @submit.prevent="saveLimit">
        <TInputNumber v-model="limit" size="sm" :min="100" :max="10000" :step="100" :disabled="!isOwner" style="width: 9rem" aria-label="Result limit"
          :invalid="!limitValid" />
        <span class="small text-secondary">rows</span>
        <TButton v-if="isOwner" type="submit" size="sm" label="Save" :loading="savingLimit" :disabled="!limitChanged || !limitValid" />
      </form>
    </div>
  </TCard>

  <TCard title="Recreate database" class="mb-0">
    <div class="d-flex flex-wrap align-items-start justify-content-between gap-3">
      <div class="text-secondary" style="max-width: 40rem">
        Drops the {{ name }} database, if it exists, and creates it again, empty, with the schema of
        {{ isDevelopment ? 'the latest save' : 'the commit promoted to it' }}. Use it to create a database that doesn't exist yet, or to start
        over. Its app stops while this runs, and starts again after if it was running.
        <div v-if="blocked" class="small mt-2">{{ blocked }}</div>
        <div v-else-if="!isOwner" class="small mt-2">Only Owners can recreate a database.</div>
      </div>
      <TButton color="error" variant="outline" icon="database-x" label="Recreate database"
        :loading="running" :disabled="!isOwner || !!blocked || running" @click="askRecreate" />
    </div>
    <BuildLog v-if="runId" :key="runId" class="mt-3" :project-id="project.id" :run-id="runId" @finished="finished" />
  </TCard>

  <TModal v-model:open="confirmOpen" :title="`Recreate the ${name} database?`" size="md">
    <div class="d-flex flex-column gap-3">
      <TAlert color="error" title="Every record in it is deleted." description="This can't be undone." class="mb-0" />
      <TFormField :label="`Type ${name} to confirm`">
        <TInput v-model="typed" autocomplete="off" :placeholder="name" autofocus @keydown.enter="typed === name && recreate()" />
      </TFormField>
    </div>
    <template #footer>
      <TButton color="neutral" label="Cancel" @click="confirmOpen = false" />
      <TButton color="error" icon="database-x" label="Recreate database" :disabled="typed !== name" @click="recreate" />
    </template>
  </TModal>
</template>

<style scoped>
/* Labels and values, side by side. */
.details { display: grid; grid-template-columns: 8rem minmax(0, 1fr); gap: 0.75rem 1rem; }
.connection {
  padding: 0.5rem 0.75rem;
  font-family: var(--tblr-font-monospace);
  font-size: 0.75rem;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
  background: var(--tblr-bg-surface-secondary);
  border: var(--tblr-border-width) solid var(--tblr-border-color);
  border-radius: var(--tblr-border-radius);
}
</style>
