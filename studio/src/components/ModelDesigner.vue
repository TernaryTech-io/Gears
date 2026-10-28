<script setup lang="ts">
// The model designer: a tree (categories › models › properties), the selected model as a
// one-column form with a try-out field per property, and an inspector for the selected
// property. Save actions go in the project page's header.
import { computed, onMounted, reactive, ref, watch } from 'vue'
import {
  api, ApiError, formats, propertyTypes,
  type BuildRun, type CategoryModel, type ModelChange, type ModelDocument, type ModelIssue,
  type ProjectModel, type PropertyModel, type PropertyType, type RecordModel, type RelationModel
} from '../api'
import { checkValue, example, inputType, typeLabel } from '../values'
import BuildLog from './BuildLog.vue'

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
const reviewOpen = ref(false)
const buildOpen = ref(false)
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
    const result = await api.saveModel(props.projectId, doc.value, needsConfirmation.value, text(message.value))
    reviewOpen.value = false
    if (result.run) {
      runId.value = result.run.id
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
    emit('saved')
  }
}

// Closing the build window keeps the run going; once it's done, closing forgets it.
watch(buildOpen, open => {
  if (!open && runDone.value) runId.value = null
})

function discard() {
  doc.value = JSON.parse(saved.value)
  issues.value = []
  select(Math.min(sel.value.c, Math.max(doc.value.categories.length - 1, 0)), null)
}

const riskColor = { Safe: 'success', Risky: 'warning', Destructive: 'error' } as const
const typeItems = propertyTypes.map(t => ({ label: t, value: t }))
const presenceItems = [{ label: 'Required', value: 'required' }, { label: 'Not null', value: 'notnull' }, { label: 'Optional', value: 'optional' }]
// Select items can't have an empty value, so "nothing chosen" has a name of its own.
const formatItems = [{ label: 'Default', value: 'default' }, ...formats.map(f => ({ label: f, value: f }))]
const inverseItems = [
  { label: 'Automatic', value: 'auto' },
  { label: 'To one: the target points back to one', value: 'ToOne' },
  { label: 'To many: the target has a list back', value: 'ToMany' },
  { label: 'Single-sided: no way back', value: 'SingleSided' }
]
const inspectorTabs = [
  { label: 'Properties', value: 'properties' }, { label: 'Relations', value: 'relations' }, { label: 'Conversions', value: 'conversions' }
]
</script>

<template>
  <div class="flex min-h-0 flex-col gap-3">
    <Teleport defer to="#project-actions">
      <template v-if="model?.canEdit">
        <span class="text-sm text-muted">{{ dirty ? 'Unsaved changes' : doc.baseCommit ? `Saved · ${doc.baseCommit.slice(0, 7)}` : 'Nothing saved yet' }}</span>
        <UButton v-if="runId && !runDone" color="neutral" variant="outline" loading @click="buildOpen = true">Building…</UButton>
        <UButton color="neutral" variant="outline" icon="i-lucide-undo-2" :disabled="!dirty || busy || !canEdit" @click="discard">Discard</UButton>
        <UButton icon="i-lucide-save" :loading="busy" :disabled="!dirty || !canEdit" @click="review">Review and save</UButton>
      </template>
    </Teleport>

    <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" class="shrink-0"
      :actions="error.includes('Reload') ? [{ label: 'Reload', color: 'error', variant: 'outline', onClick: load }] : undefined" />
    <UAlert v-if="issues.length" color="error" variant="subtle" icon="i-lucide-circle-alert" title="Fix these before saving:" class="shrink-0">
      <template #description>
        <ul class="mt-1 list-disc ps-5">
          <li v-for="i in issues" :key="i.path + i.message">
            <a href="#" class="underline underline-offset-2" @click.prevent="go(i.path)">{{ i.message }}</a>
          </li>
        </ul>
      </template>
    </UAlert>

    <div v-if="model" class="grid min-h-0 flex-1 gap-4 max-md:grid-cols-1 md:grid-cols-[15rem_minmax(0,1fr)] xl:grid-cols-[16rem_minmax(0,1fr)_22rem]">
      <!-- Tree -->
      <aside class="panel max-md:max-h-60" aria-label="Model tree">
        <div class="panel-head">
          <h2 class="font-semibold text-highlighted">Model</h2>
          <UButton v-if="canEdit" size="xs" color="neutral" variant="outline" icon="i-lucide-plus" title="Add a category" @click="addCategory">Category</UButton>
        </div>
        <p v-if="!doc.categories.length" class="p-4 text-sm text-muted">Start with a category: a group of related models, such as "Online Shop".</p>
        <ul class="p-2 text-sm" role="tree">
          <li v-for="(c, ci) in doc.categories" :key="ci" role="treeitem" :aria-expanded="!collapsed.has(`c${ci}`)">
            <div class="node" :class="{ active: isSelected(ci, null), invalid: hasIssueUnder(`categories[${ci}]`) }">
              <button type="button" class="twisty" :aria-label="collapsed.has(`c${ci}`) ? 'Expand' : 'Collapse'" @click="toggle(`c${ci}`)">
                <UIcon name="i-lucide-chevron-right" class="size-3.5 transition-transform" :class="{ 'rotate-90': !collapsed.has(`c${ci}`) }" />
              </button>
              <UIcon name="i-lucide-folder" class="size-4 shrink-0 text-muted" />
              <button type="button" class="label font-semibold" @click="select(ci, null)">{{ c.name || 'Unnamed category' }}</button>
            </div>
            <ul v-if="!collapsed.has(`c${ci}`)" role="group" class="ps-3.5">
              <li v-for="(m, mi) in c.models" :key="mi" role="treeitem" :aria-expanded="!collapsed.has(`c${ci}m${mi}`)">
                <div class="node" :class="{ active: isSelected(ci, mi), invalid: hasIssueUnder(`categories[${ci}].models[${mi}]`) }">
                  <button type="button" class="twisty" :aria-label="collapsed.has(`c${ci}m${mi}`) ? 'Expand' : 'Collapse'" @click="toggle(`c${ci}m${mi}`)">
                    <UIcon name="i-lucide-chevron-right" class="size-3.5 transition-transform" :class="{ 'rotate-90': !collapsed.has(`c${ci}m${mi}`) }" />
                  </button>
                  <UIcon name="i-lucide-table-2" class="size-4 shrink-0 text-muted" />
                  <button type="button" class="label" @click="select(ci, mi)">{{ m.name || 'Unnamed model' }}</button>
                </div>
                <ul v-if="!collapsed.has(`c${ci}m${mi}`)" role="group">
                  <li v-for="(p, pi) in m.properties" :key="`p${pi}`" role="treeitem">
                    <button type="button" class="node member" :class="{ active: isSelected(ci, mi, { kind: 'property', index: pi }), invalid: hasIssueUnder(`categories[${ci}].models[${mi}].properties[${pi}]`) }"
                      @click="select(ci, mi, { kind: 'property', index: pi })">
                      <span class="truncate">{{ p.name || 'Unnamed' }}</span><span class="type">{{ typeLabel(p) }}</span>
                    </button>
                  </li>
                  <li v-for="(r, ri) in m.relations" :key="`r${ri}`" role="treeitem">
                    <button type="button" class="node member" :class="{ active: isSelected(ci, mi, { kind: 'relation', index: ri }), invalid: hasIssueUnder(`categories[${ci}].models[${mi}].relations[${ri}]`) }"
                      @click="select(ci, mi, { kind: 'relation', index: ri })">
                      <span class="truncate">{{ r.name || 'Unnamed' }}</span><span class="type">→ {{ r.target }}{{ r.kind === 'HasMany' ? '[]' : '' }}</span>
                    </button>
                  </li>
                </ul>
              </li>
              <li v-if="canEdit">
                <button type="button" class="node member text-muted" @click="addModel(ci)">
                  <span class="flex items-center gap-1"><UIcon name="i-lucide-plus" class="size-3.5" /> Model</span>
                </button>
              </li>
            </ul>
          </li>
        </ul>
      </aside>

      <!-- Main: category or model -->
      <section class="panel flex flex-col">
        <div v-if="category && !record" class="flex flex-col gap-5 p-5">
          <h2 class="font-semibold text-highlighted">Category</h2>
          <UFormField label="Name" :error="issue(`${modelPath}.name`)"
            :help="issue(`${modelPath}.name`) ? undefined : 'Becomes the record interface (e.g. &quot;Online Shop&quot; → IOnlineShop) and the API route.'">
            <UInput v-model="category.name" :disabled="!canEdit" class="w-full" />
          </UFormField>
          <UFormField label="Description">
            <UInput :model-value="category.description ?? ''" :disabled="!canEdit" class="w-full" @update:model-value="v => category!.description = text(String(v))" />
          </UFormField>
          <div>
            <h3 class="mb-2 font-semibold text-highlighted">Models</h3>
            <p v-if="!category.models.length" class="text-sm text-muted">No models yet.</p>
            <div class="grid gap-2 sm:grid-cols-[repeat(auto-fill,minmax(12rem,1fr))]">
              <button v-for="(m, mi) in category.models" :key="mi" type="button"
                class="flex flex-col gap-0.5 rounded-lg border border-default p-3 text-left text-sm transition hover:border-primary"
                @click="select(sel.c, mi)">
                <strong class="text-highlighted">{{ m.name }}</strong>
                <span class="text-muted">{{ m.properties.length }} properties · {{ m.relations.length }} relations</span>
              </button>
            </div>
          </div>
          <div class="flex gap-2">
            <UButton v-if="canEdit" color="neutral" variant="outline" icon="i-lucide-plus" @click="addModel(sel.c)">Add model</UButton>
            <UButton v-if="canEdit" color="error" variant="ghost" icon="i-lucide-trash-2" @click="removeCategory">Remove category</UButton>
          </div>
        </div>

        <div v-else-if="record" class="flex min-h-full flex-col">
          <div class="grid gap-4 border-b border-default p-5 sm:grid-cols-[minmax(0,1fr)_minmax(0,2fr)]">
            <UFormField label="Model name" :error="issue(`${modelPath}.name`)"
              :help="issue(`${modelPath}.name`) ? undefined : record.storedName ? `Stored as ${record.storedName} (kept from a rename).` : 'A C# class name, e.g. Product.'">
              <UInput v-model="record.name" :disabled="!canEdit" class="w-full" />
            </UFormField>
            <UFormField label="Description">
              <UInput :model-value="record.description ?? ''" :disabled="!canEdit" placeholder="What this model holds" class="w-full"
                @update:model-value="v => record!.description = text(String(v))" />
            </UFormField>
          </div>

          <div role="list">
            <div v-for="(p, pi) in record.properties" :key="`p${pi}`" role="listitem" class="form-row"
              :class="{ selected: isSelected(sel.c, sel.m, { kind: 'property', index: pi }), invalid: hasIssueUnder(`${modelPath}.properties[${pi}]`) }"
              @click="select(sel.c, sel.m, { kind: 'property', index: pi })">
              <div class="flex min-w-0 flex-col gap-0.5 pt-1.5">
                <strong class="truncate text-highlighted">{{ p.label || p.name || 'Unnamed' }}<span v-if="p.required" class="ms-0.5 text-error" title="Required">*</span></strong>
                <span class="truncate font-mono text-xs text-muted">{{ p.name }} · {{ typeLabel(p) }} · {{ presenceLabel(p) }}<template v-if="p.unique"> · unique</template><template v-if="p.default"> · default {{ p.default }}</template></span>
              </div>
              <div class="min-w-0" @click.stop="select(sel.c, sel.m, { kind: 'property', index: pi })">
                <USwitch v-if="p.type === 'Bool'" :model-value="tryValues[tryKey(pi)] === true" :label="tryValues[tryKey(pi)] === true ? 'true' : 'false'"
                  :aria-label="`Try a value for ${p.name}`" class="pt-1.5" @update:model-value="tryValues[tryKey(pi)] = $event" />
                <template v-else>
                  <UInput :type="inputType(p.type)" :placeholder="example(p)" :model-value="String(tryValues[tryKey(pi)] ?? '')" :aria-label="`Try a value for ${p.name}`"
                    :color="tryValues[tryKey(pi)] !== undefined && !checkValue(p, tryValues[tryKey(pi)]).ok ? 'error' : undefined"
                    :highlight="tryValues[tryKey(pi)] !== undefined && !checkValue(p, tryValues[tryKey(pi)]).ok" class="w-full"
                    @update:model-value="v => tryValues[tryKey(pi)] = String(v)" />
                  <p v-if="tryValues[tryKey(pi)] !== undefined" class="mt-1 text-xs"
                    :class="checkValue(p, tryValues[tryKey(pi)]).ok ? 'text-muted' : 'text-error'">
                    {{ checkValue(p, tryValues[tryKey(pi)]).message }}
                  </p>
                </template>
              </div>
            </div>

            <div v-for="(r, ri) in record.relations" :key="`r${ri}`" role="listitem" class="form-row"
              :class="{ selected: isSelected(sel.c, sel.m, { kind: 'relation', index: ri }), invalid: hasIssueUnder(`${modelPath}.relations[${ri}]`) }"
              @click="select(sel.c, sel.m, { kind: 'relation', index: ri })">
              <div class="flex min-w-0 flex-col gap-0.5 pt-1.5">
                <strong class="truncate text-highlighted">{{ r.name || 'Unnamed' }}</strong>
                <span class="truncate font-mono text-xs text-muted">{{ r.kind === 'HasMany' ? 'Has many' : 'Has one' }} {{ r.target }}<template v-if="r.inverseProperty"> · ↔ {{ r.target }}.{{ r.inverseProperty }}</template></span>
              </div>
              <div class="flex min-w-0 items-center gap-2 pt-1.5 text-sm text-muted">
                <UIcon name="i-lucide-link-2" class="size-4" />
                {{ r.kind === 'HasMany' ? `A list of ${r.target} records` : `One ${r.target} record` }}
              </div>
            </div>

            <p v-if="!record.properties.length && !record.relations.length" class="p-5 text-sm text-muted">No properties yet.</p>
          </div>

          <div v-if="canEdit" class="sticky bottom-0 mt-auto flex gap-2 border-t border-default bg-(--gears-card) p-3">
            <UButton size="sm" color="neutral" variant="outline" icon="i-lucide-plus" @click="addProperty">Property</UButton>
            <UButton v-if="model.references" size="sm" color="neutral" variant="outline" icon="i-lucide-link-2" :disabled="!allModels.length" @click="addRelation">Relation</UButton>
            <UButton size="sm" color="error" variant="ghost" icon="i-lucide-trash-2" class="ms-auto" @click="removeModel">Remove model</UButton>
          </div>
        </div>

        <UEmpty v-else icon="i-lucide-shapes" title="No categories yet" description="Add a category to start designing the model." class="m-auto" />
      </section>

      <!-- Inspector -->
      <aside v-if="sel.member && (property || relation)" class="panel max-xl:col-span-full max-xl:max-h-[50vh]" aria-label="Property settings">
        <div class="panel-head">
          <h2 class="truncate font-semibold text-highlighted">{{ property?.name || relation?.name || 'Property' }}</h2>
          <UButton size="xs" color="neutral" variant="ghost" icon="i-lucide-x" aria-label="Close settings" @click="select(sel.c, sel.m)" />
        </div>
        <UTabs :model-value="inspectorTab" :items="inspectorTabs" :content="false" variant="link" size="sm" class="px-3"
          @update:model-value="v => inspectorTab = v as typeof inspectorTab" />

        <!-- Properties -->
        <div v-if="inspectorTab === 'properties'" class="flex flex-col gap-4 p-4">
          <template v-if="property">
            <UFormField label="Name" :error="issue(`${memberPath}.name`)"
              :help="issue(`${memberPath}.name`) ? undefined : property.storedName ? `Stored as ${property.storedName} (kept from a rename).` : 'A C# property name.'">
              <UInput v-model="property.name" :disabled="!canEdit" class="w-full" />
            </UFormField>
            <div class="grid grid-cols-2 gap-3">
              <UFormField label="Type">
                <USelect :model-value="property.type" :items="typeItems" :disabled="!canEdit" class="w-full"
                  @update:model-value="setType(property!, $event as PropertyType)" />
              </UFormField>
              <UFormField label="Value">
                <USelect :model-value="presence(property)" :items="presenceItems" :disabled="!canEdit" class="w-full"
                  @update:model-value="setPresence(property!, String($event))" />
              </UFormField>
            </div>
            <UFormField v-if="property.type === 'String'" label="Max length" :error="issue(`${memberPath}.maxLength`)">
              <UInput type="number" min="1" :model-value="property.maxLength ?? undefined" :disabled="!canEdit" placeholder="Unlimited" class="w-full"
                @update:model-value="v => property!.maxLength = num(String(v))" />
            </UFormField>
            <div v-if="property.type === 'Decimal'" class="grid grid-cols-2 gap-3">
              <UFormField label="Precision" :error="issue(`${memberPath}.precision`)">
                <UInput type="number" min="1" max="38" :model-value="property.precision ?? undefined" :disabled="!canEdit" placeholder="Provider default" class="w-full"
                  @update:model-value="v => property!.precision = num(String(v))" />
              </UFormField>
              <UFormField label="Scale" :error="issue(`${memberPath}.scale`)">
                <UInput type="number" min="0" :model-value="property.scale ?? undefined" :disabled="!canEdit" placeholder="0" class="w-full"
                  @update:model-value="v => property!.scale = num(String(v))" />
              </UFormField>
              <p class="col-span-2 text-xs text-muted">Precision is the total digits; scale the digits after the point. 18 and 2 fit money.</p>
            </div>
            <UFormField label="Default value"
              :error="issue(`${memberPath}.default`) ?? (property.default && !checkValue(property, property.default, true).ok ? checkValue(property, property.default, true).message : undefined)"
              :help="property.default ? checkValue(property, property.default, true).message : 'Stored by the database when a new record has no value.'">
              <UInput :model-value="property.default ?? ''" :disabled="!canEdit" placeholder="None" class="w-full"
                @update:model-value="v => property!.default = text(String(v))" />
            </UFormField>
            <UFormField label="Label">
              <UInput :model-value="property.label ?? ''" :disabled="!canEdit" placeholder="Shown in forms and tables" class="w-full"
                @update:model-value="v => property!.label = text(String(v))" />
            </UFormField>
            <UFormField label="Description">
              <UTextarea :model-value="property.description ?? ''" :disabled="!canEdit" :rows="2" autoresize class="w-full"
                @update:model-value="v => property!.description = text(String(v))" />
            </UFormField>
            <UFormField label="Display format">
              <USelect :model-value="property.format ?? 'default'" :items="formatItems" :disabled="!canEdit" class="w-full"
                @update:model-value="property!.format = $event === 'default' ? null : String($event)" />
            </UFormField>
            <div class="flex gap-6">
              <UCheckbox v-model="property.unique" label="Unique" :disabled="!canEdit" />
              <UCheckbox v-model="property.indexed" label="Indexed" :disabled="!canEdit || property.unique" />
            </div>
          </template>
          <template v-else-if="relation">
            <UFormField label="Name" :error="issue(`${memberPath}.name`)" :help="issue(`${memberPath}.name`) ? undefined : 'A C# property name.'">
              <UInput v-model="relation.name" :disabled="!canEdit" class="w-full" />
            </UFormField>
            <p class="text-sm text-muted">This property links to other records; its settings are on the Relations tab.</p>
          </template>
          <div v-if="canEdit">
            <UButton size="sm" color="error" variant="ghost" icon="i-lucide-trash-2" @click="removeMember">Remove property</UButton>
          </div>
        </div>

        <!-- Relations -->
        <div v-else-if="inspectorTab === 'relations'" class="flex flex-col gap-4 p-4">
          <template v-if="relation">
            <UFormField label="Kind">
              <USelect v-model="relation.kind" :disabled="!canEdit" class="w-full" :items="[
                { label: 'Has one (DbHasOne)', value: 'HasOne' },
                { label: 'Has many (DbHasMany)', value: 'HasMany', disabled: !model.navigations && model.provider !== 'LiteDb' }
              ]" />
            </UFormField>
            <UFormField label="Target model" :error="issue(`${memberPath}.target`)">
              <USelect v-model="relation.target" :items="allModels" :disabled="!canEdit" class="w-full" />
            </UFormField>
            <UFormField label="Inverse property" :help="`The property on ${relation.target || 'the target'} that points back here (InverseProperty).`">
              <UInput :model-value="relation.inverseProperty ?? ''" :disabled="!canEdit" list="inverse-options" placeholder="None (one-sided)" class="w-full"
                @update:model-value="v => relation!.inverseProperty = text(String(v))" />
              <datalist id="inverse-options"><option v-for="n in targetRelations" :key="n" :value="n" /></datalist>
            </UFormField>
            <UFormField label="Inverse relation" help="InverseRelation. Automatic: single-sided without an inverse property, otherwise the opposite of the kind.">
              <USelect :model-value="relation.inverseRelation ?? 'auto'" :items="inverseItems" :disabled="!canEdit" class="w-full"
                @update:model-value="relation!.inverseRelation = $event === 'auto' ? null : $event as RelationModel['inverseRelation']" />
            </UFormField>
            <UCheckbox v-if="relation.kind === 'HasMany'" v-model="relation.storeAsCollection" :disabled="!canEdit"
              label="Store as collection" description="Inline with the record, not as linked rows." />
            <div v-if="canEdit">
              <UButton size="sm" color="neutral" variant="outline" icon="i-lucide-arrow-left-right" @click="convertToValue">Make it a value property</UButton>
            </div>
          </template>
          <template v-else>
            <p class="text-sm text-muted">{{ property?.name }} holds a value. A relation links this model to other records instead.</p>
            <p v-if="!model.references" class="text-sm text-muted">{{ model.provider }} can't store relations between records.</p>
            <div v-else-if="canEdit">
              <UButton size="sm" color="neutral" variant="outline" icon="i-lucide-link-2" @click="convertToRelation">Make it a relation</UButton>
            </div>
          </template>
        </div>

        <!-- Conversions -->
        <div v-else class="p-4">
          <p class="text-sm text-muted">Coming later: how incoming data is transformed before it's stored, such as trimming text, parsing dates in a given format, or mapping codes to values.</p>
        </div>
      </aside>
      <!-- On wide screens the settings column stays, so the form doesn't change width. -->
      <aside v-else class="panel hidden xl:flex" aria-label="Property settings">
        <UEmpty icon="i-lucide-mouse-pointer-click" title="No property selected"
          description="Select a property to see its settings." class="m-auto" />
      </aside>
    </div>

    <UModal v-model:open="reviewOpen" title="Review changes" :ui="{ content: 'sm:max-w-2xl' }">
      <template #body>
        <form id="review-form" class="flex flex-col gap-4" @submit.prevent="save">
          <p v-if="!changes.length" class="text-sm text-muted">No changes to existing models. Saving regenerates the code.</p>
          <ul v-else class="flex max-h-80 flex-col gap-2 overflow-auto text-sm">
            <li v-for="(c, i) in changes" :key="i" class="flex items-baseline gap-2">
              <UBadge :color="riskColor[c.risk]" variant="subtle" size="sm" class="shrink-0">{{ c.risk }}</UBadge>
              <span><strong class="text-highlighted">{{ c.target }}</strong>: {{ c.description }}</span>
            </li>
          </ul>
          <UAlert v-if="needsConfirmation" color="warning" variant="subtle" icon="i-lucide-triangle-alert">
            <template #title>
              <UCheckbox v-model="acknowledged" label="I understand these changes affect existing data." />
            </template>
          </UAlert>
          <UFormField label="Commit message" hint="Optional">
            <UInput v-model="message" placeholder="Describes the change in the project's history" class="w-full" />
          </UFormField>
        </form>
      </template>
      <template #footer>
        <div class="flex w-full justify-end gap-2">
          <UButton color="neutral" variant="outline" @click="reviewOpen = false">Cancel</UButton>
          <UButton type="submit" form="review-form" :loading="busy" :disabled="needsConfirmation && !acknowledged">Save, build and migrate</UButton>
        </div>
      </template>
    </UModal>

    <UModal v-model:open="buildOpen" title="Build" :ui="{ content: 'sm:max-w-2xl' }">
      <template #body>
        <BuildLog v-if="runId" :project-id="projectId" :run-id="runId" @finished="finished" />
      </template>
      <template #footer>
        <div class="flex w-full justify-end">
          <UButton color="neutral" variant="outline" @click="buildOpen = false">{{ runDone ? 'Close' : 'Hide (keeps running)' }}</UButton>
        </div>
      </template>
    </UModal>
  </div>
</template>

<style scoped>
@reference "../assets/main.css";

.panel { @apply min-h-0 overflow-auto rounded-xl bg-(--gears-card) ring ring-default shadow-xs; }
.panel-head { @apply sticky top-0 z-10 flex items-center justify-between gap-2 border-b border-default bg-(--gears-card) px-4 py-3; }

.node { @apply flex w-full items-center gap-1 rounded-md text-left text-default hover:bg-elevated; }
.node.active { @apply bg-primary/10 text-primary; }
.node.invalid, .node.invalid .label { @apply text-error; }
.node .label { @apply min-w-0 flex-1 cursor-pointer truncate px-1.5 py-1.5 text-left; }
.twisty { @apply inline-flex cursor-pointer rounded p-0.5 text-muted; }
.node.member { @apply cursor-pointer justify-between gap-2 py-1 ps-9 pe-2 text-[13px]; }
.type { @apply font-mono text-[11px] whitespace-nowrap text-muted; }
.node.active .type { @apply text-primary; }

.form-row {
  @apply grid cursor-pointer grid-cols-1 items-start gap-2 border-b border-s-[3px] border-default border-s-transparent px-5 py-3 hover:bg-elevated/50
    sm:grid-cols-[minmax(11rem,2fr)_minmax(0,3fr)] sm:gap-4;
}
.form-row.selected { @apply border-s-primary bg-primary/5; }
.form-row.invalid { @apply border-s-error; }
</style>
