<script setup lang="ts">
// A form view: creates a record, or edits one, through the app. Fields come in sections of one or
// two columns; validation comes from the model (required, length, numbers), and the app has the
// last word. `defaults` are values the record gets regardless of the form, such as the master's key
// on a master-detail page; their fields are shown read-only. Dataset fields pick from the dataset's
// values (several, for a multi-select, saved through the record's relation once it's saved).
import { computed, ref, watch } from 'vue'
import { appData, errorText, type AppRecord, type FormView } from '../../api'
import {
  fieldInfo, fromInput, inputProblem, inputType, jsonName, toInput, withoutNavigations,
  type FieldInfo, type RuntimeContext
} from '../../runtime'
import DatasetPicker from './DatasetPicker.vue'
import RecordPicker from './RecordPicker.vue'

const props = defineProps<{ context: RuntimeContext; view: FormView; record: AppRecord | null; defaults?: Record<string, unknown> }>()
const emit = defineEmits<{ saved: [record: AppRecord]; cancel: [] }>()

const model = computed(() => props.context.model(props.view.model)!)
const sections = computed(() => props.view.sections.map(s => ({
  ...s,
  fields: s.fields.map(f => ({ field: fieldInfo(model.value, f.field, f.label), readOnly: f.readOnly ?? false })).filter(f => f.field && f.field.kind !== 'id') as { field: FieldInfo; readOnly: boolean }[]
})))

// Inputs by JSON name: text or booleans for properties, a key for relations.
const inputs = ref<Record<string, string | boolean | null>>({})
// Several related records (multi-select datasets) by relation name: their keys.
const many = ref<Record<string, string[]>>({})
// Dataset fields holding a value that was removed from the dataset: fixed before saving.
const retired = ref<Record<string, string>>({})
function setRetired(field: string, message: string | null) {
  const { [field]: _, ...rest } = retired.value
  retired.value = message ? { ...rest, [field]: message } : rest
}
const touched = ref(false)
const saving = ref(false)
const error = ref('')

function reset() {
  const values: Record<string, string | boolean | null> = {}
  for (const section of sections.value) {
    for (const { field } of section.fields) {
      if (field.kind === 'property') values[jsonName(field.name)] = toInput(field.property, current(jsonName(field.name)))
      else if (field.kind === 'relation') values[jsonName(field.key)] = (current(jsonName(field.key)) as string | null) ?? null
    }
  }
  inputs.value = values
  touched.value = false
  error.value = ''
  many.value = {}
  loadMany()
}
/** The multi-selects' current values, for a record being edited. */
async function loadMany() {
  const record = props.record
  if (!record) return
  const { projectId, runtime } = props.context
  for (const { field } of sections.value.flatMap(s => s.fields)) {
    if (field.kind !== 'many') continue
    const related = await appData.related(projectId, runtime.environment, model.value.route, record.id, field.relation.name).catch(() => [])
    if (props.record?.id === record.id) many.value = { ...many.value, [field.name]: related.map(r => r.id) }
  }
}
const datasetOf = (field: FieldInfo) => field.kind === 'relation' || field.kind === 'many' ? props.context.model(field.relation.target) : undefined
function current(key: string): unknown {
  return props.defaults && key in props.defaults ? props.defaults[key] : props.record?.[key]
}
watch(() => [props.record, props.view], reset, { immediate: true })

const locked = (key: string) => !!props.defaults && key in props.defaults

function problem(field: FieldInfo): string | null {
  if (field.kind === 'property') return inputProblem(field.property, inputs.value[jsonName(field.name)] ?? '')
  return null
}
const problems = computed(() => [...sections.value.flatMap(s => s.fields.map(f => problem(f.field))), ...Object.values(retired.value)].filter(Boolean))

/** The characters typed of a text field's limit, for its label. */
function count(field: FieldInfo) {
  return field.kind === 'property' && field.property.type === 'String' && field.property.maxLength
    ? `${String(inputs.value[jsonName(field.name)] ?? '').length}/${field.property.maxLength}` : undefined
}

async function save() {
  touched.value = true
  if (problems.value.length) return
  saving.value = true
  error.value = ''
  try {
    const body: Record<string, unknown> = withoutNavigations(model.value, { ...(props.record ?? {}) })
    for (const section of sections.value) {
      for (const { field, readOnly } of section.fields) {
        if (readOnly && props.record) continue
        if (field.kind === 'property') body[jsonName(field.name)] = fromInput(field.property, inputs.value[jsonName(field.name)] ?? '')
        else if (field.kind === 'relation') body[jsonName(field.key)] = inputs.value[jsonName(field.key)] || null
      }
    }
    Object.assign(body, props.defaults ?? {})
    const { projectId, runtime } = props.context
    const saved = props.record
      ? await appData.update(projectId, runtime.environment, model.value.route, props.record.id, body)
      : await appData.insert(projectId, runtime.environment, model.value.route, body)
    // Multi-selects are their own rows (a join table), set once the record exists.
    for (const section of sections.value) {
      for (const { field, readOnly } of section.fields) {
        if (field.kind !== 'many' || (readOnly && props.record)) continue
        await appData.setRelated(projectId, runtime.environment, model.value.route, saved.id, field.relation.name, many.value[field.name] ?? [])
      }
    }
    emit('saved', saved)
  } catch (e) {
    error.value = errorText(e, 'The record could not be saved.')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <form class="d-flex flex-column gap-4" novalidate @submit.prevent="save">
    <TAlert v-if="error" color="error" :title="error" class="mb-0" />
    <section v-for="(section, s) in sections" :key="s">
      <h4 v-if="section.title" class="mb-3">{{ section.title }}</h4>
      <div class="row g-3">
        <div v-for="{ field, readOnly } in section.fields" :key="field.name" :class="section.columns === 2 ? 'col-sm-6' : 'col-12'">
          <TFormField :label="field.label" :required="field.kind === 'property' && field.property.required"
            :error="touched ? problem(field) ?? undefined : undefined" :hint="count(field)">
            <DatasetPicker v-if="field.kind === 'many' && datasetOf(field)" :model-value="many[field.name] ?? []" :context="context" :target="datasetOf(field)!" multiple
              :disabled="readOnly" @update:model-value="v => many[field.name] = (v as string[] | null) ?? []" @problem="m => setRetired(field.name, m)" />
            <DatasetPicker v-else-if="field.kind === 'relation' && datasetOf(field)?.dataset" :model-value="(inputs[jsonName(field.key)] as string | null) ?? null"
              :context="context" :target="datasetOf(field)!" :disabled="readOnly || locked(jsonName(field.key))"
              @update:model-value="v => inputs[jsonName(field.key)] = (v as string | null) || null" @problem="m => setRetired(field.name, m)" />
            <RecordPicker v-else-if="field.kind === 'relation'" :model-value="(inputs[jsonName(field.key)] as string | null) ?? null" :context="context"
              :target="context.model(field.relation.target)!" :disabled="readOnly || locked(jsonName(field.key))"
              @update:model-value="inputs[jsonName(field.key)] = $event" />
            <template v-else-if="field.kind === 'property'">
              <TCheckbox v-if="field.property.type === 'Bool'" :model-value="inputs[jsonName(field.name)] === true" :disabled="readOnly || locked(jsonName(field.name))"
                class="mb-0" @update:model-value="inputs[jsonName(field.name)] = $event === true" />
              <TInput v-else :model-value="String(inputs[jsonName(field.name)] ?? '')" :type="inputType(field.property)"
                :step="field.property.type === 'Decimal' || field.property.type === 'Double' ? 'any' : undefined"
                :disabled="readOnly || locked(jsonName(field.name))" :placeholder="field.property.description ?? undefined"
                @update:model-value="inputs[jsonName(field.name)] = String($event ?? '')" />
            </template>
          </TFormField>
        </div>
      </div>
    </section>
    <div class="d-flex justify-content-end gap-2">
      <TButton color="neutral" variant="ghost" label="Cancel" @click="emit('cancel')" />
      <TButton type="submit" :loading="saving" icon="check" :label="record ? 'Save' : 'Create'" />
    </div>
  </form>
</template>
