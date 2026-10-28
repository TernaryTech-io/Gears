<script setup lang="ts">
// The model designer: a tree (categories › models › properties), the selected model as a
// one-column form with a try-out field per property, and an inspector for the selected
// property. Save actions go in the project page's header.
import { computed, onMounted, reactive, ref } from 'vue'
import {
  api, ApiError, formats, propertyTypes,
  type BuildRun, type CategoryModel, type ModelChange, type ModelDocument, type ModelIssue,
  type ProjectModel, type PropertyModel, type PropertyType, type RecordModel, type RelationModel
} from '../api'
import { checkValue, example, inputType, typeLabel } from '../values'
import BuildLog from './BuildLog.vue'
import Icon from './Icon.vue'

const props = defineProps<{ projectId: string }>()
const emit = defineEmits<{ saved: [] }>()

type Member = { kind: 'property'; index: number } | { kind: 'relation'; index: number }

const model = ref<ProjectModel | null>(null)
const doc = ref<ModelDocument>({ baseCommit: null, categories: [] })
const saved = ref('')
const sel = ref<{ c: number; m: number | null; member: Member | null }>({ c: 0, m: null, member: null })
const collapsed = reactive(new Set<string>())
const inspectorTab = ref<'properties' | 'relations' | 'conversions'>('properties')
const tryValues = reactive<Record<string, string | boolean>>({})
const issues = ref<ModelIssue[]>([])
const error = ref('')
const changes = ref<ModelChange[]>([])
const needsConfirmation = ref(false)
const acknowledged = ref(false)
const message = ref('')
const reviewDialog = ref<HTMLDialogElement>()
const buildDialog = ref<HTMLDialogElement>()
const runId = ref<string | null>(null)
const runDone = ref(false)
const busy = ref(false)

const dirty = computed(() => JSON.stringify(doc.value) !== saved.value)
const canEdit = computed(() => model.value?.canEdit === true && !(runId.value && !runDone.value))
const category = computed<CategoryModel | undefined>(() => doc.value.categories[sel.value.c])
const record = computed<RecordModel | undefined>(() => sel.value.m === null ? undefined : category.value?.models[sel.value.m])
const property = computed<PropertyModel | undefined>(() => sel.value.member?.kind === 'property' ? record.value?.properties[sel.value.member.index] : undefined)
const relation = computed<RelationModel | undefined>(() => sel.value.member?.kind === 'relation' ? record.value?.relations[sel.value.member.index] : undefined)
const allModels = computed(() => doc.value.categories.flatMap(c => c.models.map(m => m.name)).filter(Boolean))
const modelPath = computed(() => `categories[${sel.value.c}]` + (sel.value.m === null ? '' : `.models[${sel.value.m}]`))
const memberPath = computed(() => sel.value.member
  ? `${modelPath.value}.${sel.value.member.kind === 'property' ? 'properties' : 'relations'}[${sel.value.member.index}]` : '')
const targetRelations = computed(() => {
  const target = doc.value.categories.flatMap(c => c.models).find(m => m.name === relation.value?.target)
  return target ? [...target.relations.map(r => r.name), ...target.properties.map(p => p.name)] : []
})

async function load() {
  error.value = ''
  issues.value = []
  try {
    model.value = await api.model(props.projectId)
    doc.value = model.value.document
    saved.value = JSON.stringify(doc.value)
    if (sel.value.c >= doc.value.categories.length) select(0, null)
    else if (sel.value.m === null && doc.value.categories[0]?.models.length) select(sel.value.c, 0)
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'The model could not be loaded.'
  }
}
onMounted(load)

// ---- Selection and tree ----
function select(c: number, m: number | null, member: Member | null = null) {
  sel.value = { c, m, member }
  if (member?.kind === 'relation' && inspectorTab.value === 'properties') inspectorTab.value = 'relations'
  if (member?.kind === 'property' && inspectorTab.value === 'relations') inspectorTab.value = 'properties'
}
function isSelected(c: number, m: number | null, member: Member | null = null) {
  const s = sel.value
  return s.c === c && s.m === m && (member === null ? s.member === null : s.member?.kind === member.kind && s.member.index === member.index)
}
function toggle(key: string) {
  if (collapsed.has(key)) collapsed.delete(key)
  else collapsed.add(key)
}

// ---- Editing ----
function newProperty(name: string): PropertyModel {
  return { name, originalName: null, type: 'String', nullable: true, required: false, maxLength: null, precision: null, scale: null,
    default: null, label: null, description: null, format: null, indexed: false, unique: false, storedName: null }
}
function uniqueName(base: string, taken: string[]) {
  let name = base
  for (let i = 2; taken.includes(name); i++) name = `${base}${i}`
  return name
}
function addCategory() {
  doc.value.categories.push({ name: uniqueName('New Category', doc.value.categories.map(c => c.name)), originalName: null, description: null, models: [] })
  select(doc.value.categories.length - 1, null)
}
function addModel(c: number) {
  const models = doc.value.categories[c].models
  models.push({ name: uniqueName('NewModel', allModels.value), originalName: null, description: null, storedName: null, properties: [], relations: [] })
  collapsed.delete(`c${c}`)
  select(c, models.length - 1)
}
function memberNames(r: RecordModel) { return [...r.properties.map(p => p.name), ...r.relations.map(x => x.name)] }
function addProperty() {
  if (!record.value) return
  record.value.properties.push(newProperty(uniqueName('NewProperty', memberNames(record.value))))
  select(sel.value.c, sel.value.m, { kind: 'property', index: record.value.properties.length - 1 })
  inspectorTab.value = 'properties'
}
function addRelation() {
  if (!record.value) return
  record.value.relations.push({ name: uniqueName('Related', memberNames(record.value)), originalName: null,
    kind: model.value?.navigations ? 'HasMany' : 'HasOne', target: allModels.value.find(n => n !== record.value!.name) ?? allModels.value[0] ?? '',
    inverseProperty: null, inverseRelation: null, storeAsCollection: false })
  select(sel.value.c, sel.value.m, { kind: 'relation', index: record.value.relations.length - 1 })
  inspectorTab.value = 'relations'
}
function removeMember() {
  if (!record.value || !sel.value.member) return
  const list = sel.value.member.kind === 'property' ? record.value.properties : record.value.relations
  const item = list[sel.value.member.index]
  if (item.originalName && !confirm(`Remove ${item.name}? Its stored values are dropped when you save.`)) return
  list.splice(sel.value.member.index, 1)
  select(sel.value.c, sel.value.m)
}
function removeModel() {
  if (!record.value || sel.value.m === null) return
  if (record.value.originalName && !confirm(`Remove ${record.value.name}? Its table and data are dropped when you save.`)) return
  category.value!.models.splice(sel.value.m, 1)
  select(sel.value.c, null)
}
function removeCategory() {
  if (!category.value || !confirm(`Remove ${category.value.name} and its ${category.value.models.length} model(s)?`)) return
  doc.value.categories.splice(sel.value.c, 1)
  select(0, null)
}
/** A value property becomes a relation (or back); it's a new member, so the old one is dropped on save. */
function convertToRelation() {
  if (!record.value || !property.value) return
  const name = property.value.name
  record.value.properties.splice((sel.value.member as Member).index, 1)
  record.value.relations.push({ name, originalName: null, kind: 'HasOne', target: allModels.value.find(n => n !== record.value!.name) ?? '',
    inverseProperty: null, inverseRelation: null, storeAsCollection: false })
  select(sel.value.c, sel.value.m, { kind: 'relation', index: record.value.relations.length - 1 })
}
function convertToValue() {
  if (!record.value || !relation.value) return
  const name = relation.value.name
  record.value.relations.splice((sel.value.member as Member).index, 1)
  record.value.properties.push(newProperty(name))
  select(sel.value.c, sel.value.m, { kind: 'property', index: record.value.properties.length - 1 })
  inspectorTab.value = 'properties'
}

/** Required / not null / optional, mapped onto nullable and [Required]. */
function presence(p: PropertyModel) { return p.nullable ? 'optional' : p.required ? 'required' : 'notnull' }
function setPresence(p: PropertyModel, value: string) {
  p.nullable = value === 'optional'
  p.required = value === 'required'
}
function setType(p: PropertyModel, type: PropertyType) {
  p.type = type
  if (type !== 'String') p.maxLength = null
  if (type !== 'Decimal') { p.precision = null; p.scale = null }
}
function num(value: string) { return value === '' ? null : Number(value) }
function text(value: string) { return value.trim() === '' ? null : value }
function presenceLabel(p: PropertyModel) { return { required: 'Required', notnull: 'Not null', optional: 'Optional' }[presence(p)] }
function tryKey(i: number) { return `${modelPath.value}.${i}` }

// ---- Issues ----
function issue(path: string) { return issues.value.find(i => i.path === path)?.message }
function hasIssueUnder(path: string) { return issues.value.some(i => i.path.startsWith(path)) }
function go(path: string) {
  const match = /^categories\[(\d+)\](?:\.models\[(\d+)\](?:\.(properties|relations)\[(\d+)\])?)?/.exec(path)
  if (!match) return
  const member: Member | null = match[3] ? { kind: match[3] === 'properties' ? 'property' : 'relation', index: Number(match[4]) } : null
  select(Number(match[1]), match[2] === undefined ? null : Number(match[2]), member)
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
    reviewDialog.value?.showModal()
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'The change could not be checked.'
  } finally {
    busy.value = false
  }
}

async function save() {
  busy.value = true
  try {
    const result = await api.saveModel(props.projectId, doc.value, needsConfirmation.value, text(message.value))
    reviewDialog.value?.close()
    if (result.run) {
      runId.value = result.run.id
      runDone.value = false
      buildDialog.value?.showModal()
    }
  } catch (e) {
    reviewDialog.value?.close()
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
    emit('saved')
  }
}

function closeBuild() {
  buildDialog.value?.close()
  if (runDone.value) runId.value = null
}

function discard() {
  doc.value = JSON.parse(saved.value)
  issues.value = []
  select(Math.min(sel.value.c, Math.max(doc.value.categories.length - 1, 0)), null)
}

const riskClass = { Safe: 'success', Risky: 'warning', Destructive: 'danger' } as const
</script>

<template>
  <div class="designer-wrap">
    <Teleport defer to="#project-actions">
      <template v-if="model?.canEdit">
        <span class="muted status">{{ dirty ? 'Unsaved changes' : doc.baseCommit ? `Saved · ${doc.baseCommit.slice(0, 7)}` : 'Nothing saved yet' }}</span>
        <button v-if="runId && !runDone" class="btn" type="button" @click="buildDialog?.showModal()">Building…</button>
        <button class="btn" type="button" :disabled="!dirty || busy || !canEdit" @click="discard">Discard</button>
        <button class="btn primary" type="button" :disabled="!dirty || busy || !canEdit" @click="review">Review and save</button>
      </template>
    </Teleport>

    <div v-if="error" class="alert error" role="alert">
      {{ error }} <button v-if="error.includes('Reload')" class="btn small" type="button" @click="load">Reload</button>
    </div>
    <div v-if="issues.length" class="alert error issues" role="alert">
      <strong>Fix these before saving:</strong>
      <ul><li v-for="i in issues" :key="i.path + i.message"><a href="#" @click.prevent="go(i.path)">{{ i.message }}</a></li></ul>
    </div>

    <div v-if="model" class="designer" :class="{ inspecting: !!sel.member }">
      <!-- Tree -->
      <aside class="panel tree" aria-label="Model tree">
        <div class="panel-head">
          <h2>Model</h2>
          <button v-if="canEdit" class="btn small" type="button" title="Add a category" @click="addCategory"><Icon name="plus" /> Category</button>
        </div>
        <p v-if="!doc.categories.length" class="muted pad">Start with a category: a group of related models, such as "Online Shop".</p>
        <ul class="nodes" role="tree">
          <li v-for="(c, ci) in doc.categories" :key="ci" role="treeitem" :aria-expanded="!collapsed.has(`c${ci}`)">
            <div class="node category" :class="{ active: isSelected(ci, null), invalid: hasIssueUnder(`categories[${ci}]`) }">
              <button type="button" class="twisty" :class="{ open: !collapsed.has(`c${ci}`) }" :aria-label="collapsed.has(`c${ci}`) ? 'Expand' : 'Collapse'" @click="toggle(`c${ci}`)"><Icon name="chevron" /></button>
              <button type="button" class="label" @click="select(ci, null)">{{ c.name || 'Unnamed category' }}</button>
            </div>
            <ul v-if="!collapsed.has(`c${ci}`)" role="group">
              <li v-for="(m, mi) in c.models" :key="mi" role="treeitem" :aria-expanded="!collapsed.has(`c${ci}m${mi}`)">
                <div class="node model" :class="{ active: isSelected(ci, mi), invalid: hasIssueUnder(`categories[${ci}].models[${mi}]`) }">
                  <button type="button" class="twisty" :class="{ open: !collapsed.has(`c${ci}m${mi}`) }" :aria-label="collapsed.has(`c${ci}m${mi}`) ? 'Expand' : 'Collapse'" @click="toggle(`c${ci}m${mi}`)"><Icon name="chevron" /></button>
                  <button type="button" class="label" @click="select(ci, mi)">{{ m.name || 'Unnamed model' }}</button>
                </div>
                <ul v-if="!collapsed.has(`c${ci}m${mi}`)" role="group">
                  <li v-for="(p, pi) in m.properties" :key="`p${pi}`" role="treeitem">
                    <button type="button" class="node member" :class="{ active: isSelected(ci, mi, { kind: 'property', index: pi }), invalid: hasIssueUnder(`categories[${ci}].models[${mi}].properties[${pi}]`) }"
                      @click="select(ci, mi, { kind: 'property', index: pi })">
                      <span>{{ p.name || 'Unnamed' }}</span><span class="type">{{ typeLabel(p) }}</span>
                    </button>
                  </li>
                  <li v-for="(r, ri) in m.relations" :key="`r${ri}`" role="treeitem">
                    <button type="button" class="node member" :class="{ active: isSelected(ci, mi, { kind: 'relation', index: ri }), invalid: hasIssueUnder(`categories[${ci}].models[${mi}].relations[${ri}]`) }"
                      @click="select(ci, mi, { kind: 'relation', index: ri })">
                      <span>{{ r.name || 'Unnamed' }}</span><span class="type">→ {{ r.target }}{{ r.kind === 'HasMany' ? '[]' : '' }}</span>
                    </button>
                  </li>
                </ul>
              </li>
              <li v-if="canEdit"><button type="button" class="node add" @click="addModel(ci)">+ Model</button></li>
            </ul>
          </li>
        </ul>
      </aside>

      <!-- Main: category or model -->
      <section class="panel main">
        <div v-if="category && !record" class="stack pad">
          <h2>Category</h2>
          <label class="field">
            <span>Name</span>
            <input v-model="category.name" :disabled="!canEdit" :class="{ invalid: issue(`${modelPath}.name`) }" />
            <div class="hint">{{ issue(`${modelPath}.name`) ?? 'Becomes the record interface (e.g. "Online Shop" → IOnlineShop) and the API route.' }}</div>
          </label>
          <label class="field"><span>Description</span><input v-model="category.description" :disabled="!canEdit" /></label>
          <div>
            <h2>Models</h2>
            <p v-if="!category.models.length" class="muted">No models yet.</p>
            <div class="model-list">
              <button v-for="(m, mi) in category.models" :key="mi" type="button" class="model-card" @click="select(sel.c, mi)">
                <strong>{{ m.name }}</strong><span class="muted">{{ m.properties.length }} properties · {{ m.relations.length }} relations</span>
              </button>
            </div>
          </div>
          <div class="row">
            <button v-if="canEdit" class="btn" type="button" @click="addModel(sel.c)"><Icon name="plus" /> Add model</button>
            <button v-if="canEdit" class="btn danger" type="button" @click="removeCategory">Remove category</button>
          </div>
        </div>

        <div v-else-if="record" class="model-form">
          <div class="model-head pad">
            <label class="field">
              <span>Model name</span>
              <input v-model="record.name" :disabled="!canEdit" :class="{ invalid: issue(`${modelPath}.name`) }" />
              <div class="hint">{{ issue(`${modelPath}.name`) ?? (record.storedName ? `Stored as ${record.storedName} (kept from a rename).` : 'A C# class name, e.g. Product.') }}</div>
            </label>
            <label class="field"><span>Description</span><input v-model="record.description" :disabled="!canEdit" placeholder="What this model holds" /></label>
          </div>

          <div class="rows" role="list">
            <div v-for="(p, pi) in record.properties" :key="`p${pi}`" role="listitem" class="form-row"
              :class="{ selected: isSelected(sel.c, sel.m, { kind: 'property', index: pi }), invalid: hasIssueUnder(`${modelPath}.properties[${pi}]`) }"
              @click="select(sel.c, sel.m, { kind: 'property', index: pi })">
              <div class="row-label">
                <strong>{{ p.label || p.name || 'Unnamed' }}<span v-if="p.required" class="req" title="Required">*</span></strong>
                <span class="caption">{{ p.name }} · {{ typeLabel(p) }} · {{ presenceLabel(p) }}<template v-if="p.unique"> · unique</template><template v-if="p.default"> · default {{ p.default }}</template></span>
              </div>
              <div class="row-input" @click.stop="select(sel.c, sel.m, { kind: 'property', index: pi })">
                <label v-if="p.type === 'Bool'" class="row inline">
                  <input type="checkbox" class="check" :checked="tryValues[tryKey(pi)] === true" :aria-label="`Try a value for ${p.name}`"
                    @change="tryValues[tryKey(pi)] = ($event.target as HTMLInputElement).checked" />
                  <span class="muted">{{ tryValues[tryKey(pi)] === true ? 'true' : 'false' }}</span>
                </label>
                <template v-else>
                  <input :type="inputType(p.type)" :placeholder="example(p)" :value="tryValues[tryKey(pi)] ?? ''" :aria-label="`Try a value for ${p.name}`"
                    :class="{ invalid: tryValues[tryKey(pi)] !== undefined && !checkValue(p, tryValues[tryKey(pi)]).ok }"
                    @input="tryValues[tryKey(pi)] = ($event.target as HTMLInputElement).value" />
                  <div v-if="tryValues[tryKey(pi)] !== undefined" class="hint" :class="{ bad: !checkValue(p, tryValues[tryKey(pi)]).ok }">
                    {{ checkValue(p, tryValues[tryKey(pi)]).message }}
                  </div>
                </template>
              </div>
            </div>

            <div v-for="(r, ri) in record.relations" :key="`r${ri}`" role="listitem" class="form-row"
              :class="{ selected: isSelected(sel.c, sel.m, { kind: 'relation', index: ri }), invalid: hasIssueUnder(`${modelPath}.relations[${ri}]`) }"
              @click="select(sel.c, sel.m, { kind: 'relation', index: ri })">
              <div class="row-label">
                <strong>{{ r.name || 'Unnamed' }}</strong>
                <span class="caption">{{ r.kind === 'HasMany' ? 'Has many' : 'Has one' }} {{ r.target }}<template v-if="r.inverseProperty"> · ↔ {{ r.target }}.{{ r.inverseProperty }}</template></span>
              </div>
              <div class="row-input relation-preview">
                <Icon name="relation" />
                <span class="muted">{{ r.kind === 'HasMany' ? `A list of ${r.target} records` : `One ${r.target} record` }}</span>
              </div>
            </div>

            <p v-if="!record.properties.length && !record.relations.length" class="muted pad">No properties yet.</p>
          </div>

          <div v-if="canEdit" class="row pad add-bar">
            <button class="btn small" type="button" @click="addProperty"><Icon name="plus" /> Property</button>
            <button v-if="model.references" class="btn small" type="button" :disabled="!allModels.length" @click="addRelation"><Icon name="plus" /> Relation</button>
            <button class="btn small danger push" type="button" @click="removeModel">Remove model</button>
          </div>
        </div>

        <p v-else class="muted pad">Add a category to start designing the model.</p>
      </section>

      <!-- Inspector -->
      <aside v-if="sel.member && (property || relation)" class="panel inspector" aria-label="Property settings">
        <div class="panel-head">
          <h2>{{ property?.name || relation?.name || 'Property' }}</h2>
          <button class="btn small" type="button" title="Close" aria-label="Close settings" @click="select(sel.c, sel.m)">✕</button>
        </div>
        <div class="tabs" role="tablist">
          <button v-for="t in (['properties', 'relations', 'conversions'] as const)" :key="t" type="button" role="tab" class="tab"
            :class="{ active: inspectorTab === t }" :aria-selected="inspectorTab === t" @click="inspectorTab = t">
            {{ t[0].toUpperCase() + t.slice(1) }}
          </button>
        </div>

        <!-- Properties -->
        <div v-if="inspectorTab === 'properties'" class="stack pad">
          <template v-if="property">
            <label class="field">
              <span>Name</span>
              <input v-model="property.name" :disabled="!canEdit" :class="{ invalid: issue(`${memberPath}.name`) }" />
              <div class="hint">{{ issue(`${memberPath}.name`) ?? (property.storedName ? `Stored as ${property.storedName} (kept from a rename).` : 'A C# property name.') }}</div>
            </label>
            <div class="pair">
              <label class="field">
                <span>Type</span>
                <select :value="property.type" :disabled="!canEdit" @change="setType(property, ($event.target as HTMLSelectElement).value as PropertyType)">
                  <option v-for="t in propertyTypes" :key="t" :value="t">{{ t }}</option>
                </select>
              </label>
              <label class="field">
                <span>Value</span>
                <select :value="presence(property)" :disabled="!canEdit" @change="setPresence(property, ($event.target as HTMLSelectElement).value)">
                  <option value="required">Required</option>
                  <option value="notnull">Not null</option>
                  <option value="optional">Optional</option>
                </select>
              </label>
            </div>
            <label v-if="property.type === 'String'" class="field">
              <span>Max length</span>
              <input type="number" min="1" :value="property.maxLength ?? ''" :disabled="!canEdit" placeholder="Unlimited"
                :class="{ invalid: issue(`${memberPath}.maxLength`) }" @input="property.maxLength = num(($event.target as HTMLInputElement).value)" />
            </label>
            <div v-if="property.type === 'Decimal'" class="pair">
              <label class="field">
                <span>Precision</span>
                <input type="number" min="1" max="38" :value="property.precision ?? ''" :disabled="!canEdit" placeholder="Provider default"
                  :class="{ invalid: issue(`${memberPath}.precision`) }" @input="property.precision = num(($event.target as HTMLInputElement).value)" />
              </label>
              <label class="field">
                <span>Scale</span>
                <input type="number" min="0" :value="property.scale ?? ''" :disabled="!canEdit" placeholder="0"
                  :class="{ invalid: issue(`${memberPath}.scale`) }" @input="property.scale = num(($event.target as HTMLInputElement).value)" />
              </label>
            </div>
            <div v-if="property.type === 'Decimal'" class="hint">Precision is the total digits; scale the digits after the point. 18 and 2 fit money.</div>
            <label class="field">
              <span>Default value</span>
              <input :value="property.default ?? ''" :disabled="!canEdit" placeholder="None" :class="{ invalid: property.default && !checkValue(property, property.default, true).ok }"
                @input="property.default = text(($event.target as HTMLInputElement).value)" />
              <div class="hint" :class="{ bad: property.default && !checkValue(property, property.default, true).ok }">
                {{ issue(`${memberPath}.default`) ?? (property.default ? checkValue(property, property.default, true).message : 'Stored by the database when a new record has no value.') }}
              </div>
            </label>
            <label class="field"><span>Label</span><input :value="property.label ?? ''" :disabled="!canEdit" placeholder="Shown in forms and tables" @input="property.label = text(($event.target as HTMLInputElement).value)" /></label>
            <label class="field"><span>Description</span><textarea class="plain" :value="property.description ?? ''" :disabled="!canEdit" rows="2" @input="property.description = text(($event.target as HTMLTextAreaElement).value)" /></label>
            <label class="field">
              <span>Display format</span>
              <select :value="property.format ?? ''" :disabled="!canEdit" @change="property.format = text(($event.target as HTMLSelectElement).value)">
                <option value="">Default</option>
                <option v-for="f in formats" :key="f" :value="f">{{ f }}</option>
              </select>
            </label>
            <div class="row">
              <label class="row inline"><input v-model="property.unique" type="checkbox" class="check" :disabled="!canEdit" /> Unique</label>
              <label class="row inline"><input v-model="property.indexed" type="checkbox" class="check" :disabled="!canEdit || property.unique" /> Indexed</label>
            </div>
          </template>
          <template v-else-if="relation">
            <label class="field">
              <span>Name</span>
              <input v-model="relation.name" :disabled="!canEdit" :class="{ invalid: issue(`${memberPath}.name`) }" />
              <div class="hint">{{ issue(`${memberPath}.name`) ?? 'A C# property name.' }}</div>
            </label>
            <p class="muted">This property links to other records; its settings are on the Relations tab.</p>
          </template>
          <div v-if="canEdit" class="row"><button class="btn small danger" type="button" @click="removeMember">Remove property</button></div>
        </div>

        <!-- Relations -->
        <div v-else-if="inspectorTab === 'relations'" class="stack pad">
          <template v-if="relation">
            <label class="field">
              <span>Kind</span>
              <select v-model="relation.kind" :disabled="!canEdit">
                <option value="HasOne">Has one (DbHasOne)</option>
                <option value="HasMany" :disabled="!model.navigations && model.provider !== 'LiteDb'">Has many (DbHasMany)</option>
              </select>
            </label>
            <label class="field">
              <span>Target model</span>
              <select v-model="relation.target" :disabled="!canEdit" :class="{ invalid: issue(`${memberPath}.target`) }">
                <option v-for="name in allModels" :key="name" :value="name">{{ name }}</option>
              </select>
              <div v-if="issue(`${memberPath}.target`)" class="hint bad">{{ issue(`${memberPath}.target`) }}</div>
            </label>
            <label class="field">
              <span>Inverse property</span>
              <input :value="relation.inverseProperty ?? ''" :disabled="!canEdit" list="inverse-options" placeholder="None (one-sided)"
                @input="relation.inverseProperty = text(($event.target as HTMLInputElement).value)" />
              <datalist id="inverse-options"><option v-for="n in targetRelations" :key="n" :value="n" /></datalist>
              <div class="hint">The property on {{ relation.target || 'the target' }} that points back here (InverseProperty).</div>
            </label>
            <label class="field">
              <span>Inverse relation</span>
              <select :value="relation.inverseRelation ?? ''" :disabled="!canEdit"
                @change="relation.inverseRelation = (text(($event.target as HTMLSelectElement).value) as RelationModel['inverseRelation'])">
                <option value="">Automatic</option>
                <option value="ToOne">To one: the target points back to one</option>
                <option value="ToMany">To many: the target has a list back</option>
                <option value="SingleSided">Single-sided: no way back</option>
              </select>
              <div class="hint">InverseRelation. Automatic: single-sided without an inverse property, otherwise the opposite of the kind.</div>
            </label>
            <label v-if="relation.kind === 'HasMany'" class="row inline">
              <input v-model="relation.storeAsCollection" type="checkbox" class="check" :disabled="!canEdit" />
              Store as collection (inline with the record, not as linked rows)
            </label>
            <div v-if="canEdit" class="row"><button class="btn small" type="button" @click="convertToValue">Make it a value property</button></div>
          </template>
          <template v-else>
            <p class="muted">{{ property?.name }} holds a value. A relation links this model to other records instead.</p>
            <p v-if="!model.references" class="muted">{{ model.provider }} can't store relations between records.</p>
            <div v-else-if="canEdit"><button class="btn small" type="button" @click="convertToRelation">Make it a relation</button></div>
          </template>
        </div>

        <!-- Conversions -->
        <div v-else class="stack pad">
          <p class="muted">Coming later: how incoming data is transformed before it's stored, such as trimming text, parsing dates in a given format, or mapping codes to values.</p>
        </div>
      </aside>
    </div>

    <dialog ref="reviewDialog" aria-labelledby="review-title" class="wide">
      <form class="stack" @submit.prevent="save">
        <h2 id="review-title">Review changes</h2>
        <p v-if="!changes.length" class="muted">No changes to existing models. Saving regenerates the code.</p>
        <ul v-else class="changes">
          <li v-for="(c, i) in changes" :key="i">
            <span class="badge" :class="riskClass[c.risk]">{{ c.risk }}</span>
            <strong>{{ c.target }}</strong>: {{ c.description }}
          </li>
        </ul>
        <label v-if="needsConfirmation" class="row inline alert warning">
          <input v-model="acknowledged" type="checkbox" class="check" /> I understand these changes affect existing data.
        </label>
        <label class="field"><span>Commit message (optional)</span><input v-model="message" placeholder="Describes the change in the project's history" /></label>
        <div class="row">
          <button class="btn primary" type="submit" :disabled="busy || (needsConfirmation && !acknowledged)">Save, build and migrate</button>
          <button class="btn" type="button" @click="reviewDialog?.close()">Cancel</button>
        </div>
      </form>
    </dialog>

    <dialog ref="buildDialog" aria-labelledby="build-title" class="wide" @close="runDone && (runId = null)">
      <div class="stack build">
        <h2 id="build-title" class="sr-only">Build</h2>
        <BuildLog v-if="runId" :project-id="projectId" :run-id="runId" @finished="finished" />
        <div class="row end">
          <button class="btn" type="button" @click="closeBuild">{{ runDone ? 'Close' : 'Hide (keeps running)' }}</button>
        </div>
      </div>
    </dialog>
  </div>
</template>

<style scoped>
.designer-wrap { display: flex; flex-direction: column; gap: 12px; min-height: 0; }
.designer { flex: 1; min-height: 0; display: grid; grid-template-columns: 260px minmax(0, 1fr); gap: 16px; }
.designer.inspecting { grid-template-columns: 260px minmax(0, 1fr) 360px; }
.panel { background: var(--surface); border: 1px solid var(--border); border-radius: var(--radius); box-shadow: var(--shadow); overflow: auto; min-height: 0; }
.panel-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 12px 14px; border-bottom: 1px solid var(--border); position: sticky; top: 0; background: var(--surface); z-index: 1; }
.panel-head h2 { margin: 0; font-size: 15px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.pad { padding: 16px; }
.status { margin-right: 4px; }

/* Tree */
.nodes, .nodes ul { list-style: none; margin: 0; padding: 0; }
.nodes { padding: 8px; }
.nodes ul { padding-left: 14px; }
.node { display: flex; align-items: center; gap: 2px; width: 100%; border-radius: 6px; border: 0; background: none; color: var(--text); font: inherit; text-align: left; }
.node:hover { background: var(--surface-2); }
.node.active { background: var(--primary-soft); color: var(--primary); }
.node.invalid, .node.invalid .label { color: var(--danger); }
.node .label { flex: 1; min-width: 0; border: 0; background: none; color: inherit; font: inherit; text-align: left; padding: 5px 6px; cursor: pointer; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.node.category .label { font-weight: 600; }
.twisty { border: 0; background: none; color: var(--text-muted); padding: 2px; cursor: pointer; display: inline-flex; border-radius: 4px; }
.twisty :deep(svg) { width: 14px; height: 14px; transition: transform 0.12s; }
.twisty.open :deep(svg) { transform: rotate(90deg); }
.node.member { justify-content: space-between; gap: 8px; padding: 4px 8px 4px 24px; cursor: pointer; font-size: 13px; }
.node.member span:first-child { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.node .type { color: var(--text-muted); font-size: 11px; font-family: ui-monospace, Consolas, monospace; white-space: nowrap; }
.node.active .type { color: inherit; }
.node.add { padding: 4px 8px 4px 24px; color: var(--text-muted); font-size: 13px; cursor: pointer; }

/* Main */
.main { display: flex; flex-direction: column; }
.model-form { display: flex; flex-direction: column; min-height: 0; }
.model-head { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 2fr); gap: 16px; border-bottom: 1px solid var(--border); }
.rows { display: flex; flex-direction: column; }
.form-row {
  display: grid; grid-template-columns: minmax(180px, 2fr) minmax(0, 3fr); gap: 16px; align-items: start;
  padding: 12px 16px; border-bottom: 1px solid var(--border); cursor: pointer; border-left: 3px solid transparent;
}
.form-row:hover { background: var(--surface-2); }
.form-row.selected { background: var(--primary-soft); border-left-color: var(--primary); }
.form-row.invalid { border-left-color: var(--danger); }
.row-label { display: flex; flex-direction: column; gap: 2px; min-width: 0; padding-top: 6px; }
.row-label strong { overflow: hidden; text-overflow: ellipsis; }
.req { color: var(--danger); margin-left: 2px; }
.caption { font-size: 12px; color: var(--text-muted); font-family: ui-monospace, Consolas, monospace; overflow: hidden; text-overflow: ellipsis; }
.row-input { min-width: 0; }
.relation-preview { display: flex; align-items: center; gap: 8px; padding-top: 6px; color: var(--text-muted); }
.hint.bad { color: var(--danger); }
.add-bar { border-top: 1px solid var(--border); position: sticky; bottom: 0; background: var(--surface); margin-top: auto; }
.push { margin-left: auto; }
.model-list { display: grid; gap: 8px; grid-template-columns: repeat(auto-fill, minmax(200px, 1fr)); }
.model-card { display: flex; flex-direction: column; gap: 2px; text-align: left; padding: 10px 12px; border: 1px solid var(--border); border-radius: 6px; background: var(--surface); color: var(--text); font: inherit; cursor: pointer; }
.model-card:hover { border-color: var(--primary); }

/* Inspector */
.inspector .tabs { display: flex; gap: 2px; padding: 0 10px; border-bottom: 1px solid var(--border); }
.inspector .tab { border: 0; background: none; color: var(--text-muted); font: inherit; font-weight: 500; padding: 8px 10px; cursor: pointer; }
.inspector .tab.active { color: var(--primary); box-shadow: inset 0 -2px 0 var(--primary); }
.pair { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }
textarea.plain { font: inherit; font-size: 14px; min-height: 60px; }

input.invalid, select.invalid { border-color: var(--danger); }
.check { width: auto; }
.inline { gap: 8px; }
.issues ul { margin: 6px 0 0; padding-left: 18px; }
.changes { list-style: none; padding: 0; margin: 0; display: grid; gap: 8px; max-height: 320px; overflow: auto; }
dialog.wide { width: min(680px, calc(100vw - 32px)); }
.build { padding: 20px; }
.end { justify-content: flex-end; }
.sr-only { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); }

@media (max-width: 1100px) {
  .designer.inspecting { grid-template-columns: 220px minmax(0, 1fr); }
  .designer.inspecting .inspector { grid-column: 1 / -1; max-height: 50vh; }
}
@media (max-width: 760px) {
  .designer, .designer.inspecting { grid-template-columns: 1fr; }
  .tree { max-height: 240px; }
  .model-head, .form-row { grid-template-columns: 1fr; }
}
</style>
