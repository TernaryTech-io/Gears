<script setup lang="ts">
// External Data Sources: the project's data sources from outside its database, with each one's
// file in the environment selected in the top bar, and the wizard that makes one (`?new=1`): its
// kind, the kind's options (for a CSV, the Csv library's CsvOptions; for a workbook, its header
// row), then its name, description and file, previewed by the server as the app will read it.
// Finishing adds the data source and its models (one text property per column: a CSV file's one
// model, or a model for each sheet chosen) to the Models draft, uploads the file to the
// environment (it waits there until the data source is saved), and opens the Model Builder on it.
// "Data" on a row opens the builder's own load of the file into memory (`DataSourceLoadCard`).
// A database (Database Data Sources) is connected live instead: the wizard takes its provider,
// the environment's connection string (tested from Gears' server, then kept in its Vault) and
// whether it's read-only. "Tables" on its row (`?tables=`, opened after the wizard too) reads
// the tables and views picked into models in the Models draft (`DatabaseTablesModal`).
// A connector's database kind (`ConnectorDatabaseForm`) connects instead from its settings and
// a Vault credential: the environment's settings are kept in the Vault secret, and the server
// resolves the connection from them (Connectors-Plan.md, C4).
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useToast, type SelectItem, type StepItem, type TabItem, type TableColumn } from '@ternarytech-io/gears-ui'
import {
  api, errorText, formatDate,
  type ConnectionTest, type CsvPreview, type CsvSettings, type DatabaseKind, type DatabaseProvider, type DataSourceFile, type DataSourceKind, type DataSourceLoad,
  type DataSourceModel, type ModelDocument, type RecordModel, type VaultSecret, type XlsxPreview, type XlsxSettings
} from '../api'
import ConnectionStringField from './ConnectionStringField.vue'
import ConnectorDatabaseForm from './ConnectorDatabaseForm.vue'
import DataSourceLoadCard from './DataSourceLoadCard.vue'
import DatabaseTablesModal from './DatabaseTablesModal.vue'
import { toIdentifier } from '../casing'
import {
  addToProjectDatabase, databaseMissing,
  defaultCsvSettings, defaultSecret, defaultXlsxSettings, draftModel, isSecretName, previewBytes, providerLabels, sourceInterface, sourceLabel,
  textProperty, uniqueName
} from '../dataSources'
import { changeDraft, currentDocument } from '../modelDraft'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; canEdit: boolean }>()
const route = useRoute()
const router = useRouter()
const toast = useToast()

// ---- The list: the Models draft (or the saved model), and the selected environment's files ----
const saved = ref<ModelDocument | null>(null)
const current = ref<ModelDocument | null>(null)
const files = ref<DataSourceFile[]>([])
const loads = ref<DataSourceLoad[]>([])
/** The environment's Vault secrets (names only), for the databases' connection strings. */
const secrets = ref<VaultSecret[]>([])
const vaultMessage = ref<string | null>(null)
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
    await loadSecrets()
  } catch (e) {
    error.value = errorText(e, 'The data sources could not be loaded.')
  }
}
onMounted(load)
watch(() => session.environment, load)
async function loadSecrets() {
  if (!current.value?.dataSources.some(s => s.kind === 'Database')) return
  const vault = await api.vault(props.projectId, session.environment)
  secrets.value = vault.secrets
  vaultMessage.value = vault.available ? null : vault.message
  if (current.value.dataSources.some(s => s.database?.connector)) await loadDatabaseKinds()
}
/** The connectors' database kinds the environment knows (none when its Worker hasn't described them). */
const databaseKinds = ref<DatabaseKind[]>([])
async function loadDatabaseKinds() {
  try {
    const known = await api.connectors(props.projectId, session.environment)
    databaseKinds.value = known.connectors.flatMap(c => c.databases ?? [])
  } catch {
    databaseKinds.value = []
  }
}
function databaseKind(key: string | null | undefined) {
  return key ? databaseKinds.value.find(k => k.kind.toLowerCase() === key.toLowerCase()) ?? null : null
}
/** A database's connection string in the environment's Vault: whether it has a value. */
function secretOf(source: DataSourceModel) {
  return source.database ? secrets.value.find(s => s.name.toLowerCase() === source.database!.secret.toLowerCase()) : undefined
}

interface Row { source: DataSourceModel; models: RecordModel[]; saved: boolean; file: DataSourceFile | undefined; loads: DataSourceLoad[] }
const rows = computed<Row[]>(() => (current.value?.dataSources ?? []).map(source => ({
  source,
  models: current.value?.models.filter(m => m.source === source.name) ?? [],
  saved: !!saved.value?.dataSources.some(s => s.name === (source.originalName ?? source.name)),
  file: files.value.find(f => f.source === source.name),
  loads: loads.value.filter(l => l.source === source.name)
})))
function modelLabel(row: Row) {
  return row.models.length > 1 ? `${row.models.length} models` : row.models[0]?.name ?? 'Model'
}
function loadedRows(row: Row) {
  return row.loads.reduce((sum, l) => sum + l.rows, 0)
}

// ---- The selected data source's load (`?data=`) ----
const selected = computed(() => rows.value.find(r => r.source.name === route.query.data))
function openData(source: string | undefined) {
  router.replace({ query: { ...route.query, data: source } })
}
function loaded(load: DataSourceLoad[]) {
  const source = selected.value?.source.name
  loads.value = [...loads.value.filter(l => l.source !== source), ...load]
}
const unsaved = computed(() => rows.value.some(r => !r.saved) || (saved.value?.dataSources.length ?? 0) > rows.value.length)
const columns: TableColumn<Row>[] = [
  { key: 'name', label: 'Name' },
  { key: 'kind', label: 'Kind' },
  { key: 'file', label: 'File or connection' },
  { key: 'actions', label: '', align: 'end' }
]

const csvAccept = '.csv,.tsv,.txt,text/csv,text/plain'
const xlsxAccept = '.xlsx,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'
const picker = ref<HTMLInputElement>()
const pickerAccept = ref(csvAccept)
let pickingFor: string | null = null
function pickFile(source: DataSourceModel) {
  pickingFor = source.name
  pickerAccept.value = source.kind === 'Xlsx' ? xlsxAccept : csvAccept
  // The accept list is bound before the dialog opens.
  setTimeout(() => picker.value?.click())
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
    toast.add({ title: `${result.file.fileName} is uploaded.`, description: `It's in ${environmentName(session.environment)}'s file store.`, color: 'success', icon: 'check' })
    files.value = await api.dataSourceFiles(props.projectId, session.environment)
    if (props.canEdit) loads.value = await api.dataSourceLoads(props.projectId, session.environment)
  } catch (e) {
    error.value = errorText(e, `${chosen.name} couldn't be uploaded.`)
  } finally {
    uploading.value = null
  }
}

// ---- A database's tables (`?tables=`): read into models ----
const tablesFor = computed(() => typeof route.query.tables === 'string'
  ? current.value?.dataSources.find(s => s.name === route.query.tables && s.kind === 'Database') ?? null : null)
const tablesOpen = computed({
  get: () => !!tablesFor.value,
  set: value => { if (!value) router.replace({ query: { ...route.query, tables: undefined } }) }
})
function openTables(source: DataSourceModel) {
  router.replace({ query: { ...route.query, tables: source.name } })
}

const testingSource = ref<string | null>(null)
async function testSaved(source: DataSourceModel) {
  if (!source.database) return
  testingSource.value = source.name
  try {
    const result = await api.testDatabase(props.projectId, session.environment, source.database)
    toast.add({
      title: `${source.name} connects${result.database ? ` to ${result.database}` : ''}.`, color: 'success', icon: 'plug-connected',
      description: `${environmentName(session.environment)}, in ${result.milliseconds} ms${result.serverVersion ? ` · ${providerLabels[source.database.provider]} ${result.serverVersion}` : ''}.`
    })
  } catch (e) {
    toast.add({ title: `${source.name} doesn't connect.`, description: errorText(e, 'The connection couldn\'t be tested.'), color: 'error', icon: 'plug-connected-x' })
  } finally {
    testingSource.value = null
  }
}

// "Connection" on a database's row: its connection string in this environment's Vault, and
// whether it's read-only (a change to the draft, saved in Models).
const editing = ref<DataSourceModel | null>(null)
const editOpen = ref(false)
const editString = ref('')
const editReadOnly = ref(true)
const editSaving = ref(false)
const editError = ref('')
const editAccess = computed<'read' | 'write'>({ get: () => editReadOnly.value ? 'read' : 'write', set: v => { editReadOnly.value = v === 'read' } })
// A connector's database: its settings in this environment, and its credential (a change to the draft).
const editKind = computed(() => databaseKind(editing.value?.database?.connector))
const editSettings = ref<Record<string, unknown>>({})
const editCredential = ref('')
const editLoading = ref(false)
async function editConnection(source: DataSourceModel) {
  editing.value = source
  editString.value = ''
  editReadOnly.value = source.database?.readOnly ?? true
  editError.value = ''
  editSettings.value = {}
  editCredential.value = source.database?.credential ?? ''
  editOpen.value = true
  if (!source.database?.connector) return
  editLoading.value = true
  try {
    if (!databaseKinds.value.length) await loadDatabaseKinds()
    const location = await api.databaseLocation(props.projectId, session.environment, source.database.secret)
    editSettings.value = location.connector ? { ...location.settings } : {}
  } catch (e) {
    editError.value = errorText(e, 'The connection\'s settings couldn\'t be read.')
  } finally {
    editLoading.value = false
  }
}
async function saveConnection() {
  const source = editing.value
  if (!source?.database) return
  editSaving.value = true
  editError.value = ''
  try {
    const credential = editCredential.value || null
    if (source.database.connector)
      await api.saveDatabaseLocation(props.projectId, session.environment, source.database.secret, source.database.connector, editSettings.value,
        settingsDescription(source.name))
    else if (editString.value.trim())
      await api.setSecret(props.projectId, session.environment, source.database.secret, secretDescription(source.name), editString.value.trim())
    if (editReadOnly.value !== source.database.readOnly || (source.database.connector && credential !== (source.database.credential ?? null)))
      await changeDraft(props.projectId, document => {
        const found = document.dataSources.find(s => s.name === source.name)
        if (!found?.database) return
        found.database.readOnly = editReadOnly.value
        if (found.database.connector) found.database.credential = credential
      })
    editOpen.value = false
    await load()
  } catch (e) {
    editError.value = errorText(e, 'The connection couldn\'t be saved.')
  } finally {
    editSaving.value = false
  }
}
function secretDescription(name: string) {
  return `The connection string of the ${name} data source.`
}
function settingsDescription(name: string) {
  return `The connection settings of the ${name} data source.`
}

async function remove(row: Row) {
  const kept = row.source.kind === 'Database'
    ? `the database isn't touched, and its connection ${row.source.database?.connector ? 'settings stay' : 'string stays'} in each environment's Vault (${row.source.database?.secret}).`
    : 'files stay in each environment\'s database.'
  if (!confirm(`Remove ${row.source.name} and its models from the draft? Saving in Models removes them from the project; ${kept}`)) return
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
type Family = 'File' | 'Database' | 'Api'
const family = ref<Family>('File')
const steps = computed<StepItem[]>(() => family.value === 'Database'
  ? [
      { title: 'Kind', description: 'Where the data comes from' },
      { title: 'Connection', description: 'How Gears reaches it' },
      { title: 'Details', description: 'Name, description and Vault secret' }
    ]
  : [
      { title: 'Kind', description: 'Where the data comes from' },
      { title: 'Options', description: 'How to read it' },
      { title: 'Details', description: 'Name, description and file' }
    ])
const step = ref(0)
const kind = ref<DataSourceKind>('Csv')
const csv = ref<CsvSettings>(defaultCsvSettings())
const xlsx = ref<XlsxSettings>(defaultXlsxSettings())
const name = ref('')
const description = ref('')
const file = ref<File | null>(null)
const text = ref('')
const truncated = ref(false)
const readError = ref('')
const preview = ref<CsvPreview | null>(null)
const finishing = ref(false)
// A database's connection: a connection string, or a connector's database kind (`through`) with its settings and credential.
const provider = ref<DatabaseProvider>('MsSql')
const through = ref('')
const throughKind = computed(() => databaseKind(through.value))
const throughSettings = ref<Record<string, unknown>>({})
const throughCredential = ref('')
/** The connectors' database kinds for the provider picked. */
const providerKinds = computed(() => databaseKinds.value.filter(k => k.provider === provider.value))
const throughItems = computed<SelectItem<string>[]>(() => [
  { value: '', label: 'A connection string', description: 'Each environment\'s connection string, kept in its Vault.' },
  ...providerKinds.value.map(k => ({ value: k.kind, label: k.name, description: k.description ?? `From the ${k.connector} connector.` }))
])
// Another database's connection string means nothing to this one.
watch(provider, () => {
  if (!providerKinds.value.some(k => k.kind === through.value)) through.value = ''
  connectionString.value = ''
  tested.value = null
})
watch(through, () => { throughSettings.value = {}; tested.value = null })
const connectionString = ref('')
const readOnly = ref(true)
const tested = ref<ConnectionTest | null>(null)
const secret = ref('')
const secretEdited = ref(false)
watch(name, value => { if (!secretEdited.value) secret.value = defaultSecret(value.trim()) })
const secretError = computed(() => secret.value.trim() && !isSecretName(secret.value.trim())
  ? 'Start with a letter; use letters, digits, dots, dashes, underscores and colons.' : '')
/** The Vault secret the connection string goes in, when it's there already: its value is replaced. */
const secretTaken = computed(() => secrets.value.find(s => s.name.toLowerCase() === secret.value.trim().toLowerCase()))

function start() {
  router.push({ query: { ...route.query, new: '1' } })
}
function cancel() {
  router.replace({ query: { ...route.query, new: undefined } })
}
// Declared before the watch below, which runs at once when the page opens on the wizard.
/** The models (a CSV's one, by the source's name; a workbook's, by sheet) to add to the Project Database too. */
const copied = ref<string[]>([])
const copiedOne = computed({ get: () => copied.value.includes(''), set: on => { copied.value = on ? [''] : [] } })
function toggleCopy(sheet: string, on: boolean) {
  copied.value = on ? [...copied.value.filter(n => n !== sheet), sheet] : copied.value.filter(n => n !== sheet)
}
watch(creating, open => {
  if (!open) return
  step.value = 0
  family.value = 'File'
  kind.value = 'Csv'
  csv.value = defaultCsvSettings()
  xlsx.value = defaultXlsxSettings()
  name.value = ''
  description.value = ''
  copied.value = []
  file.value = null
  provider.value = 'MsSql'
  through.value = ''
  throughSettings.value = {}
  throughCredential.value = ''
  connectionString.value = ''
  readOnly.value = true
  tested.value = null
  secret.value = ''
  secretEdited.value = false
  // The wizard warns when the Vault already has the secret it would write.
  api.vault(props.projectId, session.environment).then(v => { secrets.value = v.secrets; vaultMessage.value = v.available ? null : v.message }).catch(() => { /* the save says why */ })
  void loadDatabaseKinds()
}, { immediate: true })

const familyItems: SelectItem<Family>[] = [
  { value: 'File', label: 'File Based', description: 'A file you upload, such as a CSV or a spreadsheet, read as data.' },
  { value: 'Database', label: 'External Database', description: 'A live connection to another database, such as a CRM\'s: read-only, or read and written.' },
  { value: 'Api', label: 'API Data Source', description: 'Coming soon: another application\'s API.', disabled: true }
]
const kindItems: SelectItem<DataSourceKind>[] = [
  { value: 'Csv', label: 'CSV', description: 'Comma-separated (or tab, semicolon, …) text, one row per record.' },
  { value: 'Xlsx', label: 'XLSX', description: 'An Excel workbook: each sheet you choose is a model, one row per record.' }
]

const providerItems: SelectItem<DatabaseProvider>[] = [
  { value: 'MsSql', label: 'SQL Server', description: 'Microsoft SQL Server and Azure SQL.' },
  { value: 'PgSql', label: 'PostgreSQL', description: 'PostgreSQL, and databases that speak it.' },
  { value: 'MySql', label: 'MySQL', description: 'MySQL and MariaDB.' },
  { value: 'Sqlite', label: 'SQLite', description: 'A SQLite file Gears\' server can open.' },
  { value: 'DuckDb', label: 'DuckDB', description: 'A DuckDB file Gears\' server can open, read while no other application is writing it.' },
  { value: 'Snowflake', label: 'Snowflake', description: 'A Snowflake database: its tables and views, through a warehouse.' },
  { value: 'MongoDb', label: 'MongoDB', description: 'A MongoDB database: its collections, read by sampling their documents.' },
  { value: 'LiteDb', label: 'LiteDB', description: 'A LiteDB file Gears\' server can open, shared with the application that uses it.' },
  { value: 'Cosmos', label: 'Azure Cosmos DB', description: 'A Cosmos DB for NoSQL database: its containers, read by sampling their documents.' }
]
const accessItems: SelectItem<'read' | 'write'>[] = [
  { value: 'read', label: 'Read-only', description: 'The project only reads it: no creates, updates or deletes, in the API, forms or the app\'s code.' },
  { value: 'write', label: 'Read and write', description: 'The app can create, update and delete its records, through their models. Gears never changes its tables.' }
]
const access = computed<'read' | 'write'>({ get: () => readOnly.value ? 'read' : 'write', set: v => { readOnly.value = v === 'read' } })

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
watch(kind, () => { file.value = null })
watch(file, async chosen => {
  text.value = ''
  readError.value = ''
  preview.value = null
  workbook.value = null
  if (!chosen) return
  if (kind.value === 'Xlsx') {
    if (!name.value.trim()) name.value = chosen.name.replace(/\.[^.]+$/, '').replace(/[_-]+/g, ' ')
    return
  }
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

// ---- A workbook: its sheets, read by the server; each one chosen becomes a model ----
const workbook = ref<XlsxPreview | null>(null)
const chosenSheets = ref<string[]>([])
const shownSheet = ref('')
watch([file, () => xlsx.value.headerRow], async () => {
  clearTimeout(previewTimer)
  if (kind.value !== 'Xlsx' || !file.value) return
  const chosen = file.value
  previewTimer = setTimeout(async () => {
    readError.value = ''
    try {
      const read = await api.previewXlsx(props.projectId, chosen, xlsx.value)
      if (file.value !== chosen) return
      const first = !workbook.value
      workbook.value = read
      const named = read.sheets.filter(s => s.columns.length).map(s => s.name)
      chosenSheets.value = first ? named : chosenSheets.value.filter(n => named.includes(n))
      if (!named.includes(shownSheet.value)) shownSheet.value = named[0] ?? ''
    } catch (e) {
      readError.value = errorText(e, 'The workbook couldn\'t be read.')
    }
  }, 250)
})
const sheetTabs = computed<TabItem[]>(() => (workbook.value?.sheets ?? []).filter(s => s.columns.length)
  .map(s => ({ value: s.name, label: s.name, badge: s.rowCount.toLocaleString() })))
const shown = computed(() => workbook.value?.sheets.find(s => s.name === shownSheet.value))
const shownColumns = computed(() => (shown.value?.columns ?? []).map((c, i) => ({ key: String(i), label: c })))
const shownRows = computed(() => (shown.value?.rows ?? []).map((r, i) => ({ id: i, ...Object.fromEntries(r.map((v, j) => [String(j), v])) })))
function toggleSheet(sheet: string, on: boolean) {
  chosenSheets.value = on ? [...chosenSheets.value.filter(n => n !== sheet), sheet] : chosenSheets.value.filter(n => n !== sheet)
}
const emptySheets = computed(() => (workbook.value?.sheets ?? []).filter(s => !s.columns.length).map(s => s.name))

const nameError = computed(() => {
  const value = name.value.trim()
  if (!value) return ''
  if (!/^[\p{L}]/u.test(value)) return 'Start the name with a letter.'
  if (current.value?.dataSources.some(s => s.name.toLowerCase() === value.toLowerCase())) return 'The project already has a data source with that name.'
  return ''
})
/** The connection is filled in: a connection string, or the connector's settings and credential. */
const connectionReady = computed(() => throughKind.value
  ? databaseMissing(throughKind.value, throughSettings.value, throughCredential.value).length === 0 : !!connectionString.value.trim())
const ready = computed(() => !!name.value.trim() && !nameError.value && (family.value === 'Database'
  ? connectionReady.value && !!secret.value.trim() && !secretError.value
  : kind.value === 'Xlsx'
  ? !!workbook.value && !workbook.value.error && chosenSheets.value.length > 0
  : !!preview.value?.columns.length && !preview.value.error))

async function finishDatabase() {
  finishing.value = true
  error.value = ''
  const source: DataSourceModel = {
    name: name.value.trim(), originalName: null, description: description.value.trim() || null, kind: 'Database',
    csv: null, fileName: null, columns: [],
    database: {
      provider: provider.value, readOnly: readOnly.value, secret: secret.value.trim(),
      ...(throughKind.value ? { connector: throughKind.value.kind, credential: throughCredential.value || null } : {})
    }
  }
  try {
    // The connection first: without the environment's Vault there's nothing to connect with.
    if (throughKind.value)
      await api.saveDatabaseLocation(props.projectId, session.environment, source.database!.secret, throughKind.value.kind, throughSettings.value,
        settingsDescription(source.name))
    else
      await api.setSecret(props.projectId, session.environment, source.database!.secret, secretDescription(source.name), connectionString.value.trim())
    await changeDraft(props.projectId, document => { document.dataSources.push(source) })
    toast.add({
      title: `${source.name} is in the Models draft.`, color: 'success', icon: 'database-share',
      description: `Its connection ${throughKind.value ? 'settings are' : 'string is'} in ${environmentName(session.environment)}'s Vault. Save in Models to add it to the project.`
    })
    await load()
    // Straight on to its tables.
    router.replace({ query: { ...route.query, new: undefined, tables: source.name } })
  } catch (e) {
    error.value = errorText(e, 'The data source couldn\'t be added.')
  } finally {
    finishing.value = false
  }
}

/** The Vault again, after a credential was added from the wizard. */
async function refreshSecrets() {
  try {
    const vault = await api.vault(props.projectId, session.environment)
    secrets.value = vault.secrets
  } catch { /* the list stays as it was */ }
}

async function finish() {
  if (ready.value && family.value === 'Database') return finishDatabase()
  if (!ready.value || !file.value) return
  finishing.value = true
  error.value = ''
  const isWorkbook = kind.value === 'Xlsx'
  const source: DataSourceModel = {
    name: name.value.trim(), originalName: null, description: description.value.trim() || null, kind: kind.value,
    csv: isWorkbook ? null : JSON.parse(JSON.stringify(csv.value)), fileName: file.value.name, columns: isWorkbook ? [] : preview.value!.columns,
    ...(isWorkbook ? {
      xlsx: { ...xlsx.value },
      sheets: workbook.value!.sheets.filter(s => s.columns.length).map(s => ({ name: s.name, columns: s.columns }))
    } : {})
  }
  try {
    await changeDraft(props.projectId, document => {
      const taken = [...document.models.map(m => m.name), ...document.datasets.map(d => d.name)]
      document.dataSources.push(source)
      if (!isWorkbook) {
        const model = draftModel(source, uniqueName(toIdentifier(source.name) || 'Record', taken), textProperty)
        document.models.push(model)
        if (copied.value.includes('')) addToProjectDatabase(document, model)
        return
      }
      // A model per sheet chosen, in the workbook's order, named after its sheet.
      for (const sheet of source.sheets!.filter(s => chosenSheets.value.includes(s.name))) {
        const model = draftModel(source, uniqueName(toIdentifier(sheet.name) || 'Sheet', taken), textProperty, sheet)
        taken.push(model.name)
        document.models.push(model)
        if (copied.value.includes(sheet.name)) taken.push(addToProjectDatabase(document, model))
      }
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
  <input ref="picker" type="file" :accept="pickerAccept" class="d-none" @change="upload">

  <template v-if="!creating">
    <TAlert v-if="unsaved" color="info" icon="info-circle" class="mb-0"
      title="Some changes to data sources aren't saved yet."
      description="They're in the Models draft: save and build there to add them to the project.">
      <template #actions>
        <TButton size="sm" color="info" variant="outline" icon="triangle-square-circle" label="Open Models" :to="`/projects/${projectId}/model`" />
      </template>
    </TAlert>
    <TCard title="Data sources" :subtitle="`Files shown are ${environmentName(session.environment)}'s: each environment has its own.`" flush class="mb-0">
      <template #actions>
        <TButton icon="plus" label="New data source" :disabled="!canEdit" @click="start" />
      </template>
      <TEmpty v-if="current && !rows.length" icon="plug-connected" title="No data sources yet"
        description="A data source brings in data from outside the project's database, such as a CSV file or another database. Its models are built in Models like any other.">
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
        <template #kind-cell="{ row }">
          <div class="d-flex flex-wrap gap-1">
            <TBadge color="neutral" :label="sourceLabel(row.source)" />
            <TBadge v-if="row.source.database?.readOnly" color="info" variant="soft" icon="lock" label="Read-only" />
          </div>
        </template>
        <template #file-cell="{ row }">
          <template v-if="row.source.kind === 'Database'">
            <div class="small font-monospace">{{ row.source.database?.secret }}</div>
            <div v-if="row.source.database?.connector" class="small text-secondary">
              Through {{ databaseKind(row.source.database.connector)?.name ?? row.source.database.connector }}<template v-if="row.source.database.credential">,
              signed in with <code>{{ row.source.database.credential }}</code></template>
            </div>
            <div v-if="vaultMessage" class="small text-secondary">{{ vaultMessage }}</div>
            <div v-else-if="secretOf(row.source)?.hasValue" class="small text-secondary">Set in {{ environmentName(session.environment) }}'s Vault</div>
            <div v-else class="small text-warning">No connection {{ row.source.database?.connector ? 'settings' : 'string' }} in {{ environmentName(session.environment) }}'s Vault yet</div>
          </template>
          <template v-else-if="row.file">
            <div class="small">{{ row.file.fileName }} <span class="text-secondary">· {{ size(row.file.size) }}</span></div>
            <div class="small text-secondary">Uploaded {{ formatDate(row.file.uploadedAt) }}</div>
          </template>
          <span v-else class="small text-secondary">No file in {{ environmentName(session.environment) }} yet</span>
          <div v-if="row.loads.length" class="small" :class="row.loads.some(l => l.fileChanged) ? 'text-warning' : 'text-secondary'">
            You've loaded {{ loadedRows(row).toLocaleString() }} rows{{ row.loads.length > 1 ? ` from ${row.loads.length} sheets` : '' }}{{ row.loads.some(l => l.fileChanged) ? ' from an earlier file' : '' }}
          </div>
        </template>
        <template #actions-cell="{ row }">
          <div class="d-flex justify-content-end gap-1">
            <template v-if="row.source.kind === 'Database'">
              <TButton v-if="canEdit" size="sm" color="neutral" variant="ghost" icon="plug-connected" label="Test" :loading="testingSource === row.source.name"
                :disabled="!secretOf(row.source)?.hasValue" @click="testSaved(row.source)" />
              <TButton v-if="canEdit" size="sm" color="neutral" variant="ghost" icon="table-import" label="Tables"
                :disabled="!secretOf(row.source)?.hasValue" title="Read its tables and views into models" @click="openTables(row.source)" />
              <TButton v-if="canEdit" size="sm" color="neutral" variant="ghost" icon="settings" label="Connection" @click="editConnection(row.source)" />
            </template>
            <template v-else>
              <TButton v-if="canEdit" size="sm" color="neutral" variant="ghost" icon="upload" :loading="uploading === row.source.name"
                :label="row.file ? 'Replace file' : 'Upload file'" @click="pickFile(row.source)" />
              <TButton v-if="canEdit" size="sm" color="neutral" :variant="selected === row ? 'soft' : 'ghost'" icon="table" label="Data"
                @click="openData(selected === row ? undefined : row.source.name)" />
            </template>
            <TButton size="sm" color="neutral" variant="ghost" icon="triangle-square-circle" :label="modelLabel(row)"
              :to="{ path: `/projects/${projectId}/model`, query: { source: row.source.name } }" />
            <TButton v-if="canEdit" size="sm" color="error" variant="ghost" icon="trash" aria-label="Remove" @click="remove(row)" />
          </div>
        </template>
      </TTable>
    </TCard>
    <DatabaseTablesModal v-if="canEdit" v-model:open="tablesOpen" :project-id="projectId" :source="tablesFor" :document="current" @added="load" />
    <TModal v-model:open="editOpen" :title="`${editing?.name}'s connection`" size="lg">
      <div v-if="editing?.database" class="vstack gap-3">
        <template v-if="editing.database.connector">
          <TSkeleton v-if="editLoading" :lines="3" />
          <TAlert v-else-if="!editKind" color="warning" icon="alert-triangle" class="mb-0"
            :title="`${environmentName(session.environment)} doesn't know the ${editing.database.connector} database kind.`"
            description="Is its connector added and built? The connection's form comes from it." />
          <ConnectorDatabaseForm v-else v-model:settings="editSettings" v-model:credential="editCredential" :project-id="projectId"
            :kind="editKind" :secrets="secrets" @credential-added="loadSecrets" />
          <p v-if="editKind && editCredential !== (editing.database.credential ?? '')" class="small text-secondary mb-0">
            The credential is part of the model: it changes in the Models draft, and takes effect when you save there.
          </p>
        </template>
        <ConnectionStringField v-else v-model="editString" :project-id="projectId" :provider="editing.database.provider"
          :secret="secretOf(editing)?.hasValue ? editing.database.secret : null" label="New connection"
          :description="`Replaces ${environmentName(session.environment)}'s value of the Vault secret ${editing.database.secret}. Leave it blank to keep it; Test then tries the one saved.`" />
        <TRadioGroup v-model="editAccess" :items="accessItems" variant="cards" :columns="2" legend="Access" />
        <p v-if="editReadOnly !== editing.database.readOnly" class="small text-secondary mb-0">
          The access is part of the model: it changes in the Models draft, and takes effect when you save there.
        </p>
        <TAlert v-if="editError" color="error" :title="editError" class="mb-0" />
      </div>
      <template #footer>
        <TButton color="neutral" label="Cancel" @click="editOpen = false" />
        <TButton icon="check" label="Save" :loading="editSaving"
          :disabled="editing?.database?.connector
            ? !editKind || editLoading || databaseMissing(editKind, editSettings, editCredential).length > 0
            : !editString.trim() && editReadOnly === editing?.database?.readOnly" @click="saveConnection" />
      </template>
    </TModal>
    <DataSourceLoadCard v-if="selected && canEdit" :project-id="projectId" :source="selected.source" :models="selected.models"
      :file="selected.file" :loads="selected.loads" :can-edit="canEdit" @changed="loaded" @close="openData(undefined)" />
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
        <template v-else-if="family === 'Database'">
          <TRadioGroup v-model="provider" :items="providerItems" variant="cards" :columns="2" legend="Database" />
          <TRadioGroup v-if="providerKinds.length" v-model="through" :items="throughItems" variant="cards" :columns="2" legend="How it connects" />
        </template>
        <div class="d-flex justify-content-between">
          <TButton color="neutral" variant="ghost" label="Cancel" @click="cancel" />
          <TButton trailing-icon="arrow-right" label="Next" :disabled="family === 'Api'" @click="step = 1" />
        </div>
      </div>

      <div v-else-if="step === 1 && family === 'Database'" class="vstack gap-4">
        <div>
          <h3 class="mb-1">Connection</h3>
          <p class="text-secondary mb-0">
            How Gears reaches the {{ providerLabels[provider] }} database from {{ environmentName(session.environment) }}. Each environment has its own
            connection string; the others are set from this page when you switch to them. Gears never changes the database's tables.
          </p>
        </div>
        <ConnectorDatabaseForm v-if="throughKind" v-model:settings="throughSettings" v-model:credential="throughCredential"
          :project-id="projectId" :kind="throughKind" :secrets="secrets" @tested="r => tested = r" @credential-added="refreshSecrets" />
        <ConnectionStringField v-else v-model="connectionString" :project-id="projectId" :provider="provider" @tested="r => tested = r" />
        <TRadioGroup v-model="access" :items="accessItems" variant="cards" :columns="2" legend="Access" />
        <p class="small text-secondary mb-0">
          For a read-only connection, a login that can only read is safest. Seeing the tables needs only a login that reads the database's catalog.
        </p>
        <div class="d-flex justify-content-between">
          <TButton color="neutral" icon="arrow-left" label="Back" @click="step = 0" />
          <TButton trailing-icon="arrow-right" :label="tested ? 'Next' : 'Next without testing'" :disabled="!connectionReady" @click="step = 2" />
        </div>
      </div>

      <div v-else-if="step === 1 && kind === 'Xlsx'" class="vstack gap-4">
        <div>
          <h3 class="mb-1">Workbook options</h3>
          <p class="text-secondary mb-0">How each sheet is read. The next step lists the workbook's sheets and previews them.</p>
        </div>
        <div class="row g-3">
          <div class="col-md-6">
            <TFormField label="Header row" description="The row with the column names. Rows above it, such as a title, are skipped.">
              <TInputNumber v-model="xlsx.headerRow" :min="1" style="width: 9rem" />
            </TFormField>
          </div>
          <div class="col-md-6 small text-secondary">
            <p class="mb-2">A sheet with an Excel Table is read from the table: its own header row and columns, whatever the header row here.</p>
            <p class="mb-0">Columns are read by position from the first header, and empty rows are skipped. Cells keep their types: numbers, dates and yes/no values convert straight to the model's types.</p>
          </div>
        </div>
        <div class="d-flex justify-content-between">
          <TButton color="neutral" icon="arrow-left" label="Back" @click="step = 0" />
          <TButton trailing-icon="arrow-right" label="Next" :disabled="!(xlsx.headerRow >= 1)" @click="step = 2" />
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

      <div v-else-if="family === 'Database'" class="vstack gap-4">
        <div>
          <h3 class="mb-1">Details</h3>
          <p class="text-secondary mb-0">
            Its tables and views become models in Models, read from the database itself. {{ readOnly ? 'Read-only' : 'Read and write' }},
            on {{ providerLabels[provider] }}.
          </p>
        </div>
        <div class="row g-3">
          <div class="col-md-6">
            <TFormField label="Name" required :error="nameError"
              :description="name.trim() && !nameError ? `Its models implement ${sourceInterface(name)}.` : 'Also names the record interface of its models.'">
              <TInput v-model="name" required maxlength="60" placeholder="CRM Database" />
            </TFormField>
          </div>
          <div class="col-md-6">
            <TFormField label="Description">
              <TTextarea v-model="description" :rows="2" placeholder="What the data is, and where it comes from" />
            </TFormField>
          </div>
          <div class="col-md-6">
            <TFormField label="Vault secret" required :error="secretError"
              :description="`Holds each environment's connection ${throughKind ? 'settings' : 'string'}. Every environment uses this name, with its own value.`">
              <TInput v-model="secret" class="font-monospace" maxlength="100" placeholder="CrmDatabase.ConnectionString"
                @update:model-value="secretEdited = true" />
            </TFormField>
          </div>
          <div class="col-md-6 small">
            <TAlert v-if="vaultMessage" color="warning" icon="alert-triangle" class="mb-0" :title="`${environmentName(session.environment)}'s Vault can't be written yet.`"
              :description="vaultMessage" />
            <TAlert v-else-if="secretTaken" color="warning" icon="alert-triangle" class="mb-0"
              :title="`${environmentName(session.environment)}'s Vault already has ${secretTaken.name}.`"
              :description="`Its value is replaced with this connection ${throughKind ? 'settings' : 'string'}. Choose another name to keep it.`" />
          </div>
        </div>
        <div class="d-flex justify-content-between">
          <TButton color="neutral" icon="arrow-left" label="Back" @click="step = 1" />
          <TButton icon="check" label="Add the database" :disabled="!ready || !!vaultMessage" :loading="finishing" @click="finish" />
        </div>
      </div>

      <div v-else class="vstack gap-4">
        <div>
          <h3 class="mb-1">Details</h3>
          <p class="text-secondary mb-0">The file is stored in {{ environmentName(session.environment) }}'s Project Database once the data source is saved; each environment uploads its own.</p>
        </div>
        <TFileUpload v-if="kind === 'Xlsx'" v-model="file" :accept="xlsxAccept" label="Drop the workbook here or click to choose"
          description="An .xlsx file, read with the options from the last step." />
        <TFileUpload v-else v-model="file" :accept="csvAccept" label="Drop the CSV file here or click to choose"
          description="It's read with the options from the last step." />
        <TAlert v-if="readError" color="error" :title="readError" class="mb-0" />
        <template v-if="kind === 'Xlsx' && workbook">
          <TAlert v-if="workbook.error" color="error" title="The file can't be read as a workbook." :description="workbook.error" class="mb-0" />
          <TAlert v-else-if="!sheetTabs.length" color="warning" title="No sheet has a header row."
            description="Check the header row in the last step, or the workbook." class="mb-0" />
          <template v-else>
            <div>
              <div class="form-label mb-1">Sheets</div>
              <p class="small text-secondary mb-2">Each sheet you choose becomes a model, named after it. You can add the others as models later in Models.</p>
              <div class="vstack gap-1">
                <div v-for="sheet in workbook.sheets.filter(s => s.columns.length)" :key="sheet.name" class="d-flex align-items-start gap-3">
                  <TCheckbox :model-value="chosenSheets.includes(sheet.name)" :label="sheet.name" class="mb-0"
                    :description="`${sheet.columns.length} columns, ${sheet.rowCount.toLocaleString()} rows${sheet.table ? ` · the Excel Table ${sheet.table}` : ''}`"
                    @update:model-value="(on: boolean) => toggleSheet(sheet.name, on)" />
                  <TCheckbox v-if="chosenSheets.includes(sheet.name)" class="ms-auto mb-0" label="Also to the Project Database"
                    :model-value="copied.includes(sheet.name)" @update:model-value="(on: boolean) => toggleCopy(sheet.name, on)" />
                </div>
              </div>
              <p class="small text-secondary mt-2 mb-0">
                A model also added to the Project Database gets a copy there, with its own class and table: pipelines store its records in it.
              </p>
              <p v-if="emptySheets.length" class="small text-secondary mt-2 mb-0">Not listed, with nothing on their header row: {{ emptySheets.join(', ') }}.</p>
            </div>
            <div>
              <TTabs v-model="shownSheet" :items="sheetTabs" size="sm" class="mb-2" />
              <div class="small text-secondary mb-2">The first rows of {{ shownSheet }}, as the app will read them:</div>
              <div class="table-responsive border rounded">
                <TTable :rows="shownRows" :columns="shownColumns" row-key="id" class="mb-0" />
              </div>
            </div>
          </template>
        </template>
        <template v-else-if="preview">
          <TAlert v-if="preview.error" color="error" title="The file can't be read with these options." :description="preview.error" class="mb-0" />
          <TAlert v-else-if="!preview.columns.length" color="warning" title="No columns found." description="Check the options: rows to skip, the separator and the header row." class="mb-0" />
          <div v-else>
            <div class="small text-secondary mb-2">
              {{ preview.columns.length }} columns. The first rows, as the app will read them:
            </div>
            <div class="table-responsive border rounded">
              <TTable :rows="previewRows" :columns="previewColumns" row-key="id" class="mb-0" />
            </div>
            <TSwitch v-model="copiedOne" class="mt-3 mb-0" label="Also add its model to the Project Database"
              description="A copy of the model in the Project Database, with its own class and table: pipelines store the file's records in it." />
          </div>
        </template>
        <div class="row g-3">
          <div class="col-md-6">
            <TFormField label="Name" required :error="nameError"
              :description="name.trim() && !nameError ? `Its ${kind === 'Xlsx' ? 'models implement' : 'model implements'} ${sourceInterface(name)}.` : `Also names the record interface of its ${kind === 'Xlsx' ? 'models' : 'model'}.`">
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
          <TButton icon="check" :label="kind === 'Xlsx' && chosenSheets.length > 1 ? 'Create and build the models' : 'Create and build the model'"
            :disabled="!ready" :loading="finishing" @click="finish" />
        </div>
      </div>
    </TCard>
  </template>
</template>
