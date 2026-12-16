<script setup lang="ts">
// A data item's setup (page format 4), new or changed, saved as one undo step.
// - Source: its name and kind (a Model item reads a model's rows, a Record item one record, a Query
//   item a shared saved query's rows), its data source and what it reads. A Record item says which
//   record (its Record id, found by Id or another field) and which related records it brings as
//   child items: a has-one a Record child (projectClient), a has-many a Model child (projectTasks).
//   A Model item can include its has-one relations (row.Client). A child item reads through its
//   parent: only its name, handlers and refresh change.
// - Events: its handlers, and how often it refreshes on its own.
// A new Record item reads the page's address value (id, or {model}Id when id is taken), which is
// added to the page when it's saved. Its Record id can be emptied: it then reads none until a
// handler sets its record (setRecord); a form that makes a record there gives it that one.
// In a module, a Record or Model item can be a data input: the page gives it one of its items (by the
// Module component), so it has no Record id, includes or events of its own; it reads as that item.
import { computed, ref, watch } from 'vue'
import { kindOf, type DataItem, type DataItemKind, type PageDataRelated } from '../../api'
import { newId, useBuilder } from './builder'
import ExpressionInput from './ExpressionInput.vue'
import HandlerList from './HandlerList.vue'
import { fieldsFor, itemNameFor, savesTo, usePageData } from './pageData'

const props = defineProps<{
  /** The item to change; null to make one. */
  itemId: string | null
  /** The kinds it may be (a form takes a Record item; the others a Model or Query item); all when none. */
  accepts?: DataItemKind[] | null
  /** For an Editable table or a form: it must read something that saves. */
  saves?: boolean
  disabled?: boolean
}>()
const open = defineModel<boolean>('open', { required: true })
const emit = defineEmits<{ saved: [item: DataItem] }>()
const builder = useBuilder()
const data = usePageData()
const schema = computed(() => data?.schema.value ?? null)

const kinds = computed<DataItemKind[]>(() => props.accepts?.length ? props.accepts : ['model', 'record', 'query'])
const draft = ref<DataItem>(blank())
/** The relations chosen as related items (a Record item's). */
const related = ref<string[]>([])
const tab = ref<'source' | 'events'>('source')
const tried = ref(false)
/** The Record id it was given, while it hasn't been changed by hand: it follows the model. */
let givenRecordId: string | null = null
/** Whether its name was typed (or it has one): until then it's named from what it reads. */
const nameTouched = ref(false)

function blank(): DataItem {
  const kind = kinds.value[0] ?? 'model'
  return { id: newId(), name: '', kind, source: null, model: null, query: kind === 'query' ? '' : null }
}
const isNew = computed(() => !props.itemId || !builder.locateItem(props.itemId))
watch(open, now => {
  if (!now) return
  const at = props.itemId ? builder.locateItem(props.itemId) : null
  draft.value = at ? JSON.parse(JSON.stringify(at.item)) : blank()
  related.value = at ? (builder.page.value.data ?? []).filter(i => i.parent === at.item.id && i.relation).map(i => i.relation!) : []
  tab.value = 'source'
  tried.value = false
  givenRecordId = null
  nameTouched.value = !!at
}, { immediate: true })

// ---- Name: from what it reads, until it's typed ----
const taken = computed(() => {
  const all = new Set([...builder.all()].map(l => l.component.name.toLowerCase()))
  for (const i of builder.page.value.data ?? []) if (i.id !== draft.value.id) all.add(i.name.toLowerCase())
  for (const v of builder.page.value.variables ?? []) all.add(v.name.toLowerCase())
  return all
})
function nameFromData() {
  if (!nameTouched.value) draft.value.name = itemNameFor(draft.value.model ?? query.value?.name.replace(/[^A-Za-z0-9_]/g, '') ?? null, taken.value, kind.value)
}
const nameProblem = computed(() => {
  const name = draft.value.name.trim()
  if (!name) return 'Give it a name.'
  return name === builder.locateItem(draft.value.id)?.item.name ? null : builder.nameProblem(name, draft.value.id)
})

// ---- What it reads ----
const kind = computed(() => kindOf(draft.value))
const isChild = computed(() => !!draft.value.parent)
/** A module's data input: the page gives it. */
const inModule = computed(() => builder.kind.value === 'module')
const isInput = computed(() => inModule.value && !isChild.value && kind.value !== 'query' && !!draft.value.input)
function setInput(on: boolean) {
  if (on) {
    draft.value.input = true
    delete draft.value.recordId; delete draft.value.recordField; delete draft.value.include; delete draft.value.refreshSeconds; delete draft.value.events
  } else {
    delete draft.value.input
    if (kind.value === 'record') giveRecordId()
  }
}
const parent = computed(() => (draft.value.parent ? (builder.page.value.data ?? []).find(i => i.id === draft.value.parent) ?? null : null))
const kindItems = computed(() => [
  { label: 'Model', value: 'model', description: 'Its rows' }, { label: 'Record', value: 'record', description: 'One record' }, { label: 'Saved query', value: 'query', description: 'A shared query\'s rows' }
].map(k => ({ ...k, disabled: !kinds.value.includes(k.value as DataItemKind) })))

const PROJECT = '@project'
const sourceItems = computed(() => (schema.value?.sources ?? []).map(s => ({
  label: s.label, value: s.name ?? PROJECT, description: s.name == null ? undefined : s.kind === 'Database' ? (s.writable ? 'Database, read and written live' : 'Database, read live') : s.kind === 'Csv' ? 'CSV file' : 'Excel workbook'
})))
const source = computed(() => schema.value?.sources.find(s => s.name === (draft.value.source ?? null)) ?? null)
const model = computed(() => (kind.value === 'query' ? null : source.value?.models.find(m => m.name === draft.value.model) ?? null))
const relations = computed<PageDataRelated[]>(() => model.value?.related ?? [])

/** Reads other data: what it includes and brings starts over. */
function reread(next: Partial<DataItem>) {
  Object.assign(draft.value, next)
  delete draft.value.include
  related.value = []
  if (kind.value === 'record' && !isChild.value && !draft.value.input && (draft.value.recordId == null || draft.value.recordId === givenRecordId)) giveRecordId()
  nameFromData()
}
function chooseSource(value: string | null | undefined) {
  const next = !value || value === PROJECT ? null : value
  if (next !== (draft.value.source ?? null)) reread({ source: next, model: null, query: kind.value === 'query' ? '' : null })
}
function chooseKind(value: string | number | undefined) {
  const next = value as DataItemKind
  if (!next || next === kind.value || !kinds.value.includes(next)) return
  draft.value.kind = next
  if (next === 'query') { delete draft.value.recordId; delete draft.value.recordField; delete draft.value.input; reread({ model: null, query: '' }) }
  else if (next === 'record') reread(draft.value.query != null ? { model: null, query: null } : {})
  else { delete draft.value.recordId; delete draft.value.recordField; reread(draft.value.query != null ? { model: null, query: null } : {}) }
}
/** A new Record item reads the page's address value: id, or {model}Id when id is taken. */
function giveRecordId() {
  givenRecordId = `{{ page.params.${builder.addressValueFor(draft.value.model)} }}`
  draft.value.recordId = givenRecordId
}
function setRecordId(value: string) {
  draft.value.recordId = value || null
  givenRecordId = null
}

const modelItems = computed(() => (source.value?.models ?? []).map(m => ({ label: m.name, value: m.name })))
const queryItems = computed(() => (schema.value?.queries ?? []).filter(q => q.source === (draft.value.source ?? null))
  .map(q => ({ label: q.name, value: q.id, description: q.summarizes ? `${q.model}, summarized` : q.model })))
const query = computed(() => schema.value?.queries.find(q => q.id === draft.value.query) ?? null)
const missingModel = computed(() => !!schema.value && !!draft.value.model && kind.value !== 'query' && !modelItems.value.some(m => m.value === draft.value.model))
const missingQuery = computed(() => !!schema.value && !!draft.value.query && !query.value)
const readOnly = computed(() => props.saves && (kind.value === 'query' || !savesTo(schema.value, draft.value)))

// The fields a Record item can be found by: its key first, then the rest that can be compared as equal.
const fields = computed(() => fieldsFor(schema.value, { source: draft.value.source ?? null, model: kind.value === 'query' ? null : draft.value.model, query: null }))
const keyItems = computed(() => [{ label: 'Id', value: '' }, ...fields.value.filter(f => f.name !== 'Id' && f.operators.includes('Equals')).map(f => ({ label: f.name, value: f.name, description: f.type }))])

// ---- A Model item's included has-one relations ----
const includes = computed(() => relations.value.filter(r => !r.many))
const includeItems = computed(() => includes.value.map(r => ({ label: r.name, value: r.name, description: r.target })))
const missingIncludes = computed(() => (draft.value.include ?? []).filter(n => !includes.value.some(r => r.name === n)))
function chooseIncludes(value: unknown) {
  const next = Array.isArray(value) ? value.map(String) : []
  if (next.length) draft.value.include = next
  else delete draft.value.include
}

// ---- A Record item's related items ----
const children = computed(() => (builder.page.value.data ?? []).filter(i => i.parent === draft.value.id))
/** The child item a relation makes (or has made): its name and kind. */
function childOf(relation: PageDataRelated) {
  const existing = children.value.find(c => c.relation === relation.name)
  const name = existing?.name ?? builder.childNameFor(draft.value.name.trim() || 'record', relation, taken.value)
  return { name, kind: relation.many ? 'Model' : 'Record', existing }
}
const relatedLabel = (r: PageDataRelated) => r.many ? `${r.target} records` : `Its ${r.target}`
function toggleRelated(relation: PageDataRelated, on: boolean) {
  related.value = on ? [...new Set([...related.value, relation.name])] : related.value.filter(n => n !== relation.name)
}
/** Child items it would remove (unchosen, or it no longer brings any), with what reads them. */
const removing = computed(() => {
  const kept = kind.value === 'record' && draft.value.source === (builder.locateItem(draft.value.id)?.item.source ?? draft.value.source) ? related.value : []
  return children.value.filter(c => !kept.includes(c.relation ?? '')).map(c => ({ item: c, readers: builder.readersUnder(c.id) }))
})

// ---- Refreshing on its own ----
const refreshProblem = computed(() => {
  const s = draft.value.refreshSeconds ?? 0
  return s === 0 || (Number.isInteger(s) && s >= 5 && s <= 86400) ? null : 'Every 5 to 86,400 seconds, or 0 for never.'
})
function setRefresh(value: string | number | null | undefined) {
  const n = Number(value)
  if (Number.isFinite(n) && n > 0) draft.value.refreshSeconds = Math.round(n)
  else delete draft.value.refreshSeconds
}

// ---- Saving ----
const problem = computed(() => {
  if (nameProblem.value) return nameProblem.value
  if (isChild.value) return refreshProblem.value
  if (kind.value === 'query' ? !draft.value.query : !draft.value.model) return kind.value === 'query' ? 'Choose a saved query.' : 'Choose a model.'
  if (missingIncludes.value.length) return `${draft.value.model} can't include ${missingIncludes.value.join(', ')} now.`
  return refreshProblem.value
})
function save() {
  tried.value = true
  if (problem.value) {
    if (nameProblem.value || !refreshProblem.value) tab.value = 'source'
    else tab.value = 'events'
    return
  }
  const read = removing.value.filter(r => r.readers.length)
  if (read.length && !confirm(read.map(r => `${r.item.name} is read by ${r.readers.map(c => c.name).join(', ')}.`).join('\n')
    + `\nRemove ${read.length === 1 ? 'it' : 'them'} anyway? ${read.length === 1 ? 'Its readers' : 'Their readers'} will need other data.`)) return
  const next: DataItem = { ...draft.value, name: draft.value.name.trim() }
  if (kind.value !== 'model') delete next.include
  if (!isInput.value) delete next.input
  const address = kind.value === 'record' && !isChild.value && !isInput.value ? /^\{\{\s*page\.params\.([A-Za-z_][A-Za-z0-9_]*)\s*\}\}$/.exec(next.recordId ?? '')?.[1] ?? null : null
  const chosen = isChild.value ? null : relations.value.filter(r => related.value.includes(r.name))
  const saved = builder.saveItem(next, chosen, { addressValue: address })
  if (saved) emit('saved', saved)
  open.value = false
}
</script>

<template>
  <TModal v-model:open="open" :title="isNew ? 'New data item' : `Data item ${draft.name}`" size="lg" scrollable>
    <TTabs v-model="tab" :items="[{ label: 'Source', value: 'source' }, { label: 'Events', value: 'events' }]" size="sm" class="mb-3" />
    <TAlert v-if="data?.error.value" color="error" :title="data.error.value" class="mb-0" />
    <TSkeleton v-else-if="!schema" :lines="3" />

    <div v-else-if="tab === 'source'" class="vstack gap-3">
      <TFormField label="Name" :error="tried || nameTouched ? nameProblem ?? undefined : undefined" class="mb-0" description="Components choose it by this; expressions read it by it.">
        <TInput v-model="draft.name" size="sm" class="font-monospace" :disabled="disabled" aria-label="Data item name" @update:model-value="nameTouched = true" />
      </TFormField>

      <div v-if="isChild" class="item-box small">
        <div><span class="text-secondary">Reads through</span> <code>{{ parent?.name ?? draft.parent }}.{{ draft.relation }}</code>:
          {{ kind === 'record' ? `its ${draft.model} record` : `its ${draft.model} records` }}.</div>
        <div class="text-secondary">It reads again when {{ parent?.name ?? 'its parent' }}'s record changes, and has nothing without one. Choose its relations on {{ parent?.name ?? 'its parent' }}.</div>
      </div>

      <template v-else>
        <TFormField label="Kind" class="mb-0">
          <TTabs :model-value="kind" :items="kindItems" variant="segmented" size="sm" :class="{ 'pe-none opacity-50': disabled }" aria-label="Kind" @update:model-value="chooseKind" />
        </TFormField>
        <TFormField label="Data source" class="mb-0">
          <TSelect :model-value="draft.source ?? PROJECT" :items="sourceItems" size="sm" :disabled="disabled" aria-label="Data source" @update:model-value="chooseSource" />
        </TFormField>

        <TFormField v-if="kind !== 'query'" label="Model" required class="mb-0" :error="missingModel ? `${source?.label} has no model ${draft.model} now.` : tried && !draft.model ? 'Choose a model.' : undefined">
          <TSelect :model-value="draft.model" :items="modelItems" size="sm" placeholder="Choose a model" :disabled="disabled" aria-label="Model"
            @update:model-value="v => v && v !== draft.model && reread({ model: v, query: null })" />
          <div v-if="!modelItems.length" class="small text-secondary mt-1">{{ source?.label }} has no models yet.</div>
        </TFormField>
        <TFormField v-else label="Saved query" required class="mb-0" :error="missingQuery ? 'That query is gone, or isn\'t shared any more.' : tried && !draft.query ? 'Choose a saved query.' : undefined">
          <TSelect :model-value="draft.query || null" :items="queryItems" size="sm" placeholder="Choose a saved query" :disabled="disabled" aria-label="Saved query"
            @update:model-value="v => v && v !== draft.query && reread({ query: v, model: null })" />
          <div v-if="!queryItems.length" class="small text-secondary mt-1">No shared queries on {{ source?.label }}. Save one in Queries and share it.</div>
          <div v-else-if="query" class="small text-secondary mt-1">Its filter and sort are the query's own{{ query.summarizes ? ', and its rows are its groups' : '' }}.</div>
        </TFormField>
        <div v-if="readOnly" class="small text-danger">This saves records: choose a model of the Project Database or of a read-write database.</div>
        <div v-if="inModule && kind !== 'query'" class="vstack gap-1">
          <TCheckbox :model-value="!!draft.input" :disabled="disabled" label="Data input" class="mb-0" @update:model-value="v => setInput(!!v)" />
          <div class="small text-secondary">{{ kind === 'record'
            ? `The page gives it a Record item of ${draft.model ?? 'its model'}: the record it reads, and its refreshes, are that item's.`
            : `The page gives it a Model item of ${draft.model ?? 'its model'}: its components read that item's rows.` }}
            Where the module's placed, its Module component chooses which.</div>
        </div>

        <template v-if="kind === 'record' && draft.model">
          <TFormField v-if="!isInput" label="Record id" class="mb-0"
            description="Which record: {{ page.params.id }} opens the one the page's address names (?id=42), {{ peopleTable.selectedRow.Id }} follows a table's row. Empty: none, until a handler sets it (Control component, setRecord).">
            <ExpressionInput :model-value="draft.recordId ?? ''" whole placeholder="{{ page.params.id }}" aria-label="Record id" :disabled="disabled"
              @update:model-value="setRecordId" />
          </TFormField>
          <TFormField v-if="!isInput" label="Found by" class="mb-0" description="The field that holds it: Id, or another that's one per record (a code, a slug).">
            <TSelect :model-value="draft.recordField ?? ''" :items="keyItems" size="sm" :disabled="disabled" aria-label="Found by"
              @update:model-value="v => { if (v) draft.recordField = String(v); else delete draft.recordField }" />
          </TFormField>
          <!-- Not a form field: it would give each checkbox its one id. -->
          <div role="group" aria-labelledby="related-items-label" class="vstack gap-1">
            <div id="related-items-label" class="form-label mb-0">Related items</div>
            <div v-for="r in relations" :key="r.name" class="d-flex align-items-center gap-2">
              <TCheckbox :model-value="related.includes(r.name)" :disabled="disabled" :label="r.name" class="mb-0" @update:model-value="v => toggleRelated(r, !!v)" />
              <span class="small text-secondary text-truncate">{{ relatedLabel(r) }} ·
                <span class="font-monospace">{{ childOf(r).name }}</span>, a {{ childOf(r).kind }} item</span>
            </div>
            <div class="small text-secondary">{{ relations.length
              ? 'Each makes a data item of its own, read through this record: a table can show its rows, and a row added there belongs to it.'
              : `${draft.model} has no relations.` }}</div>
          </div>
        </template>

        <template v-if="kind === 'model' && draft.model && !isInput">
          <TFormField v-if="includes.length || draft.include?.length" label="Include" class="mb-0"
            description="Related records each row carries, as well as their key: a row reads them as row.Client.Name.">
            <TSelectMenu :model-value="draft.include ?? []" :items="includeItems" multiple size="sm" placeholder="None" :disabled="disabled"
              aria-label="Include" @update:model-value="chooseIncludes" />
          </TFormField>
          <div v-if="missingIncludes.length" class="small text-danger">{{ draft.model }} can't include {{ missingIncludes.join(', ') }} now.</div>
        </template>
      </template>

      <div v-if="kind === 'record'" class="small text-secondary">Read it as <code v-pre>{{</code> <code>{{ draft.name || 'item' }}.record.Field</code> <code v-pre>}}</code>;
        <code>{{ draft.name || 'item' }}.found</code> says whether there's one.</div>
      <div v-if="removing.length" class="small text-warning">Saving removes {{ removing.map(r => r.item.name).join(', ') }}.</div>
    </div>

    <div v-else-if="isInput" class="small text-secondary">
      A data input's events, and how often it refreshes, are those of the page's item it's given.
    </div>
    <div v-else class="vstack gap-3">
      <div class="small text-secondary">
        It reports <code v-for="e in builder.catalog.dataItem.events" :key="e.name" class="me-1" :title="e.description">{{ e.name }}</code>
        when the components reading it have loaded. Handlers can call
        <code v-for="m in builder.catalog.dataItem.methods" :key="m.name" :title="m.description">{{ draft.name || 'item' }}.{{ m.name }}()</code>.
      </div>
      <HandlerList :handlers="draft.events ?? []" :type="builder.catalog.dataItem" :component="null" :items="builder.page.value.data ?? []"
        :level="0" :disabled="disabled" @change="next => draft.events = next" />
      <TFormField label="Refresh every" :error="refreshProblem ?? undefined" class="mb-0"
        description="Seconds; 0 for never. Its readers, and the items under it, load again. It waits while the tab is hidden or there are unsaved changes.">
        <TInput :model-value="String(draft.refreshSeconds ?? 0)" type="number" size="sm" :disabled="disabled" :invalid="!!refreshProblem" aria-label="Refresh every"
          @update:model-value="setRefresh" />
      </TFormField>
    </div>

    <template #footer>
      <div v-if="tried && problem" class="small text-danger me-auto">{{ problem }}</div>
      <TButton color="neutral" variant="ghost" label="Cancel" @click="open = false" />
      <TButton :label="isNew ? 'Add' : 'Save'" :disabled="disabled" @click="save" />
    </template>
  </TModal>
</template>

<style scoped>
.item-box { display: flex; flex-direction: column; gap: 0.25rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
:deep(.nav-segmented) { display: flex; width: 100%; flex-wrap: nowrap; }
:deep(.nav-segmented .nav-link) { flex: 1 1 0; justify-content: center; white-space: nowrap; }
</style>
