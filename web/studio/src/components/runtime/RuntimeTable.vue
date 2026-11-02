<script setup lang="ts">
// A table view: records in pages, sorted and filtered by the app (the query route), with a search
// over its text columns. Has-one columns show the related record, multi-select columns their values. Users who can write add, edit
// and delete through the view's form; rows open its detail view. On a master-detail page, `link`
// limits it to the master's selected record (and new records get that key), and `selectable`
// makes it drive the views below.
import { computed, defineAsyncComponent, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { appData, errorText, type AppRecord, type DetailView, type FilterGroup, type FormView, type TableView } from '../../api'
import { canWrite, fieldInfo, formatValue, humanize, jsonName, rawValue, recordLabel, relatedLabel, type FieldInfo, type RuntimeContext } from '../../runtime'
import RuntimeForm from './RuntimeForm.vue'

// Detail views hold tables of their own.
const RuntimeDetail = defineAsyncComponent(() => import('./RuntimeDetail.vue'))

const props = defineProps<{
  context: RuntimeContext
  view: TableView
  link?: { field: string; value: string } | null
  selectable?: boolean
  selected?: string | null
}>()
const emit = defineEmits<{ select: [id: string | null] }>()
const toast = useToast()

const model = computed(() => props.context.model(props.view.model)!)
const noun = computed(() => humanize(model.value.name).toLowerCase())
const columns = computed(() => props.view.columns.map(c => fieldInfo(model.value, c.field, c.label)).filter((f): f is FieldInfo => !!f))
const form = computed(() => props.context.view(props.view.form) as FormView | undefined)
const detail = computed(() => props.context.view(props.view.detail) as DetailView | undefined)
const writable = computed(() => canWrite(props.context.runtime.role))
const defaults = computed(() => props.link ? { [jsonName(props.link.field)]: props.link.value } : undefined)

const rows = ref<AppRecord[]>([])
const total = ref(0)
const page = ref(1)
const sort = ref<{ field: string; descending: boolean } | null>(null)
const search = ref('')
const loading = ref(false)
const error = ref('')
// Related records' labels, by key, for has-one columns; multi-select columns' text, by column and row.
const labels = ref<Record<string, string>>({})
const manyLabels = ref<Record<string, Record<string, string>>>({})

function filter(): FilterGroup | null {
  const children: FilterGroup['children'] = []
  if (props.view.filter?.children.length) children.push(props.view.filter)
  if (props.link) children.push({ kind: 'condition', field: props.link.field, operator: 'Equals', value: props.link.value })
  const term = search.value.trim()
  const text = columns.value.filter(c => c.kind === 'property' && c.property.type === 'String').map(c => c.name)
  if (term && text.length) children.push({ kind: 'group', logic: 'Or', children: text.map(field => ({ kind: 'condition', field, operator: 'Contains', value: term })) })
  return children.length ? { kind: 'group', logic: 'And', children } : null
}

let loads = 0
async function load() {
  const mine = ++loads
  loading.value = true
  try {
    const { projectId, runtime } = props.context
    const result = await appData.query(projectId, runtime.environment, model.value.route, {
      filter: filter(),
      sort: sort.value ? [sort.value] : props.view.sort,
      skip: (page.value - 1) * props.view.pageSize,
      take: props.view.pageSize
    })
    if (mine !== loads) return
    rows.value = result.items
    total.value = result.total
    error.value = ''
    await loadLabels()
  } catch (e) {
    if (mine === loads) error.value = errorText(e, 'The records could not be loaded.')
  } finally {
    if (mine === loads) loading.value = false
  }
}

async function loadLabels() {
  const found: Record<string, string> = {}
  const many: Record<string, Record<string, string>> = {}
  for (const column of columns.value) {
    if (column.kind === 'many') {
      const related = await appData.relatedOfMany(props.context.projectId, props.context.runtime.environment, model.value.route,
        column.relation.name, rows.value.map(r => r.id)).catch(() => ({} as Record<string, AppRecord[]>))
      const target = props.context.model(column.relation.target)
      many[column.name] = Object.fromEntries(Object.entries(related).map(([id, records]) => [id, relatedLabel(target, records)]))
      continue
    }
    if (column.kind !== 'relation') continue
    const target = props.context.model(column.relation.target)
    if (!target) continue
    const ids = [...new Set(rows.value.map(r => rawValue(r, column)).filter((v): v is string => typeof v === 'string'))]
    const records = await appData.fetchMany(props.context.projectId, props.context.runtime.environment, target.route, ids).catch(() => [])
    for (const record of records) found[record.id] = recordLabel(target, record)
  }
  labels.value = found
  manyLabels.value = many
}

let searchTimer: ReturnType<typeof setTimeout> | undefined
watch(search, () => { clearTimeout(searchTimer); searchTimer = setTimeout(() => { page.value = 1; load() }, 300) })
watch(() => [props.view, props.link?.value], () => { page.value = 1; sort.value = null; load() }, { immediate: true })
watch(page, load)

function cell(record: AppRecord, column: FieldInfo): string {
  const value = rawValue(record, column)
  if (column.kind === 'property') return formatValue(column.property, value)
  if (column.kind === 'relation') return typeof value === 'string' ? labels.value[value] ?? '…' : ''
  if (column.kind === 'many') return manyLabels.value[column.name]?.[record.id] ?? ''
  return `#${String(value).slice(-6)}`
}
function sortable(column: FieldInfo) { return column.kind !== 'relation' && column.kind !== 'many' }
function sortBy(column: FieldInfo) {
  if (!sortable(column)) return
  const current = sort.value ?? props.view.sort[0] ?? null
  sort.value = current?.field === column.name ? { field: column.name, descending: !current.descending } : { field: column.name, descending: false }
  page.value = 1
  load()
}
/** The column's sort direction, for Tabler's sort arrows: asc, desc, or none. */
function sortClass(column: FieldInfo) {
  const current = sort.value ?? props.view.sort[0]
  return current?.field === column.name ? (current.descending ? 'desc' : 'asc') : undefined
}

function select(record: AppRecord) {
  if (props.selectable) emit('select', props.selected === record.id ? null : record.id)
}

// Create and edit in a modal; open the detail view in a slideover.
const editing = ref<{ record: AppRecord | null } | null>(null)
const opened = ref<string | null>(null)
function saved(record: AppRecord) {
  const created = !editing.value?.record
  editing.value = null
  toast.add({ title: created ? `${humanize(model.value.name)} created.` : `${humanize(model.value.name)} saved.`, color: 'success', icon: 'check' })
  load()
  if (created && props.selectable) emit('select', record.id)
}
async function remove(record: AppRecord) {
  if (!confirm(`Delete this ${noun.value}? This can't be undone.`)) return
  try {
    await appData.remove(props.context.projectId, props.context.runtime.environment, model.value.route, record.id)
    toast.add({ title: `${humanize(model.value.name)} deleted.`, color: 'neutral', icon: 'trash' })
    if (props.selected === record.id) emit('select', null)
    load()
  } catch (e) {
    toast.add({ title: errorText(e, 'The record could not be deleted.'), color: 'error', icon: 'alert-circle' })
  }
}

const pages = computed(() => Math.max(1, Math.ceil(total.value / props.view.pageSize)))
const actions = computed(() => writable.value && form.value && props.view.allowEdit || writable.value && props.view.allowDelete || !!detail.value)
defineExpose({ reload: load })
</script>

<template>
  <TCard flush class="mb-0">
    <template #header>
      <div class="min-w-0">
        <h3 class="card-title">{{ view.title || view.name }}</h3>
        <p class="card-subtitle mb-0">{{ total }} {{ total === 1 ? 'record' : 'records' }}</p>
      </div>
    </template>
    <template #actions>
      <TInput v-model="search" icon="search" placeholder="Search" size="sm" style="width: 12rem" aria-label="Search" />
      <TButton v-if="writable && form && view.allowCreate" size="sm" icon="plus" label="New" @click="editing = { record: null }" />
    </template>

    <TAlert v-if="error" color="error" :title="error" class="m-3" />
    <div class="table-responsive">
      <table class="table table-vcenter card-table mb-0">
        <thead>
          <tr>
            <th v-for="column in columns" :key="column.name" class="text-nowrap" :aria-sort="sortClass(column) ? (sortClass(column) === 'asc' ? 'ascending' : 'descending') : undefined">
              <button v-if="sortable(column)" type="button" :class="['table-sort', sortClass(column)]" @click="sortBy(column)">{{ column.label }}</button>
              <template v-else>{{ column.label }}</template>
            </th>
            <th v-if="actions" class="w-1" />
          </tr>
        </thead>
        <tbody>
          <tr v-if="!rows.length">
            <td :colspan="columns.length + 1" class="text-center text-secondary py-4">{{ loading ? 'Loading…' : search ? 'Nothing matches.' : 'No records yet.' }}</td>
          </tr>
          <tr v-for="record in rows" :key="record.id" :class="{ 'cursor-pointer': selectable, 'table-active': record.id === selected }" @click="select(record)">
            <td v-for="column in columns" :key="column.name"
              :class="{ 'text-end font-monospace': column.kind === 'property' && ['Int', 'Long', 'Decimal', 'Double'].includes(column.property.type) }">
              {{ cell(record, column) }}
            </td>
            <td v-if="actions" class="text-nowrap text-end py-1" @click.stop>
              <TButton v-if="detail" size="sm" color="neutral" variant="ghost" icon="layout-sidebar-right-expand" aria-label="Open" @click="opened = record.id" />
              <TButton v-if="writable && form && view.allowEdit" size="sm" color="neutral" variant="ghost" icon="pencil" aria-label="Edit" @click="editing = { record }" />
              <TButton v-if="writable && view.allowDelete" size="sm" color="error" variant="ghost" icon="trash" aria-label="Delete" @click="remove(record)" />
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <template v-if="pages > 1" #footer>
      <div class="d-flex align-items-center justify-content-between gap-2 small text-secondary">
        <span>Page {{ page }} of {{ pages }}</span>
        <TPagination v-model:page="page" :total="total" :items-per-page="view.pageSize" size="sm" />
      </div>
    </template>
  </TCard>

  <TModal :open="!!editing" :title="`${editing?.record ? 'Edit' : 'New'} ${noun}`" size="lg" @update:open="open => { if (!open) editing = null }">
    <RuntimeForm v-if="editing && form" :context="context" :view="form" :record="editing.record" :defaults="defaults"
      @saved="saved" @cancel="editing = null" />
  </TModal>

  <TSlideover :open="!!opened" :title="detail?.title || humanize(model.name)" @update:open="open => { if (!open) { opened = null; load() } }">
    <RuntimeDetail v-if="opened && detail" :context="context" :view="detail" :record-id="opened" />
  </TSlideover>
</template>
