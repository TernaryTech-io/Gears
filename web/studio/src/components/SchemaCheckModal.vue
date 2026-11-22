<script setup lang="ts">
// Check again (Database Data Sources): a database's models compared with its live schema, read
// with the environment's connection string. The changes show as a save shows them (added,
// changed, removed); accepting puts the updated models in the draft. The schema's parts follow
// the database; names, labels, descriptions, form settings and Converters stay the Builder's.
import { ref, watch } from 'vue'
import { api, errorText, type DataSourceModel, type ModelChange, type RecordModel } from '../api'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; source: DataSourceModel | null; models: RecordModel[] }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ accept: [models: RecordModel[]] }>()

const riskColor = { Safe: 'success', Risky: 'warning', Destructive: 'error' } as const
const loading = ref(false)
const error = ref('')
const changes = ref<ModelChange[]>([])
const warnings = ref<string[]>([])
const updated = ref<RecordModel[]>([])

watch(open, async isOpen => {
  if (!isOpen || !props.source?.database) return
  loading.value = true
  error.value = ''
  changes.value = []
  warnings.value = []
  try {
    const result = await api.schemaCheck(props.projectId, session.environment, props.source.database.provider, props.source.database.secret,
      JSON.parse(JSON.stringify(props.models)))
    changes.value = result.changes
    warnings.value = result.warnings
    updated.value = result.models
  } catch (e) {
    error.value = errorText(e, 'The database couldn\'t be read.')
  } finally {
    loading.value = false
  }
})

function accept() {
  emit('accept', updated.value)
  open.value = false
}
</script>

<template>
  <TModal v-model:open="open" :title="`Check ${source?.name ?? 'the database'} again`" size="lg" scrollable>
    <div class="vstack gap-3">
      <p class="small text-secondary mb-0">
        {{ environmentName(session.environment) }}'s database, read live, against the {{ models.length }} models in the draft.
        The database's tables are the truth: accepting updates the models' columns, keys and indexes, and keeps your names, labels and form settings.
      </p>
      <div v-if="loading" class="d-flex align-items-center gap-2 text-secondary small"><TSpinner size="sm" /> Reading the database…</div>
      <TAlert v-else-if="error" color="error" :title="error" class="mb-0" />
      <TAlert v-else-if="!changes.length" color="success" icon="circle-check" class="mb-0" title="The models match the database." />
      <ul v-else class="list-unstyled vstack gap-2 mb-0">
        <li v-for="(c, i) in changes" :key="i" class="d-flex align-items-start gap-2">
          <TBadge :color="riskColor[c.risk]" :label="c.risk" class="flex-shrink-0" />
          <div class="small"><span class="fw-medium font-monospace">{{ c.target }}</span> — {{ c.description }}</div>
        </li>
      </ul>
      <TAlert v-if="warnings.length && !loading" color="warning" icon="alert-triangle" class="mb-0" title="Left out on the way">
        <ul class="small mb-0 ps-3">
          <li v-for="w in warnings" :key="w">{{ w }}</li>
        </ul>
      </TAlert>
    </div>
    <template #footer>
      <TButton color="neutral" :label="changes.length ? 'Cancel' : 'Close'" @click="open = false" />
      <TButton v-if="changes.length" icon="check" label="Accept into the draft" @click="accept" />
    </template>
  </TModal>
</template>
