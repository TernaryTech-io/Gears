<script setup lang="ts">
// A project database's connection, as one form wherever it's set: the new project wizard, the
// import wizard, the AI project builder and the Environment's Database page. Details fills the
// database's own fields (host, port, database, …) and builds the connection string; Connection
// string takes one pasted as it is. SQLite and LiteDB can also leave the file to Gears, which keeps
// each environment's file in the project's data folder: the value is then empty. With `readonly` it
// shows a connection (its passwords hidden) without changing it.
import { computed, ref, watch } from 'vue'
import type { TabItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type ConnectionTest, type Provider } from '../api'
import { connectionForms, databaseName, initialValues, isFileProvider, maskConnection, maskedPassword, valuesComplete,
  type ConnectionField, type ConnectionValues } from '../connectionStrings'
import { providerLabels } from '../dataSources'
import { session } from '../session'

type Mode = 'managed' | 'fields' | 'string'

const props = defineProps<{
  provider: Provider
  /** Shows the connection without changing it. */
  readonly?: boolean
  /** With `readonly`: the connection is the file Gears picked. */
  managed?: boolean
  /** The name the database is suggested from ("Online Shop" → online_shop). */
  database?: string
  label?: string
  description?: string
  /** Offers a Test button, connecting from Gears' server for this project's selected environment. */
  projectId?: string
}>()
/** The connection string; empty when Gears keeps the file. */
const model = defineModel<string>({ default: '' })
/** Whether what's filled in can be saved. */
const valid = defineModel<boolean>('valid', { default: false })

const form = computed(() => connectionForms[props.provider])
const fileProvider = computed(() => isFileProvider(props.provider))
const suggested = computed(() => databaseName(props.provider, props.database ?? ''))

const mode = ref<Mode>('fields')
const values = ref<ConnectionValues>({})
const raw = ref('')
/** The password came back hidden: it has to be typed again. */
const passwordHidden = ref(false)
// What this form last set the model to, so its own changes aren't read back.
let emitted: string | null = null

const modes = computed<TabItem[]>(() => [
  ...(fileProvider.value ? [{ label: 'Let Gears decide', value: 'managed', icon: 'sparkles' }] : []),
  { label: fileProvider.value ? 'Choose the file' : 'Details', value: 'fields', icon: 'forms' },
  { label: 'Connection string', value: 'string', icon: 'code' }
])

/** Reads a connection string into the form: Gears' file when it's empty, else the fields when it can. */
function load(connection: string) {
  const trimmed = connection.trim()
  raw.value = connection
  passwordHidden.value = false
  if (!trimmed) {
    values.value = initialValues(props.provider, suggested.value)
    mode.value = fileProvider.value ? 'managed' : 'fields'
    return
  }
  const parsed = form.value.parse(trimmed)
  values.value = { ...initialValues(props.provider), ...(parsed ?? {}) }
  if (!props.readonly && values.value.password === maskedPassword) {
    values.value.password = ''
    passwordHidden.value = true
  }
  mode.value = parsed ? 'fields' : 'string'
}

function emit(value: string) {
  if (props.readonly) return
  emitted = value
  model.value = value
}

const built = computed(() => form.value.build(values.value))
const current = computed(() => mode.value === 'managed' ? '' : mode.value === 'fields' ? built.value : raw.value.trim())

function setMode(next: string | undefined) {
  if (!next) return
  const was = mode.value
  if (next === was) return
  if (next === 'fields' && was === 'string' && raw.value.trim()) {
    const parsed = form.value.parse(raw.value.trim())
    if (parsed) values.value = { ...initialValues(props.provider), ...parsed }
  }
  if (next === 'string' && was === 'fields') raw.value = built.value
  mode.value = next as Mode
  emit(current.value)
}

function setValue(key: string, value: unknown) {
  values.value = { ...values.value, [key]: typeof value === 'boolean' ? value : String(value ?? '') }
  if (key === 'password') passwordHidden.value = false
  emit(current.value)
}

function setRaw(value: unknown) {
  raw.value = String(value ?? '')
  emit(current.value)
}

function loadAndEmit(connection: string) {
  load(connection)
  emit(current.value)
}
loadAndEmit(model.value)
watch(model, value => { if (value !== emitted) loadAndEmit(value) })
watch(() => props.provider, () => loadAndEmit(props.readonly ? model.value : ''))
// A suggested database follows the name it's suggested from, until someone types their own.
watch(suggested, (next, previous) => {
  if (props.readonly || mode.value !== 'fields' || !('database' in values.value) || values.value.database !== previous) return
  setValue('database', next)
})

valid.value = false
watch(() => [mode.value, values.value, raw.value, passwordHidden.value], () => {
  valid.value = mode.value === 'managed' ? true
    : mode.value === 'string' ? !!raw.value.trim() && !raw.value.includes(maskedPassword)
      : valuesComplete(props.provider, values.value) && !passwordHidden.value
}, { immediate: true, deep: true })

const shownFields = computed(() => form.value.fields.filter(f => f.shown?.(values.value) ?? true))
const fieldId = (field: ConnectionField) => `connection-${field.key}`

// ---- Read-only ----

const readView = ref<'fields' | 'string'>('fields')
const readValue = (field: ConnectionField) => {
  const value = values.value[field.key]
  if (field.kind === 'switch') return value ? 'Yes' : 'No'
  if (field.kind === 'password') return value ? '••••••••' : ''
  if (field.kind === 'select') return field.items?.find(i => i.value === value)?.label ?? String(value ?? '')
  return String(value ?? '')
}
const readFields = computed(() => shownFields.value
  .filter(f => f.kind === 'switch' || !!readValue(f))
  .map(f => ({ label: f.label, value: readValue(f), mono: f.key === 'path' || f.key === 'options' })))

// ---- Testing ----

const testing = ref(false)
const result = ref<ConnectionTest | null>(null)
const testError = ref('')
watch(current, () => { result.value = null; testError.value = '' })

async function test() {
  if (!props.projectId) return
  testing.value = true
  result.value = null
  testError.value = ''
  try {
    result.value = await api.testConnection(props.projectId, session.environment, props.provider, current.value, null)
  } catch (e) {
    testError.value = errorText(e, 'The connection couldn\'t be tested.')
  } finally {
    testing.value = false
  }
}
</script>

<template>
  <!-- Read-only: the connection's details, or its string. -->
  <div v-if="readonly" class="vstack gap-2">
    <div v-if="!model.trim()" class="text-secondary">Not configured</div>
    <template v-else>
      <div class="d-flex flex-wrap align-items-center justify-content-between gap-2">
        <div class="d-flex align-items-center gap-2">
          <TBadge v-if="managed" icon="sparkles" label="Gears decides" />
          <span class="text-secondary small">{{ providerLabels[provider] }}</span>
        </div>
        <TTabs v-if="mode === 'fields'" v-model="readView" variant="segmented" size="sm"
          :items="[{ label: 'Details', value: 'fields' }, { label: 'Connection string', value: 'string' }]" />
      </div>
      <div v-if="mode === 'fields' && readView === 'fields'" class="connection-details">
        <template v-for="f in readFields" :key="f.label">
          <div class="text-secondary">{{ f.label }}</div>
          <div class="min-w-0 text-break" :class="{ 'font-monospace small': f.mono }">{{ f.value }}</div>
        </template>
      </div>
      <div v-else class="connection-string">{{ maskConnection(model) }}</div>
      <div v-if="managed" class="small text-secondary">Gears keeps this file in the project's data folder.</div>
      <div v-else-if="model.includes(maskedPassword)" class="small text-secondary">Passwords are hidden.</div>
    </template>
  </div>

  <!-- Editing. -->
  <div v-else class="vstack gap-3">
    <div class="d-flex flex-wrap align-items-end justify-content-between gap-2">
      <div>
        <div class="form-label mb-0">{{ label ?? 'Connection' }}</div>
        <div v-if="description" class="small text-secondary">{{ description }}</div>
      </div>
      <TTabs :model-value="mode" :items="modes" variant="segmented" size="sm" aria-label="How to set the connection"
        @update:model-value="setMode" />
    </div>

    <TAlert v-if="mode === 'managed'" color="info" icon="folder" class="mb-0"
      :title="`Gears keeps each environment's ${providerLabels[provider]} file in the project's data folder.`"
      description="Nothing to fill in. You can point an environment at a file of your own later, on its Database page." />

    <div v-else-if="mode === 'fields'" class="row g-3">
      <TFormField v-for="field in shownFields" :key="`${provider}-${field.key}`" :id="fieldId(field)" :class="`col-sm-${field.span}`"
        :label="field.kind === 'switch' ? undefined : field.label" :required="field.required"
        :description="field.key === 'password' && passwordHidden ? 'Hidden: type it again to save.' : field.description"
        :error="field.key === 'password' && passwordHidden ? true : undefined">
        <TSwitch v-if="field.kind === 'switch'" :model-value="!!values[field.key]" :label="field.label"
          @update:model-value="v => setValue(field.key, !!v)" />
        <TSelect v-else-if="field.kind === 'select'" :model-value="String(values[field.key] ?? '')" :items="field.items ?? []"
          @update:model-value="v => setValue(field.key, v)" />
        <TInput v-else :model-value="String(values[field.key] ?? '')" :type="field.kind === 'password' ? 'password' : 'text'"
          :inputmode="field.kind === 'port' ? 'numeric' : undefined" :placeholder="field.placeholder" spellcheck="false"
          :autocomplete="field.kind === 'password' ? 'new-password' : 'off'"
          :class="{ 'font-monospace': field.key === 'path' || field.key === 'options' }"
          @update:model-value="v => setValue(field.key, v)" />
      </TFormField>
      <div class="col-12">
        <div class="small text-secondary mb-1">Connection string</div>
        <div class="connection-string">{{ maskConnection(built) }}</div>
      </div>
    </div>

    <TFormField v-else label="Connection string" required description="Pasted as it is. Stored encrypted.">
      <TTextarea :model-value="raw" :rows="2" autoresize class="font-monospace small" spellcheck="false" autocomplete="off"
        :placeholder="form.build({ ...initialValues(provider, suggested || 'database'), password: '…' })" @update:model-value="setRaw" />
    </TFormField>

    <template v-if="projectId && mode !== 'managed'">
      <div class="d-flex align-items-center gap-2">
        <TButton color="neutral" variant="outline" size="sm" icon="plug-connected" label="Test connection" :loading="testing"
          :disabled="!valid" @click="test" />
        <span class="small text-secondary">From Gears' server, which must be able to reach the database.</span>
      </div>
      <TAlert v-if="result" color="success" icon="circle-check" class="mb-0"
        :title="`Connected${result.database ? ` to ${result.database}` : ''} in ${result.milliseconds} ms.`"
        :description="result.serverVersion ? `${providerLabels[provider]} ${result.serverVersion}` : undefined" />
      <TAlert v-if="testError" color="error" title="Gears couldn't connect." :description="testError" class="mb-0" />
    </template>
  </div>
</template>

<style scoped>
.connection-details { display: grid; grid-template-columns: 9rem minmax(0, 1fr); gap: 0.5rem 1rem; }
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
