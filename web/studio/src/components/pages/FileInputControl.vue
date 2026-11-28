<script setup lang="ts">
// A File input's control: a place to drop or pick a file, or, once there is one, its name, size and
// type with Replace, Remove and a download link. The file goes to the environment's File Storage
// (`upload`, given by the app); the value is the stored file's id, name, size and type, as JSON
// (a File property's value). With `multiple` (a Files property) it takes several: each is listed
// with Remove, the place to drop stays below them, and the value is a JSON list of files (empty
// text for none). In the builder (`preview`) and when read only it can't be changed. With a
// `classify` setting (File-Storage-Plan S6b step 5), uploads get a file type: Fixed's, or the one
// the person picks when it's Ask (FileClassifyDialog), one answer for the files dropped together.
import { computed, ref } from 'vue'
import type { AddableFileType, FileAnswer, FileValue } from '../../api'
import { errorText } from '../../api'
import { viewLinks } from '../../fileViewer'
import { acceptAttribute, answerFor, fileProblem, fileSize, fileType, fileValueOf, fileValuesOf, type ClassifySetting } from '../../files'
import FileClassifyDialog from './FileClassifyDialog.vue'

const props = defineProps<{
  placeholder?: string
  accept?: string | null
  maxSize?: number | null
  /** The storage its files go to; App files when unset (which take 100 MB a file). */
  storage?: string | null
  multiple?: boolean
  disabled?: boolean
  readOnly?: boolean
  preview?: boolean
  invalid?: boolean
  label?: string
  /** Stores a file (with its type and fields, when it's classified) and gives its value; none in the builder. */
  upload?: (file: File, answer?: FileAnswer | null) => Promise<FileValue>
  /** How uploads are classified: None, Fixed or Ask. */
  classify?: ClassifySetting | null
  /** The file types the person may add here, for classifying. */
  addable?: () => Promise<AddableFileType[]>
  /** Where a stored file downloads from. */
  href?: (file: FileValue) => string
}>()
const model = defineModel<string>({ default: '' })

const picker = ref<HTMLInputElement | null>(null)
const uploading = ref(false)
const problem = ref('')
const over = ref(false)

const shown = computed(() => {
  if (props.multiple) return fileValuesOf(model.value)
  const one = fileValueOf(model.value)
  return one ? [one] : []
})
const locked = computed(() => props.disabled || props.readOnly || props.preview || uploading.value)
const changeable = computed(() => !props.readOnly && !props.disabled)
const accepts = computed(() => acceptAttribute(props.accept))
/** The place to drop: while there's no file, and always for several. */
const dropShown = computed(() => props.multiple ? changeable.value || shown.value.length === 0 : shown.value.length === 0)
// The input's starting placeholder reads as one file: for several, it's said for several.
const single = 'Drop a file here, or choose one'
const prompt = computed(() => (props.multiple && (!props.placeholder || props.placeholder === single) ? 'Drop files here, or choose them' : props.placeholder || single))

// Ask: the dialog, and the answer it gives the upload waiting on it.
const asking = ref(false)
const askTypes = ref<AddableFileType[]>([])
const askCount = ref(0)
let answered: ((answer: FileAnswer | null) => void) | null = null
function ask(types: AddableFileType[], count: number): Promise<FileAnswer | null> {
  askTypes.value = types
  askCount.value = count
  asking.value = true
  return new Promise(resolve => { answered = resolve })
}
function answer(given: FileAnswer | null) {
  answered?.(given)
  answered = null
}

function choose() {
  if (!locked.value) picker.value?.click()
}
function keep(files: FileValue[]) {
  model.value = files.length === 0 ? '' : props.multiple ? JSON.stringify(files) : JSON.stringify(files[0])
}
async function take(chosen: File[]) {
  if (chosen.length === 0 || locked.value) return
  const taking = props.multiple ? chosen : chosen.slice(0, 1)
  const wrong = taking.map(f => fileProblem(f, props.accept, props.maxSize, props.storage)).filter((p): p is string => p !== null)
  problem.value = wrong.join(' ')
  if (wrong.length) return
  if (!props.upload) {
    problem.value = 'Files can be uploaded in the app.'
    return
  }
  // Classified: what they all are, asked once.
  let given: FileAnswer | null | undefined = null
  if (props.classify && props.classify.mode !== 'none' && props.addable) {
    try {
      given = await answerFor(props.classify, props.addable, types => ask(types, taking.length))
    } catch (e) {
      problem.value = errorText(e, 'The files could not be classified.')
      return
    }
    if (given === undefined) {
      if (picker.value) picker.value.value = ''
      return
    }
  }
  uploading.value = true
  // One at a time: those stored stay when a later one fails.
  const stored: FileValue[] = []
  try {
    for (const file of taking) {
      try {
        stored.push(await props.upload(file, given))
      } catch (e) {
        problem.value = errorText(e, `${file.name} could not be uploaded.`)
        break
      }
    }
  } finally {
    if (stored.length) keep(props.multiple ? [...shown.value, ...stored] : stored)
    uploading.value = false
    if (picker.value) picker.value.value = ''
  }
}
function dropped(event: DragEvent) {
  over.value = false
  void take(Array.from(event.dataTransfer?.files ?? []))
}
function picked(event: Event) {
  void take(Array.from((event.target as HTMLInputElement).files ?? []))
}
// A file opens in the viewer, beside the field's others.
function view(file: FileValue) {
  viewLinks(shown.value.map(f => ({ id: f.id, name: f.name, href: props.href!(f), size: f.size, type: f.type })), file.id)
}
function remove(file: FileValue) {
  problem.value = ''
  keep(shown.value.filter(f => f.id !== file.id))
}
</script>

<template>
  <div :class="['file-input', { invalid, over, locked }]">
    <input ref="picker" type="file" class="visually-hidden" :accept="accepts" :multiple="multiple" tabindex="-1" aria-hidden="true"
      @change="picked">
    <div v-for="file in shown" :key="file.id" class="file-input-file">
      <TIcon name="file" class="file-input-icon" />
      <div class="file-input-text">
        <a v-if="href && !preview" :href="href(file)" class="file-input-name text-truncate" @click.prevent="view(file)">{{ file.name }}</a>
        <span v-else class="file-input-name text-truncate">{{ file.name }}</span>
        <span class="small text-secondary text-truncate">{{ fileSize(file.size) }} · {{ fileType(file.type) }}</span>
      </div>
      <template v-if="changeable">
        <TButton v-if="!multiple" size="sm" variant="ghost" color="neutral" icon="replace" label="Replace" :disabled="locked" @click="choose" />
        <TButton size="sm" variant="ghost" color="neutral" icon="x" square :aria-label="`Remove ${file.name}`" :disabled="locked" @click="remove(file)" />
      </template>
    </div>
    <button v-if="dropShown" type="button" class="file-input-drop" :disabled="locked && !preview"
      :aria-label="label ? `${label}: choose ${multiple ? 'files' : 'a file'}` : multiple ? 'Choose files' : 'Choose a file'"
      @click="choose" @dragover.prevent="over = !locked" @dragleave="over = false" @drop.prevent="dropped">
      <TSpinner v-if="uploading" size="sm" />
      <TIcon v-else name="cloud-upload" class="file-input-icon" />
      <span class="text-truncate">{{ uploading ? 'Uploading…' : prompt }}</span>
    </button>
    <div v-if="problem" class="file-input-problem small text-danger">{{ problem }}</div>
    <FileClassifyDialog v-model:open="asking" :types="askTypes" :files="askCount" @answer="answer" />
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
