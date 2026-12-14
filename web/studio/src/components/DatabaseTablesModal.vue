<script setup lang="ts">
// A Database Data Source's tables and views, read live with the environment's connection string
// (its Vault secret): pick some, and Gears reads them into models (keys, foreign keys as
// relations, indexes, Title Case labels) and adds them to the Models draft, for review in Models
// before saving. Tables already read show their model. Nothing is written to the database.
// A document database's (MongoDB, LiteDB, Azure Cosmos DB) are its collections, read by sampling their documents:
// their nested objects become embedded models, added with them.
import { computed, ref, watch } from 'vue'
import { api, errorText, type DataSourceModel, type ModelDocument, type SchemaTable } from '../api'
import { changeDraft } from '../modelDraft'
import { isDocumentProvider, providerLabels } from '../dataSources'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; source: DataSourceModel | null; document: ModelDocument | null }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ added: [source: string] }>()

const tables = ref<SchemaTable[]>([])
const loading = ref(false)
const error = ref('')
const chosen = ref<string[]>([])
const search = ref('')
const adding = ref(false)
const warnings = ref<string[]>([])
const added = ref<string[]>([])

/** A document database's collections, or a SQL database's tables, in words. */
const documents = computed(() => isDocumentProvider(props.source?.database?.provider))
const tablesWord = computed(() => documents.value ? 'collections' : 'tables')

const keyOf = (schema: string | null | undefined, name: string) => `${(schema ?? '').toLowerCase()}.${name.toLowerCase()}`
const shown = (t: { schema: string | null; name: string }) => t.schema ? `${t.schema}.${t.name}` : t.name
/** The data source's models, by the table or view each reads. */
const modelled = computed(() => new Map((props.document?.models ?? [])
  .filter(m => m.source === props.source?.name && m.storedName)
  .map(m => [keyOf(m.schema, m.storedName!), m.name])))

watch(open, async isOpen => {
  if (!isOpen || !props.source?.database) return
  chosen.value = []
  search.value = ''
  warnings.value = []
  added.value = []
  error.value = ''
  loading.value = true
  try {
    tables.value = await api.schemaTables(props.projectId, session.environment, props.source.database.provider, props.source.database.secret)
  } catch (e) {
    tables.value = []
    error.value = errorText(e, 'The database\'s tables couldn\'t be read.')
  } finally {
    loading.value = false
  }
}, { immediate: true })

const visible = computed(() => {
  const term = search.value.trim().toLowerCase()
  return tables.value.filter(t => !term || shown(t).toLowerCase().includes(term) || (t.comment ?? '').toLowerCase().includes(term))
})
const pickable = computed(() => visible.value.filter(t => !modelled.value.has(keyOf(t.schema, t.name))))
function toggle(table: SchemaTable, on: boolean) {
  const key = keyOf(table.schema, table.name)
  chosen.value = on ? [...chosen.value.filter(k => k !== key), key] : chosen.value.filter(k => k !== key)
}
function all(on: boolean) {
  const keys = pickable.value.map(t => keyOf(t.schema, t.name))
  chosen.value = on ? [...new Set([...chosen.value, ...keys])] : chosen.value.filter(k => !keys.includes(k))
}
function describe(t: SchemaTable) {
  const parts = documents.value ? [`${t.columns} fields`, t.view ? 'view' : 'collection'] : [`${t.columns} columns`, t.view ? 'view' : 'table']
  if (!t.keyed) parts.push('no key: read-only')
  return parts.join(' · ') + (t.comment ? ` — ${t.comment}` : '')
}

async function add() {
  const source = props.source
  if (!source?.database || !chosen.value.length) return
  adding.value = true
  error.value = ''
  try {
    const picked = tables.value.filter(t => chosen.value.includes(keyOf(t.schema, t.name))).map(t => ({ schema: t.schema, name: t.name }))
    const document = props.document
    const taken = [...(document?.models ?? []).map(m => m.name), ...(document?.datasets ?? []).map(d => d.name)]
    const existing = (document?.models ?? []).filter(m => m.source === source.name && m.storedName)
      .map(m => ({ schema: m.schema ?? null, table: m.storedName!, model: m.name }))
    const result = await api.schemaModels(props.projectId, session.environment, source.database.provider, source.database.secret, picked, taken, existing)
    await changeDraft(props.projectId, draft => {
      for (const model of result.models) draft.models.push({ ...model, source: source.name, originalName: null })
    })
    warnings.value = result.warnings
    // Embedded models come with the collections that embed them.
    added.value = result.models.filter(m => !m.embedded).map(m => m.name)
    chosen.value = []
    emit('added', source.name)
  } catch (e) {
    error.value = errorText(e, 'The tables couldn\'t be read into models.')
  } finally {
    adding.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" :title="`${source?.name ?? 'The database'}'s ${tablesWord}`" size="lg" scrollable>
    <div class="vstack gap-3">
      <p class="small text-secondary mb-0">
        Read live from {{ environmentName(session.environment) }}'s {{ source?.database ? providerLabels[source.database.provider] : '' }} database.
        <template v-if="documents">
          Each collection you pick becomes a model in the Models draft, read from a sample of its documents: its fields, its key (_id),
          its indexes, and its nested objects as embedded models, for you to review before saving.
        </template>
        <template v-else>Each table or view you pick becomes a model in the Models draft, with its keys, foreign keys and indexes, for you to review before saving.</template>
      </p>
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />
      <template v-if="added.length">
        <TAlert color="success" icon="circle-check" class="mb-0" :title="`Added ${added.join(', ')} to the Models draft.`"
          description="Review them in Models, then save to add them to the project." />
        <TAlert v-if="warnings.length" color="warning" icon="alert-triangle" class="mb-0" :title="documents ? 'Some fields need a look.' : 'Some columns and keys need a look.'">
          <ul class="small mb-0 ps-3">
            <li v-for="w in warnings" :key="w">{{ w }}</li>
          </ul>
        </TAlert>
      </template>
      <div v-if="loading" class="d-flex align-items-center gap-2 text-secondary small"><TSpinner size="sm" /> Reading the database…</div>
      <template v-else-if="tables.length">
        <div class="d-flex align-items-center gap-2">
          <TInput v-model="search" icon="search" size="sm" :placeholder="`Search ${tablesWord}…`" :aria-label="`Search ${tablesWord}`" class="flex-fill" />
          <TButton size="sm" color="neutral" variant="ghost" label="All" :disabled="!pickable.length" @click="all(true)" />
          <TButton size="sm" color="neutral" variant="ghost" label="None" :disabled="!chosen.length" @click="all(false)" />
        </div>
        <div class="vstack gap-1">
          <template v-for="table in visible" :key="keyOf(table.schema, table.name)">
            <div v-if="modelled.has(keyOf(table.schema, table.name))" class="d-flex align-items-center gap-2 small">
              <TIcon name="circle-check" class="text-success" />
              <span class="font-monospace">{{ shown(table) }}</span>
              <span class="text-secondary">is {{ modelled.get(keyOf(table.schema, table.name)) }}</span>
            </div>
            <TCheckbox v-else :model-value="chosen.includes(keyOf(table.schema, table.name))" :label="shown(table)" :description="describe(table)" class="mb-0"
              @update:model-value="(on: boolean) => toggle(table, on)" />
          </template>
        </div>
        <p v-if="!visible.length" class="small text-secondary mb-0">No {{ tablesWord }} match.</p>
      </template>
      <p v-else-if="!error" class="small text-secondary mb-0">The database has no {{ documents ? 'collections' : 'tables or views' }} this login can see.</p>
    </div>
    <template #footer>
      <TButton color="neutral" :label="added.length ? 'Close' : 'Cancel'" @click="open = false" />
      <TButton v-if="added.length" color="neutral" variant="outline" icon="triangle-square-circle" label="Open Models"
        :to="{ path: `/projects/${projectId}/model`, query: { source: source?.name } }" />
      <TButton icon="table-import" :label="chosen.length ? `Read ${chosen.length} into models` : 'Read into models'" :disabled="!chosen.length" :loading="adding" @click="add" />
    </template>
  </TModal>
</template>
