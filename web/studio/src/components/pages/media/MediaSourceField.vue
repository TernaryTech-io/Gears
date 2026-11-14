<script setup lang="ts">
// An image or PDF's source in the inspector (the Image and Pdf property kinds), chosen per
// component: With the page (files kept with the pages: pick one, upload one, or delete one;
// deployed and promoted with the page), File Storage (a name each environment resolves to its
// own file; pick one of Development's or type one, or upload to Development's), or a URL. A
// component's URL (an Image's, a Circular image's, a PDF's) can be an expression: {{ item.url }}
// in a List view's template, worked out where it's shown.
import { computed, onMounted, ref } from 'vue'
import { api, errorText, type JsonValue, type MediaSource, type PageComponent, type PageFile, type PropertyDefinition, type StoredFile } from '../../../api'
import ExpressionInput from '../ExpressionInput.vue'
import { usePageData } from '../pageData'
import { accepts, sourceOf } from './media'

const props = defineProps<{
  definition: PropertyDefinition; value: JsonValue | undefined; disabled?: boolean; /** Any file (Download's), not only the definition's kind. */ anyFile?: boolean
  /** The component whose property it is: its URL can then be an expression, reading what this component can. */
  component?: PageComponent | null
}>()
const emit = defineEmits<{ change: [value: JsonValue] }>()
const data = usePageData()
const projectId = computed(() => data?.projectId ?? '')
const kind = computed(() => (props.anyFile ? 'File' : props.definition.kind === 'Pdf' ? 'Pdf' : 'Image'))
const accept = computed(() => accepts(kind.value))

const source = computed(() => sourceOf(props.value))
const set = (change: Partial<MediaSource>) => emit('change', { ...source.value, ...change } as unknown as JsonValue)
const fromItems = [{ label: 'With the page', value: 'page' }, { label: 'File Storage', value: 'storage' }, { label: 'URL', value: 'url' }]
function choose(from: string | number | undefined) {
  if (from === source.value.from) return
  emit('change', { from: from as MediaSource['from'], name: null, url: null } as unknown as JsonValue)
}

// ---- Files kept with the pages ----
const pageFiles = ref<PageFile[] | null>(null)
const shownPageFiles = computed(() => (pageFiles.value ?? []).filter(f => accept.value.types(f.contentType)))
const problem = ref('')
const busy = ref(false)
async function loadPageFiles() {
  try {
    pageFiles.value = await api.pageFiles(projectId.value)
  } catch (e) {
    problem.value = errorText(e, 'The page files could not be loaded.')
  }
}
const picker = ref<HTMLInputElement | null>(null)
async function upload(event: Event) {
  const file = (event.target as HTMLInputElement).files?.[0]
  ;(event.target as HTMLInputElement).value = ''
  if (!file) return
  busy.value = true
  problem.value = ''
  try {
    if (source.value.from === 'storage') {
      const saved = await api.uploadFile(projectId.value, 'development', file, [])
      await loadStorage()
      set({ name: saved.fileName })
    } else {
      const saved = await api.savePageFile(projectId.value, file)
      await loadPageFiles()
      set({ name: saved.name })
    }
  } catch (e) {
    problem.value = errorText(e, 'The file could not be uploaded.')
  } finally {
    busy.value = false
  }
}
async function remove(file: PageFile) {
  if (!confirm(`Delete ${file.name}? Pages that show it show a placeholder instead.`)) return
  try {
    await api.deletePageFile(projectId.value, file.name)
    if (source.value.name === file.name) set({ name: null })
    await loadPageFiles()
  } catch (e) {
    problem.value = errorText(e, 'The file could not be deleted.')
  }
}
const thumb = (name: string) => api.pageFileUrl(projectId.value, 'development', name)

// ---- File Storage (Development's, to pick from) ----
const stored = ref<StoredFile[] | null>(null)
const storageItems = computed(() => [...new Set((stored.value ?? [])
  .filter(f => !f.dataSource && accept.value.types(f.mimeType)).map(f => f.fileName))]
  .sort((a, b) => a.localeCompare(b)).map(name => ({ label: name, value: name })))
async function loadStorage() {
  try {
    stored.value = await api.files(projectId.value, 'development')
  } catch {
    // Before Development has a database there's nothing to pick; a name can still be typed.
    stored.value = []
  }
}
onMounted(() => {
  void loadPageFiles()
  void loadStorage()
})
const kb = (bytes: number) => (bytes < 1024 * 1024 ? `${Math.max(1, Math.round(bytes / 1024))} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`)
</script>

<template>
  <div class="media-field vstack gap-2">
    <label class="property-label">{{ definition.label }}
      <TTooltip v-if="definition.help" :text="definition.help"><TIcon name="info-circle" class="text-secondary" /></TTooltip>
    </label>
    <TTabs :model-value="source.from" :items="fromItems" variant="segmented" size="sm" :class="{ 'pe-none opacity-50': disabled }"
      @update:model-value="choose" />
    <input ref="picker" type="file" class="d-none" :accept="accept.input" @change="upload">

    <template v-if="source.from === 'page'">
      <div v-if="pageFiles === null" class="small text-secondary">Loading…</div>
      <div v-else-if="shownPageFiles.length" class="media-grid" role="listbox" :aria-label="`${definition.label}: files kept with the pages`">
        <div v-for="f in shownPageFiles" :key="f.name" :class="['media-tile', { chosen: source.name === f.name }]">
          <button type="button" class="media-pick" role="option" :aria-selected="source.name === f.name" :title="`${f.name} · ${kb(f.size)}`"
            :disabled="disabled" @click="set({ name: f.name })">
            <img v-if="f.contentType.startsWith('image/')" :src="thumb(f.name)" :alt="f.name" loading="lazy">
            <TIcon v-else name="file-type-pdf" class="media-pdf" />
            <span class="media-name">{{ f.name }}</span>
          </button>
          <button type="button" class="media-delete" :aria-label="`Delete ${f.name}`" title="Delete" :disabled="disabled" @click="remove(f)">
            <TIcon name="trash" />
          </button>
        </div>
      </div>
      <div v-else class="small text-secondary">No {{ accept.noun }}s kept with the pages yet.</div>
      <TButton size="sm" variant="outline" color="neutral" icon="upload" :label="`Upload ${kind === 'Pdf' ? 'a PDF' : kind === 'File' ? 'a file' : 'an image'}`" :loading="busy" :disabled="disabled"
        @click="picker?.click()" />
      <div class="small text-secondary">Deployed and promoted with the page. At most 10 MB.</div>
    </template>

    <template v-else-if="source.from === 'storage'">
      <TSelect :model-value="storageItems.some(i => i.value === source.name) ? source.name : null" :items="storageItems" size="sm"
        :placeholder="storageItems.length ? `Choose one of Development's ${accept.noun}s` : `No ${accept.noun}s in Development's File Storage`"
        :disabled="disabled || !storageItems.length" :aria-label="`${definition.label} in File Storage`" @update:model-value="(v: string | null | undefined) => v && set({ name: v })" />
      <TInput :model-value="source.name ?? ''" size="sm" placeholder="Or type its name" :disabled="disabled" :aria-label="`${definition.label} file name`"
        @update:model-value="v => set({ name: String(v ?? '').trim() || null })" />
      <TButton size="sm" variant="outline" color="neutral" icon="upload" label="Upload to Development's File Storage" :loading="busy" :disabled="disabled"
        @click="picker?.click()" />
      <div class="small text-secondary">Each environment shows its own File Storage's newest file by this name; one without it shows a placeholder.</div>
    </template>

    <template v-else>
      <template v-if="component">
        <ExpressionInput :model-value="source.url ?? ''" :from="component" placeholder="https://… or {{ item.url }}" :disabled="disabled"
          :aria-label="`${definition.label} URL`" @update:model-value="(v: string) => set({ url: v.trim() || null })" />
        <div class="small text-secondary">An address, or an expression giving one: <code v-pre>{{ item.url }}</code> in a List view's template.</div>
      </template>
      <TInput v-else :model-value="source.url ?? ''" size="sm" placeholder="https://…" :disabled="disabled" :aria-label="`${definition.label} URL`"
        @update:model-value="(v: string | number | null | undefined) => set({ url: String(v ?? '').trim() || null })" />
    </template>
    <TAlert v-if="problem" color="error" :title="problem" class="mb-0" />
  </div>
</template>

<style scoped>
.property-label { display: inline-flex; align-items: center; gap: 0.25rem; font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
.media-field :deep(.nav-segmented) { display: flex; width: 100%; }
.media-field :deep(.nav-segmented .nav-link) { flex: 1 1 0; justify-content: center; font-size: 0.6875rem; padding-inline: 0.25rem; white-space: nowrap; }
.media-grid { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 0.375rem; max-height: 14rem; overflow-y: auto; }
.media-tile { position: relative; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); overflow: hidden; }
.media-tile.chosen { border-color: var(--tblr-primary); box-shadow: 0 0 0 1px var(--tblr-primary); }
.media-pick { display: flex; flex-direction: column; width: 100%; padding: 0; border: 0; background: var(--tblr-bg-surface-secondary); cursor: pointer; }
.media-pick img { width: 100%; aspect-ratio: 4 / 3; object-fit: cover; display: block; }
.media-pdf { font-size: 2rem; height: 3.5rem; display: grid; place-items: center; width: 100%; color: var(--tblr-danger); }
.media-name { font-size: 0.6875rem; padding: 0.125rem 0.25rem; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; text-align: left; color: var(--tblr-body-color); }
.media-delete { position: absolute; top: 2px; right: 2px; display: none; padding: 0.125rem 0.25rem; border: 0; border-radius: var(--tblr-border-radius); background: var(--tblr-bg-surface); color: var(--tblr-danger); }
.media-tile:hover .media-delete, .media-delete:focus-visible { display: block; }
</style>
