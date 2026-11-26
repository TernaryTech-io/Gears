<script setup lang="ts">
// The File Explorer's info panel (File-Storage-Plan S7 step 5): for one file, its Details (size,
// kind, drive and path, status, who added it), Metadata (its file type and fields, set with the
// file type dialog), Tags, Linked records (and Link to record…) and History; for a folder, its
// Details and History; for several, how many. `tab` lets the explorer's menu open a tab.
import { computed, ref, watch } from 'vue'
import type { ExplorerItem } from '@ternarytech-io/gears-ui'
import {
  api, errorText, formatDate, type EnvironmentSlug, type ExplorerDetailsView, type ExplorerEventView, type FileClassification, type RecordModel, type StoredFile
} from '../api'
import { fileSize, fileTypeLabel } from '../files'
import FileTypeModal from './FileTypeModal.vue'

const props = defineProps<{ projectId: string; environment: EnvironmentSlug; items: ExplorerItem[]; types: RecordModel[]; models: string[]; canEdit: boolean }>()
const tab = defineModel<'details' | 'metadata' | 'tags' | 'links' | 'history'>('tab', { default: 'details' })
const emit = defineEmits<{ changed: [] }>()

const item = computed(() => props.items.length === 1 ? props.items[0]! : null)
const details = ref<ExplorerDetailsView | null>(null)
const history = ref<ExplorerEventView[]>([])
const classification = ref<FileClassification | null>(null)
const loading = ref(false)
const error = ref('')

async function load() {
  details.value = null
  history.value = []
  classification.value = null
  error.value = ''
  if (!item.value) return
  loading.value = true
  try {
    const id = item.value.id
    const [d, h, c] = await Promise.all([
      api.explorerDetails(props.projectId, props.environment, id),
      api.explorerHistory(props.projectId, props.environment, id),
      item.value.folder ? Promise.resolve(null) : api.fileType(props.projectId, props.environment, id).catch(() => null)
    ])
    if (item.value?.id !== id) return
    details.value = d
    history.value = h
    classification.value = c
    tags.value = [...d.tags]
  } catch (e) {
    error.value = errorText(e, 'Its details couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => [item.value?.id, props.environment], load, { immediate: true })
watch(item, i => { if (i?.folder && !['details', 'history'].includes(tab.value)) tab.value = 'details' })

const tabs = computed(() => item.value?.folder
  ? [{ value: 'details', label: 'Details' }, { value: 'history', label: 'History' }]
  : [{ value: 'details', label: 'Details' }, { value: 'metadata', label: 'Metadata' }, { value: 'tags', label: 'Tags' }, { value: 'links', label: 'Linked' }, { value: 'history', label: 'History' }])

// ---- Metadata: the file type dialog ----
const typeOpen = ref(false)
const asStored = computed(() => item.value ? ({ id: item.value.id, fileName: item.value.name } as StoredFile) : null)
const fields = computed(() => Object.entries(classification.value?.values ?? {}).filter(([, v]) => v !== null && v !== ''))

// ---- Tags ----
const tags = ref<string[]>([])
const tagsDirty = computed(() => JSON.stringify(tags.value) !== JSON.stringify(details.value?.tags ?? []))
const saving = ref(false)
async function saveTags() {
  if (!item.value) return
  saving.value = true
  error.value = ''
  try {
    await api.setFileTags(props.projectId, props.environment, item.value.id, tags.value)
    await load()
    emit('changed')
  } catch (e) {
    error.value = errorText(e, 'The tags couldn\'t be saved.')
  } finally {
    saving.value = false
  }
}

// ---- Linked records ----
const linkModel = ref<string | undefined>()
const linkRecord = ref('')
const linkAs = ref('')
async function link() {
  if (!item.value || !linkModel.value || !linkRecord.value.trim()) return
  error.value = ''
  try {
    await api.linkFile(props.projectId, props.environment, item.value.id, linkModel.value, linkRecord.value.trim(), linkAs.value.trim() || null)
    linkRecord.value = ''
    linkAs.value = ''
    await load()
  } catch (e) {
    error.value = errorText(e, 'The link couldn\'t be made.')
  }
}
async function unlink(model: string, record: string, property: string | null) {
  if (!item.value) return
  error.value = ''
  try {
    await api.unlinkFile(props.projectId, props.environment, item.value.id, model, record, property)
    await load()
  } catch (e) {
    error.value = errorText(e, 'The link couldn\'t be taken off.')
  }
}

const sourceMetadata = computed(() => Object.entries(details.value?.metadata ?? {}).filter(([k]) => !k.startsWith('gears.')).sort(([a], [b]) => a.localeCompare(b)))
</script>

<template>
  <div class="explorer-info small">
    <div v-if="!items.length" class="p-3 text-secondary">Choose a file or folder to see its details.</div>
    <div v-else-if="!item" class="p-3">
      <div class="fw-medium">{{ items.length }} chosen</div>
      <div class="text-secondary">{{ fileSize(items.reduce((sum, i) => sum + (i.size ?? 0), 0)) }} in files</div>
    </div>
    <template v-else>
      <div class="p-3 pb-2">
        <div class="fw-medium text-break">{{ item.name }}</div>
        <div class="text-secondary">{{ item.folder ? 'Folder' : item.kind }}</div>
      </div>
      <TTabs v-model="tab" :items="tabs" class="px-2" />
      <TAlert v-if="error" color="error" :title="error" class="m-2 mb-0" />
      <TSkeleton v-if="loading && !details" :lines="4" class="p-3" />
      <div v-else-if="details" class="p-3 vstack gap-2">
        <template v-if="tab === 'details'">
          <dl class="explorer-info-list mb-0">
            <template v-if="!item.folder"><dt>Size</dt><dd>{{ fileSize(item.size ?? 0) }}</dd></template>
            <dt>Drive</dt><dd>{{ details.drive || 'App files' }}</dd>
            <template v-if="details.path"><dt>Path</dt><dd class="text-break">{{ details.path }}</dd></template>
            <template v-if="!item.folder"><dt>Type</dt><dd>{{ item.mimeType }}</dd></template>
            <dt>Status</dt><dd>{{ details.status }}</dd>
            <template v-if="details.uploadedAt"><dt>Added</dt><dd>{{ formatDate(details.uploadedAt) }}<span v-if="details.uploadedBy"> by {{ details.uploadedBy }}</span></dd></template>
            <template v-if="item.modifiedAt"><dt>Changed</dt><dd>{{ formatDate(item.modifiedAt) }}</dd></template>
          </dl>
          <template v-if="sourceMetadata.length">
            <div class="fw-medium mt-2">Metadata</div>
            <dl class="explorer-info-list mb-0">
              <template v-for="[k, v] in sourceMetadata" :key="k"><dt class="text-break">{{ k }}</dt><dd class="text-break">{{ v }}</dd></template>
            </dl>
          </template>
        </template>
        <template v-else-if="tab === 'metadata'">
          <div class="d-flex align-items-center gap-2">
            <TIcon name="file-description" class="text-secondary" />
            <span class="fw-medium flex-fill">{{ fileTypeLabel(classification?.type === 'Unclassified' ? null : classification?.type) }}</span>
            <TButton size="sm" variant="outline" color="neutral" :label="canEdit ? 'Set file type…' : 'Open'" @click="typeOpen = true" />
          </div>
          <dl v-if="fields.length" class="explorer-info-list mb-0">
            <template v-for="[k, v] in fields" :key="k"><dt>{{ k }}</dt><dd class="text-break">{{ v }}</dd></template>
          </dl>
          <div v-else class="text-secondary">No fields filled in.</div>
        </template>
        <template v-else-if="tab === 'tags'">
          <TInputTags v-model="tags" :disabled="!canEdit" placeholder="Type a tag, then Enter" />
          <div v-if="canEdit"><TButton size="sm" label="Save tags" :disabled="!tagsDirty" :loading="saving" @click="saveTags" /></div>
        </template>
        <template v-else-if="tab === 'links'">
          <div v-if="!details.links.length" class="text-secondary">Not linked to any record.</div>
          <div v-for="l in details.links" :key="`${l.model}:${l.record}:${l.property}`" class="d-flex align-items-center gap-2 border rounded px-2 py-1">
            <TIcon name="link" class="text-secondary" />
            <span class="flex-fill min-w-0">
              <span class="d-block text-truncate">{{ l.model }} {{ l.record }}</span>
              <span v-if="l.property" class="d-block text-secondary text-truncate">as {{ l.property }}</span>
            </span>
            <TButton v-if="canEdit" size="sm" variant="ghost" color="neutral" icon="unlink" :aria-label="`Unlink ${l.model} ${l.record}`" @click="unlink(l.model, l.record, l.property)" />
          </div>
          <template v-if="canEdit">
            <div class="fw-medium mt-2">Link to record…</div>
            <TSelect v-model="linkModel" :items="models.map(m => ({ label: m, value: m }))" placeholder="Model" aria-label="Model" />
            <TInput v-model="linkRecord" placeholder="The record's id" aria-label="The record's id" />
            <TInput v-model="linkAs" placeholder="Linked as (optional)" aria-label="Linked as" />
            <div><TButton size="sm" icon="link" label="Link" :disabled="!linkModel || !linkRecord.trim()" @click="link" /></div>
          </template>
        </template>
        <template v-else-if="tab === 'history'">
          <div v-if="!history.length" class="text-secondary">Nothing yet.</div>
          <div v-for="(e, i) in [...history].reverse()" :key="i" class="explorer-info-event">
            <span class="fw-medium text-capitalize">{{ e.action }}</span>
            <span class="text-secondary"> · {{ formatDate(e.at) }}<span v-if="e.by"> · {{ e.by }}</span></span>
            <div v-if="e.detail" class="text-secondary text-break">{{ e.detail }}</div>
          </div>
        </template>
      </div>
    </template>
    <FileTypeModal v-model:open="typeOpen" :project-id="projectId" :file="asStored" :types="types" :can-edit="canEdit" @saved="load(); emit('changed')" />
  </div>
</template>

<style scoped>
.explorer-info-list { display: grid; grid-template-columns: auto 1fr; gap: .25rem .75rem; }
.explorer-info-list dt { color: var(--tblr-secondary); font-weight: normal; }
.explorer-info-list dd { margin: 0; }
.explorer-info-event { padding-block: .25rem; border-bottom: 1px solid var(--tblr-border-color-translucent, var(--tblr-border-color)); }
</style>
