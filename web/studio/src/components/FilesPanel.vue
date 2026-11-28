<script setup lang="ts">
// Files: the Project Database file store of the environment selected in the top bar, read by the
// Gears server straight from the store. Upload (with tags), download, tag, and delete: a deleted
// file is hidden and kept until it's purged. Until the Recycle Bin exists, the Deleted tab is
// where deleted files are restored or purged. Editors and up upload, tag, delete and restore;
// Builders and up purge.
import { computed, ref, watch } from 'vue'
import { useToast, type TabItem, type TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, hasFileStatus, type RecordModel, type StoredFile } from '../api'
import FileTypeModal from './FileTypeModal.vue'
import { fileSize, fileType, fileTypeLabel } from '../files'
import { viewLinks } from '../fileViewer'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; canEdit: boolean; canPurge: boolean }>()
const toast = useToast()

const files = ref<StoredFile[]>([])
/** The project's file types (models marked as file types), for classifying. */
const fileTypes = ref<RecordModel[]>([])
const deleted = ref<StoredFile[]>([])
const tags = ref<string[]>([])
const error = ref('')
const unavailable = ref('')
const loading = ref(false)
const busy = ref<string | null>(null)
const pageSize = 25
const page = ref(1)

async function load() {
  loading.value = true
  error.value = ''
  unavailable.value = ''
  try {
    const totals = await api.fileTotals(props.projectId, session.environment)
    if (!totals.available) {
      unavailable.value = totals.message ?? ''
      files.value = deleted.value = tags.value = []
      return
    }
    let model: Awaited<ReturnType<typeof api.model>> | null
    ;[files.value, deleted.value, tags.value, model] = await Promise.all([
      api.files(props.projectId, session.environment),
      api.files(props.projectId, session.environment, true),
      api.fileTags(props.projectId, session.environment),
      api.model(props.projectId).catch(() => null)
    ])
    fileTypes.value = (model?.document.models ?? []).filter(m => m.fileType && m.name).sort((a, b) => a.name.localeCompare(b.name))
  } catch (e) {
    error.value = errorText(e, 'The files couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => session.environment, () => {
  page.value = 1
  load()
}, { immediate: true })

// ---- File types (S5): Unclassified, or a file type with its fields ----
const typeOpen = ref(false)
const typing = ref<StoredFile | null>(null)
function classify(file: StoredFile) {
  typing.value = file
  typeOpen.value = true
}

// ---- Upload ----
const chosen = ref<File[]>([])
const uploadTags = ref<string[]>([])
const uploading = ref(false)
async function upload() {
  if (!chosen.value.length) return
  uploading.value = true
  error.value = ''
  let done = 0
  try {
    for (const file of chosen.value) {
      await api.uploadFile(props.projectId, session.environment, file, uploadTags.value)
      done++
    }
    toast.add({ title: done === 1 ? `${chosen.value[0].name} is uploaded.` : `${done} files are uploaded.`,
      description: `They're in ${environmentName(session.environment)}'s file store.`, color: 'success', icon: 'check' })
    chosen.value = []
    uploadTags.value = []
  } catch (e) {
    error.value = errorText(e, 'The files couldn\'t all be uploaded.')
  } finally {
    uploading.value = false
    await load()
  }
}

// ---- Which files: tabs, a search, and a tag ----
type Tab = 'all' | 'sources' | 'orphaned' | 'missing' | 'deleted'
const tab = ref<Tab>('all')
const search = ref('')
const tagFilter = ref<string | undefined>(undefined)
const tabs = computed<TabItem[]>(() => [
  { value: 'all', label: 'All files', badge: files.value.length },
  { value: 'sources', label: 'Data source files', badge: files.value.filter(f => f.dataSource).length },
  { value: 'orphaned', label: 'Orphaned', badge: files.value.filter(f => hasFileStatus(f, 'Orphaned')).length },
  { value: 'missing', label: 'Missing', badge: files.value.filter(f => hasFileStatus(f, 'Missing')).length },
  { value: 'deleted', label: 'Deleted', badge: deleted.value.length }
])
const tagItems = computed(() => [{ value: undefined, label: 'Any tag' }, ...tags.value.map(t => ({ value: t, label: t }))])
const shown = computed(() => {
  const list = tab.value === 'deleted' ? deleted.value
    : tab.value === 'sources' ? files.value.filter(f => f.dataSource)
      : tab.value === 'orphaned' ? files.value.filter(f => hasFileStatus(f, 'Orphaned'))
        : tab.value === 'missing' ? files.value.filter(f => hasFileStatus(f, 'Missing'))
        : files.value
  const text = search.value.trim().toLowerCase()
  return list.filter(f =>
    (!tagFilter.value || f.tags.some(t => t.toLowerCase() === tagFilter.value!.toLowerCase()))
    && (!text || f.fileName.toLowerCase().includes(text) || f.tags.some(t => t.toLowerCase().includes(text)) || (f.dataSource ?? '').toLowerCase().includes(text)))
})
watch([tab, search, tagFilter], () => (page.value = 1))

const pageRows = computed(() => shown.value.slice((page.value - 1) * pageSize, page.value * pageSize))

const columns = computed<TableColumn<StoredFile>[]>(() => [
  { key: 'fileName', label: 'File' },
  { key: 'size', label: 'Size', align: 'end' },
  { key: 'tags', label: 'Tags' },
  tab.value === 'deleted'
    ? { key: 'deletedAt', label: 'Deleted' }
    : { key: 'uploadedAt', label: 'Uploaded' },
  { key: 'actions', label: '', align: 'end' }
])

// ---- Tags ----
const editing = ref<StoredFile | null>(null)
const editingTags = ref<string[]>([])
const tagsOpen = ref(false)
function editTags(file: StoredFile) {
  editing.value = file
  editingTags.value = [...file.tags]
  tagsOpen.value = true
}
async function saveTags() {
  if (!editing.value) return
  const file = editing.value
  await act(file, () => api.setFileTags(props.projectId, session.environment, file.id, editingTags.value), `${file.fileName}'s tags couldn't be saved.`)
  tagsOpen.value = false
}

// ---- Delete, restore, purge ----
async function act(file: StoredFile, action: () => Promise<unknown>, failed: string) {
  busy.value = file.id
  error.value = ''
  try {
    await action()
    await load()
  } catch (e) {
    error.value = errorText(e, failed)
  } finally {
    busy.value = null
  }
}
function remove(file: StoredFile) {
  const note = file.dataSource ? ` It's ${file.dataSource}'s file, which can't be loaded until a file is uploaded again or this one is restored.` : ''
  if (!confirm(`Delete ${file.fileName}? It's hidden, and kept until it's purged.${note}`)) return
  act(file, () => api.deleteFile(props.projectId, session.environment, file.id), `${file.fileName} couldn't be deleted.`)
}
const restore = (file: StoredFile) =>
  act(file, () => api.restoreFile(props.projectId, session.environment, file.id), `${file.fileName} couldn't be restored.`)
function purge(file: StoredFile) {
  if (!confirm(`Purge ${file.fileName}? Its content is removed for good; this can't be undone.`)) return
  act(file, () => api.purgeFile(props.projectId, session.environment, file.id), `${file.fileName} couldn't be purged.`)
}
const download = (file: StoredFile) => api.fileContentUrl(props.projectId, session.environment, file.id)
// A file opens in the viewer, beside the others on the page.
function view(file: StoredFile) {
  viewLinks(pageRows.value.map(f => ({ id: f.id, name: f.fileName, href: download(f), size: f.size, type: f.mimeType })), file.id)
}
</script>

<template>
  <div class="vstack gap-3">
    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0" @close="error = ''" />

    <TCard v-if="unavailable" class="mb-0">
      <TEmpty icon="database-off" :title="`${environmentName(session.environment)} has no file store yet`" :description="unavailable" />
    </TCard>

    <template v-else>
      <TCard v-if="canEdit" title="Upload" :subtitle="`To ${environmentName(session.environment)}'s file store`" class="mb-0">
        <div class="row g-3 align-items-end">
          <div class="col-lg-7">
            <TFileUpload v-model="chosen" multiple label="Drop files here, or click to choose" description="Up to 100 MB each" icon="upload" />
          </div>
          <div class="col-lg-5 vstack gap-2">
            <TFormField label="Tags" description="Given to every file in this upload. Press Enter after each.">
              <TInputTags v-model="uploadTags" placeholder="Invoice, 2026…" />
            </TFormField>
            <div>
              <TButton icon="upload" :label="chosen.length > 1 ? `Upload ${chosen.length} files` : 'Upload'" :loading="uploading"
                :disabled="!chosen.length" @click="upload" />
            </div>
          </div>
        </div>
      </TCard>

      <TCard flush class="mb-0">
        <template #header>
          <div class="d-flex flex-wrap align-items-center gap-2 w-100 p-3 pb-0">
            <TTabs v-model="tab" :items="tabs" />
          </div>
        </template>
        <div class="d-flex flex-wrap gap-2 p-3">
          <TInput v-model="search" icon="search" placeholder="Search names, tags and data sources" style="max-width: 22rem" />
          <TSelect v-if="tags.length" v-model="tagFilter" :items="tagItems" style="max-width: 14rem" />
          <span class="ms-auto small text-secondary align-self-center">
            {{ shown.length.toLocaleString() }} {{ shown.length === 1 ? 'file' : 'files' }} · {{ fileSize(shown.reduce((n, f) => n + f.size, 0)) }}
          </span>
        </div>
        <TAlert v-if="tab === 'deleted'" color="info" icon="trash" class="mx-3 mb-3" title="Deleted files are hidden everywhere else, and kept until they're purged."
          description="Restore puts a file back as it was. Purging removes it for good." />
        <TAlert v-if="tab === 'orphaned'" color="info" icon="link-off" class="mx-3 mb-3" title="Files that were attached to records and no longer are."
          description="Files are attached to records once models have File properties; until then this list stays empty." />
        <TAlert v-if="tab === 'missing'" color="warning" icon="file-alert" class="mx-3 mb-3" title="Files a scan found gone from their storage."
          description="They keep their details and links. A file that comes back is no longer Missing after the next scan; one that's gone for good can be deleted." />
        <div class="table-responsive">
          <TTable :rows="pageRows" :columns="columns" row-key="id" :loading="loading" class="mb-0"
            :empty="search || tagFilter ? 'No files match.' : tab === 'deleted' ? 'Nothing is deleted.' : 'No files here yet.'">
            <template #fileName-cell="{ row }">
              <a v-if="tab !== 'deleted'" :href="download(row)" class="fw-medium text-break d-block" @click.prevent="view(row)">{{ row.fileName }}</a>
              <div v-else class="fw-medium text-break">{{ row.fileName }}</div>
              <div class="small text-secondary">
                {{ fileType(row.mimeType) }}
                <template v-if="row.storage"> · <TIcon name="server-2" /> in {{ row.storage }}</template>
                <template v-if="row.dataSource"> · <TIcon name="plug-connected" /> {{ row.dataSource }}'s file</template>
                <template v-if="hasFileStatus(row, 'Attached')"> · attached</template>
                <template v-if="row.fileType"> · <TIcon name="file-description" /> {{ fileTypeLabel(row.fileType) }}</template>
                <span v-if="hasFileStatus(row, 'Missing')" class="text-warning"> · <TIcon name="file-alert" /> missing</span>
              </div>
            </template>
            <template #size-cell="{ row }"><span class="text-nowrap">{{ fileSize(row.size) }}</span></template>
            <template #tags-cell="{ row }">
              <div class="d-flex flex-wrap align-items-center gap-1">
                <TBadge v-for="t in row.tags" :key="t" color="neutral" :label="t" />
                <TButton v-if="canEdit && tab !== 'deleted'" size="sm" variant="ghost" color="neutral" icon="tag" square
                  :aria-label="`Edit ${row.fileName}'s tags`" :title="row.tags.length ? 'Edit tags' : 'Add tags'" @click="editTags(row)" />
              </div>
            </template>
            <template #uploadedAt-cell="{ row }">
              <div class="small text-nowrap">{{ row.uploadedAt ? formatDate(row.uploadedAt) : '—' }}</div>
              <div v-if="row.uploadedBy" class="small text-secondary">{{ row.uploadedBy }}</div>
            </template>
            <template #deletedAt-cell="{ row }">
              <div class="small text-nowrap">{{ row.deletedAt ? formatDate(row.deletedAt) : '—' }}</div>
              <div v-if="row.deletedBy" class="small text-secondary">{{ row.deletedBy }}</div>
            </template>
            <template #actions-cell="{ row }">
              <div class="d-flex justify-content-end gap-1">
                <TButton v-if="tab !== 'deleted'" size="sm" variant="ghost" color="neutral" icon="file-description" square :aria-label="`Type of ${row.fileName}`"
                  :title="`${fileTypeLabel(row.fileType)}: ${canEdit ? 'set its type and fields' : 'its type and fields'}`" @click="classify(row)" />
                <TButton size="sm" variant="ghost" color="neutral" icon="download" square :href="download(row)" :aria-label="`Download ${row.fileName}`" title="Download" />
                <template v-if="tab === 'deleted'">
                  <TButton v-if="canEdit" size="sm" variant="outline" icon="restore" label="Restore" :loading="busy === row.id" @click="restore(row)" />
                  <TButton v-if="canPurge" size="sm" variant="ghost" color="error" icon="trash-x" label="Purge" :disabled="busy === row.id" @click="purge(row)" />
                </template>
                <TButton v-else-if="canEdit" size="sm" variant="ghost" color="error" icon="trash" square :loading="busy === row.id"
                  :aria-label="`Delete ${row.fileName}`" title="Delete" @click="remove(row)" />
              </div>
            </template>
          </TTable>
        </div>
        <div v-if="shown.length > pageSize" class="d-flex justify-content-end p-3">
          <TPagination v-model:page="page" :total="shown.length" :items-per-page="pageSize" size="sm" />
        </div>
      </TCard>
    </template>

    <FileTypeModal v-model:open="typeOpen" :project-id="projectId" :file="typing" :types="fileTypes" :can-edit="canEdit" @saved="load" />
    <TModal v-model:open="tagsOpen" :title="editing ? `${editing.fileName}'s tags` : 'Tags'" size="sm">
      <TFormField label="Tags" description="Press Enter after each. Tags are for finding and grouping files.">
        <TInputTags v-model="editingTags" placeholder="Add a tag" />
      </TFormField>
      <div v-if="tags.length" class="d-flex flex-wrap gap-1 mt-2">
        <span class="small text-secondary me-1">Used:</span>
        <TButton v-for="t in tags.filter(t => !editingTags.some(e => e.toLowerCase() === t.toLowerCase()))" :key="t" size="sm" variant="soft" color="neutral"
          :label="t" @click="editingTags = [...editingTags, t]" />
      </div>
      <template #footer="{ close }">
        <TButton color="neutral" variant="ghost" label="Cancel" @click="close" />
        <TButton icon="check" label="Save tags" :loading="!!busy" @click="saveTags" />
      </template>
    </TModal>
  </div>
</template>
