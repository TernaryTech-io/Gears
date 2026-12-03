<script setup lang="ts">
// A credential in the environment's Vault: one secret holding the fields of its shape (an S3
// access key, a user name and password, an integration's own), as JSON. The form is the shape's:
// secret fields are hidden as they're typed and never come back, so one left empty keeps its
// value. Test tries to sign in with what's saved (on the server for Gears' own and the shipped
// integrations, through the environment's running Worker for the project's own).
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type CredentialShape, type CredentialTestResult, type EnvironmentIntegrations } from '../api'
import { environmentName, session } from '../session'

// `suggested`: a new one's name and shape to start with (an import's needs, Project-Export-Plan step 4).
const props = defineProps<{ projectId: string; name: string | null; suggested?: { name: string; shape?: string | null } | null }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ saved: [name: string] }>()
const toast = useToast()

const known = ref<EnvironmentIntegrations | null>(null)
const loading = ref(false)
const error = ref('')
const form = ref({ name: '', description: '', shape: '' })
const values = ref<Record<string, unknown>>({})
const secretsSet = ref<string[]>([])
const saving = ref(false)
const testing = ref(false)
const result = ref<CredentialTestResult | null>(null)
// The name it's saved under: the one it was opened with, or the new one once it's first saved (it's then edited, not added).
const saved = ref<string | null>(null)

/** Every shape the environment knows, each with the integration it's from. */
const shapes = computed(() => {
  const all: { shape: CredentialShape; from: string }[] = (known.value?.shapes ?? []).map(shape => ({ shape, from: 'Gears' }))
  for (const integration of known.value?.integrations ?? [])
    for (const shape of integration.credentials)
      all.push({ shape, from: integration.name })
  return all
})
const shapeItems = computed(() => [
  { label: 'Pick what it signs in to', value: '' },
  ...shapes.value.map(s => ({ label: s.shape.name, value: s.shape.key, description: s.from, icon: s.from === 'Gears' ? 'key' : 'plug-connected' }))
])
const shape = computed(() => shapes.value.find(s => s.shape.key === form.value.shape)?.shape ?? null)

async function load() {
  loading.value = true
  error.value = ''
  result.value = null
  saved.value = props.name
  try {
    known.value = await api.integrations(props.projectId, session.environment)
    if (props.name) {
      const view = await api.credential(props.projectId, session.environment, props.name)
      form.value = { name: view.name, description: view.description ?? '', shape: view.shape }
      values.value = { ...view.values }
      secretsSet.value = view.secretsSet
    } else {
      form.value = { name: props.suggested?.name ?? '', description: '', shape: props.suggested?.shape ?? '' }
      values.value = {}
      secretsSet.value = []
    }
  } catch (e) {
    error.value = errorText(e, 'The credential couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(open, value => { if (value) load() }, { immediate: true })

// A new shape: its fields start at their defaults.
watch(() => form.value.shape, (_key, before) => {
  if (!before || saved.value) return
  values.value = {}
})
watch(shape, s => {
  if (!s) return
  for (const f of s.fields)
    if (values.value[f.name] === undefined && f.default !== undefined && f.default !== null && !f.secret)
      values.value[f.name] = f.default
})

function fieldItems(options: string[] | null) {
  return (options ?? []).map(o => ({ label: o, value: o }))
}
const missing = computed(() => (shape.value?.fields ?? [])
  .filter(f => f.required && !(f.secret && secretsSet.value.includes(f.name)))
  .filter(f => values.value[f.name] === undefined || values.value[f.name] === null || values.value[f.name] === '')
  .map(f => f.label))
const canSave = computed(() => !!form.value.name.trim() && !!shape.value && !missing.value.length)

async function save(quiet = false) {
  saving.value = true
  error.value = ''
  try {
    const name = form.value.name.trim()
    const view = await api.saveCredential(props.projectId, session.environment, name, form.value.description.trim() || null, form.value.shape, values.value)
    secretsSet.value = view.secretsSet
    saved.value = name
    // Secrets never come back: the fields hold what's saved without them.
    for (const f of shape.value?.fields ?? []) if (f.secret) delete values.value[f.name]
    emit('saved', name)
    if (!quiet)
      toast.add({ title: `${name} is saved.`, description: `In ${environmentName(session.environment)}'s vault.`, color: 'success', icon: 'check' })
    return true
  } catch (e) {
    error.value = errorText(e, 'The credential couldn\'t be saved.')
    return false
  } finally {
    saving.value = false
  }
}

async function saveAndTest() {
  result.value = null
  if (!await save(true)) return
  testing.value = true
  try {
    result.value = await api.testCredential(props.projectId, session.environment, form.value.name.trim())
  } catch (e) {
    result.value = { succeeded: false, message: errorText(e, 'The test couldn\'t run.') }
  } finally {
    testing.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" :title="saved ? `Edit ${saved}` : 'Add a credential'">
    <div class="vstack gap-3">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TSkeleton v-if="loading" :lines="4" />
      <template v-else>
        <TFormField label="Signs in to" description="The kind of credential: Gears' own, or an integration's.">
          <TSelect v-model="form.shape" :items="shapeItems" :disabled="!!saved" aria-label="Signs in to" />
        </TFormField>
        <p v-if="shape?.description" class="small text-secondary mb-0">{{ shape.description }}</p>
        <TFormField label="Name" description="What nodes and storages name it by. Letters, digits, dots, dashes, underscores and colons.">
          <TInput v-model="form.name" :disabled="!!saved" placeholder="Archive.S3" />
        </TFormField>
        <TFormField label="Description" description="What it's for. Promotion brings it to the next environment with the name.">
          <TInput v-model="form.description" placeholder="The archive bucket's access key" />
        </TFormField>
        <template v-if="shape">
          <template v-for="f in shape.fields" :key="f.name">
            <TSwitch v-if="f.type === 'boolean'" :model-value="!!values[f.name]" :label="f.label" :description="f.help ?? undefined"
              @update:model-value="v => values[f.name] = v" />
            <TFormField v-else :label="f.label" :required="f.required && !(f.secret && secretsSet.includes(f.name))"
              :description="f.secret && secretsSet.includes(f.name) ? 'Saved. Leave it empty to keep it.' : f.help ?? undefined">
              <TSelect v-if="f.type === 'choice'" :model-value="(values[f.name] as string | undefined) ?? ''" :items="fieldItems(f.options)" :aria-label="f.label"
                @update:model-value="v => values[f.name] = v" />
              <TInput v-else-if="f.type === 'number'" type="number" :model-value="(values[f.name] as string | undefined) ?? ''"
                @update:model-value="v => values[f.name] = v === '' ? undefined : Number(v)" />
              <TInput v-else :type="f.secret ? 'password' : 'text'" :model-value="(values[f.name] as string | undefined) ?? ''"
                :placeholder="f.secret && secretsSet.includes(f.name) ? 'Unchanged' : ''" autocomplete="off"
                @update:model-value="v => values[f.name] = v" />
            </TFormField>
          </template>
        </template>
        <TAlert v-if="result" :color="result.succeeded ? 'success' : 'warning'" :icon="result.succeeded ? 'circle-check' : 'alert-triangle'"
          :title="result.succeeded ? 'It signed in.' : 'It didn\'t sign in.'" :description="result.message" class="mb-0" />
      </template>
    </div>
    <template #footer="{ close }">
      <TButton color="neutral" variant="ghost" label="Cancel" @click="close" />
      <TButton v-if="shape?.testable" color="neutral" variant="soft" icon="plug-connected" label="Save and test" :loading="testing" :disabled="!canSave || saving"
        @click="saveAndTest" />
      <TButton icon="check" :label="saved ? 'Save' : 'Add'" :loading="saving && !testing" :disabled="!canSave"
        :title="missing.length ? `It needs ${missing.join(', ')}.` : undefined" @click="async () => { if (await save()) close() }" />
    </template>
  </TModal>
</template>
