<script setup lang="ts">
// External Data Sources: the project's data sources from outside its database, with each one's
// file in the environment selected in the top bar, and the wizard that makes one (`?new=1`): its
// kind, the kind's options (for a CSV, the Csv library's CsvOptions), then its name, description
// and file, previewed by the server as the app will read it. Finishing adds the data source and
// its model (one text property per column) to the Model Builder's draft, uploads the file to the
// environment (it waits there until the data source is saved), and opens the Model Builder on it.
// "Data" on a row opens the builder's own load of the file into memory (`DataSourceLoadCard`).
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useToast, type SelectItem, type StepItem, type TableColumn } from '@ternarytech-io/gears-ui'
import {
  api, errorText, formatDate,
  type CsvPreview, type CsvSettings, type DataSourceFile, type DataSourceKind, type DataSourceLoad, type DataSourceModel, type ModelDocument
} from '../api'
import DataSourceLoadCard from './DataSourceLoadCard.vue'
import { toIdentifier } from '../casing'
import { defaultCsvSettings, draftModel, kindLabels, previewBytes, sourceInterface, textProperty, uniqueName } from '../dataSources'
import { changeDraft, currentDocument } from '../modelDraft'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; canEdit: boolean }>()
const route = useRoute()
const router = useRouter()
const toast = useToast()

// ---- The list: the Model Builder's draft (or the saved model), and the selected environment's files ----
const saved = ref<ModelDocument | null>(null)
const current = ref<ModelDocument | null>(null)
const files = ref<DataSourceFile[]>([])
const loads = ref<DataSourceLoad[]>([])
const error = ref('')
const uploading = ref<string | null>(null)

async function load() {
  error.value = ''
  try {
    const documents = await currentDocument(props.projectId)
    saved.value = documents.saved
    current.value = documents.current
    files.value = await api.dataSourceFiles(props.projectId, session.environment)
    loads.value = props.canEdit ? await api.dataSourceLoads(props.projectId, session.environment) : []
  } catch (e) {
    error.value = errorText(e, 'The data sources could not be loaded.')
  }
}
onMounted(load)
watch(() => session.environment, load)

interface Row { source: DataSourceModel; model: string | null; saved: boolean; file: DataSourceFile | undefined; load: DataSourceLoad | undefined }
const rows = computed<Row[]>(() => (current.value?.dataSources ?? []).map(source => ({
  source,
  model: current.value?.models.find(m => m.source === source.name)?.name ?? null,
  saved: !!saved.value?.dataSources.some(s => s.name === (source.originalName ?? source.name)),
  file: files.value.find(f => f.source === source.name),
  load: loads.value.find(l => l.source === source.name)
})))

// ---- The selected data source's load (`?data=`) ----
const selected = computed(() => rows.value.find(r => r.source.name === route.query.data))
const selectedModel = computed(() => current.value?.models.find(m => m.source === selected.value?.source.name) ?? null)
function openData(source: string | undefined) {
  router.replace({ query: { ...route.query, data: source } })
}
function loaded(load: DataSourceLoad | null) {
  const source = selected.value?.source.name
  loads.value = [...loads.value.filter(l => l.source !== source), ...(load ? [load] : [])]
}
const unsaved = computed(() => rows.value.some(r => !r.saved) || (saved.value?.dataSources.length ?? 0) > rows.value.length)
const columns: TableColumn<Row>[] = [
  { key: 'name', label: 'Name' },
  { key: 'kind', label: 'Kind' },
  { key: 'file', label: 'File' },
  { key: 'actions', label: '', align: 'end' }
]

const picker = ref<HTMLInputElement>()
let pickingFor: string | null = null
function pickFile(source: string) {
  pickingFor = source
  picker.value?.click()
}
async function upload(event: Event) {
  const input = event.target as HTMLInputElement
  const chosen = input.files?.[0]
  input.value = ''
  if (!chosen || !pickingFor) return
  await uploadFile(pickingFor, chosen)
}
async function uploadFile(source: string, chosen: File) {
  uploading.value = source
  try {
    const result = await api.uploadDataSourceFile(props.projectId, session.environment, source, chosen)
    toast.add(result.run
      ? { title: `Writing ${chosen.name} to ${environmentName(session.environment)}…`, description: 'Follow it in History.', color: 'info', icon: 'loader' }
      : { title: `${chosen.name} is uploaded.`, description: `It's written to ${environmentName(session.environment)}'s database once ${source} is saved there.`, color: 'success', icon: 'check' })
    files.value = await api.dataSourceFiles(props.projectId, session.environment)
    if (props.canEdit) loads.value = await api.dataSourceLoads(props.projectId, session.environment)
  } catch (e) {
    error.value = errorText(e, `${chosen.name} couldn't be uploaded.`)
  } finally {
    uploading.value = null
  }
}

async function remove(row: Row) {
  if (!confirm(`Remove ${row.source.name} and its model from the draft? Saving in the Model Builder removes them from the project; files stay in each environment's database.`)) return
  await changeDraft(props.projectId, document => {
    document.dataSources = document.dataSources.filter(s => s.name !== row.source.name)
    document.models = document.models.filter(m => m.source !== row.source.name)
  })
  await load()
}
function size(bytes: number) {
  return bytes < 1024 ? `${bytes} B` : bytes < 1024 * 1024 ? `${(bytes / 1024).toFixed(1)} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`
}

// ---- The wizard ----
const creating = computed(() => route.query.new !== undefined)
const steps: StepItem[] = [
  { title: 'Kind', description: 'Where the data comes from' },
  { title: 'Options', description: 'How to read it' },
  { title: 'Details', description: 'Name, description and file' }
]
const step = ref(0)
type Family = 'File' | 'Database' | 'Api'
const family = ref<Family>('File')
const kind = ref<DataSourceKind>('Csv')
const csv = ref<CsvSettings>(defaultCsvSettings())
const name = ref('')
const description = ref('')
const file = ref<File | null>(null)
const text = ref('')
const truncated = ref(false)
const readError = ref('')
const preview = ref<CsvPreview | null>(null)
const finishing = ref(false)

function start() {
  router.push({ query: { ...route.query, new: '1' } })
}
function cancel() {
  router.replace({ query: { ...route.query, new: undefined } })
}
watch(creating, open => {
  if (!open) return
  step.value = 0
  family.value = 'File'
  kind.value = 'Csv'
  csv.value = defaultCsvSettings()
  name.value = ''
  description.value = ''
  file.value = null
}, { immediate: true })

const familyItems: SelectItem<Family>[] = [
  { value: 'File', label: 'File Based', description: 'A file you upload, such as a CSV or a spreadsheet, read as data.' },
  { value: 'Database', label: 'External Database', description: 'Coming soon: a live, read-only connection to another database.', disabled: true },
  { value: 'Api', label: 'API Data Source', description: 'Coming soon: another application\'s API.', disabled: true }
]
const kindItems: SelectItem<DataSourceKind>[] = [
  { value: 'Csv', label: 'CSV', description: 'Comma-separated (or tab, semicolon, …) text, one row per record.' },
  { value: 'Xlsx', label: 'XLSX', description: 'Coming next: an Excel workbook, a sheet per model.', disabled: true }
]

// ---- CSV options ----
const separatorItems: SelectItem<string>[] = [
  { value: '', label: 'Detect from the header row' },
  { value: ',', label: 'Comma ( , )' },
  { value: ';', label: 'Semicolon ( ; )' },
  { value: '\t', label: 'Tab' },
  { value: '|', label: 'Pipe ( | )' },
  { value: 'other', label: 'Another character…' }
]
const separatorChoice = ref('')
const otherSeparator = ref('')
watch([separatorChoice, otherSeparator], ([choice, other]) => { csv.value.separator = choice === 'other' ? other.slice(0, 1) : choice })
const headerItems: SelectItem<CsvSettings['headerMode']>[] = [
  { value: 'HeaderPresent', label: 'The first row is the header', description: 'Columns are named by their headers.' },
  { value: 'HeaderAbsent', label: 'No header row', description: 'Columns are named Header0, Header1, … by position.' }
]
const newLineItems: SelectItem<CsvSettings['newLine']>[] = [
  { value: '', label: 'The server\'s default' },
  { value: '\r\n', label: 'Windows (CR LF)' },
  { value: '\n', label: 'Unix (LF)' }
]
function addAlias() { csv.value.aliases.push([]) }
function removeAlias(i: number) { csv.value.aliases.splice(i, 1) }

// ---- Details and the file: read by the server, as the app will ----
watch(file, async chosen => {
  text.value = ''
  readError.value = ''
  preview.value = null
  if (!chosen) return
  try {
    truncated.value = chosen.size > previewBytes
    text.value = await chosen.slice(0, previewBytes).text()
    if (!name.value.trim()) name.value = chosen.name.replace(/\.[^.]+$/, '').replace(/[_-]+/g, ' ')
  } catch {
    readError.value = `${chosen.name} couldn't be read.`
  }
})
let previewTimer: ReturnType<typeof setTimeout> | undefined
watch([text, csv], () => {
  clearTimeout(previewTimer)
  if (!text.value) return
  previewTimer = setTimeout(async () => {
    try {
      preview.value = await api.previewCsv(props.projectId, text.value, truncated.value, csv.value)
    } catch (e) {
      readError.value = errorText(e, 'The file couldn\'t be read.')
    }
  }, 250)
}, { deep: true })
const previewColumns = computed(() => (preview.value?.columns ?? []).map((c, i) => ({ key: String(i), label: c })))
const previewRows = computed(() => (preview.value?.rows ?? []).map((r, i) => ({ id: i, ...Object.fromEntries(r.map((v, j) => [String(j), v])) })))

const nameError = computed(() => {
  const value = name.value.trim()
  if (!value) return ''
  if (!/^[\p{L}]/u.test(value)) return 'Start the name with a letter.'
  if (current.value?.dataSources.some(s => s.name.toLowerCase() === value.toLowerCase())) return 'The project already has a data source with that name.'
  return ''
})
const ready = computed(() => !!name.value.trim() && !nameError.value && !!preview.value?.columns.length && !preview.value.error)

async function finish() {
  if (!ready.value || !file.value) return
  finishing.value = true
  error.value = ''
  const source: DataSourceModel = {
    name: name.value.trim(), originalName: null, description: description.value.trim() || null, kind: kind.value,
    csv: JSON.parse(JSON.stringify(csv.value)), fileName: file.value.name, columns: preview.value!.columns
  }
  try {
    await changeDraft(props.projectId, document => {
      const taken = [...document.models.map(m => m.name), ...document.datasets.map(d => d.name)]
      document.dataSources.push(source)
      document.models.push(draftModel(source, uniqueName(toIdentifier(source.name) || 'Record', taken), textProperty))
    })
    // The file waits in the environment until the data source is saved there.
    await uploadFile(source.name, file.value)
    router.push({ path: `/projects/${props.projectId}/model`, query: { source: source.name } })
  } catch (e) {
    error.value = errorText(e, 'The data source couldn\'t be added.')
  } finally {
    finishing.value = false
  }
}
</script>

<template>
  <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0" @close="error = ''" />
  <input ref="picker" type="file" accept=".csv,.tsv,.txt,text/csv,text/plain" class="d-none" @change="upload">

  <template v-if="!creating">
    <TAlert v-if="unsaved" color="info" icon="info-circle" class="mb-0"
      title="Some changes to data sources aren't saved yet."
      description="They're in the Model Builder's draft: save and build there to add them to the project.">
      <template #actions>
        <TButton size="sm" color="info" variant="outline" icon="triangle-square-circle" label="Open the Model Builder" :to="`/projects/${projectId}/model`" />
      </template>
    </TAlert>
    <TCard title="Data sources" :subtitle="`Files shown are ${environmentName(session.environment)}'s: each environment has its own.`" flush class="mb-0">
      <template #actions>
        <TButton icon="plus" label="New data source" :disabled="!canEdit" @click="start" />
      </template>
      <TEmpty v-if="current && !rows.length" icon="plug-connected" title="No data sources yet"
        description="A data source brings in data from outside the project's database, such as a CSV file. Its model is built in the Model Builder like any other.">
        <TButton v-if="canEdit" icon="plus" label="New data source" @click="start" />
      </TEmpty>
      <TTable v-else card :rows="rows" :columns="columns" :row-key="(r: Row) => r.source.name">
        <template #name-cell="{ row }">
          <div class="d-flex align-items-center gap-2">
            <span class="fw-medium">{{ row.source.name }}</span>
            <TBadge v-if="!row.saved" color="warning" label="Not saved" />
          </div>
          <div class="small text-secondary">{{ row.source.description || sourceInterface(row.source.name) }}</div>
        </template>
        <template #kind-cell="{ row }"><TBadge color="neutral" :label="kindLabels[row.source.kind]" /></template>
        <template #file-cell="{ row }">
          <template v-if="row.file">
            <div class="small">{{ row.file.fileName }} <span class="text-secondary">· {{ size(row.file.size) }}</span></div>
            <div class="small" :class="row.file.written ? 'text-secondary' : 'text-warning'">
              {{ row.file.written ? `In the database since ${formatDate(row.file.written)}` : row.saved ? 'Waiting to be written' : 'Written once the data source is saved' }}
            </div>
          </template>
          <span v-else class="small text-secondary">No file in {{ environmentName(session.environment) }} yet</span>
          <div v-if="row.load" class="small" :class="row.load.fileChanged ? 'text-warning' : 'text-secondary'">
            You've loaded {{ row.load.rows.toLocaleString() }} rows{{ row.load.fileChanged ? ' from an earlier file' : '' }}
          </div>
        </template>
        <template #actions-cell="{ row }">
          <div class="d-flex justify-content-end gap-1">
            <TButton v-if="canEdit" size="sm" color="neutral" variant="ghost" icon="upload" :loading="uploading === row.source.name"
              :label="row.file ? 'Replace file' : 'Upload file'" @click="pickFile(row.source.name)" />
            <TButton v-if="canEdit" size="sm" color="neutral" :variant="selected === row ? 'soft' : 'ghost'" icon="table" label="Data"
              @click="openData(selected === row ? undefined : row.source.name)" />
            <TButton size="sm" color="neutral" variant="ghost" icon="triangle-square-circle" :label="row.model ?? 'Model'"
              :to="{ path: `/projects/${projectId}/model`, query: { source: row.source.name } }" />
            <TButton v-if="canEdit" size="sm" color="error" variant="ghost" icon="trash" aria-label="Remove" @click="remove(row)" />
          </div>
        </template>
      </TTable>
    </TCard>
    <DataSourceLoadCard v-if="selected && canEdit" :project-id="projectId" :source="selected.source" :model="selectedModel"
      :file="selected.file" :load="selected.load" :can-edit="canEdit" @changed="loaded" @close="openData(undefined)" />
  </template>

  <template v-else>
    <TCard class="mb-0">
      <TSteps v-model="step" :items="steps" />
    </TCard>

    <TCard class="mb-0">
      <div v-if="step === 0" class="vstack gap-4">
        <div>
          <h3 class="mb-1">Kind</h3>
          <p class="text-secondary mb-0">Where the data comes from.</p>
        </div>
        <TRadioGroup v-model="family" :items="familyItems" variant="cards" :columns="3" legend="Data source" />
        <TRadioGroup v-if="family === 'File'" v-model="kind" :items="kindItems" variant="cards" legend="File type" />
        <div class="d-flex justify-content-between">
          <TButton color="neutral" variant="ghost" label="Cancel" @click="cancel" />
          <TButton trailing-icon="arrow-right" label="Next" :disabled="family !== 'File' || kind !== 'Csv'" @click="step = 1" />
        </div>
      </div>

      <div v-else-if="step === 1" class="vstack gap-4">
        <div>
          <h3 class="mb-1">CSV options</h3>
          <p class="text-secondary mb-0">How the file is read. The defaults suit most files; the next step previews the result.</p>
        </div>
        <TRadioGroup v-model="csv.headerMode" :items="headerItems" variant="cards" legend="Header row" />
        <div class="row g-3">
          <div class="col-md-6">
            <TFormField label="Separator" description="The character between values.">
              <TSelect v-model="separatorChoice" :items="separatorItems" />
            </TFormField>
            <TFormField v-if="separatorChoice === 'other'" label="Separator character" class="mt-2">
              <TInput v-model="otherSeparator" maxlength="1" style="width: 5rem" class="font-monospace" />
            </TFormField>
          </div>
          <div class="col-md-6">
            <TFormField label="Rows to skip" description="Rows before the header row, such as a title.">
              <TInputNumber v-model="csv.rowsToSkip" :min="0" />
            </TFormField>
          </div>
        </div>

        <TSeparator label="Values" />
        <div class="row g-3">
          <div class="col-md-6 vstack gap-2">
            <TSwitch v-model="csv.trimData" label="Trim values" description="Remove spaces around each value." class="mb-0" />
            <TSwitch v-model="csv.allowEnclosedFieldValues" label="Allow quoted values" description="Values can be enclosed in double quotes; otherwise quotes are plain characters." class="mb-0" />
            <TSwitch v-model="csv.allowSingleQuoteToEncloseFieldValues" :disabled="!csv.allowEnclosedFieldValues" label="Allow single quotes" description="Values can also be enclosed in single quotes." class="mb-0" />
            <TSwitch v-model="csv.allowBackSlashToEscapeQuote" :disabled="!csv.allowEnclosedFieldValues" label="Allow \&quot; to escape a quote" description='Besides "" (two quotes), the usual escape.' class="mb-0" />
          </div>
          <div class="col-md-6 vstack gap-2">
            <TSwitch v-model="csv.allowNewLineInEnclosedFieldValues" :disabled="!csv.allowEnclosedFieldValues" label="Allow new lines in quoted values" description="A quoted value can span lines." class="mb-0" />
            <TFormField v-if="csv.allowNewLineInEnclosedFieldValues" label="New line" description="Written into values that span lines.">
              <TSelect v-model="csv.newLine" :items="newLineItems" />
            </TFormField>
          </div>
        </div>

        <TSeparator label="Columns" />
        <div class="row g-3">
          <div class="col-md-6 vstack gap-2">
            <TSwitch v-model="csv.autoRenameHeaders" label="Rename duplicate headers" description="A second Name becomes Name2; an empty header becomes Empty. Off, a duplicate header is an error." class="mb-0" />
            <TSwitch v-model="csv.validateColumnCount" label="Check the column count" description="Every row must have as many values as the header." class="mb-0" />
            <TSwitch v-model="csv.returnEmptyForMissingColumn" label="Empty for a missing column" description="A row with fewer values reads the rest as empty, instead of an error." class="mb-0" />
          </div>
          <div class="col-md-6">
            <div class="form-label">Aliases</div>
            <p class="small text-secondary">Other names a column can have, so files from different sources map the same, such as Qty and Quantity.</p>
            <div v-for="(_, i) in csv.aliases" :key="i" class="d-flex align-items-start gap-2 mb-2">
              <TInputTags v-model="csv.aliases[i]" placeholder="Type a name, then Enter" class="flex-fill" :aria-label="`Alias group ${i + 1}`" />
              <TButton color="neutral" variant="ghost" icon="x" :aria-label="`Remove alias group ${i + 1}`" @click="removeAlias(i)" />
            </div>
            <TButton size="sm" color="neutral" variant="outline" icon="plus" label="Add aliases" @click="addAlias" />
          </div>
        </div>
        <p class="small text-secondary mb-0">Empty rows, and rows starting with #, are always skipped.</p>

        <div class="d-flex justify-content-between">
          <TButton color="neutral" icon="arrow-left" label="Back" @click="step = 0" />
          <TButton trailing-icon="arrow-right" label="Next" :disabled="separatorChoice === 'other' && !otherSeparator" @click="step = 2" />
        </div>
      </div>

      <div v-else class="vstack gap-4">
        <div>
          <h3 class="mb-1">Details</h3>
          <p class="text-secondary mb-0">The file is stored in {{ environmentName(session.environment) }}'s Project Database once the data source is saved; each environment uploads its own.</p>
        </div>
        <TFileUpload v-model="file" accept=".csv,.tsv,.txt,text/csv,text/plain" label="Drop the CSV file here or click to choose"
          description="It's read with the options from the last step." />
        <TAlert v-if="readError" color="error" :title="readError" class="mb-0" />
        <template v-if="preview">
          <TAlert v-if="preview.error" color="error" title="The file can't be read with these options." :description="preview.error" class="mb-0" />
          <TAlert v-else-if="!preview.columns.length" color="warning" title="No columns found." description="Check the options: rows to skip, the separator and the header row." class="mb-0" />
          <div v-else>
            <div class="small text-secondary mb-2">
              {{ preview.columns.length }} columns. The first rows, as the app will read them:
            </div>
            <div class="table-responsive border rounded">
              <TTable :rows="previewRows" :columns="previewColumns" row-key="id" class="mb-0" />
            </div>
          </div>
        </template>
        <div class="row g-3">
          <div class="col-md-6">
            <TFormField label="Name" required :error="nameError"
              :description="name.trim() && !nameError ? `Its model implements ${sourceInterface(name)}.` : 'Also names the record interface of its model.'">
              <TInput v-model="name" required maxlength="60" placeholder="Customer List" />
            </TFormField>
          </div>
          <div class="col-md-6">
            <TFormField label="Description">
              <TTextarea v-model="description" :rows="2" placeholder="What the data is, and where it comes from" />
            </TFormField>
          </div>
        </div>
        <div class="d-flex justify-content-between">
          <TButton color="neutral" icon="arrow-left" label="Back" @click="step = 1" />
          <TButton icon="check" label="Create and build the model" :disabled="!ready" :loading="finishing" @click="finish" />
        </div>
      </div>
    </TCard>
  </template>
</template>
