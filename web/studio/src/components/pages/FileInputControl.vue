<script setup lang="ts">
// A File input's control: a place to drop or pick a file, or, once there is one, its name, size and
// type with Replace, Remove and a download link. The file goes to the environment's File Storage
// (`upload`, given by the app); the value is the stored file's id, name, size and type, as JSON
// (a File property's value). In the builder (`preview`) and when read only it can't be changed.
import { computed, ref } from 'vue'
import type { FileValue } from '../../api'
import { errorText } from '../../api'
import { acceptAttribute, fileProblem, fileSize, fileType, fileValueOf } from '../../files'

const props = defineProps<{
  placeholder?: string
  accept?: string | null
  maxSize?: number | null
  disabled?: boolean
  readOnly?: boolean
  preview?: boolean
  invalid?: boolean
  label?: string
  /** Stores a file and gives its value; none in the builder. */
  upload?: (file: File) => Promise<FileValue>
  /** Where a stored file downloads from. */
  href?: (file: FileValue) => string
}>()
const model = defineModel<string>({ default: '' })

const picker = ref<HTMLInputElement | null>(null)
const uploading = ref(false)
const problem = ref('')
const over = ref(false)

const file = computed(() => fileValueOf(model.value))
const locked = computed(() => props.disabled || props.readOnly || props.preview || uploading.value)
const accepts = computed(() => acceptAttribute(props.accept))

function choose() {
  if (!locked.value) picker.value?.click()
}
async function take(chosen: File | undefined) {
  if (!chosen || locked.value) return
  problem.value = fileProblem(chosen, props.accept, props.maxSize) ?? ''
  if (problem.value) return
  if (!props.upload) {
    problem.value = 'Files can be uploaded in the app.'
    return
  }
  uploading.value = true
  try {
    const stored = await props.upload(chosen)
    model.value = JSON.stringify(stored)
  } catch (e) {
    problem.value = errorText(e, `${chosen.name} could not be uploaded.`)
  } finally {
    uploading.value = false
    if (picker.value) picker.value.value = ''
  }
}
function dropped(event: DragEvent) {
  over.value = false
  void take(event.dataTransfer?.files?.[0])
}
function remove() {
  problem.value = ''
  model.value = ''
}
</script>

<template>
  <div :class="['file-input', { invalid, over, locked }]">
    <input ref="picker" type="file" class="visually-hidden" :accept="accepts" tabindex="-1" aria-hidden="true"
      @change="take(($event.target as HTMLInputElement).files?.[0])">
    <div v-if="file" class="file-input-file">
      <TIcon name="file" class="file-input-icon" />
      <div class="file-input-text">
        <a v-if="href && !preview" :href="href(file)" class="file-input-name text-truncate" :download="file.name">{{ file.name }}</a>
        <span v-else class="file-input-name text-truncate">{{ file.name }}</span>
        <span class="small text-secondary text-truncate">{{ fileSize(file.size) }} · {{ fileType(file.type) }}</span>
      </div>
      <template v-if="!readOnly && !disabled">
        <TButton size="sm" variant="ghost" color="neutral" icon="replace" label="Replace" :disabled="locked" @click="choose" />
        <TButton size="sm" variant="ghost" color="neutral" icon="x" square :aria-label="`Remove ${file.name}`" :disabled="locked" @click="remove" />
      </template>
    </div>
    <button v-else type="button" class="file-input-drop" :disabled="locked && !preview" :aria-label="label ? `${label}: choose a file` : 'Choose a file'"
      @click="choose" @dragover.prevent="over = !locked" @dragleave="over = false" @drop.prevent="dropped">
      <TSpinner v-if="uploading" size="sm" />
      <TIcon v-else name="cloud-upload" class="file-input-icon" />
      <span class="text-truncate">{{ uploading ? 'Uploading…' : placeholder || 'Drop a file here, or choose one' }}</span>
    </button>
    <div v-if="problem" class="file-input-problem small text-danger">{{ problem }}</div>
  </div>
</template>

<style scoped>
.file-input { display: flex; flex-direction: column; gap: 0.25rem; min-width: 0; }
.file-input-drop {
  display: flex; align-items: center; justify-content: center; gap: 0.5rem; width: 100%; min-height: 3.25rem; padding: 0.5rem 0.75rem;
  border: 1px dashed var(--tblr-border-color); border-radius: var(--tblr-border-radius); background: var(--tblr-bg-forms, transparent);
  color: var(--tblr-secondary); font-size: 0.875rem; cursor: pointer;
}
.file-input-drop:hover:not(:disabled), .file-input.over .file-input-drop { border-color: var(--tblr-primary); color: var(--tblr-primary); }
.file-input-drop:disabled { cursor: default; opacity: 0.65; }
.file-input.locked .file-input-drop { cursor: default; }
.file-input.invalid .file-input-drop, .file-input.invalid .file-input-file { border-color: var(--tblr-danger); }
.file-input-file {
  display: flex; align-items: center; gap: 0.5rem; min-height: 3.25rem; padding: 0.375rem 0.5rem 0.375rem 0.75rem;
  border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); background: var(--tblr-bg-forms, transparent);
}
.file-input-icon { font-size: 1.25rem; flex: none; }
.file-input-text { display: flex; flex-direction: column; min-width: 0; flex: 1; line-height: 1.3; }
.file-input-name { font-weight: 500; }
</style>
