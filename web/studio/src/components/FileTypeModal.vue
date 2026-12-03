<script setup lang="ts">
// A file's type (File-Storage-Plan S5 step 2): Unclassified, or one of the project's file types
// (models marked as file types in the Model Builder), with that type's fields filled in. The
// fields are the type's record for the file, kept in its table and keyed by the file's id. The File
// Explorer (S7) takes this over; Editors and up classify (decision 10).
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type PropertyModel, type RecordModel, type StoredFile } from '../api'
import { session } from '../session'
import { DATA_SOURCE_FILE, fileTypeLabel } from '../files'

const props = defineProps<{ projectId: string; file: StoredFile | null; types: RecordModel[]; canEdit: boolean }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ saved: [] }>()
const toast = useToast()

const UNCLASSIFIED = 'Unclassified'
const type = ref(UNCLASSIFIED)
const values = ref<Record<string, unknown>>({})
const loading = ref(false)
const saving = ref(false)
const error = ref('')

watch(open, async value => {
  if (!value || !props.file) return
  error.value = ''
  loading.value = true
  try {
    const current = await api.fileType(props.projectId, session.environment, props.file.id)
    type.value = current.type
    values.value = { ...(current.values ?? {}) }
  } catch (e) {
    error.value = errorText(e, 'Its type couldn\'t be read.')
  } finally {
    loading.value = false
  }
}, { immediate: true })

const model = computed(() => props.types.find(t => t.name === type.value) ?? null)
/** A data source's file: its type is the system's, and isn't changed here. */
const system = computed(() => type.value === DATA_SOURCE_FILE)
const items = computed(() => [
  { label: UNCLASSIFIED, value: UNCLASSIFIED, description: 'No type, and no fields' },
  ...props.types.map(t => ({ label: t.name, value: t.name, description: t.description ?? undefined, icon: 'file-description' })),
  ...(system.value ? [{ label: fileTypeLabel(type.value), value: type.value, description: "An external data source's file", icon: 'lock' }]
    : type.value !== UNCLASSIFIED && !model.value ? [{ label: type.value, value: type.value, description: 'Not a file type any more', icon: 'alert-triangle' }] : [])
])
/** The fields a form can fill in: the type's properties, but lists and files. */
const fields = computed(() => (model.value?.properties ?? []).filter(p => p.name && !p.array && !p.file))
const kindOf = (p: PropertyModel) => p.type === 'Bool' ? 'bool'
  : ['Int', 'Long', 'Decimal', 'Double'].includes(p.type) ? 'number'
    : p.type === 'Date' ? 'date' : p.type === 'DateTime' ? 'datetime' : p.type === 'Time' ? 'time' : 'text'
/** A date and time as the input shows it (local, to the minute), and back as the API takes it (UTC). */
const local = (value: unknown) => typeof value === 'string' && value ? value.slice(0, 16) : ''

async function save() {
  if (!props.file) return
  saving.value = true
  error.value = ''
  try {
    const picked = type.value === UNCLASSIFIED ? null : type.value
    const sent = picked ? Object.fromEntries(fields.value.map(f => [f.name, values.value[f.name] === '' ? null : values.value[f.name] ?? null])) : null
    const saved = await api.setFileType(props.projectId, session.environment, props.file.id, picked, sent)
    toast.add({ title: `${props.file.fileName} is ${saved.type === UNCLASSIFIED ? 'Unclassified' : `a ${saved.type}`}.`, color: 'success', icon: 'check' })
    emit('saved')
    open.value = false
  } catch (e) {
    error.value = errorText(e, 'Its type couldn\'t be saved.')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" :title="file ? `Type of ${file.fileName}` : 'File type'">
    <div class="vstack gap-3">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <TAlert v-if="!types.length" color="info" icon="info-circle" class="mb-0" title="The project has no file types yet."
        description="A file type is a model whose records describe files, such as a Contract with its Counterparty: switch on File type for a model in the Model Builder." />
      <TFormField label="File type" description="What the file is. Its fields are kept in the type's table, one record per file.">
        <TSelect v-model="type" :items="items" :disabled="!canEdit || loading || system" aria-label="File type" />
      </TFormField>
      <p v-if="system" class="small text-secondary mb-0">An external data source reads this file: Gears keeps its type, in the Data Sources category.</p>
      <template v-if="model">
        <p v-if="!fields.length" class="small text-secondary mb-0">{{ model.name }} has no fields to fill in.</p>
        <TFormField v-for="f in fields" :key="f.name" :label="f.name" :description="f.form?.help ?? undefined">
          <TSwitch v-if="kindOf(f) === 'bool'" :model-value="!!values[f.name]" :disabled="!canEdit" @update:model-value="v => values[f.name] = v" />
          <TInputNumber v-else-if="kindOf(f) === 'number'" :model-value="typeof values[f.name] === 'number' ? values[f.name] as number : null" :disabled="!canEdit"
            @update:model-value="v => values[f.name] = v ?? null" />
          <TInput v-else-if="kindOf(f) === 'date'" type="date" :model-value="typeof values[f.name] === 'string' ? (values[f.name] as string).slice(0, 10) : ''" :disabled="!canEdit"
            @update:model-value="v => values[f.name] = v || null" />
          <TInput v-else-if="kindOf(f) === 'datetime'" type="datetime-local" :model-value="local(values[f.name])" :disabled="!canEdit"
            @update:model-value="v => values[f.name] = v ? new Date(String(v)).toISOString() : null" />
          <TInput v-else-if="kindOf(f) === 'time'" type="time" :model-value="typeof values[f.name] === 'string' ? values[f.name] as string : ''" :disabled="!canEdit"
            @update:model-value="v => values[f.name] = v || null" />
          <TInput v-else :model-value="values[f.name] == null ? '' : String(values[f.name])" :disabled="!canEdit"
            @update:model-value="v => values[f.name] = v" />
        </TFormField>
      </template>
    </div>
    <template #footer="{ close }">
      <TButton color="neutral" variant="ghost" :label="canEdit ? 'Cancel' : 'Close'" @click="close" />
      <TButton v-if="canEdit && !system" icon="check" label="Save" :loading="saving" :disabled="loading" @click="save" />
    </template>
  </TModal>
</template>
