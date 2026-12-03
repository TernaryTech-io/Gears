<script setup lang="ts">
// A dataset in the Datasets section, in two columns: its settings (name and description, then two
// tabs: Usage, with what its values are, select one or multi-select and how they're sorted, and
// Settings, with the two switches, the properties that use it and Remove), and its
// values: each a data value (of the dataset's type) and a display value (text), numbered by their place. With a sort chosen the list keeps itself sorted (and isn't dragged);
// with None, dragging sets the order. Everything is part of the model's draft, like properties:
// it's written to the Development database when the model is saved and built, and to other
// environments when they're promoted (with Promote values). Values app users add stay beside them.
import { computed, nextTick, ref, watch } from 'vue'
import TSortable from '@ternarytech-io/gears-ui/components/TSortable.vue'
import type { DatasetModel, DatasetSort, DatasetValue, ModelDocument, ModelIssue, PropertyType } from '../api'
import { identifierProblem } from '../casing'
import { datasetValueTypes } from '../propertyKinds'

const props = defineProps<{ dataset: DatasetModel; index: number; doc: ModelDocument; canEdit: boolean; navigations: boolean; issues: ModelIssue[] }>()
const emit = defineEmits<{ rename: [before: string]; remove: []; open: [model: string] }>()

const path = computed(() => `datasets[${props.index}]`)
const issue = (field: string) => props.issues.find(i => i.path === `${path.value}.${field}`)?.message
// The properties (relations) that pick from it.
const usedBy = computed(() => props.doc.models.flatMap(m => m.relations.filter(r => r.target === props.dataset.name).map(r => ({ model: m.name, name: r.name }))))
const selectionItems = computed(() => [
  { label: 'Select one', value: 'one', description: 'A property holds one value, such as a ticket\'s Priority.' },
  { label: 'Multi-select', value: 'many', disabled: !props.navigations,
    description: props.navigations ? 'A property holds several values, such as a product\'s Tags.' : 'The project\'s database can\'t store several yet.' }
])
const sortItems: { label: string; value: DatasetSort }[] = [
  { label: 'None: use the order I set', value: 'None' },
  { label: 'Data value, ascending', value: 'ValueAscending' },
  { label: 'Data value, descending', value: 'ValueDescending' },
  { label: 'Display value, ascending', value: 'DisplayAscending' },
  { label: 'Display value, descending', value: 'DisplayDescending' }
]
let before = props.dataset.name

// The two tabs: Usage (what the values are, how properties hold them, their sort) and Settings.
const tabs = [{ label: 'Usage', value: 'usage' }, { label: 'Settings', value: 'settings' }]
const tab = ref<'usage' | 'settings'>('usage')
// A problem with what's under Usage shows it.
watch(() => issue('valueType') ?? issue('multiple'), problem => { if (problem) tab.value = 'usage' })

// ---- Values ----
const isNumber = computed(() => props.dataset.valueType !== 'String')
const sorted = computed(() => props.dataset.sort !== 'None')
const addingValue = ref('')
const addingDisplay = ref('')
const addError = ref('')
const list = ref<HTMLElement>()
const rows = computed({
  get: () => props.dataset.values,
  set: values => { props.dataset.values.splice(0, props.dataset.values.length, ...values) }
})
const keyOf = (value: DatasetValue) => props.dataset.values.indexOf(value)
/** What a value shows: its display value, or its data value. */
const shown = (value: DatasetValue) => value.display?.trim() || value.value.trim()

/** The values in the dataset's sort, as the server sorts them (numbers by number, text ignoring case). */
function sortValues() {
  const sort = props.dataset.sort
  if (sort === 'None') return
  const text = (a: string, b: string) => a.localeCompare(b, undefined, { sensitivity: 'base' })
  const data = (a: DatasetValue, b: DatasetValue) => isNumber.value ? Number(a.value) - Number(b.value) : text(a.value.trim(), b.value.trim())
  const compare = sort.startsWith('Value') ? data : (a: DatasetValue, b: DatasetValue) => text(shown(a), shown(b))
  const direction = sort.endsWith('Descending') ? -1 : 1
  const next = [...props.dataset.values].sort((a, b) => compare(a, b) * direction)
  if (next.some((v, i) => v !== props.dataset.values[i])) rows.value = next
}
watch(() => [props.dataset.sort, props.dataset.valueType], sortValues)

function valueProblem(text: string, except?: DatasetValue): string {
  const trimmed = text.trim()
  if (!trimmed) return 'Enter a data value.'
  if (isNumber.value && !Number.isFinite(Number(trimmed))) return 'Enter a number.'
  if (['Int', 'Long'].includes(props.dataset.valueType) && !Number.isInteger(Number(trimmed))) return 'Enter a whole number.'
  const same = props.dataset.values.find(v => v !== except && (isNumber.value ? Number(v.value) === Number(trimmed) : v.value.trim().toLowerCase() === trimmed.toLowerCase()))
  return same ? `${trimmed} is already listed.` : ''
}
function displayProblem(display: string, except?: DatasetValue): string {
  const text = display.trim().toLowerCase()
  if (!text) return ''
  return props.dataset.values.some(v => v !== except && shown(v).toLowerCase() === text) ? `${display.trim()} is already shown: display values are unique.` : ''
}
const rowProblem = (v: DatasetValue, field: 'value' | 'display') =>
  issue(`values[${props.dataset.values.indexOf(v)}].${field}`) ?? (field === 'value' ? valueProblem(v.value, v) : displayProblem(shown(v), v))

async function add() {
  addError.value = valueProblem(addingValue.value) || displayProblem(addingDisplay.value || addingValue.value)
  if (addError.value) return
  const added: DatasetValue = { value: addingValue.value.trim(), display: addingDisplay.value.trim() || null, originalValue: null }
  props.dataset.values.push(added)
  sortValues()
  addingValue.value = ''
  addingDisplay.value = ''
  await nextTick()
  list.value?.querySelector<HTMLElement>(`[data-row="${props.dataset.values.indexOf(added)}"]`)?.scrollIntoView({ block: 'nearest' })
}

function remove(value: DatasetValue) {
  const at = props.dataset.values.indexOf(value)
  if (at >= 0) props.dataset.values.splice(at, 1)
}
</script>

<template>
  <div class="dataset-editor">
    <!-- Settings -->
    <div class="vstack gap-4 p-4 dataset-settings">
      <TFormField label="Dataset name" :error="issue('name') ?? identifierProblem(dataset.name) ?? undefined"
        description="Also its class in the code, with Order, Value and DisplayValue.">
        <TInput v-model="dataset.name" :disabled="!canEdit" @focus="before = dataset.name" @blur="emit('rename', before)" />
      </TFormField>
      <TFormField label="Description">
        <TInput :model-value="dataset.description ?? ''" :disabled="!canEdit" placeholder="What the values are for"
          @update:model-value="v => dataset.description = String(v ?? '').trim() || null" />
      </TFormField>

      <!-- Usage (what the values are, and how properties hold and sort them) and Settings (the switches) -->
      <div class="card mb-0">
        <div class="card-header pb-0">
          <TTabs v-model="tab" :items="tabs" />
        </div>
        <div v-if="tab === 'usage'" class="card-body vstack gap-4">
          <TFormField label="Values are" :error="issue('valueType')" description="The data value's type: text, or a number of the type chosen. Display values are always text.">
            <TSelect :model-value="dataset.valueType" :items="datasetValueTypes" :disabled="!canEdit" aria-label="Values are"
              @update:model-value="v => dataset.valueType = v as PropertyType" />
          </TFormField>
          <div>
            <TRadioGroup :model-value="dataset.multiple ? 'many' : 'one'" :items="selectionItems" variant="cards" legend="Properties using it" :disabled="!canEdit"
              @update:model-value="v => dataset.multiple = v === 'many'" />
            <div v-if="issue('multiple')" class="invalid-feedback d-block">{{ issue('multiple') }}</div>
          </div>
          <div>
            <TRadioGroup v-model="dataset.sort" :items="sortItems" legend="Sort values by" :disabled="!canEdit" />
            <div class="small text-secondary mt-1">
              {{ sorted ? 'The values stay in this order as they\'re added and changed, and the database indexes it.' : 'The values are in the order you drag them into.' }}
            </div>
          </div>
        </div>
        <div v-else class="card-body vstack gap-4">
          <div class="vstack gap-3">
            <TSwitch v-model="dataset.allowNew" :disabled="!canEdit" label="Allow creating new values"
              description="App users can add a value from a form, beside picking one." class="mb-0" />
            <TSwitch v-model="dataset.promoteValues" :disabled="!canEdit" label="Promote values"
              description="Promoting writes these values to the next environment's database. Off, each environment keeps its own." class="mb-0" />
          </div>
          <div>
            <div class="fw-medium mb-2">Used by</div>
            <p v-if="!usedBy.length" class="small text-secondary mb-0">No properties yet. In Models, give a property the Dataset kind and choose {{ dataset.name }}.</p>
            <div v-else class="d-flex flex-wrap gap-2">
              <TButton v-for="u in usedBy" :key="`${u.model}.${u.name}`" size="sm" color="neutral" icon="link" :label="`${u.model}.${u.name}`" @click="emit('open', u.model)" />
            </div>
          </div>
          <div v-if="canEdit">
            <TButton size="sm" color="error" variant="ghost" icon="trash" label="Remove dataset" @click="emit('remove')" />
          </div>
        </div>
      </div>
    </div>

    <!-- Values -->
    <div ref="list" class="dataset-values-column">
      <div class="px-4 pt-4 pb-2">
        <div class="fw-medium">Values</div>
        <div class="small text-secondary">
          {{ sorted ? 'Kept sorted.' : 'In order; drag to move one.' }} Saved with the model, into the Development database{{ dataset.promoteValues ? ', and promoted with it' : '' }}.
        </div>
      </div>
      <div class="dataset-value dataset-value-head small text-secondary px-4">
        <span /><span class="text-end">#</span><span>Data value</span><span>Display value</span><span /><span />
      </div>
      <div class="px-4 flex-fill overflow-auto">
        <p v-if="!dataset.values.length" class="small text-secondary py-3 mb-0">No values yet. Add the first one below.</p>
        <TSortable v-model="rows" :item-key="keyOf" handle :disabled="!canEdit || sorted" class="dataset-values" role="list">
          <template #item="{ item, index }">
            <div class="dataset-value" role="listitem" :data-row="index">
              <TIcon name="grip-vertical" :class="['text-secondary', { 'sortable-handle cursor-move': canEdit && !sorted, 'opacity-25': sorted }]"
                :aria-label="sorted ? 'Sorted' : 'Drag to reorder'" />
              <span class="small text-secondary text-end dataset-order" :aria-label="`Order ${index + 1}`">{{ index + 1 }}</span>
              <div class="min-w-0">
                <TInput v-model="item.value" size="sm" :type="isNumber ? 'number' : 'text'" :disabled="!canEdit" :aria-label="`Data value ${index + 1}`"
                  :invalid="!!rowProblem(item, 'value')" @blur="sortValues" />
                <div v-if="rowProblem(item, 'value')" class="invalid-feedback d-block">{{ rowProblem(item, 'value') }}</div>
                <div v-else-if="item.originalValue && item.originalValue !== item.value.trim()" class="small text-secondary">Renamed from {{ item.originalValue }}</div>
              </div>
              <div class="min-w-0">
                <TInput :model-value="item.display ?? ''" size="sm" :placeholder="item.value.trim() || 'Display value'" :disabled="!canEdit"
                  :aria-label="`Display value ${index + 1}`" :invalid="!!rowProblem(item, 'display')"
                  @update:model-value="v => item.display = String(v ?? '') || null" @blur="sortValues" />
                <div v-if="rowProblem(item, 'display')" class="invalid-feedback d-block">{{ rowProblem(item, 'display') }}</div>
              </div>
              <TBadge v-if="!item.originalValue" color="success" label="New" />
              <span v-else />
              <TButton v-if="canEdit" size="sm" color="neutral" variant="ghost" icon="x" :aria-label="`Remove ${shown(item)}`" @click="remove(item)" />
            </div>
          </template>
        </TSortable>
      </div>
      <form v-if="canEdit" class="d-flex flex-column gap-1 p-4 border-top" @submit.prevent="add">
        <div class="d-flex gap-2">
          <TInput v-model="addingValue" size="sm" class="flex-fill" :type="isNumber ? 'number' : 'text'" placeholder="Data value" aria-label="New data value"
            :invalid="!!addError" @update:model-value="addError = ''" />
          <TInput v-model="addingDisplay" size="sm" class="flex-fill" :placeholder="addingValue.trim() || 'Display value'" aria-label="New display value"
            @update:model-value="addError = ''" />
          <TButton type="submit" size="sm" icon="plus" label="Add" :disabled="!addingValue.trim()" />
        </div>
        <div v-if="addError" class="invalid-feedback d-block">{{ addError }}</div>
      </form>
    </div>
  </div>
</template>

<style scoped>
/* Settings and values side by side, each scrolling on its own; stacked on narrow screens. */
.dataset-editor { display: grid; grid-template-columns: minmax(0, 1fr); min-height: 100%; }
@media (min-width: 992px) {
  .dataset-editor { grid-template-columns: minmax(0, 5fr) minmax(24rem, 6fr); height: 100%; }
  .dataset-settings { overflow-y: auto; }
  .dataset-values-column { border-inline-start: var(--tblr-border-width) solid var(--tblr-border-color); }
}
@media (max-width: 991.98px) {
  .dataset-values-column { border-top: var(--tblr-border-width) solid var(--tblr-border-color); }
}
.dataset-values-column { display: flex; flex-direction: column; min-height: 0; }
.dataset-values { display: flex; flex-direction: column; gap: 0.375rem; padding-bottom: 1rem; }
/* Grip, order, data value, display value, new, remove. */
.dataset-value { display: grid; grid-template-columns: 1rem 1.5rem minmax(0, 1fr) minmax(0, 1fr) 2.75rem 2rem; align-items: start; gap: 0.5rem; }
.dataset-value-head { padding-bottom: 0.25rem; }
.dataset-value > :first-child, .dataset-order, .dataset-value > .badge { margin-top: 0.4rem; }
</style>
