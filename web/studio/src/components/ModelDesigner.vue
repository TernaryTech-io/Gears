<script setup lang="ts">
// The Model Builder: the project's models in the section's panel (every one implements the
// project's base interface, such as IOnlineShop), the selected model's properties and relations as one list you can reorder,
// each with its kind (Text, Number, …, Has many) and the main choice for that kind, and an inspector
// for the selected one (the same kind and choice, with the rest of its settings), docked beside the
// list or as a slide-over. Save actions go in the project
// page's header. Edits are a draft, kept in the browser across tabs and reloads, until they're saved
// (which builds and commits). With `mode="datasets"` it's the Datasets section instead: the datasets
// in the panel and the selected one's settings, on the same draft, saved the same way. A Data
// Source select above "New model" picks whose models are listed: the Project Database's, or an
// external data source's (a CSV file has one model, a workbook a model per sheet; values only: no
// relations or datasets).
import { computed, nextTick, onMounted, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { createReusableTemplate, useLocalStorage } from '@vueuse/core'
import { useToast } from '@ternarytech-io/gears-ui'
import type { PanelListItem, TabItem } from '@ternarytech-io/gears-ui'
import TAdvancedSelect from '@ternarytech-io/gears-ui/components/TAdvancedSelect.vue'
import TSortable from '@ternarytech-io/gears-ui/components/TSortable.vue'
import {
  api, ApiError, errorText, formats,
  type BuildRun, type SampleState, type DatasetModel, type ModelChange, type ModelDocument, type ModelIssue,
  type ProjectModel, type PropertyModel, type PropertyType, type RecordModel, type RelationModel, type TextFormat
} from '../api'
import { checkValue, typeLabel } from '../values'
import { identifierProblem, toIdentifier } from '../casing'
import {
  applyKind, arrayTypes, dateTypes, defaultTextLength, fileAccepts, kindItems, kindOf, numberTypes, textFormats,
  type PropertyKind, type ValueKind
} from '../propertyKinds'
import { session } from '../session'
import { apiAddress, apiBase, interfaceSegment } from '../apiAddress'
import { addToProjectDatabase, copyDiffers, draftModel, isDocumentProvider, projectCopyOf, projectDatabase, shapesList, updateCopy, relationKindLabel, sourceColumns, sourceIcon, sourceInterface, sourceLabel } from '../dataSources'
import { draftKey as draftKeyOf, normalize, readDraft as readStoredDraft, type Draft } from '../modelDraft'
import BuildLog from './BuildLog.vue'
import SaveBuildGroup from './SaveBuildGroup.vue'
import { projectSaved } from '../projectBuild'
import DatasetEditor from './DatasetEditor.vue'
import PropertyFormTab from './PropertyFormTab.vue'
import PropertyConversionsTab from './PropertyConversionsTab.vue'
import SchemaCheckModal from './SchemaCheckModal.vue'
import ModelImportDialog from './ModelImportDialog.vue'
import ModelAccessDialog from './ModelAccessDialog.vue'
import ExportPieceModal from './sharing/ExportPieceModal.vue'
import ImportPieceModal from './sharing/ImportPieceModal.vue'
import AiChatPanel from './ai/AiChatPanel.vue'
import { useAiStatus } from './ai/aiStatus'

const props = withDefaults(defineProps<{ projectId: string; mode?: 'models' | 'datasets' }>(), { mode: 'models' })
const router = useRouter()
const route = useRoute()
const emit = defineEmits<{ saved: [] }>()

type Member = { kind: 'property'; index: number } | { kind: 'relation'; index: number }
/** A line of the list: a property or relation, by its place in its own list. */
interface Row { key: string; kind: 'property' | 'relation'; index: number }

const model = ref<ProjectModel | null>(null)
const doc = ref<ModelDocument>({ baseCommit: null, interface: null, models: [], datasets: [], dataSources: [] })
const saved = ref('')
const sel = ref<{ m: number | null; member: Member | null }>({ m: null, member: null })
const modelSearch = ref('')
const inspectorTab = ref<'properties' | 'form' | 'conversions'>('properties')
// The selected model's access per User Group, in a dialog of its own (it saves without a build).
const accessOpen = ref(false)
const issues = ref<ModelIssue[]>([])
const error = ref('')
const changes = ref<ModelChange[]>([])
const needsConfirmation = ref(false)
const acknowledged = ref(false)
const message = ref('')
const reviewOpen = ref(false)
const buildOpen = ref(false)
const runId = ref<string | null>(null)
const runDone = ref(false)
const busy = ref(false)
/** Rows with their advanced number settings open, by row key. */
const advanced = reactive(new Set<string>())
/** The inspector beside the list, or sliding over the page (remembered per browser). */
const inspectorMode = useLocalStorage<'docked' | 'slideover'>('gears.model-inspector', 'docked')

const dirty = computed(() => JSON.stringify(doc.value) !== saved.value)
const canEdit = computed(() => model.value?.canEdit === true && !(runId.value && !runDone.value))
const record = computed<RecordModel | undefined>(() => sel.value.m === null ? undefined : doc.value.models[sel.value.m])
/**
 * Where the selected environment's API serves the selected model (or, with none, the data source's
 * models) to an Api Key: /{environment}/api/{interface}/{model} (apiAddress.ts).
 */
const apiInterface = computed(() => (selectedSource.value ? sourceInterface(selectedSource.value.name) : doc.value.interface))
const apiExample = computed(() => !apiInterface.value || isShapes.value ? null
  : record.value ? apiAddress(session.environment, apiInterface.value, record.value.name)
  : `${apiBase(session.environment)}/${interfaceSegment(apiInterface.value)}/{model}`)
const property = computed<PropertyModel | undefined>(() => sel.value.member?.kind === 'property' ? record.value?.properties[sel.value.member.index] : undefined)
const relation = computed<RelationModel | undefined>(() => sel.value.member?.kind === 'relation' ? record.value?.relations[sel.value.member.index] : undefined)
/** The selected property or relation's line. */
const selectedRow = computed<Row | null>(() => {
  const member = sel.value.member
  return member && (property.value || relation.value) ? { key: `${member.kind}:${member.index}`, ...member } : null
})
const allModels = computed(() => doc.value.models.map(m => m.name).filter(Boolean))
/** The Project Database's models: what relations can link to. */
const projectModels = computed(() => doc.value.models.filter(m => !m.source && !m.shape).map(m => m.name).filter(Boolean))

// ---- Data sources: whose models are listed ----
const externalSources = computed(() => doc.value.dataSources ?? [])
/** The selected data source's name; empty for the Project Database. */
const source = computed<string>({
  get: () => typeof route.query.source === 'string' && (route.query.source === shapesList || externalSources.value.some(s => s.name === route.query.source)) ? route.query.source : '',
  set: name => { router.replace({ query: { ...route.query, source: name || undefined, model: undefined } }) }
})
const selectedSource = computed(() => externalSources.value.find(s => s.name === source.value))
/** Whether the list is the shapes: structures only, such as a pipeline's target, with no table. */
const isShapes = computed(() => source.value === shapesList)
/** The selected data source model's Project Database copy (Add to the Project Database), if it has one. */
const copyOfRecord = computed(() => record.value?.source ? projectCopyOf(doc.value, record.value) : undefined)
function addCopy() {
  if (record.value) addToProjectDatabase(doc.value, record.value)
}
/** Shows the copy, among the Project Database's models. */
async function openCopy() {
  const name = copyOfRecord.value?.name
  if (!name) return
  pickSource(projectDatabase)
  await nextTick()
  select(doc.value.models.findIndex(m => m.name === name))
}
// A copy that's never been saved follows its data source model (whose types are often still being set).
watch(() => JSON.stringify(doc.value.models.filter(m => m.source && m.projectModel).map(m => [m.name, m.properties])), () => {
  for (const model of doc.value.models.filter(m => m.source && m.projectModel)) {
    const copy = projectCopyOf(doc.value, model)
    if (copy && !copy.originalName && copyDiffers(model, copy)) updateCopy(model, copy)
  }
})
/** Whether a model is listed under the selected data source (the shapes under Shapes, and only there). */
const listed = (m: RecordModel) => isShapes.value ? !!m.shape : !m.shape && (m.source ?? '') === source.value
/**
 * A database's models follow its schema (Database Data Sources): their columns' types, lengths,
 * nullability, keys and indexes can't be changed here, only read again (Check again). Names,
 * labels, descriptions and form settings are the Builder's.
 */
const schemaLocked = computed(() => selectedSource.value?.kind === 'Database')
/** Whether the schema's parts of the selected model can be changed. */
const schemaEdit = computed(() => canEdit.value && !schemaLocked.value)
const checkOpen = ref(false)
/**
 * Check again's result: the source's models, in their order in the document, replaced, and any it
 * adds after them (a document database's new embedded models).
 */
function acceptCheck(updated: RecordModel[]) {
  const at = doc.value.models.map((m, i) => ({ m, i })).filter(({ m }) => m.source === source.value)
  at.forEach(({ i }, k) => { if (updated[k]) doc.value.models[i] = updated[k] })
  for (const extra of updated.slice(at.length)) doc.value.models.push({ ...extra, source: source.value })
  select(sel.value.m)
}
/** Whether the selected source keeps documents (MongoDB, LiteDB, Azure Cosmos DB): collections, whose documents embed models. */
const documentSource = computed(() => isDocumentProvider(selectedSource.value?.database?.provider))
/** Whether a relation is an embedded model's, saved inside the record's documents. */
const embeds = (r: RelationModel) => r.kind === 'EmbedsOne' || r.kind === 'EmbedsMany'
/** What a database's property reads: its column, the database's type, its place in the key. */
function columnOf(p: PropertyModel) {
  const key = p.key == null ? '' : ` · key${(record.value?.properties.filter(x => x.key != null).length ?? 0) > 1 ? ` ${p.key + 1}` : ''}${p.generated === 'Database' ? ', made by the database' : ''}`
  return `${p.storedName ?? p.name}${p.storeType ? ` (${p.storeType})` : ''}${key}`
}
function pickSource(value: unknown) {
  source.value = value === projectDatabase ? '' : String(value ?? '')
}
const sourceItems = computed(() => [
  { value: projectDatabase, label: 'Project Database', description: model.value?.provider, icon: 'database' },
  ...externalSources.value.map(s => ({ value: s.name, label: s.name, description: sourceLabel(s), icon: sourceIcon(s) })),
  { value: shapesList, label: 'Shapes', description: 'Structures only: no table', icon: 'shape' }
])
/** The models in the selected data source, with their positions in the document. */
const sourceModels = computed(() => doc.value.models.map((m, index) => ({ m, index })).filter(({ m }) => listed(m)))
/** A workbook's sheets no model reads yet: "New model" drafts the first. */
const freeSheets = computed(() => selectedSource.value?.kind === 'Xlsx'
  ? (selectedSource.value.sheets ?? []).filter(s => !sourceModels.value.some(({ m }) => m.sheet === s.name))
  : [])
/** A CSV file holds one record type, so it has one model; a workbook has one per sheet. */
const canAddModel = computed(() => canEdit.value && !(selectedSource.value && (selectedSource.value.kind === 'Database'
  ? true
  : selectedSource.value.kind === 'Xlsx'
    ? !freeSheets.value.length
    : sourceModels.value.length)))
const addModelTitle = computed(() => !selectedSource.value || canAddModel.value ? undefined
  : selectedSource.value.kind === 'Database' ? (documentSource.value
    ? 'A document database\'s models are its collections, and the parts their documents embed, read from the database itself.'
    : 'A database\'s models are its tables and views, read from the database itself.')
  : selectedSource.value.kind === 'Xlsx' ? 'Every sheet of the workbook has a model.' : 'A CSV file has one model.')
watch(source, () => {
  modelSearch.value = ''
  select(sourceModels.value[0]?.index ?? null)
})
const modelPath = computed(() => sel.value.m === null ? '' : `models[${sel.value.m}]`)
const memberPath = computed(() => sel.value.member
  ? `${modelPath.value}.${sel.value.member.kind === 'property' ? 'properties' : 'relations'}[${sel.value.member.index}]` : '')
const models = computed(() => doc.value.models)

// ---- Drafts: unsaved edits survive tab switches and reloads ----
const draftKey = () => draftKeyOf(props.projectId)
/** A draft made on an older commit than the server's: offered, not applied. */
const staleDraft = ref<Draft | null>(null)
const restored = ref<string | null>(null)
const readDraft = () => readStoredDraft(props.projectId)
function writeDraft() {
  // A stale draft stays stored until it's restored or discarded.
  if (!dirty.value && staleDraft.value) return
  try {
    if (dirty.value) localStorage.setItem(draftKey(), JSON.stringify({ baseCommit: saved.value ? JSON.parse(saved.value).baseCommit : null, document: doc.value, at: new Date().toISOString() }))
    else localStorage.removeItem(draftKey())
  } catch { /* storage unavailable: the draft lives only in memory */ }
}
function clearDraft() {
  try { localStorage.removeItem(draftKey()) } catch { /* nothing to clear */ }
  staleDraft.value = null
  restored.value = null
}
watch(doc, writeDraft, { deep: true })

async function load() {
  error.value = ''
  issues.value = []
  try {
    model.value = await api.model(props.projectId)
    normalize(model.value.document)
    saved.value = JSON.stringify(model.value.document)
    const draft = readDraft()
    if (draft && draft.baseCommit === model.value.document.baseCommit && JSON.stringify(draft.document) !== saved.value) {
      doc.value = { ...draft.document, interface: model.value.document.interface }
      restored.value = draft.at
    } else {
      doc.value = model.value.document
      staleDraft.value = draft && JSON.stringify(draft.document) !== saved.value ? draft : null
    }
    // Drafts from before datasets (or their values) or data sources have none.
    normalize(doc.value)
    if (sel.value.m !== null && sel.value.m >= doc.value.models.length) select(null)
    if (sel.value.m !== null && !listed(doc.value.models[sel.value.m])) select(null)
    const linked = doc.value.models.findIndex(m => m.name === route.query.model)
    if (linked >= 0) select(linked)
    if (sel.value.m === null && sourceModels.value.length) select(sourceModels.value[0].index)
    if (selectedDataset.value !== null && selectedDataset.value >= doc.value.datasets.length) selectedDataset.value = null
    if (selectedDataset.value === null && doc.value.datasets.length) selectedDataset.value = 0
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'The model could not be loaded.'
  }
}
onMounted(load)

// The storages a File property can keep its files in (Development's, as the Model Builder edits Development).
const storageNames = ref<string[]>([])
onMounted(async () => { storageNames.value = (await api.storages(props.projectId, 'development').catch(() => null))?.storages.map(s => s.storage.name) ?? [] })
/** The project's File Categories, for a file type's category (the reserved ones hold only the system's own types). */
const categoryNames = ref<string[]>([])
onMounted(async () => { categoryNames.value = (await api.fileCategories(props.projectId).catch(() => null))?.categories.map(c => c.name) ?? [] })
function storageItems(p: PropertyModel) {
  const current = p.form?.storage
  const names = current && !storageNames.value.includes(current) ? [current, ...storageNames.value] : storageNames.value
  return [{ label: 'App files (the Project Database)', value: '' },
    ...names.map(n => ({ label: n, value: n, description: storageNames.value.includes(n) ? undefined : 'Not on the Storages page' }))]
}

// ---- Selection and tree ----
function select(m: number | null, member: Member | null = null) {
  sel.value = { m, member }
}
function selectRow(row: Row) {
  select(sel.value.m, { kind: row.kind, index: row.index })
}
function isSelected(row: Row) {
  const member = sel.value.member
  return member?.kind === row.kind && member.index === row.index
}
/** The models matching the search, with their positions. */
const visibleModels = computed(() => sourceModels.value
  .filter(({ m }) => m.name.toLowerCase().includes(modelSearch.value.trim().toLowerCase())))
const modelItems = computed<PanelListItem<number>[]>(() => visibleModels.value.map(({ m, index }) => ({
  value: index, label: m.name || 'Unnamed model', icon: m.shape ? 'shape' : m.fileType ? 'file-description' : m.embedded ? 'box-model-2' : 'table',
  trailing: String(m.properties.length + m.relations.length),
  description: m.embedded ? 'Embedded' : undefined,
  invalid: hasIssueUnder(`models[${index}]`)
})))
/** The list in two groups when there are file types: the models, then the file types (whose records describe files). */
const modelGroups = computed(() => {
  const fileTypes = new Set(visibleModels.value.filter(({ m }) => m.fileType).map(({ index }) => index))
  if (!fileTypes.size) return [{ label: null, items: modelItems.value }]
  return [
    { label: 'Models', items: modelItems.value.filter(i => !fileTypes.has(i.value)) },
    { label: 'File types', items: modelItems.value.filter(i => fileTypes.has(i.value)) }
  ].filter(g => g.items.length)
})

// ---- The list: properties and relations in one order ----
function memberOf(row: Row): PropertyModel | RelationModel {
  return row.kind === 'property' ? record.value!.properties[row.index] : record.value!.relations[row.index]
}
/** The model's properties and relations by position; reordering the list renumbers them. */
const rows = computed<Row[]>({
  get: () => {
    const r = record.value
    if (!r) return []
    return [
      ...r.properties.map((p, index) => ({ key: `property:${index}`, kind: 'property' as const, index, position: p.position })),
      ...r.relations.map((x, index) => ({ key: `relation:${index}`, kind: 'relation' as const, index, position: x.position }))
    ]
      .map((row, order) => ({ ...row, order }))
      .sort((a, b) => (a.position ?? Number.MAX_SAFE_INTEGER) - (b.position ?? Number.MAX_SAFE_INTEGER) || a.order - b.order)
      .map(({ key, kind, index }) => ({ key, kind, index }))
  },
  set: ordered => { ordered.forEach((row, i) => { memberOf(row).position = i }) }
})
/** The position after the last member. */
function nextPosition(r: RecordModel) {
  return Math.max(-1, ...r.properties.map(p => p.position ?? -1), ...r.relations.map(x => x.position ?? -1)) + 1
}
function rowKind(row: Row): PropertyKind {
  if (row.kind === 'property') return kindOf(record.value!.properties[row.index])
  const r = record.value!.relations[row.index]
  return datasetOf(r) ? 'Dataset' : r.kind
}
function rowInvalid(row: Row) {
  return hasIssueUnder(`${modelPath.value}.${row.kind === 'property' ? 'properties' : 'relations'}[${row.index}]`)
}

// ---- Editing ----
function newProperty(name: string, position: number | null = null): PropertyModel {
  return { name, originalName: null, type: 'String', array: false, textFormat: null, position, nullable: true, required: false,
    maxLength: defaultTextLength, precision: null, scale: null, default: null, label: null, description: null, format: null,
    indexed: false, unique: false, storedName: null }
}
function newRelation(name: string, kind: RelationModel['kind'], owner: string, position: number | null): RelationModel {
  return { name, originalName: null, kind, target: projectModels.value.find(n => n !== owner) ?? projectModels.value[0] ?? '',
    inverseProperty: null, inverseRelation: null, storeAsCollection: false, position }
}
function uniqueName(base: string, taken: string[]) {
  let name = base
  for (let i = 2; taken.includes(name); i++) name = `${base}${i}`
  return name
}
function addModel() {
  modelSearch.value = ''
  if (!canAddModel.value) return
  // A workbook's next model reads the first sheet no model reads yet, drafted from its columns.
  const sheet = freeSheets.value[0]
  if (selectedSource.value && sheet) {
    doc.value.models.push(draftModel(selectedSource.value, uniqueName(toIdentifier(sheet.name) || 'Sheet', allModels.value), newProperty, sheet))
    select(doc.value.models.length - 1)
    return
  }
  if (isShapes.value) {
    doc.value.models.push({ name: uniqueName('NewShape', allModels.value), originalName: null, description: null, storedName: null, shape: true, properties: [], relations: [] })
    select(doc.value.models.length - 1)
    return
  }
  doc.value.models.push({ name: uniqueName('NewModel', allModels.value), originalName: null, description: null, storedName: null,
    ...(source.value ? { source: source.value } : {}), properties: [], relations: [] })
  select(doc.value.models.length - 1)
}
// ---- New from file: models read from a CSV or workbook, reviewed, then added to the draft ----
const importOpen = ref(false)
// Export and Import (Project-Export-Plan step 5): the model selected, as saved, and what it uses; or an export into the project.
const exportOpen = ref(false)
const importPieceOpen = ref(false)
// Ask AI (AI-Studio-Plan step 3): a chat that works on the models, offered while AI is the builder's to use.
const aiStatus = useAiStatus()
const aiOpen = ref(false)
const aiContext = computed(() => props.mode === 'datasets'
  ? `The Model Builder's datasets${selectedDataset.value !== null && doc.value.datasets[selectedDataset.value] ? `, with the dataset ${doc.value.datasets[selectedDataset.value]!.name} open` : ''}.`
  : `The Model Builder${record.value ? `, with the model ${record.value.name} open` : ''}.`)
// It works on what's saved, so the builder's own changes come first.
// Sample data (step 5): records the AI wrote, loaded into Development at a build; loaded again on asking.
const toast = useToast()
const samples = ref<SampleState | null>(null)
onMounted(readSamples)
const loadingSamples = ref(false)
async function readSamples() {
  const state = await api.samples(props.projectId).catch(() => null)
  samples.value = Array.isArray(state?.models) ? state : null
}
async function loadSamples() {
  loadingSamples.value = true
  try {
    const loaded = await api.loadSamples(props.projectId)
    toast.add({ title: `Loaded the sample data: ${loaded.summary}.`, color: 'success', icon: 'check' })
    await readSamples()
  } catch (e) {
    toast.add({ title: errorText(e, 'The sample data couldn\'t be loaded.'), color: 'error', icon: 'alert-triangle' })
  } finally {
    loadingSamples.value = false
  }
}
const samplesText = computed(() => samples.value?.models.map(m => `${m.model} (${m.records})`).join(', ') ?? '')
const aiBlocked = computed(() => dirty.value ? 'Save or discard your changes first: the AI works on what\'s saved.' : null)
const exportable = computed(() => !!record.value && !source.value && !!model.value?.document.models.some(m => m.name === record.value!.name))
const exportItems = computed(() => record.value ? [{ kind: record.value.shape ? 'shape' : record.value.fileType ? 'fileType' : 'model', name: record.value.name }] : [])
function addImported(models: RecordModel[], datasets: DatasetModel[]) {
  const first = doc.value.models.length
  if (isShapes.value) {
    // A shape from a sample file: its values, without relations (a shape isn't stored).
    for (const m of models) doc.value.models.push({ ...m, name: uniqueName(m.name, allModels.value), shape: true, relations: [],
      properties: m.properties.map(p => ({ ...p, indexed: false, unique: false, key: null })) })
    select(first)
    return
  }
  // The dialog refuses names the project has, so these keep theirs (and the relations to them stay right).
  for (const d of datasets) doc.value.datasets.push(d)
  for (const m of models) doc.value.models.push({ ...m, name: uniqueName(m.name, allModels.value) })
  select(first)
}
function memberNames(r: RecordModel) { return [...r.properties.map(p => p.name), ...r.relations.map(x => x.name)] }
function addProperty() {
  if (!record.value) return
  const added = newProperty(uniqueName('NewProperty', memberNames(record.value)), nextPosition(record.value))
  // A file data source's property reads a column: the next one no property reads yet.
  if (record.value.source) added.column = Math.max(-1, ...record.value.properties.map(p => p.column ?? -1)) + 1
  record.value.properties.push(added)
  const index = record.value.properties.length - 1
  select(sel.value.m, { kind: 'property', index })
  inspectorTab.value = 'properties'
  startRename({ key: `property:${index}`, kind: 'property', index })
}
function addRelation() {
  if (!record.value) return
  record.value.relations.push(newRelation(uniqueName('Related', memberNames(record.value)),
    model.value?.navigations ? 'HasMany' : 'HasOne', record.value.name, nextPosition(record.value)))
  select(sel.value.m, { kind: 'relation', index: record.value.relations.length - 1 })
  inspectorTab.value = 'properties'
}
function removeMember() {
  if (!record.value || !sel.value.member) return
  const list = sel.value.member.kind === 'property' ? record.value.properties : record.value.relations
  const item = list[sel.value.member.index]
  if (item.originalName && !confirm(`Remove ${item.name}? Its stored values are dropped when you save.`)) return
  if (sel.value.member.kind === 'relation') unpair(record.value, record.value.relations[sel.value.member.index])
  list.splice(sel.value.member.index, 1)
  select(sel.value.m)
}
function removeModel() {
  if (!record.value || sel.value.m === null) return
  if (record.value.originalName && !confirm(`Remove ${record.value.name}? Its table and data are dropped when you save.`)) return
  doc.value.models.splice(sel.value.m, 1)
  select(null)
}

/**
 * Gives a line a new kind. A value kind changes the property's type; Has one and Has many make
 * it a relation. Switching between a value and a relation makes a new member (the old one is
 * dropped on save), in the same place in the list.
 */
function setRowKind(row: Row, kind: PropertyKind) {
  const owner = record.value
  if (!owner || kind === rowKind(row)) return
  if (kind === 'Dataset') {
    const first = doc.value.datasets[0]
    if (!first) return
    let r: RelationModel
    if (row.kind === 'property') {
      const p = owner.properties[row.index]
      owner.properties.splice(row.index, 1)
      r = newRelation(p.name, 'HasOne', owner.name, p.position)
      owner.relations.push(r)
      select(sel.value.m, { kind: 'relation', index: owner.relations.length - 1 })
    } else {
      r = owner.relations[row.index]
      unpair(owner, r)
      selectRow(row)
    }
    setDataset(r, first)
    return
  }
  // From a dataset to a relation between models: the first other model.
  if (row.kind === 'relation' && datasetOf(owner.relations[row.index]) && (kind === 'HasOne' || kind === 'HasMany')) {
    const r = owner.relations[row.index]
    r.target = projectModels.value.find(n => n !== owner.name) ?? projectModels.value[0] ?? ''
    r.inverseRelation = null
    r.kind = kind
    selectRow(row)
    return
  }
  const relationKind = kind === 'HasOne' || kind === 'HasMany'
  if (row.kind === 'property' && relationKind) {
    const p = owner.properties[row.index]
    owner.properties.splice(row.index, 1)
    owner.relations.push(newRelation(p.name, kind, owner.name, p.position))
    select(sel.value.m, { kind: 'relation', index: owner.relations.length - 1 })
  } else if (row.kind === 'relation' && relationKind) {
    setKind(owner, owner.relations[row.index], kind)
    selectRow(row)
  } else if (row.kind === 'relation') {
    const r = owner.relations[row.index]
    unpair(owner, r)
    owner.relations.splice(row.index, 1)
    const p = newProperty(r.name, r.position)
    applyKind(p, kind as ValueKind)
    owner.properties.push(p)
    select(sel.value.m, { kind: 'property', index: owner.properties.length - 1 })
  } else {
    applyKind(owner.properties[row.index], kind as ValueKind)
    selectRow(row)
  }
}

/** Required / not null / optional, mapped onto nullable and [Required]. */
function presence(p: PropertyModel) { return p.nullable ? 'optional' : p.required ? 'required' : 'notnull' }
function setPresence(p: PropertyModel, value: string) {
  p.nullable = value === 'optional'
  p.required = value === 'required'
}
function setNumberType(p: PropertyModel, type: PropertyType) {
  p.type = type
  if (type !== 'Decimal') { p.precision = null; p.scale = null }
}
function text(value: string) { return value.trim() === '' ? null : value }
function presenceLabel(p: PropertyModel) {
  return p.array ? 'List' : { required: 'Required', notnull: 'Not null', optional: 'Optional' }[presence(p)]
}
/** The label of a kind's main choice. */
function choiceLabel(row: Row) {
  return ({ HasOne: 'Target model', HasMany: 'Target model', Dataset: 'Dataset', Text: 'Max length', Number: 'Number type', Date: 'Date type', Array: 'Item type', LongText: 'Format', File: 'Accepts' } as Partial<Record<PropertyKind, string>>)[rowKind(row)]
}
/** A File property's accepted files, as the choice shows them: any, images, documents, or extensions typed. */
function acceptOf(p: PropertyModel) {
  const accept = p.form?.accept?.trim() ?? ''
  return accept === '' || accept === 'images' || accept === 'documents' ? accept : 'custom'
}
function setAccept(p: PropertyModel, choice: string) {
  const accept = choice === 'custom' ? (acceptOf(p) === 'custom' ? p.form!.accept! : '.pdf') : choice
  p.form = { ...p.form, accept: accept || null }
}
function setFormSetting(p: PropertyModel, key: 'accept' | 'maxSize' | 'storage', value: string | number | null) {
  p.form = { ...p.form, [key]: value === '' ? null : value }
}
/** Number rows with Double or Decimal have advanced settings. */
function hasAdvanced(p: PropertyModel) { return !p.array && (p.type === 'Double' || p.type === 'Decimal') }
function toggleAdvanced(row: Row) {
  if (advanced.has(row.key)) advanced.delete(row.key)
  else advanced.add(row.key)
}
/** The JSON column type of the project's database, if it has one. */
const jsonColumn = computed(() => ({ PgSql: 'jsonb', MySql: 'json' } as Record<string, string>)[model.value?.provider ?? ''])

// ---- Names: a property is renamed by its label; its code name follows ----
function nameProblem(name: string) { return identifierProblem(name) }
/** A file data source's column, by position, with its header: `column 2 (Last_name)`. */
function columnLabel(p: PropertyModel) {
  const header = sourceColumns(selectedSource.value, record.value)[p.column ?? -1]
  return `column ${p.column}${header && selectedSource.value?.csv?.headerMode !== 'HeaderAbsent' ? ` (${header})` : ''}`
}
function nameHelp(kind: 'model' | 'member', storedName: string | null, p?: PropertyModel) {
  if (p?.column !== undefined && p.column !== null) return `Reads ${columnLabel(p)}, by position: renaming it keeps the column.`
  if (selectedSource.value?.kind === 'Database' && storedName)
    return kind === 'model' ? `Reads ${record.value?.schema ? `${record.value.schema}.` : ''}${storedName}: renaming it keeps the ${record.value?.view ? 'view' : 'table'}.`
      : `Reads the column ${storedName}${p?.storeType ? ` (${p.storeType})` : ''}: renaming it keeps the column.`
  return storedName ? `Stored as ${storedName} (kept from a rename).`
    : kind === 'model' ? 'Type it any way: "order line" becomes OrderLine.' : 'Filled in from the label: "first name" becomes FirstName. Change it to choose another.'
}
const renaming = ref<Row | null>(null)
const nameDraft = ref('')
let nameBefore = ''
function startRename(row: Row) {
  if (!record.value) return
  renaming.value = row
  const member = memberOf(row)
  nameDraft.value = row.kind === 'property' ? ((member as PropertyModel).label || member.name) : member.name
}
function isRenaming(row: Row) { return renaming.value?.key === row.key }
function finishRename() {
  const row = renaming.value
  renaming.value = null
  if (!row || !record.value) return
  if (row.kind === 'property') relabel(record.value.properties[row.index], nameDraft.value)
  else renameRelation(record.value, record.value.relations[row.index], nameDraft.value)
}
/**
 * Sets a property's label from what was typed on its line. The code name follows ("first name" →
 * FirstName) while it still matches the label; once it's been changed by hand, it stays.
 */
function relabel(p: PropertyModel, typed: string) {
  const label = typed.trim()
  if (!label) return
  const follows = p.name === toIdentifier(p.label || p.name)
  if (follows) p.name = toIdentifier(label) || p.name
  p.label = label === p.name ? null : label
}
/** The label typed in the inspector: the same as on the line, except that clearing it keeps the name. */
function setLabel(p: PropertyModel, typed: string) {
  if (typed.trim()) relabel(p, typed)
  else p.label = null
}
/** Remembers the name an inspector field started with, so a rename can follow it. */
function noteName(name: string) { nameBefore = name }
function renameProperty(p: PropertyModel, typed: string) {
  p.name = toIdentifier(typed) || p.name
}
function renameRelation(owner: RecordModel, r: RelationModel, typed: string, before = r.name) {
  r.name = toIdentifier(typed) || r.name
  // The other side names this one: keep it pointing here.
  const partner = models.value.find(m => m.name === r.target)?.relations.find(x => x.name === r.inverseProperty && x.target === owner.name)
  if (partner && partner.inverseProperty === before) partner.inverseProperty = r.name
}
function renameModel(m: RecordModel, typed: string, before = nameBefore) {
  m.name = toIdentifier(typed) || m.name
  if (before && before !== m.name)
    for (const r of models.value.flatMap(x => x.relations)) if (r.target === before) r.target = m.name
}

// ---- Relations: only the shapes Ternary.Data builds ----
/** The relation on the other model that names `r` back, if any. */
function partnerOf(owner: RecordModel, r: RelationModel) {
  if (!r.inverseProperty) return undefined
  return models.value.find(m => m.name === r.target)?.relations.find(x => x.name === r.inverseProperty && x.target === owner.name)
}
/** Whether a `kind` relation can pair with an `other` relation back: one-to-many either way, or many-to-many. */
function canPair(kind: RelationModel['kind'], other: RelationModel['kind']) {
  if (kind === 'HasOne') return other === 'HasMany'
  return other === 'HasOne' || !!model.value?.navigations
}
function pair(owner: RecordModel, r: RelationModel, other: RelationModel) {
  unpair(owner, r)
  r.inverseProperty = other.name
  r.inverseRelation = other.kind === 'HasMany' ? 'ToMany' : 'ToOne'
  other.inverseProperty = r.name
  other.inverseRelation = r.kind === 'HasMany' ? 'ToMany' : 'ToOne'
}
function unpair(owner: RecordModel, r: RelationModel) {
  const partner = partnerOf(owner, r)
  if (partner && partner.inverseProperty === r.name) {
    partner.inverseProperty = null
    partner.inverseRelation = null
  }
  r.inverseProperty = null
  r.inverseRelation = null
}
interface SideOption { label: string; value: string; description?: string }
/** The other side's choices: none, a compatible relation on the target that's free or names this one, or a new one. */
const otherSideItems = computed<SideOption[]>(() => {
  const owner = record.value
  const r = relation.value
  if (!owner || !r) return []
  const target = models.value.find(m => m.name === r.target)
  if (!target) return [{ label: 'None (one-sided)', value: 'none' }]
  const items: SideOption[] = [{ label: 'None (one-sided)', value: 'none' }]
  for (const x of target.relations)
    if (x.target === owner.name && canPair(r.kind, x.kind) && (!x.inverseProperty || x.inverseProperty === r.name))
      items.push({ label: `${target.name}.${x.name}`, value: `use:${x.name}`, description: x.kind === 'HasMany' ? 'has many' : 'has one' })
  const taken = memberNames(target)
  const plural = uniqueName(owner.name.endsWith('s') ? owner.name : `${owner.name}s`, taken)
  if (r.kind === 'HasMany') {
    items.push({ label: `New: ${target.name}.${uniqueName(owner.name, taken)}`, value: 'new:HasOne', description: `each ${target.name} has one ${owner.name}` })
    if (model.value?.navigations)
      items.push({ label: `New: ${target.name}.${plural}`, value: 'new:HasMany', description: 'many-to-many' })
  } else {
    items.push({ label: `New: ${target.name}.${plural}`, value: 'new:HasMany', description: `each ${target.name} has many ${owner.name}` })
  }
  return items
})
const otherSide = computed(() => {
  const owner = record.value
  const r = relation.value
  if (!owner || !r || !r.inverseProperty) return 'none'
  return partnerOf(owner, r) ? `use:${r.inverseProperty}` : 'none'
})
function setOtherSide(value: string) {
  const owner = record.value
  const r = relation.value
  if (!owner || !r) return
  if (value === 'none') return unpair(owner, r)
  const target = models.value.find(m => m.name === r.target)
  if (!target) return
  if (value.startsWith('use:')) {
    const other = target.relations.find(x => x.name === value.slice(4))
    if (other) pair(owner, r, other)
    return
  }
  const kind = value.slice(4) as RelationModel['kind']
  const taken = memberNames(target)
  const name = kind === 'HasOne' ? uniqueName(owner.name, taken) : uniqueName(owner.name.endsWith('s') ? owner.name : `${owner.name}s`, taken)
  const other: RelationModel = { name, originalName: null, kind, target: owner.name, inverseProperty: null, inverseRelation: null, storeAsCollection: false, position: nextPosition(target) }
  target.relations.push(other)
  pair(owner, r, other)
}
function setKind(owner: RecordModel, r: RelationModel, kind: RelationModel['kind']) {
  if (r.kind === kind) return
  unpair(owner, r)
  r.kind = kind
}
function setTarget(owner: RecordModel, r: RelationModel, target: string) {
  if (r.target === target) return
  unpair(owner, r)
  r.target = target
}
// ---- Datasets ----
const datasetNames = computed(() => doc.value.datasets.map(d => d.name))
/** The dataset a relation picks from, if it's one. */
function datasetOf(r: RelationModel): DatasetModel | undefined {
  return doc.value.datasets.find(d => d.name === r.target)
}
/** Points a relation at a dataset, shaped by it: one value, or several. */
function setDataset(r: RelationModel, dataset: DatasetModel) {
  r.target = dataset.name
  r.kind = dataset.multiple ? 'HasMany' : 'HasOne'
  r.inverseProperty = null
  r.inverseRelation = dataset.multiple ? 'ToMany' : 'SingleSided'
}
// A dataset switched between select one and multi-select reshapes the relations using it.
watch(() => doc.value.datasets.map(d => d.multiple), () => {
  for (const r of doc.value.models.flatMap(m => m.relations)) {
    const d = datasetOf(r)
    if (d) setDataset(r, d)
  }
})
const selectedDataset = ref<number | null>(null)
const dataset = computed(() => selectedDataset.value === null ? undefined : doc.value.datasets[selectedDataset.value])
const datasetSearch = ref('')
const datasetItems = computed<PanelListItem<number>[]>(() => doc.value.datasets
  .map((d, index) => ({ d, index }))
  .filter(({ d }) => d.name.toLowerCase().includes(datasetSearch.value.trim().toLowerCase()))
  .map(({ d, index }) => ({
    value: index, label: d.name || 'Unnamed dataset', icon: 'list-details', trailing: d.multiple ? 'many' : 'one',
    invalid: hasIssueUnder(`datasets[${index}]`)
  })))
function addDataset() {
  datasetSearch.value = ''
  doc.value.datasets.push({
    name: uniqueName('NewDataset', [...allModels.value, ...datasetNames.value]), originalName: null, description: null,
    valueType: 'String', multiple: false, allowNew: false, promoteValues: true, sort: 'None', values: []
  })
  selectedDataset.value = doc.value.datasets.length - 1
}
function renameDataset(d: DatasetModel, before: string) {
  d.name = toIdentifier(d.name) || before
  if (before && before !== d.name)
    for (const r of doc.value.models.flatMap(m => m.relations)) if (r.target === before) r.target = d.name
}
function removeDataset() {
  const d = dataset.value
  if (!d || selectedDataset.value === null) return
  const using = doc.value.models.flatMap(m => m.relations.filter(r => r.target === d.name).map(r => `${m.name}.${r.name}`))
  const lines = [`Remove the ${d.name} dataset?`]
  if (using.length) lines.push(`The properties that use it are removed too: ${using.join(', ')}.`)
  if (d.originalName) lines.push('Its table and values are dropped when you save.')
  if (!confirm(lines.join(' '))) return
  for (const m of doc.value.models) m.relations = m.relations.filter(r => r.target !== d.name)
  doc.value.datasets.splice(selectedDataset.value, 1)
  selectedDataset.value = doc.value.datasets.length ? Math.min(selectedDataset.value, doc.value.datasets.length - 1) : null
}
function openModel(name: string) {
  router.push({ path: `/projects/${props.projectId}/model`, query: { model: name } })
}

/** The relationship in words. */
const shape = computed(() => {
  const owner = record.value
  const r = relation.value
  if (!owner || !r) return ''
  const partner = partnerOf(owner, r)
  if (!partner) return r.kind === 'HasMany'
    ? `One-to-many, one-sided: each ${owner.name} has many ${r.target}. ${r.target} doesn't refer back.`
    : `Many-to-one, one-sided: each ${owner.name} refers to one ${r.target}. ${r.target} doesn't list them.`
  if (r.kind === 'HasMany' && partner.kind === 'HasMany') return `Many-to-many: each ${owner.name} has many ${r.target}, and each ${r.target} has many ${owner.name}.`
  return r.kind === 'HasMany'
    ? `One-to-many: each ${owner.name} has many ${r.target}; each ${r.target} has one ${owner.name} (${r.target}.${partner.name}).`
    : `Many-to-one: each ${owner.name} has one ${r.target}; each ${r.target} has many ${owner.name} (${r.target}.${partner.name}).`
})

// ---- Issues ----
function issue(path: string) { return issues.value.find(i => i.path === path)?.message }
function hasIssueUnder(path: string) { return issues.value.some(i => i.path.startsWith(path)) }
function go(path: string) {
  const datasetMatch = /^datasets\[(\d+)\]/.exec(path)
  if (datasetMatch) {
    if (props.mode === 'datasets') selectedDataset.value = Number(datasetMatch[1])
    else router.push(`/projects/${props.projectId}/datasets`)
    return
  }
  const match = /^models\[(\d+)\](?:\.(properties|relations)\[(\d+)\])?/.exec(path)
  if (!match) return
  const member: Member | null = match[2] ? { kind: match[2] === 'properties' ? 'property' : 'relation', index: Number(match[3]) } : null
  select(Number(match[1]), member)
  if (member?.kind === 'property' && /\.conversions(\[|$)/.test(path)) inspectorTab.value = 'conversions'
}

// ---- Saving ----
async function review() {
  error.value = ''
  busy.value = true
  try {
    const result = await api.previewModel(props.projectId, doc.value)
    issues.value = result.issues
    if (result.issues.length > 0) {
      go(result.issues[0].path)
      return
    }
    changes.value = result.changes
    needsConfirmation.value = result.needsConfirmation
    acknowledged.value = false
    message.value = ''
    reviewOpen.value = true
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'The change could not be checked.'
  } finally {
    busy.value = false
  }
}

async function save() {
  busy.value = true
  try {
    // Saved, not built (Project-Build-Plan step 1): Build compiles it and updates the database.
    const result = await api.saveModel(props.projectId, doc.value, false, text(message.value), false)
    reviewOpen.value = false
    clearDraft()
    if (result.run) {
      runId.value = result.run.id
      runKind.value = 'Save'
      runDone.value = false
      buildOpen.value = true
    }
  } catch (e) {
    reviewOpen.value = false
    if (e instanceof ApiError && e.code === 'invalid_model') issues.value = e.body?.issues ?? []
    error.value = e instanceof ApiError ? e.message : 'The model could not be saved.'
  } finally {
    busy.value = false
  }
}

async function finished(run: BuildRun) {
  runDone.value = true
  if (run.status === 'Succeeded' || run.status === 'Warning') {
    await load()
    await projectSaved(props.projectId)
    emit('saved')
  }
}

// ---- The status: built, or saved and waiting for Build (the shared [ Save | Build | Discard ]) ----
const runKind = ref<'Save'>('Save')
const pendingSaves = computed(() => model.value?.build?.saves ?? 0)
const builtCommit = computed(() => model.value?.build?.builtCommit ?? null)
async function built(run: BuildRun) {
  if (run.status === 'Succeeded' || run.status === 'Warning') {
    await load()
    void readSamples()
    emit('saved')
  }
}
/** What the status says: unsaved, saved and not built, or built at a commit. */
const status = computed(() => dirty.value ? 'Draft · not saved'
  : pendingSaves.value ? `Saved · ${pendingSaves.value} ${pendingSaves.value === 1 ? 'save' : 'saves'} not built`
  : builtCommit.value ? `Built · ${builtCommit.value.slice(0, 7)}`
  : doc.value.baseCommit ? `Saved · ${doc.value.baseCommit.slice(0, 7)}` : 'Nothing saved yet')

// Closing the build window keeps the run going; once it's done, closing forgets it.
watch(buildOpen, open => {
  if (!open && runDone.value) runId.value = null
})

function discard() {
  clearDraft()
  doc.value = JSON.parse(saved.value)
  issues.value = []
  select(doc.value.models.length ? Math.min(sel.value.m ?? 0, doc.value.models.length - 1) : null)
}

const riskColor = { Safe: 'success', Risky: 'warning', Destructive: 'error' } as const
const presenceItems = [{ label: 'Required', value: 'required' }, { label: 'Not null', value: 'notnull' }, { label: 'Optional', value: 'optional' }]
// "Nothing chosen" has a name of its own, so every choice is a string.
const formatItems = [{ label: 'Default', value: 'default' }, ...formats.map(f => ({ label: f, value: f }))]
function restoreStale() {
  if (!staleDraft.value) return
  doc.value = staleDraft.value.document
  restored.value = staleDraft.value.at
  staleDraft.value = null
}
// The Form and Conversions tabs are a property's (a relation is edited by its key's select, and isn't converted).
// Conversions turn values written to a source, so a read-only database has none.
const inspectorTabs = computed<TabItem[]>(() => [
  { label: 'Properties', value: 'properties' },
  ...(property.value ? [{ label: 'Form', value: 'form' }] : []),
  ...(property.value && !(schemaLocked.value && selectedSource.value?.database?.readOnly) ? [{ label: 'Conversions', value: 'conversions' }] : [])
])
watch(inspectorTabs, tabs => { if (!tabs.some(t => t.value === inspectorTab.value)) inspectorTab.value = 'properties' })
watch(property, p => { if (!p && inspectorTab.value !== 'properties') inspectorTab.value = 'properties' })

// The inspector is the same whether it's docked or slides over the page.
const [DefineInspector, Inspector] = createReusableTemplate()
// A kind's main choice, on the line and in the inspector.
const [DefineChoice, Choice] = createReusableTemplate<{ row: Row; size: 'sm' | 'md' }>()
// The kinds a line can have: relations only where the database stores them; Dataset once there's one.
// A database's lines follow its schema (the select is locked), so its relations and embedded models show as they are.
const kinds = computed(() => (record.value?.shape
  // A shape holds values: no relations, datasets or files (it isn't stored).
  ? kindItems.filter(k => k.group === 'Values' && k.value !== 'Dataset' && k.value !== 'File' && k.value !== 'Files')
  : model.value?.references && !record.value?.source ? kindItems.filter(k => k.group !== 'Embedded')
  : kindItems.filter(k => (k.group === 'Values' || (schemaLocked.value && k.value !== 'Dataset' && (k.group === 'Relations' || documentSource.value)))
    && k.value !== 'Dataset' && !(record.value?.source && (k.value === 'File' || k.value === 'Files'))))
  .map(k => k.value === 'Dataset' && !datasetNames.value.length ? { ...k, disabled: true, description: 'Make one under Datasets first' } : k))
const inspecting = computed(() => !!sel.value.member && !!(property.value || relation.value))
const slideoverOpen = computed({
  get: () => inspectorMode.value === 'slideover' && inspecting.value,
  set: open => { if (!open) select(sel.value.m) }
})
</script>

<template>
  <TSectionLayout :title="mode === 'datasets' ? 'Datasets' : 'Models'">
    <template v-if="mode === 'datasets'" #panel-header>
      <div class="d-flex flex-column gap-2 p-3 border-bottom">
        <TButton block size="sm" :disabled="!canEdit || !model?.references" :color="doc.datasets.length ? 'neutral' : 'primary'" icon="plus" label="New dataset" @click="addDataset" />
        <TInput v-if="doc.datasets.length" v-model="datasetSearch" icon="search" size="sm" placeholder="Search datasets…" aria-label="Search datasets" />
      </div>
    </template>
    <template v-if="mode === 'datasets'" #panel>
      <p v-if="!doc.datasets.length" class="p-3 small text-secondary mb-0">No datasets yet. A dataset is a list of values properties pick from, such as Priority or Tags.</p>
      <p v-else-if="!datasetItems.length" class="p-3 small text-secondary mb-0">No datasets match.</p>
      <TPanelList v-else :model-value="selectedDataset ?? undefined" :items="datasetItems" @update:model-value="d => d !== undefined && (selectedDataset = d)" />
    </template>
    <template v-if="mode === 'models'" #panel-header>
      <div class="d-flex flex-column gap-2 p-3 border-bottom">
        <div>
          <div class="small text-secondary mb-1">Data Source</div>
          <TAdvancedSelect :model-value="source || projectDatabase" :items="sourceItems" size="sm" aria-label="Data source"
            @update:model-value="pickSource" />
        </div>
        <TButton block size="sm" :disabled="!canAddModel" :color="sourceModels.length ? 'neutral' : 'primary'" icon="plus" label="New model"
          :title="addModelTitle" @click="addModel" />
        <TButton v-if="!source || isShapes" block size="sm" color="neutral" variant="outline" icon="file-import" label="New from file…" :disabled="!canEdit"
          :title="isShapes ? 'Shapes made from a sample CSV, XLSX, JSON or YAML file' : 'Models made from a CSV, XLSX, JSON, YAML or DBML file'" @click="importOpen = true" />
        <div v-if="!source || isShapes" class="d-flex gap-2">
          <TButton class="flex-fill" size="sm" color="neutral" variant="ghost" icon="package-import" label="Import…" :disabled="!canEdit || dirty"
            :title="dirty ? 'Save or discard your changes first' : 'From a Gears export: models, file types, and what they use'" @click="importPieceOpen = true" />
          <TButton class="flex-fill" size="sm" color="neutral" variant="ghost" icon="package-export" label="Export…" :disabled="!exportable || dirty"
            :title="exportable ? `${record?.name} as a Gears export, with what it uses` : 'Select a saved model to export it'" @click="exportOpen = true" />
        </div>
        <TInput v-if="sourceModels.length > 1" v-model="modelSearch" icon="search" size="sm" placeholder="Search models…" aria-label="Search models" />
      </div>
    </template>
    <template v-if="mode === 'models'" #panel>
      <p v-if="!sourceModels.length && selectedSource?.kind === 'Database'" class="p-3 small text-secondary mb-0">
        No models yet. Pick its tables and views in
        <RouterLink :to="{ path: `/projects/${projectId}/sources`, query: { tables: selectedSource.name } }">External Data Sources</RouterLink>.
      </p>
      <p v-else-if="!sourceModels.length && selectedSource" class="p-3 small text-secondary mb-0">
        No model yet. {{ selectedSource.kind === 'Xlsx' ? 'Add a model for a sheet of the workbook.' : 'Add the one model this file holds.' }}
      </p>
      <p v-else-if="!sourceModels.length && isShapes" class="p-3 small text-secondary mb-0">
        No shapes yet. A shape describes a structure without storing it, such as the records a pipeline sends to another system or writes to a file.
      </p>
      <p v-else-if="!sourceModels.length" class="p-3 small text-secondary mb-0">No models yet. A model is one kind of record, such as Product or Ticket.</p>
      <p v-else-if="!modelItems.length" class="p-3 small text-secondary mb-0">No models match.</p>
      <template v-else>
        <template v-for="group in modelGroups" :key="group.label ?? 'all'">
          <div v-if="group.label" class="model-group-label">{{ group.label }}</div>
          <TPanelList :model-value="sel.m ?? undefined" :items="group.items" :aria-label="group.label ?? undefined"
            @update:model-value="m => m !== undefined && select(m)" />
        </template>
      </template>
      <p v-if="selectedSource?.kind === 'Database'" class="px-3 pb-3 small text-secondary mb-0">
        <template v-if="documentSource">
          Its models implement <code>{{ sourceInterface(selectedSource.name) }}</code> and read its collections live,
          {{ selectedSource.database?.readOnly ? 'read-only' : 'read and written' }}; embedded models are saved inside their documents.
          Each keeps its collection's and fields' names, so models and properties can be renamed freely.
        </template>
        <template v-else>
          Its models implement <code>{{ sourceInterface(selectedSource.name) }}</code> and read its tables and views live,
          {{ selectedSource.database?.readOnly ? 'read-only' : 'read and written' }}. Each keeps its table's and columns' names, so models and properties can be renamed freely.
        </template>
      </p>
      <p v-else-if="selectedSource" class="px-3 pb-3 small text-secondary mb-0">
        <template v-if="selectedSource.kind === 'Xlsx'">
          Its models implement <code>{{ sourceInterface(selectedSource.name) }}</code> and each read a sheet of {{ selectedSource.fileName ?? 'its workbook' }}, read-only.
        </template>
        <template v-else>
          Its model implements <code>{{ sourceInterface(selectedSource.name) }}</code> and reads {{ selectedSource.fileName ?? 'its file' }}, read-only.
        </template>
        Each property reads its column by position, so properties can be renamed freely.
      </p>
      <p v-else-if="isShapes" class="px-3 pb-3 small text-secondary mb-0">
        A shape gets a class with its properties and their rules, and no table, migrations, pages or API routes. Pipelines map to it and validate against it.
      </p>
      <p v-else-if="doc.interface" class="px-3 pb-3 small text-secondary mb-0">
        Every model implements <code>{{ doc.interface }}</code>.
      </p>
      <div v-if="!source && samples?.models.length" class="px-3 pb-3 small text-secondary" data-testid="sample-data">
        Sample data: {{ samplesText }}.
        <template v-if="samples.loadedAt && samples.current"> Loaded into Development {{ new Date(samples.loadedAt).toLocaleString() }}.</template>
        <template v-else> It loads into Development when it's built.</template>
        <TButton v-if="canEdit" size="xs" variant="ghost" color="neutral" icon="database-import" :label="samples.current ? 'Load again' : 'Load now'" class="ms-1"
          :loading="loadingSamples" title="Puts the sample records in Development, in place of the ones loaded before; other records stay" @click="loadSamples" />
      </div>
      <p v-if="apiExample" class="px-3 pb-3 small text-secondary mb-0">
        With an Api Key, the API serves {{ record ? record.name : 'them' }} at <code class="text-break">{{ apiExample }}</code>
        <TCopyButton v-if="record" :text="apiExample" size="xs" variant="ghost" icon-only label="Copy the address" class="ms-1" />
      </p>
    </template>

    <Teleport defer to="#project-actions">
      <template v-if="model?.canEdit">
        <span class="small text-secondary text-nowrap" aria-live="polite">{{ status }}</span>
        <TButton v-if="aiStatus?.available" color="neutral" variant="outline" icon="sparkles" label="Ask AI" @click="aiOpen = true" />
        <TButton v-if="runId && !runDone" color="neutral" loading label="Saving…" @click="buildOpen = true" />
        <!-- [ Save | Build | Discard ] (Project-Build-Plan): saving keeps the changes; building compiles them and updates the database. -->
        <SaveBuildGroup :project-id="projectId" :dirty="dirty" :busy="busy && !buildOpen" :can-edit="canEdit" @save="review" @discard="discard" @built="built" />
      </template>
    </Teleport>

    <TAlert v-if="error" color="error" :title="error" class="mb-0 flex-shrink-0">
      <template v-if="error.includes('Reload')" #actions>
        <TButton size="sm" color="error" variant="outline" label="Reload" @click="load" />
      </template>
    </TAlert>
    <TAlert v-if="restored && dirty" color="info" icon="history" dismissible class="mb-0 flex-shrink-0"
      :title="`Your unsaved changes from ${new Date(restored).toLocaleString()} are back.`"
      description="They're a draft until you save and build." @close="restored = null" />
    <TAlert v-if="staleDraft" color="warning" icon="history" class="mb-0 flex-shrink-0"
      title="You have unsaved changes made before the model was last saved.">
      <template #actions>
        <TButton size="sm" color="warning" variant="outline" label="Restore them" @click="restoreStale" />
        <TButton size="sm" color="neutral" variant="ghost" label="Discard them" @click="clearDraft" />
      </template>
    </TAlert>
    <TAlert v-if="issues.length" color="error" title="Fix these before saving:" class="mb-0 flex-shrink-0">
      <ul class="mb-0 mt-1 ps-3">
        <li v-for="i in issues" :key="i.path + i.message">
          <a href="#" class="link-danger" @click.prevent="go(i.path)">{{ i.message }}</a>
        </li>
      </ul>
    </TAlert>

    <!-- A kind's main choice: what a relation links to, a text's length, a number's or date's type, an array's items, a long text's format. -->
    <DefineChoice v-slot="{ row, size }">
      <template v-if="record">
        <TSelect v-if="row.kind === 'relation' && datasetOf(record.relations[row.index])" :model-value="record.relations[row.index].target" :items="datasetNames"
          :size="size" :disabled="!schemaEdit" aria-label="Dataset"
          @update:model-value="v => { const d = doc.datasets.find(x => x.name === v); if (d) setDataset(record!.relations[row.index], d) }" />
        <TSelect v-else-if="row.kind === 'relation'" :model-value="record.relations[row.index].target" :items="projectModels" :size="size" :disabled="!schemaEdit" aria-label="Target model"
          :invalid="!!issue(`${modelPath}.relations[${row.index}].target`)" @update:model-value="setTarget(record!, record!.relations[row.index], String($event))" />
        <TInput v-else-if="kindOf(record.properties[row.index]) === 'Text'" type="number" min="1" :size="size" :model-value="record.properties[row.index].maxLength" placeholder="No limit"
          :disabled="!schemaEdit" :invalid="!!issue(`${modelPath}.properties[${row.index}].maxLength`)" aria-label="Max length" class="option-length"
          @update:model-value="v => record!.properties[row.index].maxLength = v == null ? null : Number(v)">
          <template #trailing><span class="small text-secondary">chars</span></template>
        </TInput>
        <TSelect v-else-if="kindOf(record.properties[row.index]) === 'Number'" :model-value="record.properties[row.index].type" :items="numberTypes" :size="size"
          :disabled="!schemaEdit" aria-label="Number type" @update:model-value="setNumberType(record!.properties[row.index], $event as PropertyType)" />
        <TSelect v-else-if="kindOf(record.properties[row.index]) === 'Date'" :model-value="record.properties[row.index].type" :items="dateTypes" :size="size"
          :disabled="!schemaEdit" aria-label="Date type" @update:model-value="record!.properties[row.index].type = $event as PropertyType" />
        <TSelect v-else-if="kindOf(record.properties[row.index]) === 'Array'" :model-value="record.properties[row.index].type" :items="arrayTypes" :size="size"
          :disabled="!schemaEdit" aria-label="Item type" @update:model-value="setNumberType(record!.properties[row.index], $event as PropertyType)" />
        <TSelect v-else-if="record.properties[row.index].file" :model-value="acceptOf(record.properties[row.index])" :items="fileAccepts" :size="size"
          :disabled="!canEdit" aria-label="Accepted files" @update:model-value="setAccept(record!.properties[row.index], String($event ?? ''))" />
        <TSelect v-else-if="kindOf(record.properties[row.index]) === 'LongText'" :model-value="record.properties[row.index].textFormat" :items="textFormats" :size="size"
          :disabled="!canEdit" aria-label="Format" @update:model-value="record!.properties[row.index].textFormat = $event as TextFormat" />
      </template>
    </DefineChoice>

    <!-- The selected property's settings: docked beside the list, or in a slide-over. -->
    <DefineInspector>
      <TTabs :model-value="inspectorTab" :items="inspectorTabs" class="px-3 pt-2" @update:model-value="v => inspectorTab = v as typeof inspectorTab" />

      <!-- Properties -->
      <div v-if="inspectorTab === 'properties'" class="vstack gap-3 p-3">
        <template v-if="selectedRow">
          <TFormField label="Kind">
            <TAdvancedSelect :model-value="rowKind(selectedRow)" :items="kinds"
              :disabled="!schemaEdit" aria-label="Kind" @update:model-value="kind => kind && setRowKind(selectedRow!, kind as PropertyKind)" />
          </TFormField>
          <TFormField v-if="choiceLabel(selectedRow)" :label="choiceLabel(selectedRow)"
            :description="property?.textFormat === 'Json' && jsonColumn ? `Stored in a ${jsonColumn} column.` : undefined">
            <Choice :row="selectedRow" size="md" />
          </TFormField>
        </template>
        <template v-if="property">
          <TAlert v-if="property.missing" color="warning" icon="alert-triangle" class="mb-0" title="The column isn't in the database any more"
            description="It's kept, marked missing, and isn't read or written. Change the pages and forms that use it, then choose Don't read it, or Check again once it's back." />
          <TFormField v-if="schemaLocked" label="Column" description="From the database, as Check again last read it. It changes there, not here.">
            <div class="font-monospace small">{{ columnOf(property) }}</div>
          </TFormField>
          <div v-if="hasAdvanced(property) && property.type === 'Decimal'" class="row g-2">
            <div class="col-6">
              <TFormField label="Precision" :error="issue(`${memberPath}.precision`)" description="Total digits">
                <TInput type="number" min="1" max="38" :model-value="property.precision" placeholder="Default" :disabled="!schemaEdit"
                  @update:model-value="v => property!.precision = v == null ? null : Number(v)" />
              </TFormField>
            </div>
            <div class="col-6">
              <TFormField label="Scale" :error="issue(`${memberPath}.scale`)" description="Digits after the point">
                <TInput type="number" min="0" :model-value="property.scale" placeholder="0" :disabled="!schemaEdit"
                  @update:model-value="v => property!.scale = v == null ? null : Number(v)" />
              </TFormField>
            </div>
          </div>
          <TFormField label="Label" description="Shown in forms and tables, and on the line in the list.">
            <TInput :model-value="property.label || property.name" :disabled="!canEdit"
              @update:model-value="v => setLabel(property!, String(v ?? ''))" />
          </TFormField>
          <TFormField label="Name" :error="issue(`${memberPath}.name`) ?? nameProblem(property.name) ?? undefined"
            :description="nameHelp('member', property.storedName, property)">
            <TInput v-model="property.name" :disabled="!canEdit" class="font-monospace" @blur="renameProperty(property!, property!.name)" />
          </TFormField>
          <TFormField v-if="!property.array" label="Value">
            <TSelect :model-value="presence(property)" :items="presenceItems" :disabled="!schemaEdit" @update:model-value="setPresence(property!, String($event))" />
          </TFormField>
          <template v-if="property.file">
            <TFormField v-if="acceptOf(property) === 'custom'" label="Extensions" description="Separated by commas, such as .pdf, .docx."
              :error="issue(`${memberPath}.form.accept`)">
              <TInput :model-value="property.form?.accept ?? ''" :disabled="!canEdit" placeholder=".pdf, .docx"
                @update:model-value="v => setFormSetting(property!, 'accept', String(v ?? '').trim() || '.pdf')" />
            </TFormField>
            <TFormField label="Storage" description="Where its files go: App files take up to 100 MB a file; a storage, what its own limit allows."
              :error="issue(`${memberPath}.form.storage`)">
              <TSelect :model-value="property.form?.storage ?? ''" :items="storageItems(property)" :disabled="!canEdit" aria-label="Storage"
                @update:model-value="v => setFormSetting(property!, 'storage', v ? String(v) : null)" />
            </TFormField>
            <TFormField label="Largest file" :description="property.form?.storage ? 'Empty for the storage\'s own limit.' : 'Up to 100 MB. Empty for that.'" :error="issue(`${memberPath}.form.maxSize`)">
              <TInput type="number" min="1" :model-value="property.form?.maxSize ?? null" :disabled="!canEdit" placeholder="No limit"
                @update:model-value="v => setFormSetting(property!, 'maxSize', v == null || v === '' ? null : Number(v))">
                <template #trailing><span class="small text-secondary">MB</span></template>
              </TInput>
            </TFormField>
          </template>
          <TFormField v-if="!property.array && !property.file && !schemaLocked" label="Default value"
            :error="issue(`${memberPath}.default`) ?? (property.default && !checkValue(property, property.default, true).ok ? checkValue(property, property.default, true).message : undefined)"
            :description="property.default ? checkValue(property, property.default, true).message : 'Stored by the database when a new record has no value.'">
            <TInput :model-value="property.default ?? ''" :disabled="!canEdit" placeholder="None" @update:model-value="v => property!.default = text(String(v ?? ''))" />
          </TFormField>
          <TFormField label="Description">
            <TTextarea :model-value="property.description ?? ''" :disabled="!canEdit" :rows="2" autoresize @update:model-value="v => property!.description = text(v ?? '')" />
          </TFormField>
          <TFormField v-if="!property.array && !property.textFormat && !property.file" label="Display format">
            <TSelect :model-value="property.format ?? 'default'" :items="formatItems" :disabled="!canEdit"
              @update:model-value="property!.format = $event === 'default' ? null : String($event)" />
          </TFormField>
          <div v-if="!property.array && !property.file && !record?.shape" class="d-flex gap-4">
            <TCheckbox v-model="property.unique" label="Unique" :disabled="!schemaEdit" class="mb-0" />
            <TCheckbox v-model="property.indexed" label="Indexed" :disabled="!schemaEdit || property.unique" class="mb-0" />
          </div>
          <TAlert v-if="issue(`${memberPath}.array`) || issue(`${memberPath}.textFormat`) || issue(`${memberPath}.maxLength`) || issue(`${memberPath}.file`)" color="error" class="mb-0"
            :title="issue(`${memberPath}.array`) ?? issue(`${memberPath}.textFormat`) ?? issue(`${memberPath}.maxLength`) ?? issue(`${memberPath}.file`)" />
        </template>
        <template v-else-if="relation">
          <TAlert v-if="relation.missing" color="warning" icon="alert-triangle" class="mb-0" title="The foreign key isn't in the database any more"
            description="It's kept, marked missing, and isn't read. Change the pages that use it, then remove it, or Check again once it's back." />
          <TFormField label="Name" :error="issue(`${memberPath}.name`) ?? nameProblem(relation.name) ?? undefined" description='Type it any way: "first name" becomes FirstName.'>
            <TInput v-model="relation.name" :disabled="!canEdit" @focus="noteName(relation.name)" @blur="renameRelation(record!, relation!, relation!.name, nameBefore)" />
          </TFormField>
          <p v-if="embeds(relation)" class="small text-secondary bg-surface-secondary rounded p-3 mb-0">
            {{ relation.kind === 'EmbedsMany'
              ? `Each ${record!.name}'s document holds a list of ${relation.target} in its field ${relation.storedName ?? relation.name}.`
              : `Each ${record!.name}'s document holds one ${relation.target} in its field ${relation.storedName ?? relation.name}.` }}
            It's read and written with the {{ record!.name }}, not on its own.
          </p>
          <p v-else-if="datasetOf(relation)" class="small text-secondary bg-surface-secondary rounded p-3 mb-0">
            {{ relation.kind === 'HasMany'
              ? `Multi-select: each ${record!.name} picks any number of ${relation.target} values (a join table).`
              : `Select one: each ${record!.name} picks one ${relation.target} value.` }}
            Its values, and whether app users can add them, are set under Datasets.
          </p>
          <template v-else>
          <TFormField label="Other side" :error="issue(`${memberPath}.inverseProperty`) ?? issue(`${memberPath}.inverseRelation`) ?? issue(`${memberPath}.kind`)"
            :description="`The relation on ${relation.target || 'the target'} that refers back here, if any.`">
            <TSelect :model-value="otherSide" :items="otherSideItems" :disabled="!schemaEdit || !relation.target" @update:model-value="setOtherSide(String($event))" />
          </TFormField>
          <p v-if="schemaLocked && relation.foreignKey" class="small text-secondary bg-surface-secondary rounded p-3 mb-0">
            Each {{ record!.name }} points to one {{ relation.target }} by {{ relation.foreignKey }}, as the database's foreign key has it.
          </p>
          <p v-else class="small text-secondary bg-surface-secondary rounded p-3 mb-0">{{ shape }}</p>
          </template>
          <TAlert v-if="relation.storeAsCollection" color="warning" title="Stored inline: records can't be stored that way." class="mb-0">
            <template #actions>
              <TButton size="sm" color="warning" variant="outline" label="Store as linked rows" @click="relation!.storeAsCollection = false" />
            </template>
          </TAlert>
        </template>
        <div v-if="canEdit">
          <TButton size="sm" color="error" variant="ghost" icon="trash" :label="schemaLocked ? 'Don\'t read it' : 'Remove property'"
            :title="schemaLocked ? 'The column stays in the database; the model leaves it out. Check again adds it back.' : undefined" @click="removeMember" />
        </div>
      </div>

      <!-- Form: what forms check, and how they show it. -->
      <PropertyFormTab v-else-if="inspectorTab === 'form' && property" :property="property" :can-edit="canEdit" :issue="p => issue(p)" :path="memberPath"
        :database="schemaLocked ? selectedSource?.database ?? null : null" />

      <!-- Conversions: the property's Converters, in the order they're tried. -->
      <PropertyConversionsTab v-else-if="property" :project-id="projectId" :property="property" :sources="externalSources" :can-edit="canEdit"
        :issue="p => issue(p)" :path="memberPath" />

    </DefineInspector>

    <section v-if="model && mode === 'datasets'" class="card mb-0 datasets-panel">
      <TAlert v-if="!model.references" color="info" class="m-4" title="Datasets need relations between records."
        :description="`The project's database (${model.provider}) can't store them.`" />
      <DatasetEditor v-else-if="dataset && selectedDataset !== null" :key="selectedDataset" :dataset="dataset" :index="selectedDataset" :doc="doc"
        :can-edit="canEdit" :navigations="model.navigations" :issues="issues"
        @rename="before => renameDataset(dataset!, before)" @remove="removeDataset" @open="openModel" />
      <TEmpty v-else icon="list-details" title="No datasets yet" class="m-auto"
        description="A dataset is a list of values that properties pick from, such as a ticket's Priority (Low, Medium, High) or a product's Tags.">
        <TButton v-if="canEdit" icon="plus" label="New dataset" @click="addDataset" />
      </TEmpty>
    </section>

    <div v-else-if="model" :class="['designer', { 'designer-docked': inspectorMode === 'docked' }]">
      <!-- Main: the models, or the selected model -->
      <section class="card mb-0 designer-panel d-flex flex-column">
        <div v-if="!record && sourceModels.length" class="vstack gap-3 p-4">
          <h3 class="mb-0">Models</h3>
          <div class="model-tiles">
            <button v-for="{ m, index: mi } in sourceModels" :key="mi" type="button" class="model-tile" @click="select(mi)">
              <strong>{{ m.name }} <TBadge v-if="m.missing" color="warning" label="Missing" /></strong>
              <span class="small text-secondary">{{ m.properties.length }} properties · {{ m.relations.length }} relations</span>
            </button>
          </div>
          <div v-if="canAddModel">
            <TButton color="neutral" icon="plus" label="Add model" @click="addModel" />
          </div>
        </div>

        <div v-else-if="record" class="d-flex flex-column" style="min-height: 100%">
          <div class="model-head">
            <TFormField label="Model name" :error="issue(`${modelPath}.name`) ?? issue(`${modelPath}.sheet`) ?? nameProblem(record.name) ?? undefined"
              :description="record.sheet ? `Reads the sheet ${record.sheet}.` : nameHelp('model', record.storedName)">
              <TInput v-model="record.name" :disabled="!canEdit" @focus="noteName(record.name)" @blur="renameModel(record!, record!.name)" />
            </TFormField>
            <TFormField label="Description">
              <TInput :model-value="record.description ?? ''" :disabled="!canEdit" placeholder="What this model holds"
                @update:model-value="v => record!.description = text(String(v))" />
            </TFormField>
            <TSwitch v-if="!record.source && !record.shape" :model-value="!!record.fileType" :disabled="!canEdit" label="File type"
              :description="record.fileType ? 'Its records describe files: one per file, keyed by its file. Files are given this type, and their fields, on the Files page.' : 'Make it a file type, whose records describe files (a Contract with its Counterparty and Signed on).'"
              @update:model-value="v => { record!.fileType = v || undefined; if (!v) record!.fileCategory = null }" />
            <TFormField v-if="record.fileType" label="File Category" :error="issue(`${modelPath}.fileCategory`)"
              :description="categoryNames.length ? 'Access to its files is given by category.' : 'Make a category under Schema › File Categories first.'">
              <TSelect :model-value="record.fileCategory ?? undefined" :items="categoryNames.map(n => ({ label: n, value: n }))" :disabled="!canEdit || !categoryNames.length"
                placeholder="Choose a category" aria-label="File Category" @update:model-value="v => record!.fileCategory = (v as string | undefined) ?? null" />
            </TFormField>
          </div>

          <div v-if="record.source && !record.missing" class="project-copy small">
            <template v-if="copyOfRecord">
              <TIcon name="database" class="text-secondary" />
              <span>
                Also in the Project Database as <a href="#" @click.prevent="openCopy">{{ copyOfRecord.name }}</a>{{ copyOfRecord.originalName ? '' : ', with the next build' }}.
                Pipelines store its records there.
              </span>
              <TButton v-if="canEdit && copyOfRecord.originalName && copyDiffers(record, copyOfRecord)" size="sm" variant="outline" color="neutral" icon="refresh"
                label="Update it" title="Bring its properties to this model's: changed ones follow, missing ones are added" @click="updateCopy(record!, copyOfRecord!)" />
              <TButton v-if="canEdit" size="sm" variant="ghost" color="neutral" label="Unlink" title="The copy stays, as an ordinary model" @click="record!.projectModel = null" />
            </template>
            <template v-else-if="record.projectModel">
              <TIcon name="alert-triangle" class="text-warning" />
              <span>Added to the Project Database as {{ record.projectModel }}, which isn't one of its models now.</span>
              <TButton v-if="canEdit" size="sm" variant="ghost" color="neutral" label="Unlink" @click="record!.projectModel = null" />
            </template>
            <template v-else>
              <span class="text-secondary">Only in {{ record.source }}: pipelines pass its records on without storing them.</span>
              <TButton v-if="canEdit" size="sm" variant="outline" color="neutral" icon="database-plus" label="Add to the Project Database"
                title="A copy of this model in the Project Database, with its own class and table" @click="addCopy" />
            </template>
          </div>

          <TAlert v-if="record.missing" color="warning" icon="alert-triangle" class="mx-3 mb-0"
            :title="`${record.storedName ?? record.name} isn't in the database any more`"
            description="Check again kept the model, marked missing, so nothing that uses it changes unseen. Nothing reads it now. Change the pages and the API that use it, then remove the model, or Check again once the table is back." />
          <TSortable v-model="rows" item-key="key" handle :disabled="!canEdit" role="list">
            <template #item="{ item: row }">
              <div role="listitem" :class="['member', { selected: isSelected(row), invalid: rowInvalid(row) }]" @click="selectRow(row)">
                <div class="member-line">
                  <TIcon name="grip-vertical" :class="['grip text-secondary', { 'sortable-handle': canEdit }]" :aria-label="canEdit ? 'Drag to reorder' : undefined" />

                  <!-- The label (or name) and the code name and type under it -->
                  <div class="member-title">
                    <TInput v-if="isRenaming(row)" v-model="nameDraft" size="sm" autofocus :placeholder="row.kind === 'property' ? 'Label' : 'Relation name'"
                      :aria-label="row.kind === 'property' ? 'Label' : 'Relation name'"
                      @click.stop @focus="($event.target as HTMLInputElement).select()" @keydown.enter="finishRename" @keydown.esc="renaming = null" @blur="finishRename" />
                    <template v-else-if="row.kind === 'property'">
                      <div class="row-title d-flex align-items-center gap-1">
                        <strong class="text-truncate">{{ record.properties[row.index].label || record.properties[row.index].name || 'Unnamed' }}<span v-if="record.properties[row.index].required" class="ms-1 text-danger" title="Required">*</span></strong>
                        <TBadge v-if="record.properties[row.index].missing" color="warning" label="Missing" title="The database no longer has this column" />
                        <TButton v-if="canEdit" size="xs" color="neutral" variant="ghost" icon="pencil" aria-label="Rename" class="rename" @click.stop="startRename(row)" />
                      </div>
                      <span class="text-truncate font-monospace small text-secondary">{{ record.properties[row.index].column != null ? columnLabel(record.properties[row.index]) : record.properties[row.index].name }} · {{ typeLabel(record.properties[row.index]) }} · {{ presenceLabel(record.properties[row.index]) }}<template v-if="record.properties[row.index].unique"> · unique</template></span>
                    </template>
                    <template v-else>
                      <div class="row-title d-flex align-items-center gap-1">
                        <strong class="text-truncate">{{ record.relations[row.index].name || 'Unnamed' }}</strong>
                        <TBadge v-if="record.relations[row.index].missing" color="warning" label="Missing" title="The database no longer has this foreign key" />
                        <TButton v-if="canEdit" size="xs" color="neutral" variant="ghost" icon="pencil" aria-label="Rename" class="rename" @click.stop="startRename(row)" />
                      </div>
                      <span v-if="datasetOf(record.relations[row.index])" class="text-truncate font-monospace small text-secondary">{{ record.relations[row.index].name }} · {{ record.relations[row.index].target }} · {{ record.relations[row.index].kind === 'HasMany' ? 'several' : 'one' }}</span>
                      <span v-else class="text-truncate font-monospace small text-secondary">{{ relationKindLabel(record.relations[row.index].kind) }} {{ record.relations[row.index].target }}<template v-if="record.relations[row.index].inverseProperty"> · ↔ {{ record.relations[row.index].target }}.{{ record.relations[row.index].inverseProperty }}</template></span>
                    </template>
                  </div>

                  <!-- Number types with more settings open them under the line. -->
                  <div class="member-extra" @click.stop>
                    <TButton v-if="row.kind === 'property' && hasAdvanced(record.properties[row.index])" size="sm" color="neutral" variant="ghost"
                      :trailing-icon="advanced.has(row.key) ? 'chevron-up' : 'chevron-down'" label="Advanced" @click.stop="toggleAdvanced(row)" />
                  </div>

                  <!-- The kind, and its main choice -->
                  <div class="member-kind" @click.stop="selectRow(row)">
                    <TAdvancedSelect :model-value="rowKind(row)" :items="kinds"
                      size="sm" :disabled="!schemaEdit" :aria-label="`Kind of ${memberOf(row).name}`"
                      @update:model-value="kind => kind && setRowKind(row, kind as PropertyKind)" />
                  </div>
                  <div class="member-choice" @click.stop="selectRow(row)">
                    <Choice :row="row" size="sm" />
                  </div>
                </div>

                <!-- Advanced number settings -->
                <div v-if="row.kind === 'property' && hasAdvanced(record.properties[row.index]) && advanced.has(row.key)" class="member-advanced" @click.stop>
                  <div class="row g-2">
                    <div class="col-6 col-lg-3">
                      <TFormField label="Precision" :error="issue(`${modelPath}.properties[${row.index}].precision`)"
                        :description="record.properties[row.index].type === 'Double' ? 'Decimal only' : 'Total digits'">
                        <TInput type="number" min="1" max="38" size="sm" :model-value="record.properties[row.index].precision" placeholder="Default"
                          :disabled="!schemaEdit || record.properties[row.index].type !== 'Decimal'"
                          @update:model-value="v => record!.properties[row.index].precision = v == null ? null : Number(v)" />
                      </TFormField>
                    </div>
                    <div class="col-6 col-lg-3">
                      <TFormField label="Scale" :error="issue(`${modelPath}.properties[${row.index}].scale`)"
                        :description="record.properties[row.index].type === 'Double' ? 'Decimal only' : 'Digits after the point'">
                        <TInput type="number" min="0" size="sm" :model-value="record.properties[row.index].scale" placeholder="0"
                          :disabled="!schemaEdit || record.properties[row.index].type !== 'Decimal'"
                          @update:model-value="v => record!.properties[row.index].scale = v == null ? null : Number(v)" />
                      </TFormField>
                    </div>
                    <div class="col-6 col-lg-3">
                      <TFormField label="Min value" description="Coming soon">
                        <TInput type="number" size="sm" placeholder="None" disabled />
                      </TFormField>
                    </div>
                    <div class="col-6 col-lg-3">
                      <TFormField label="Max value" description="Coming soon">
                        <TInput type="number" size="sm" placeholder="None" disabled />
                      </TFormField>
                    </div>
                  </div>
                </div>
              </div>
            </template>
          </TSortable>
          <p v-if="!record.properties.length && !record.relations.length" class="p-4 small text-secondary mb-0">No properties yet.</p>

          <div v-if="canEdit" class="model-actions">
            <TButton v-if="schemaLocked" size="sm" color="neutral" icon="refresh" label="Check again" title="Compare the models with the database's tables now"
              :disabled="!selectedSource?.database" @click="checkOpen = true" />
            <TButton v-else size="sm" color="neutral" icon="plus" label="Property" @click="addProperty" />
            <TButton v-if="model.references && !record.source && !record.shape" size="sm" color="neutral" icon="link" :disabled="!projectModels.length" label="Relation" @click="addRelation" />
            <TButton v-if="!record.shape && !record.embedded" size="sm" color="neutral" variant="ghost" icon="lock" label="Access"
              title="Which User Groups may create, read, change and delete its records" @click="accessOpen = true" />
            <TButton size="sm" color="error" variant="ghost" icon="trash" class="ms-auto" label="Remove model" @click="removeModel" />
          </div>
        </div>

        <TEmpty v-else icon="triangle-square-circle" title="No models yet" class="m-auto"
          :description="doc.interface ? `Add a model to start the schema. Every model implements ${doc.interface}.` : 'Add a model to start the schema.'">
          <TButton v-if="canAddModel" icon="plus" label="Add model" @click="addModel" />
        </TEmpty>
      </section>

      <!-- Inspector, docked -->
      <template v-if="inspectorMode === 'docked'">
        <aside v-if="inspecting" class="card mb-0 designer-panel inspector" aria-label="Property settings">
          <div class="inspector-head">
            <h3 class="card-title text-truncate">{{ property?.label || property?.name || relation?.name || 'Property' }}</h3>
            <div class="d-flex">
              <TTooltip text="Open as a side panel">
                <TButton size="sm" color="neutral" variant="ghost" icon="layout-sidebar-right-expand" aria-label="Open the settings as a side panel"
                  @click="inspectorMode = 'slideover'" />
              </TTooltip>
              <TButton size="sm" color="neutral" variant="ghost" icon="x" aria-label="Close settings" @click="select(sel.m)" />
            </div>
          </div>
          <Inspector />
        </aside>
        <!-- On wide screens the settings column stays, so the list doesn't change width. -->
        <aside v-else class="card mb-0 designer-panel inspector inspector-empty" aria-label="Property settings">
          <TEmpty icon="click" title="No property selected" description="Select a property to see its settings." class="m-auto" />
        </aside>
      </template>
    </div>

    <!-- Inspector, as a slide-over -->
    <TSlideover v-model:open="slideoverOpen" side="end">
      <template #header>
        <div class="d-flex align-items-center gap-2 flex-fill min-w-0">
          <h2 class="offcanvas-title text-truncate flex-fill">{{ property?.label || property?.name || relation?.name || 'Property' }}</h2>
          <TTooltip text="Dock beside the list">
            <TButton size="sm" color="neutral" variant="ghost" icon="layout-sidebar-right-collapse" aria-label="Dock the settings beside the list"
              @click="inspectorMode = 'docked'" />
          </TTooltip>
        </div>
      </template>
      <div class="mx-n3 mt-n3">
        <Inspector />
      </div>
    </TSlideover>

    <ModelAccessDialog v-if="record" v-model:open="accessOpen" :project-id="projectId" :model="record.name" :can-edit="canEdit" />

    <ExportPieceModal v-model:open="exportOpen" :project-id="projectId" :items="exportItems" />
    <ImportPieceModal v-model:open="importPieceOpen" :project-id="projectId" @imported="load" />
    <AiChatPanel v-if="aiStatus?.available" v-model:open="aiOpen" :project-id="projectId" place="model-builder" :context="aiContext" :blocked="aiBlocked"
      @saved="load(); readSamples()" />
    <ModelImportDialog v-model:open="importOpen" :project-id="projectId" :taken="[...allModels, ...doc.datasets.map(d => d.name)]" @add="addImported" />

    <SchemaCheckModal v-if="schemaLocked" v-model:open="checkOpen" :project-id="projectId" :source="selectedSource ?? null"
      :models="sourceModels.map(({ m }) => m)" @accept="acceptCheck" />
    <TModal v-model:open="reviewOpen" title="Review changes" size="lg">
      <form id="review-form" class="vstack gap-3" @submit.prevent="save">
        <p v-if="!changes.length" class="small text-secondary mb-0">No changes to existing models. Saving regenerates the code.</p>
        <ul v-else class="list-unstyled vstack gap-2 mb-0 overflow-auto" style="max-height: 20rem">
          <li v-for="(c, i) in changes" :key="i" class="d-flex align-items-baseline gap-2">
            <TBadge :color="riskColor[c.risk]" :label="c.risk" class="flex-shrink-0" />
            <span><strong>{{ c.target }}</strong>: {{ c.description }}</span>
          </li>
        </ul>
        <TAlert v-if="needsConfirmation" color="warning" class="mb-0" title="Some changes affect existing data."
          description="Saving keeps them; Build asks you to confirm them before it changes the database." />
        <TFormField label="Commit message" hint="Optional">
          <TInput v-model="message" placeholder="Describes the change in the project's history" />
        </TFormField>
      </form>
      <template #footer>
        <TButton color="neutral" variant="ghost" label="Cancel" @click="reviewOpen = false" />
        <TButton type="submit" form="review-form" :loading="busy" label="Save" />
      </template>
    </TModal>

    <TModal v-model:open="buildOpen" :title="runKind" size="lg">
      <BuildLog v-if="runId" :project-id="projectId" :run-id="runId" @finished="finished" />
      <template #footer>
        <TButton color="neutral" :label="runDone ? 'Close' : 'Hide (keeps running)'" @click="buildOpen = false" />
      </template>
    </TModal>
  </TSectionLayout>
</template>

<style scoped>
/* The model list's groups: Models, and File types. */
.model-group-label {
  padding: 0.75rem 1rem 0.25rem; font-size: 0.6875rem; font-weight: 600; letter-spacing: 0.04em;
  text-transform: uppercase; color: var(--tblr-secondary);
}
/* The Datasets section's work area scrolls on its own. */
.datasets-panel { flex: 1 1 auto; min-height: 0; overflow-y: auto; }
/* The list, and with the inspector docked, the settings beside it on wide screens. */
.designer {
  display: grid;
  flex: 1 1 auto;
  gap: 1rem;
  min-height: 0;
}
@media (min-width: 1200px) {
  .designer-docked { grid-template-columns: minmax(0, 1fr) 22rem; }
}
@media (max-width: 1199.98px) {
  .inspector { max-height: 50vh; }
  .inspector-empty { display: none; }
}
.designer-panel { min-height: 0; overflow: auto; container-type: inline-size; }

.inspector-head {
  position: sticky;
  top: 0;
  z-index: 1;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 0.5rem;
  padding: 0.75rem 1rem;
  background: var(--tblr-bg-surface);
  border-bottom: var(--tblr-border-width) solid var(--tblr-border-color);
}

.model-head {
  display: grid;
  gap: 1rem;
  padding: 1.25rem;
  border-bottom: var(--tblr-border-width) solid var(--tblr-border-color);
}
@media (min-width: 576px) {
  .model-head { grid-template-columns: minmax(0, 1fr) minmax(0, 2fr); }
}

.model-tiles { display: grid; gap: 0.5rem; grid-template-columns: repeat(auto-fill, minmax(12rem, 1fr)); }
.model-tile {
  display: flex;
  flex-direction: column;
  gap: 0.125rem;
  padding: 0.75rem;
  color: inherit;
  text-align: start;
  background: transparent;
  border: var(--tblr-border-width) solid var(--tblr-border-color);
  border-radius: var(--tblr-border-radius);
}
.model-tile:hover { border-color: var(--tblr-primary); }

/* A line of the list: drag handle, label and type, kind, and the kind's choices. */
.member {
  cursor: pointer;
  border-bottom: var(--tblr-border-width) solid var(--tblr-border-color);
  border-inline-start: 3px solid transparent;
  background: var(--tblr-bg-surface);
}
.member:hover { background: color-mix(in oklab, var(--tblr-body-color) 3%, var(--tblr-bg-surface)); }
.member.selected { border-inline-start-color: var(--tblr-primary); background: color-mix(in oklab, var(--tblr-primary) 5%, var(--tblr-bg-surface)); }
.member.invalid { border-inline-start-color: var(--tblr-danger); }
/*
 * The kind and its main choice are the same width and line up at the right on every line. A narrow
 * list puts them on a line under the title (sharing it when it's very narrow); a wide one beside it.
 */
.member-line {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) minmax(0, 1fr);
  grid-template-areas: "grip title title" ". kind choice" ". extra extra";
  gap: 0.5rem 0.75rem;
  align-items: center;
  padding: 0.625rem 1.25rem 0.625rem 0.5rem;
}
/* With Advanced (a decimal's precision) beside them, the kind and choice give up some width rather than overflow. */
@container (min-width: 26rem) {
  .member-line {
    grid-template-columns: auto minmax(0, 1fr) auto minmax(0, 10rem) minmax(0, 10rem);
    grid-template-areas: "grip title title title title" ". . extra kind choice";
  }
}
@container (min-width: 36rem) {
  .member-line {
    grid-template-columns: auto minmax(0, 1fr) auto 10rem 10rem;
    grid-template-areas: "grip title extra kind choice";
  }
}
.grip { grid-area: grip; }
.member-title { grid-area: title; display: flex; flex-direction: column; gap: 0.125rem; min-width: 0; }
.member-extra { grid-area: extra; display: flex; justify-content: flex-end; }
.member-extra:empty { display: none; }
.member-kind { grid-area: kind; min-width: 0; }
.member-choice { grid-area: choice; min-width: 0; }
/* Room for "chars" at the end, without the number arrows. */
:deep(.option-length) { padding-inline-end: 3.75rem; appearance: textfield; -moz-appearance: textfield; }
:deep(.option-length ~ .input-icon-addon) { padding-inline-end: 0.75rem; }
:deep(.option-length::-webkit-inner-spin-button), :deep(.option-length::-webkit-outer-spin-button) { appearance: none; margin: 0; }
.member-advanced { padding: 0 1rem 0.75rem 2.75rem; }
.grip { font-size: 1.125rem; }
.member-extra :deep(.btn) { white-space: nowrap; }
.grip.sortable-handle { cursor: grab; }
.row-title .rename { opacity: 0; }
.row-title:hover .rename, .row-title .rename:focus-visible { opacity: 1; }

.model-actions {
  position: sticky;
  bottom: 0;
  /* Above the lines' inputs scrolling under it (Tabler puts their icons at z-index 10). */
  z-index: 11;
  display: flex;
  gap: 0.5rem;
  margin-top: auto;
  padding: 0.75rem;
  background: var(--tblr-bg-surface);
  border-top: var(--tblr-border-width) solid var(--tblr-border-color);
}
.project-copy { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem; margin: 0 1rem 0.75rem; }
</style>
