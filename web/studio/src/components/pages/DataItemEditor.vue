<script setup lang="ts">
// One data item in the inspector (page format 4): its name, its data source (the Project Database
// or an External Data Source), and its kind: a Model item reads a model's rows, a Record item one
// record (the one its Record id names, found by Id or another field), a Query item a shared saved
// query's rows. A Model or Record item can include its has-one relations: each row then carries
// the related record (row.Client) as well as the key. A child item reads through its parent's
// relation. Filters, sort and transformers belong to the components that read it.
import { computed, ref, watch } from 'vue'
import { kindOf, type DataItem, type DataItemKind } from '../../api'
import { useBuilder } from './builder'
import ExpressionInput from './ExpressionInput.vue'
import HandlerList from './HandlerList.vue'
import { fieldsFor, savesTo, usePageData } from './pageData'

const props = defineProps<{ item: DataItem; disabled?: boolean; /** Opened from an Editable table, which edits a model of the Project Database. */ editsModel?: boolean }>()
const builder = useBuilder()
const data = usePageData()
const schema = computed(() => data?.schema.value ?? null)

// The name, applied when it's valid (on Enter or leaving the field).
const name = ref(props.item.name)
watch(() => props.item.name, value => { name.value = value })
const nameProblem = computed(() => (name.value.trim() === props.item.name ? null : builder.nameProblem(name.value.trim(), props.item.id)))
function applyName() {
  const value = name.value.trim()
  if (!nameProblem.value && value !== props.item.name) builder.renameItem(props.item.id, value)
}

/** Reads other data: what it includes starts over, and so do the columns of the components reading it. */
function reread(change: Partial<DataItem>) {
  builder.setItem(props.item.id, { ...change, include: null })
  for (const { component } of builder.usersOf(props.item.id)) {
    const columns = component.props?.columns
    if (Array.isArray(columns) && columns.length) builder.setProp(component.id, 'columns', [])
  }
}

const kind = computed(() => kindOf(props.item))
const parent = computed(() => (props.item.parent ? (builder.page.value.data ?? []).find(i => i.id === props.item.parent) ?? null : null))

const PROJECT = '@project'
const sourceItems = computed(() => (schema.value?.sources ?? []).map(s => ({
  label: s.label, value: s.name ?? PROJECT, description: s.name == null ? undefined : s.kind === 'Database' ? (s.writable ? 'Database, read and written live' : 'Database, read live') : s.kind === 'Csv' ? 'CSV file' : 'Excel workbook'
})))
const source = computed(() => schema.value?.sources.find(s => s.name === (props.item.source ?? null)) ?? null)
function chooseSource(value: string | null | undefined) {
  const next = !value || value === PROJECT ? null : value
  if (next !== (props.item.source ?? null)) reread({ source: next, model: null, query: kind.value === 'query' ? '' : null })
}
const kindItems = [{ label: 'Model', value: 'model' }, { label: 'Record', value: 'record' }, { label: 'Saved query', value: 'query' }]
function chooseKind(value: string | number | undefined) {
  const next = value as DataItemKind
  if (!next || next === kind.value) return
  if (next === 'query') reread({ kind: 'query', model: null, query: '', recordId: null, recordField: null })
  else if (kind.value === 'query') reread({ kind: next, model: null, query: null, ...(next === 'record' ? { recordId: '{{ page.params.id }}' } : {}) })
  else builder.setItem(props.item.id, next === 'record'
    ? { kind: 'record', recordId: props.item.recordId ?? '{{ page.params.id }}' }
    : { kind: 'model', recordId: null, recordField: null })
}
const modelItems = computed(() => (source.value?.models ?? []).map(m => ({ label: m.name, value: m.name })))
const queryItems = computed(() => (schema.value?.queries ?? []).filter(q => q.source === (props.item.source ?? null))
  .map(q => ({ label: q.name, value: q.id, description: q.summarizes ? `${q.model}, summarized` : q.model })))
const query = computed(() => schema.value?.queries.find(q => q.id === props.item.query) ?? null)
const missingModel = computed(() => !!schema.value && !!props.item.model && !modelItems.value.some(m => m.value === props.item.model))
const missingQuery = computed(() => !!schema.value && !!props.item.query && !query.value)
/** An Editable table can't edit what this reads. */
const readOnlyForTable = computed(() => props.editsModel && !savesTo(schema.value, props.item))

// The fields a Record item can be found by: its key first, then the rest that can be compared as equal.
const fields = computed(() => fieldsFor(schema.value, { source: props.item.source ?? null, model: kind.value === 'query' ? null : props.item.model, query: null }))
const keyItems = computed(() => [{ label: 'Id', value: '' }, ...fields.value.filter(f => f.name !== 'Id' && f.operators.includes('Equals')).map(f => ({ label: f.name, value: f.name, description: f.type }))])

// ---- Included has-one relations ----
const includes = computed(() => (kind.value === 'query' ? [] : (source.value?.models.find(m => m.name === props.item.model)?.related ?? []).filter(r => !r.many)))
const includeItems = computed(() => includes.value.map(r => ({ label: r.name, value: r.name, description: r.target })))
/** What it includes that its model can't (any more). */
const missingIncludes = computed(() => (props.item.include ?? []).filter(n => !includes.value.some(r => r.name === n)))
function chooseIncludes(value: unknown) {
  const next = Array.isArray(value) ? value.map(String) : []
  builder.setItem(props.item.id, { include: next.length ? next : null })
}
const includeHint = computed(() => {
  const first = includes.value.find(r => (props.item.include ?? []).includes(r.name))
  return first ? `row.${first.name}.Field` : null
})

// ---- Refreshing on its own ----
const refreshProblem = computed(() => {
  const s = props.item.refreshSeconds ?? 0
  return s === 0 || (Number.isInteger(s) && s >= 5 && s <= 86400) ? null : 'Every 5 to 86,400 seconds, or 0 for never.'
})
function setRefresh(value: string | number | null | undefined) {
  const n = Number(value)
  builder.setItem(props.item.id, { refreshSeconds: Number.isFinite(n) && n > 0 ? Math.round(n) : null }, `${props.item.id}.refresh`)
}
</script>

<template>
  <div class="data-item vstack gap-2">
    <TFormField label="Name" :error="nameProblem ?? undefined" class="mb-0" description="Components choose it by this.">
      <TInput v-model="name" size="sm" class="font-monospace" :disabled="disabled" :invalid="!!nameProblem" aria-label="Data item name"
        @keydown.enter="applyName" @blur="applyName" />
    </TFormField>
    <TAlert v-if="data?.error.value" color="error" :title="data.error.value" class="mb-0" />
    <TSkeleton v-else-if="!schema" :lines="2" />
    <template v-else>
      <div v-if="item.parent" class="small text-secondary">
        {{ kind === 'record' ? 'The record' : 'The records' }} {{ parent?.name ?? 'its parent' }}'s record has through <code>{{ item.relation }}</code>:
        {{ item.model }}{{ kind === 'record' ? '' : ' rows' }}, read again when that record changes.
      </div>
      <template v-else>
        <TSelect :model-value="item.source ?? PROJECT" :items="sourceItems" size="sm" :disabled="disabled" aria-label="Data source" @update:model-value="chooseSource" />
        <TTabs :model-value="kind" :items="kindItems" variant="segmented" size="sm" :class="{ 'pe-none opacity-50': disabled }" aria-label="Kind"
          @update:model-value="chooseKind" />
        <div v-if="readOnlyForTable" class="small text-danger">An Editable table edits a model of the Project Database or a read-write database. This reads something read-only.</div>

        <template v-if="kind !== 'query'">
          <TSelect :model-value="item.model" :items="modelItems" size="sm" placeholder="Choose a model" :disabled="disabled" :invalid="missingModel" aria-label="Model"
            @update:model-value="v => v && v !== item.model && reread({ model: v, query: null })" />
          <div v-if="missingModel" class="small text-danger">{{ source?.label }} has no model {{ item.model }} now.</div>
          <div v-else-if="!modelItems.length" class="small text-secondary">{{ source?.label }} has no models yet.</div>
        </template>
        <template v-else>
          <TSelect :model-value="item.query || null" :items="queryItems" size="sm" placeholder="Choose a saved query" :disabled="disabled" :invalid="missingQuery"
            aria-label="Saved query" @update:model-value="v => v && v !== item.query && reread({ query: v, model: null })" />
          <div v-if="missingQuery" class="small text-danger">That query is gone, or isn't shared any more.</div>
          <div v-else-if="!queryItems.length" class="small text-secondary">No shared queries on {{ source?.label }}. Save one in Queries and share it.</div>
          <div v-else-if="query" class="small text-secondary">Its filter and sort are the query's own{{ query.summarizes ? ', and its rows are its groups' : '' }}.</div>
        </template>

        <template v-if="kind === 'record' && item.model">
          <TFormField label="Record id" required class="mb-0" description="Which record: {{ page.params.id }} opens the one the address names.">
            <ExpressionInput :model-value="item.recordId ?? ''" whole placeholder="{{ page.params.id }}" aria-label="Record id" :disabled="disabled"
              @update:model-value="v => builder.setItem(item.id, { recordId: v || null }, `${item.id}.recordId`)" />
          </TFormField>
          <TFormField label="Found by" class="mb-0" description="The field that holds it: Id, or another that's one per record (a code, a slug).">
            <TSelect :model-value="item.recordField ?? ''" :items="keyItems" size="sm" :disabled="disabled" aria-label="Found by"
              @update:model-value="v => builder.setItem(item.id, { recordField: v ? String(v) : null })" />
          </TFormField>
        </template>
      </template>
      <div v-if="kind === 'record'" class="small text-secondary">Read it as <code v-pre>{{</code> <code>{{ item.name }}.record.Field</code> <code v-pre>}}</code>; <code>{{ item.name }}.found</code> says whether there's one.</div>

      <template v-if="kind !== 'query' && item.model">
        <TFormField v-if="includes.length || item.include?.length" label="Include" class="mb-0"
          description="Related records each row carries, as well as their key.">
          <TSelectMenu :model-value="item.include ?? []" :items="includeItems" multiple size="sm" placeholder="None" :disabled="disabled"
            aria-label="Include" @update:model-value="chooseIncludes" />
        </TFormField>
        <div v-if="missingIncludes.length" class="small text-danger">{{ item.model }} can't include {{ missingIncludes.join(', ') }} now.</div>
        <div v-else-if="includeHint" class="small text-secondary">A row reads it as <code>{{ includeHint }}</code>{{ kind === 'record' ? `, the record as ${item.name}.record.${includeHint.slice(4)}` : '' }}.</div>
      </template>

      <TFormField label="Refresh every" :error="refreshProblem ?? undefined" class="mb-0"
        description="Seconds; 0 for never. Waits while the tab is hidden or there are unsaved changes.">
        <TInput :model-value="String(item.refreshSeconds ?? 0)" type="number" size="sm" :disabled="disabled" :invalid="!!refreshProblem" aria-label="Refresh every"
          @update:model-value="setRefresh" />
      </TFormField>

      <!-- Its event handlers, and what others' can call. -->
      <div class="vstack gap-1">
        <div class="small fw-medium">Event handlers</div>
        <div class="small text-secondary">
          It reports <code v-for="e in builder.catalog.dataItem.events" :key="e.name" class="me-1" :title="e.description">{{ e.name }}</code>
          when the components reading it have loaded. Handlers can call
          <code v-for="m in builder.catalog.dataItem.methods" :key="m.name" :title="m.description">{{ item.name }}.{{ m.name }}()</code>.
        </div>
        <HandlerList :handlers="item.events ?? []" :type="builder.catalog.dataItem" :component="null" :items="builder.itemsFor({ kind: 'item', id: item.id })"
          :level="0" :disabled="disabled" @change="(next, coalesce) => builder.setHandlers({ kind: 'item', id: item.id }, next, coalesce)" />
      </div>
    </template>
  </div>
</template>

<style scoped>
.data-item :deep(.nav-segmented) { display: flex; width: 100%; flex-wrap: nowrap; }
.data-item :deep(.nav-segmented .nav-link) { flex: 1 1 0; justify-content: center; padding-inline: 0.25rem; white-space: nowrap; font-size: 0.625rem; }
</style>
