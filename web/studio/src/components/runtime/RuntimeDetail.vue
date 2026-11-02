<script setup lang="ts">
// A detail view: one record, read-only, in sections, with lists of its related records below
// (each a table limited to this record). Users who can write edit it through the view's form.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { appData, errorText, type AppRecord, type DetailView, type FormView, type TableView } from '../../api'
import { canWrite, fieldInfo, formatValue, humanize, rawValue, recordLabel, relatedLabel, type FieldInfo, type RuntimeContext } from '../../runtime'
import RuntimeForm from './RuntimeForm.vue'
import RuntimeTable from './RuntimeTable.vue'

const props = defineProps<{ context: RuntimeContext; view: DetailView; recordId: string }>()
const emit = defineEmits<{ changed: [] }>()
const toast = useToast()

const model = computed(() => props.context.model(props.view.model)!)
const form = computed(() => props.context.view(props.view.form) as FormView | undefined)
const sections = computed(() => props.view.sections.map(s => ({
  ...s, fields: s.fields.map(f => fieldInfo(model.value, f.field, f.label)).filter((f): f is FieldInfo => !!f)
})))
const related = computed(() => props.view.related.flatMap(r => {
  const relation = model.value.relations.find(x => x.name === r.relation)
  const table = props.context.view(r.view) as TableView | undefined
  return relation?.inverseKey && table?.kind === 'table' ? [{ relation, table, link: { field: relation.inverseKey, value: props.recordId } }] : []
}))

const record = ref<AppRecord | null>(null)
const labels = ref<Record<string, string>>({})
const error = ref('')
const editing = ref(false)

async function load() {
  try {
    const { projectId, runtime } = props.context
    record.value = await appData.fetch(projectId, runtime.environment, model.value.route, props.recordId)
    error.value = ''
    const found: Record<string, string> = {}
    for (const field of sections.value.flatMap(s => s.fields)) {
      if (field.kind === 'many' && record.value) {
        const related = await appData.related(projectId, runtime.environment, model.value.route, record.value.id, field.relation.name).catch(() => [])
        found[`many:${field.name}`] = relatedLabel(props.context.model(field.relation.target), related)
        continue
      }
      const key = record.value && field.kind === 'relation' ? rawValue(record.value, field) : null
      const target = field.kind === 'relation' ? props.context.model(field.relation.target) : undefined
      if (typeof key === 'string' && target) {
        const [found1] = await appData.fetchMany(projectId, runtime.environment, target.route, [key]).catch(() => [])
        found[key] = found1 ? recordLabel(target, found1) : key
      }
    }
    labels.value = found
  } catch (e) {
    record.value = null
    error.value = errorText(e, 'The record could not be loaded.')
  }
}
watch(() => [props.recordId, props.view], load, { immediate: true })

function text(field: FieldInfo): string {
  if (!record.value) return ''
  const value = rawValue(record.value, field)
  if (field.kind === 'property') return formatValue(field.property, value)
  if (field.kind === 'relation') return typeof value === 'string' ? labels.value[value] ?? '…' : ''
  if (field.kind === 'many') return labels.value[`many:${field.name}`] ?? '…'
  return String(value)
}

function saved() {
  editing.value = false
  toast.add({ title: `${humanize(model.value.name)} saved.`, color: 'success', icon: 'check' })
  load()
  emit('changed')
}
</script>

<template>
  <div class="d-flex flex-column gap-3">
    <TAlert v-if="error" color="error" :title="error" class="mb-0" />
    <TCard v-if="record" class="mb-0">
      <template #header>
        <h3 class="card-title text-truncate">{{ view.title ? `${view.title}: ` : '' }}{{ recordLabel(model, record) }}</h3>
      </template>
      <template v-if="form && canWrite(context.runtime.role)" #actions>
        <TButton size="sm" color="neutral" icon="pencil" label="Edit" @click="editing = true" />
      </template>
      <div class="d-flex flex-column gap-4">
        <section v-for="(section, s) in sections" :key="s">
          <h4 v-if="section.title" class="mb-2">{{ section.title }}</h4>
          <div class="datagrid" :style="section.columns === 2 ? undefined : { gridTemplateColumns: '1fr' }">
            <div v-for="field in section.fields" :key="field.name" class="datagrid-item">
              <div class="datagrid-title">{{ field.label }}</div>
              <div class="datagrid-content text-break">{{ text(field) || '—' }}</div>
            </div>
          </div>
        </section>
      </div>
    </TCard>

    <RuntimeTable v-for="list in related" :key="list.relation.name" :context="context" :view="list.table" :link="list.link" />

    <TModal :open="editing" :title="`Edit ${humanize(model.name).toLowerCase()}`" size="lg" @update:open="open => { if (!open) editing = false }">
      <RuntimeForm v-if="editing && form && record" :context="context" :view="form" :record="record" @saved="saved" @cancel="editing = false" />
    </TModal>
  </div>
</template>
