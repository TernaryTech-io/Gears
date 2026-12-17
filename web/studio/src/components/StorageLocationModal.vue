<script setup lang="ts">
// Where a storage is in the environment selected in the top bar: its kind's settings (a folder;
// a bucket and a prefix), kept as one Vault secret (Storage.{name}), so Testing can point at a test
// share and Production at the real one. A bucket and the like are picked from the outside system
// with the storage's credential. Test opens it and lists its top; Create makes a managed one's
// folder or bucket.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type CredentialTestResult, type NodeSettingField, type StorageView } from '../api'
import OptionPicker from './pipelines/OptionPicker.vue'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; storage: StorageView | null }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ saved: [] }>()
const toast = useToast()

const values = ref<Record<string, unknown>>({})
const set = ref(false)
const loading = ref(false)
const saving = ref(false)
const working = ref<'test' | 'create' | null>(null)
const error = ref('')
const result = ref<CredentialTestResult | null>(null)

const name = computed(() => props.storage?.storage.name ?? '')
const kind = computed(() => props.storage?.kind ?? null)
const fields = computed(() => kind.value?.settings ?? [])
const canCreate = computed(() => !!props.storage?.storage.managed && !!kind.value?.creatable)
// What an options source reads: the storage's credential, and the location so far.
const pickSettings = computed(() => ({ ...values.value, credential: props.storage?.storage.credential ?? null }))

watch(open, async value => {
  if (!value || !props.storage) return
  loading.value = true
  error.value = ''
  result.value = null
  try {
    const location = await api.storageLocation(props.projectId, session.environment, name.value)
    values.value = { ...location.settings }
    set.value = location.set
  } catch (e) {
    error.value = errorText(e, 'The location couldn\'t be read.')
  } finally {
    loading.value = false
  }
}, { immediate: true })

/**
 * Whether a setting shows: always, or while the setting it depends on shows and has one of its
 * values (any set value when it names none). A OneDrive's form has no Site; a SharePoint one no User.
 */
function shows(f: NodeSettingField, depth = 0): boolean {
  if (!f.when) return true
  const other = fields.value.find(x => x.name.toLowerCase() === f.when!.setting.toLowerCase())
  if (other && depth < 5 && !shows(other, depth + 1)) return false
  const value = String(values.value[other?.name ?? f.when.setting] ?? other?.default ?? '')
  return f.when.values.length ? f.when.values.some(v => v.toLowerCase() === value.toLowerCase()) : !!value && value.toLowerCase() !== 'none'
}
const shown = computed(() => fields.value.filter(f => shows(f)))
const missing = computed(() => shown.value
  .filter(f => f.required && (values.value[f.name] === undefined || values.value[f.name] === null || String(values.value[f.name]).trim() === ''))
  .map(f => f.label))
// Choices come camelCase (oneDrive, sharePoint): shown with a capital, as their names are written.
function choiceItems(options: string[] | null | undefined) {
  return (options ?? []).map(o => ({ label: o.charAt(0).toUpperCase() + o.slice(1), value: o }))
}

async function save(quiet = false) {
  saving.value = true
  error.value = ''
  try {
    const location = await api.saveStorageLocation(props.projectId, session.environment, name.value, values.value)
    values.value = { ...location.settings }
    set.value = true
    emit('saved')
    if (!quiet)
      toast.add({ title: `${name.value}'s location is saved.`, description: `In ${environmentName(session.environment)}'s vault.`, color: 'success', icon: 'check' })
    return true
  } catch (e) {
    error.value = errorText(e, 'The location couldn\'t be saved.')
    return false
  } finally {
    saving.value = false
  }
}

async function run(what: 'test' | 'create') {
  result.value = null
  if (!await save(true)) return
  working.value = what
  try {
    if (what === 'test')
      result.value = await api.testStorage(props.projectId, session.environment, name.value)
    else {
      const made = await api.createStorage(props.projectId, session.environment, name.value)
      result.value = { succeeded: true, message: made.message }
    }
  } catch (e) {
    result.value = { succeeded: false, message: errorText(e, what === 'test' ? 'The test couldn\'t run.' : 'It couldn\'t be made.') }
  } finally {
    working.value = null
  }
}
</script>

<template>
  <TModal v-model:open="open" :title="`Where ${name} is in ${environmentName(session.environment)}`">
    <div class="vstack gap-3">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TSkeleton v-if="loading" :lines="3" />
      <TAlert v-else-if="!kind" color="warning" icon="alert-triangle" class="mb-0"
        :title="`${environmentName(session.environment)} doesn't know ${storage?.storage.kind} storages.`"
        description="Is its connector added and built? Its location's form comes from it." />
      <template v-else>
        <p class="small text-secondary mb-0">
          {{ kind.name }}. Kept in {{ environmentName(session.environment) }}'s vault as <code>Storage.{{ name }}</code>; each environment has its own.
          <template v-if="storage?.storage.credential"> It signs in with <code>{{ storage.storage.credential }}</code>.</template>
        </p>
        <template v-for="f in shown" :key="f.name">
          <TSwitch v-if="f.type === 'boolean'" :model-value="!!values[f.name]" :label="f.label" :description="f.description ?? undefined"
            @update:model-value="v => values[f.name] = v" />
          <TFormField v-else :label="f.label" :required="f.required" :description="f.description ?? undefined">
            <OptionPicker v-if="f.picks === 'option' && f.source" :project-id="projectId" :environment="session.environment" :source="f.source"
              :settings="pickSettings" :label="f.label" :model-value="(values[f.name] as string | undefined) ?? ''"
              @update:model-value="v => values[f.name] = v" />
            <TSelect v-else-if="f.type === 'choice'" :model-value="(values[f.name] as string | undefined) ?? ''" :items="choiceItems(f.options)" :aria-label="f.label"
              @update:model-value="v => values[f.name] = v" />
            <TInput v-else-if="f.type === 'number'" type="number" :model-value="String(values[f.name] ?? '')"
              @update:model-value="v => values[f.name] = v === '' ? undefined : Number(v)" />
            <TInput v-else :model-value="(values[f.name] as string | undefined) ?? ''" :aria-label="f.label" @update:model-value="v => values[f.name] = v" />
          </TFormField>
        </template>
        <TAlert v-if="result" :color="result.succeeded ? 'success' : 'warning'" :icon="result.succeeded ? 'circle-check' : 'alert-triangle'"
          :title="result.succeeded ? 'It worked.' : 'It didn\'t work.'" :description="result.message" class="mb-0" />
      </template>
    </div>
    <template #footer="{ close }">
      <TButton color="neutral" variant="ghost" label="Cancel" @click="close" />
      <TButton v-if="canCreate" color="neutral" variant="soft" icon="folder-plus" label="Save and create" :loading="working === 'create'"
        :disabled="!kind || missing.length > 0 || saving" title="Make its folder or bucket, when it isn't there" @click="run('create')" />
      <TButton color="neutral" variant="soft" icon="plug-connected" label="Save and test" :loading="working === 'test'"
        :disabled="!kind || missing.length > 0 || saving" @click="run('test')" />
      <TButton icon="check" :label="set ? 'Save' : 'Set'" :loading="saving && !working" :disabled="!kind || missing.length > 0"
        :title="missing.length ? `It needs ${missing.join(', ')}.` : undefined" @click="async () => { if (await save()) close() }" />
    </template>
  </TModal>
</template>
