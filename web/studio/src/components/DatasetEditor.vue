<script setup lang="ts">
// A dataset in the Datasets section: its name, what its values are (text or a number type), whether
// a property picks one or several, whether app users can add values, and whether promoting copies
// its values; the properties that use it; and its values in the selected environment.
import { computed } from 'vue'
import type { DatasetModel, ModelDocument, ModelIssue, PropertyType } from '../api'
import { identifierProblem } from '../casing'
import { datasetValueTypes } from '../propertyKinds'
import DatasetValues from './DatasetValues.vue'

const props = defineProps<{ projectId: string; dataset: DatasetModel; index: number; doc: ModelDocument; canEdit: boolean; navigations: boolean; issues: ModelIssue[] }>()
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
let before = props.dataset.name
</script>

<template>
  <div class="vstack gap-4 p-4">
    <div class="row g-3">
      <div class="col-md-6">
        <TFormField label="Dataset name" :error="issue('name') ?? identifierProblem(dataset.name) ?? undefined"
          description="Also its class in the code, with Order and Value.">
          <TInput v-model="dataset.name" :disabled="!canEdit" @focus="before = dataset.name" @blur="emit('rename', before)" />
        </TFormField>
      </div>
      <div class="col-md-6">
        <TFormField label="Values are" :error="issue('valueType')" description="Text, or a number of the type chosen.">
          <TSelect :model-value="dataset.valueType" :items="datasetValueTypes" :disabled="!canEdit" aria-label="Values are"
            @update:model-value="v => dataset.valueType = v as PropertyType" />
        </TFormField>
      </div>
      <div class="col-12">
        <TFormField label="Description">
          <TInput :model-value="dataset.description ?? ''" :disabled="!canEdit" placeholder="What the values are for"
            @update:model-value="v => dataset.description = String(v ?? '').trim() || null" />
        </TFormField>
      </div>
    </div>

    <div>
      <TRadioGroup :model-value="dataset.multiple ? 'many' : 'one'" :items="selectionItems" variant="cards" legend="Properties using it" :disabled="!canEdit"
        @update:model-value="v => dataset.multiple = v === 'many'" />
      <div v-if="issue('multiple')" class="invalid-feedback d-block">{{ issue('multiple') }}</div>
    </div>

    <div class="vstack gap-3">
      <TSwitch v-model="dataset.allowNew" :disabled="!canEdit" label="Allow creating new values"
        description="App users can add a value from a form, beside picking one." class="mb-0" />
      <TSwitch v-model="dataset.promoteValues" :disabled="!canEdit" label="Promote values"
        description="Promoting copies its values to the next environment's database. Off, each environment keeps its own." class="mb-0" />
    </div>

    <div>
      <div class="fw-medium mb-2">Used by</div>
      <p v-if="!usedBy.length" class="small text-secondary mb-0">No properties yet. In the Model Builder, give a property the Dataset kind and choose {{ dataset.name }}.</p>
      <div v-else class="d-flex flex-wrap gap-2">
        <TButton v-for="u in usedBy" :key="`${u.model}.${u.name}`" size="sm" color="neutral" icon="link" :label="`${u.model}.${u.name}`" @click="emit('open', u.model)" />
      </div>
    </div>

    <!-- The saved dataset's values (a renamed one, under the name it's deployed with). -->
    <DatasetValues v-if="dataset.originalName" :project-id="projectId" :name="dataset.originalName" :can-edit="canEdit" />
    <TCard v-else title="Values" class="mb-0">
      <p class="small text-secondary mb-0">Save and build to create the dataset's table, then enter its values here.</p>
    </TCard>

    <div v-if="canEdit">
      <TButton size="sm" color="error" variant="ghost" icon="trash" label="Remove dataset" @click="emit('remove')" />
    </div>
  </div>
</template>
