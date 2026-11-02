<script setup lang="ts">
// Edits a table view in place: its columns (order and labels), default sort and filter, page size,
// and the form and detail view its actions use.
import { computed } from 'vue'
import type { FilterGroup, QueryField, RuntimeModel, TableView, ViewDefinition } from '../../api'
import { fieldInfo } from '../../runtime'
import FilterGroupEditor from '../FilterGroupEditor.vue'

const props = defineProps<{ view: TableView; model: RuntimeModel; views: ViewDefinition[]; queryFields: QueryField[] }>()

const fields = computed(() => ['Id', ...props.model.properties.map(p => p.name), ...props.model.relations.filter(r => r.foreignKey).map(r => r.name)])
const unused = computed(() => fields.value.filter(f => !props.view.columns.some(c => c.field === f))
  .map(f => ({ label: fieldInfo(props.model, f)?.label ?? f, value: f })))
const sortFields = computed(() => props.queryFields.map(f => f.name))
const forms = computed(() => [{ label: 'None', value: null as string | null },
  ...props.views.filter(v => v.kind === 'form' && v.model === props.model.name).map(v => ({ label: v.name, value: v.name as string | null }))])
const details = computed(() => [{ label: 'None', value: null as string | null },
  ...props.views.filter(v => v.kind === 'detail' && v.model === props.model.name).map(v => ({ label: v.name, value: v.name as string | null }))])
const directions = [{ label: 'Ascending', value: false }, { label: 'Descending', value: true }]

function move<T>(list: T[], index: number, by: number) {
  const target = index + by
  if (target < 0 || target >= list.length) return
  const [item] = list.splice(index, 1)
  list.splice(target, 0, item)
}
function addColumn(field: string) { props.view.columns.push({ field, label: null }) }
function addSort() {
  const field = sortFields.value.find(f => !props.view.sort.some(s => s.field === f))
  if (field) props.view.sort.push({ field, descending: false })
}
const filtering = computed({
  get: () => props.view.filter !== null,
  set: on => { props.view.filter = on ? { kind: 'group', logic: 'And', children: [] } as FilterGroup : null }
})
</script>

<template>
  <TCard title="Columns" subtitle="In order. Has-one relations show the related record." flush class="mb-0">
    <template #actions>
      <TSelectMenu :items="unused" placeholder="Add a column…" size="sm" style="width: 12rem" :model-value="null" aria-label="Add a column"
        @update:model-value="v => v && addColumn(String(v))" />
    </template>
    <p v-if="!view.columns.length" class="card-body text-secondary mb-0">Add at least one column.</p>
    <div class="list-group list-group-flush">
      <div v-for="(column, i) in view.columns" :key="column.field" class="list-group-item d-flex align-items-center gap-2 py-2">
        <div class="d-flex flex-column">
          <TButton size="xs" color="neutral" variant="ghost" icon="chevron-up" :disabled="i === 0" aria-label="Move up" @click="move(view.columns, i, -1)" />
          <TButton size="xs" color="neutral" variant="ghost" icon="chevron-down" :disabled="i === view.columns.length - 1" aria-label="Move down" @click="move(view.columns, i, 1)" />
        </div>
        <code class="text-truncate small flex-shrink-0" style="width: 10rem">{{ column.field }}</code>
        <div class="flex-fill" style="min-width: 0">
          <TInput :model-value="column.label ?? ''" :placeholder="fieldInfo(model, column.field)?.label ?? column.field" size="sm" aria-label="Heading"
            @update:model-value="v => column.label = v ? String(v) : null" />
        </div>
        <TButton size="sm" color="neutral" variant="ghost" icon="x" aria-label="Remove column" @click="view.columns.splice(i, 1)" />
      </div>
    </div>
  </TCard>

  <div class="row g-3">
    <div class="col-lg-6">
      <TCard title="Default sort" subtitle="Users can sort by a column instead." class="mb-0 h-100">
        <template #actions>
          <TButton size="sm" color="neutral" variant="ghost" icon="plus" label="Sort key" @click="addSort" />
        </template>
        <p v-if="!view.sort.length" class="text-secondary mb-0">The database's order.</p>
        <div v-for="(key, i) in view.sort" :key="i" class="d-flex align-items-center gap-2 mb-2">
          <TSelect v-model="key.field" :items="sortFields" size="sm" class="flex-fill" aria-label="Field" />
          <TSelect v-model="key.descending" :items="directions" size="sm" style="width: 9rem" aria-label="Direction" />
          <TButton size="sm" color="neutral" variant="ghost" icon="x" aria-label="Remove sort key" @click="view.sort.splice(i, 1)" />
        </div>
      </TCard>
    </div>

    <div class="col-lg-6">
      <TCard title="Actions" subtitle="For users who can write (Editors and up). Viewers only read." class="mb-0 h-100">
        <div class="actions-grid">
          <span class="text-secondary">Form</span>
          <TSelect :model-value="view.form" :items="forms" size="sm" aria-label="Form" @update:model-value="v => view.form = v ?? null" />
          <span class="text-secondary">Opens</span>
          <TSelect :model-value="view.detail" :items="details" size="sm" aria-label="Detail view" @update:model-value="v => view.detail = v ?? null" />
          <span class="text-secondary">Allow</span>
          <div class="d-flex flex-wrap gap-4">
            <TCheckbox v-model="view.allowCreate" label="Create" :disabled="!view.form" class="mb-0" />
            <TCheckbox v-model="view.allowEdit" label="Edit" :disabled="!view.form" class="mb-0" />
            <TCheckbox v-model="view.allowDelete" label="Delete" class="mb-0" />
          </div>
          <span class="text-secondary">Rows per page</span>
          <TInputNumber :model-value="view.pageSize" :min="1" :max="1000" size="sm" style="width: 8rem" aria-label="Rows per page"
            @update:model-value="v => view.pageSize = v ?? 25" />
        </div>
      </TCard>
    </div>
  </div>

  <TCard title="Filter" subtitle="Which records the table shows. Users search within them." class="mb-0">
    <template #actions>
      <TSwitch v-model="filtering" label="Only some records" class="mb-0" />
    </template>
    <FilterGroupEditor v-if="view.filter" :group="view.filter" :fields="queryFields" />
    <p v-else class="text-secondary mb-0">Every record.</p>
  </TCard>
</template>

<style scoped>
.actions-grid { display: grid; grid-template-columns: 7rem minmax(0, 1fr); align-items: center; gap: 0.75rem; }
</style>
