<script setup lang="ts">
// A Database Data Source's connection string, with a Test button: Gears' server connects with
// the provider's driver and reports the server and database it reached, changing nothing (a
// SQLite file is opened read-only). Details fills the database's own fields (host, database,
// user, …) and builds the string (connectionStrings.ts); Connection string takes one pasted as it
// is. The value stays empty until the details are complete, or something is pasted. With `secret`
// and nothing filled in, it tests the environment's connection string from its Vault instead.
import { computed, ref, watch } from 'vue'
import { api, errorText, type ConnectionTest, type DatabaseProvider } from '../api'
import { connectionForms, initialValues, maskConnection, valuesComplete, type ConnectionField, type ConnectionValues } from '../connectionStrings'
import { connectionExamples, providerLabels } from '../dataSources'
import { environmentName, session } from '../session'

const props = defineProps<{
  projectId: string
  provider: DatabaseProvider
  /** The Vault secret to test when nothing is filled in. */
  secret?: string | null
  label?: string
  description?: string
}>()
const value = defineModel<string>({ default: '' })
const emit = defineEmits<{ tested: [result: ConnectionTest | null] }>()

type Mode = 'fields' | 'string'
const form = computed(() => connectionForms[props.provider])
const mode = ref<Mode>('fields')
const values = ref<ConnectionValues>(initialValues(props.provider))
const raw = ref('')
// What this field last set the value to, so its own changes aren't read back.
let emitted: string | null = null

const built = computed(() => form.value.build(values.value))
const complete = computed(() => valuesComplete(props.provider, values.value))
const current = computed(() => mode.value === 'fields' ? (complete.value ? built.value : '') : raw.value.trim())
/** Something is filled in: the details' own or a pasted string (an untouched form is the initial values). */
const touched = ref(false)

function send() {
  const next = touched.value ? current.value : ''
  emitted = next
  value.value = next
}

/** Reads a value set from outside (a reset, or one to start from) into the form. */
function load(connection: string) {
  const trimmed = connection.trim()
  touched.value = !!trimmed
  raw.value = trimmed
  const parsed = trimmed ? form.value.parse(trimmed) : null
  values.value = { ...initialValues(props.provider), ...(parsed ?? {}) }
  mode.value = trimmed && !parsed ? 'string' : 'fields'
}
load(value.value)
watch(value, next => { if (next !== emitted) load(next) })
watch(() => props.provider, () => { load(''); send() })

function setValue(key: string, next: unknown) {
  values.value = { ...values.value, [key]: typeof next === 'boolean' ? next : String(next ?? '') }
  touched.value = true
  send()
}
function setRaw(next: unknown) {
  raw.value = String(next ?? '')
  touched.value = true
  send()
}
function setMode(next: string | undefined) {
  if (!next || next === mode.value) return
  if (next === 'string' && touched.value) raw.value = built.value
  if (next === 'fields' && raw.value.trim()) {
    const parsed = form.value.parse(raw.value.trim())
    if (parsed) values.value = { ...initialValues(props.provider), ...parsed }
  }
  mode.value = next as Mode
  send()
}

const modes = [{ label: 'Details', value: 'fields', icon: 'forms' }, { label: 'Connection string', value: 'string', icon: 'code' }]
const shownFields = computed(() => form.value.fields.filter(f => f.shown?.(values.value) ?? true))
const fieldId = (field: ConnectionField) => `source-connection-${field.key}`
const mono = (field: ConnectionField) => field.key === 'path' || field.key === 'options' || field.key === 'endpoint'

// ---- Testing ----

const testing = ref(false)
const result = ref<ConnectionTest | null>(null)
const error = ref('')
watch([value, () => props.provider], () => {
  result.value = null
  error.value = ''
  emit('tested', null)
})

async function test() {
  testing.value = true
  result.value = null
  error.value = ''
  try {
    result.value = await api.testConnection(props.projectId, session.environment, props.provider, value.value.trim() || null, props.secret ?? null)
    emit('tested', result.value)
  } catch (e) {
    error.value = errorText(e, 'The connection couldn\'t be tested.')
    emit('tested', null)
  } finally {
    testing.value = false
  }
}
</script>

<template>
  <div class="vstack gap-3">
    <div class="d-flex flex-wrap align-items-end justify-content-between gap-2">
      <div class="min-w-0">
        <div class="form-label mb-0">{{ label ?? 'Connection' }}</div>
        <div class="small text-secondary">
          {{ description ?? `${environmentName(session.environment)}'s connection to the ${providerLabels[provider]} database. It's kept in the environment's Vault, never in git.` }}
        </div>
      </div>
      <TTabs :model-value="mode" :items="modes" variant="segmented" size="sm" aria-label="How to set the connection" @update:model-value="setMode" />
    </div>

    <div v-if="mode === 'fields'" class="row g-3">
      <TFormField v-for="field in shownFields" :key="`${provider}-${field.key}`" :id="fieldId(field)" :class="`col-sm-${field.span}`"
        :label="field.kind === 'switch' ? undefined : field.label" :required="field.required" :description="field.description">
        <TSwitch v-if="field.kind === 'switch'" :model-value="!!values[field.key]" :label="field.label"
          @update:model-value="v => setValue(field.key, !!v)" />
        <TSelect v-else-if="field.kind === 'select'" :model-value="String(values[field.key] ?? '')" :items="field.items ?? []"
          @update:model-value="v => setValue(field.key, v)" />
        <TInput v-else :model-value="String(values[field.key] ?? '')" :type="field.kind === 'password' ? 'password' : 'text'"
          :inputmode="field.kind === 'port' ? 'numeric' : undefined" :placeholder="field.placeholder" spellcheck="false"
          :autocomplete="field.kind === 'password' ? 'new-password' : 'off'" :class="{ 'font-monospace': mono(field) }"
          @update:model-value="v => setValue(field.key, v)" />
      </TFormField>
      <div v-if="touched" class="col-12">
        <div class="small text-secondary mb-1">Connection string{{ complete ? '' : ': fill in the required fields' }}</div>
        <div class="connection-string">{{ maskConnection(built) }}</div>
      </div>
    </div>

    <TFormField v-else label="Connection string" description="Pasted as it is.">
      <TTextarea :model-value="raw" :rows="2" autoresize class="font-monospace small" spellcheck="false" autocomplete="off"
        :placeholder="connectionExamples[provider]" @update:model-value="setRaw" />
    </TFormField>

    <div class="d-flex align-items-center gap-2">
      <TButton color="neutral" variant="outline" size="sm" icon="plug-connected" label="Test connection" :loading="testing"
        :disabled="!value.trim() && !secret" @click="test" />
      <span class="small text-secondary">From Gears' server, which must be able to reach the database.</span>
    </div>
    <TAlert v-if="result" color="success" icon="circle-check" class="mb-0"
      :title="`Connected${result.database ? ` to ${result.database}` : ''} in ${result.milliseconds} ms.`"
      :description="result.serverVersion ? `${providerLabels[provider]} ${result.serverVersion}` : undefined" />
    <TAlert v-if="error" color="error" title="Gears couldn't connect." :description="error" class="mb-0" />
  </div>
</template>

<style scoped>
.connection-string {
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
