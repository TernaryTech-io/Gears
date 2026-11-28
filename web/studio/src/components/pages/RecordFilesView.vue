<script setup lang="ts">
// The Record files component (File-Storage-Plan S5 step 4): a record's files, by its File
// properties and linked to it without one. People open them, add files (uploaded to the
// component's storage and linked to the record, as Link as says) and unlink the plain links; a
// File property's own file comes off by changing the property, so it isn't unlinked here. On the
// Page Builder's canvas it shows what the list looks like, with nothing to add or unlink. Its
// Classify setting (File-Storage-Plan S6b step 5) gives what's added a file type: Fixed's, or the
// one the person picks when it's Ask, one answer for the files added together.
import { computed, ref, watch } from 'vue'
import { api, errorText, type AddableFileType, type EnvironmentSlug, type FileAnswer, type JsonValue, type LinkedFile } from '../../api'
import { answerFor, classifyOf, fileSize, fileType } from '../../files'
import { viewLinks } from '../../fileViewer'
import FileClassifyDialog from './FileClassifyDialog.vue'

const props = defineProps<{ preview: boolean; prop: (key: string) => JsonValue | undefined; projectId: string; environment: EnvironmentSlug }>()
const emit = defineEmits<{ add: []; unlink: []; state: [state: { files: unknown[]; count: number }] }>()

const text = (key: string) => String(props.prop(key) ?? '').trim()
const model = computed(() => text('model'))
const record = computed(() => text('record'))
const linkAs = computed(() => text('linkAs') || null)
const canAdd = computed(() => props.prop('canAdd') !== false && !props.preview)
const canUnlink = computed(() => props.prop('canUnlink') !== false && !props.preview)

const files = ref<LinkedFile[]>([])
// A file opens in the viewer, beside the record's others.
function view(id: string) {
  const seen = new Set<string>()
  const each = files.value.filter(f => !seen.has(f.file.id) && seen.add(f.file.id))
  viewLinks(each.map(f => ({ id: f.file.id, name: f.file.fileName, href: api.fileContentUrl(props.projectId, props.environment, f.file.id), size: f.file.size, type: f.file.mimeType })), id)
}
const loading = ref(false)
const busy = ref<string | null>(null)
const error = ref('')
const input = ref<HTMLInputElement | null>(null)

const sample: LinkedFile[] = [
  { file: { id: 'a', fileName: 'Site plan.pdf', mimeType: 'application/pdf', size: 1_240_000, status: 'Attached', uploadedAt: null, uploadedBy: null, deletedAt: null, deletedBy: null, tags: [], dataSource: null, system: {} }, property: null, linkedAt: null, linkedBy: null },
  { file: { id: 'b', fileName: 'Contract.docx', mimeType: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document', size: 84_000, status: 'Attached', uploadedAt: null, uploadedBy: null, deletedAt: null, deletedBy: null, tags: [], dataSource: null, system: {} }, property: 'Contract', linkedAt: null, linkedBy: null }
]

async function refresh() {
  error.value = ''
  if (props.preview) {
    files.value = model.value ? sample : []
    return
  }
  if (!model.value || !record.value) {
    files.value = []
    return
  }
  loading.value = true
  try {
    const all = await api.recordFiles(props.projectId, props.environment, model.value, record.value)
    files.value = linkAs.value ? all.filter(f => f.property?.toLowerCase() === linkAs.value!.toLowerCase()) : all
  } catch (e) {
    error.value = errorText(e, 'The files couldn\'t be read.')
    files.value = []
  } finally {
    loading.value = false
  }
}
watch([model, record, linkAs], () => void refresh(), { immediate: true })
watch(files, list => emit('state', {
  files: list.map(f => ({ id: f.file.id, name: f.file.fileName, size: f.file.size, type: f.file.mimeType, linkedAs: f.property })),
  count: list.length
}), { immediate: true })

/** A plain link (none, or this component's Link as) can come off here; a File property's file comes off by changing it. */
const unlinkable = (f: LinkedFile) => canUnlink.value && (f.property === null || f.property.toLowerCase() === linkAs.value?.toLowerCase())

// Ask: the dialog, and the answer the files added wait on.
const asking = ref(false)
const askTypes = ref<AddableFileType[]>([])
const askCount = ref(0)
let answered: ((answer: FileAnswer | null) => void) | null = null
function answer(given: FileAnswer | null) {
  answered?.(given)
  answered = null
}

async function add(event: Event) {
  const chosen = [...((event.target as HTMLInputElement).files ?? [])]
  if (input.value) input.value.value = ''
  if (!chosen.length || !model.value || !record.value) return
  error.value = ''
  let given: FileAnswer | null | undefined
  try {
    given = await answerFor(classifyOf(props.prop), () => api.addableFileTypes(props.projectId, props.environment), types => {
      askTypes.value = types
      askCount.value = chosen.length
      asking.value = true
      return new Promise(resolve => { answered = resolve })
    })
  } catch (e) {
    error.value = errorText(e, 'The files couldn\'t be classified.')
    return
  }
  if (given === undefined) return
  busy.value = 'add'
  try {
    for (const file of chosen) {
      const stored = await api.uploadFile(props.projectId, props.environment, file, [], text('storage') || null, undefined, given)
      await api.linkFile(props.projectId, props.environment, stored.id, model.value, record.value, linkAs.value)
    }
    await refresh()
    emit('add')
  } catch (e) {
    error.value = errorText(e, 'The file couldn\'t be added.')
  } finally {
    busy.value = null
  }
}

async function unlink(f: LinkedFile) {
  busy.value = f.file.id
  error.value = ''
  try {
    await api.unlinkFile(props.projectId, props.environment, f.file.id, model.value, record.value, f.property)
    await refresh()
    emit('unlink')
  } catch (e) {
    error.value = errorText(e, `${f.file.fileName} couldn't be unlinked.`)
  } finally {
    busy.value = null
  }
}

defineExpose({ refresh })
</script>

<template>
  <div class="page-record-files">
    <div class="d-flex align-items-center gap-2 mb-2">
      <span class="fw-medium">{{ text('title') || 'Files' }}</span>
      <span class="small text-secondary">{{ files.length }}</span>
      <template v-if="canAdd && model && record">
        <input ref="input" type="file" multiple class="d-none" @change="add" />
        <TButton class="ms-auto" size="sm" variant="outline" icon="upload" label="Add" :loading="busy === 'add'" @click="input?.click()" />
      </template>
    </div>
    <TAlert v-if="error" color="error" :title="error" class="mb-2" />
    <p v-if="!model" class="small text-secondary mb-0">Set the component's Model and Record.</p>
    <p v-else-if="!files.length && !loading" class="small text-secondary mb-0">{{ record || preview ? 'No files yet.' : 'No record.' }}</p>
    <ul v-else class="list-unstyled mb-0">
      <li v-for="f in files" :key="`${f.file.id}-${f.property ?? ''}`" class="d-flex align-items-center gap-2 py-1 border-bottom">
        <TIcon name="file" class="text-secondary" />
        <div class="flex-grow-1 text-break">
          <a v-if="!preview" :href="api.fileContentUrl(projectId, environment, f.file.id)" @click.prevent="view(f.file.id)">{{ f.file.fileName }}</a>
          <span v-else>{{ f.file.fileName }}</span>
          <div class="small text-secondary">{{ fileType(f.file.mimeType) }} · {{ fileSize(f.file.size) }}<template v-if="f.property"> · {{ f.property }}</template></div>
        </div>
        <TButton v-if="unlinkable(f)" size="sm" variant="ghost" color="neutral" icon="unlink" square :loading="busy === f.file.id"
          :aria-label="`Unlink ${f.file.fileName}`" title="Unlink: the file stays in File Storage" @click="unlink(f)" />
      </li>
    </ul>
    <FileClassifyDialog v-model:open="asking" :types="askTypes" :files="askCount" @answer="answer" />
  </div>
</template>

<style scoped>
.page-record-files { height: 100%; overflow: auto; }
</style>
