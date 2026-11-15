<script setup lang="ts">
// One endpoint of the API documentation: its method, path and summary, opening to its parameters,
// the request body and the responses, each with a schema table and an example. A body or response
// that's one of the documented models (or a list of them) links to the model's properties instead
// of listing them again. What it answers when it fails is listed briefly: those are problem
// details, described once at the end.
import { computed } from 'vue'
import type { TableColumn } from '@ternarytech-io/gears-ui'
import DocText from './DocText.vue'
import SchemaTable from './SchemaTable.vue'
import { constraints, modelOf, statusText, typeLabel, type DocOperation, type DocResponse, type OpenApiDocument, type Parameter, type Schema } from '../../openApi'

// `models`: the documented models' links (#product), by name.
const props = defineProps<{ doc: OpenApiDocument; operation: DocOperation; models: Record<string, string> }>()
const modelNames = computed(() => new Set(Object.keys(props.models)))
const model = (schema: Schema | undefined) => modelOf(props.doc, schema, modelNames.value)
const shapes = { one: (name: string) => `A ${name}`, list: (name: string) => `A list of ${name} records`, either: (name: string) => `A ${name}, or a list of them` }
const open = defineModel<boolean>('open', { default: false })
defineEmits<{ link: [] }>()

// The path with its parameters ({key}) set apart.
const pathParts = computed(() => props.operation.path.split(/(\{[^}]+\})/).filter(Boolean).map(text => ({ text, param: text.startsWith('{') })))

const parameterColumns: TableColumn<Parameter>[] = [
  { key: 'name', label: 'Name', width: '30%' },
  { key: 'in', label: 'In', width: '12%' },
  { key: 'type', label: 'Type', width: '18%' },
  { key: 'description', label: 'Description' }
]
const problemColumns: TableColumn<DocResponse>[] = [
  { key: 'status', label: 'Status', width: '30%' },
  { key: 'description', label: 'When' }
]
const statusColor = (status: string) => (status.startsWith('2') ? 'success' : status.startsWith('3') ? 'info' : 'error')
const headingId = computed(() => `${props.operation.anchor}-heading`)
</script>

<template>
  <div :id="operation.anchor" class="card docs-operation mb-3">
    <div class="card-header p-0">
      <button type="button" class="docs-operation-toggle" :aria-expanded="open" :aria-controls="`${operation.anchor}-body`" @click="open = !open">
        <TMethodBadge :method="operation.method" />
        <span :id="headingId" class="docs-operation-path font-monospace">
          <template v-for="(part, i) in pathParts" :key="i"><span :class="{ 'text-primary': part.param }">{{ part.text }}</span></template>
        </span>
        <span class="docs-operation-summary text-secondary">{{ operation.summary }}</span>
        <TIcon :name="open ? 'chevron-up' : 'chevron-down'" class="text-secondary flex-shrink-0 ms-auto" />
      </button>
    </div>
    <div v-if="open" :id="`${operation.anchor}-body`" class="card-body vstack gap-4" role="region" :aria-labelledby="headingId">
      <div class="d-flex align-items-start gap-2">
        <p v-if="operation.description" class="mb-0 flex-fill"><DocText :text="operation.description" /></p>
        <TButton size="sm" variant="ghost" color="neutral" icon="link" label="Link" class="ms-auto flex-shrink-0"
          :href="`#${operation.anchor}`" @click="$emit('link')" />
      </div>

      <section v-if="operation.parameters.length">
        <h4 class="docs-subheading">Parameters</h4>
        <div class="table-responsive border rounded">
          <TTable :rows="operation.parameters" :columns="parameterColumns" :row-key="p => `${p.in}:${p.name}`" class="mb-0 table-sm">
            <template #name-cell="{ row }">
              <code class="docs-param-name">{{ row.name }}</code>
              <TBadge v-if="row.required" color="warning" label="required" class="ms-1" />
            </template>
            <template #in-cell="{ row }"><span class="small text-secondary">{{ row.in }}</span></template>
            <template #type-cell="{ row }"><span class="font-monospace small">{{ typeLabel(doc, row.schema) }}</span></template>
            <template #description-cell="{ row }">
              <span class="small text-secondary text-break">{{ [row.description, ...constraints(row.schema)].filter(Boolean).join(' ') }}</span>
            </template>
          </TTable>
        </div>
      </section>

      <section v-if="operation.body">
        <h4 class="docs-subheading">
          Request body
          <span class="fw-normal text-secondary small ms-1">{{ operation.body.mediaType }} · {{ typeLabel(doc, operation.body.schema) }}{{ operation.body.required ? '' : ' · optional' }}</span>
        </h4>
        <p v-if="operation.body.description" class="small text-secondary">{{ operation.body.description }}</p>
        <template v-if="model(operation.body.schema)">
          <p class="small mb-2">
            {{ shapes[model(operation.body.schema)!.shape](model(operation.body.schema)!.name) }}: see
            <a :href="`#${models[model(operation.body.schema)!.name]}`">{{ model(operation.body.schema)!.name }}'s properties</a>.
          </p>
          <TCodeBlock v-if="operation.body.example !== undefined" :value="operation.body.example" title="Example" max-height="20rem" />
        </template>
        <div v-else class="row g-3">
          <div :class="operation.body.example !== undefined ? 'col-xl-7' : 'col-12'">
            <div class="border rounded">
              <SchemaTable :doc="doc" :schema="operation.body.schema" :label="`${operation.summary}: request body`" />
            </div>
          </div>
          <div v-if="operation.body.example !== undefined" class="col-xl-5">
            <TCodeBlock :value="operation.body.example" title="Example" max-height="24rem" />
          </div>
        </div>
      </section>

      <section>
        <h4 class="docs-subheading">Responses</h4>
        <div class="vstack gap-3">
          <div v-for="response in operation.responses" :key="response.status">
            <div class="d-flex flex-wrap align-items-center gap-2 mb-2">
              <TBadge :color="statusColor(response.status)" variant="solid" :label="response.status" class="font-monospace" />
              <span class="fw-medium">{{ statusText(response.status) }}</span>
              <span class="text-secondary small">{{ response.description }}</span>
              <span v-if="response.schema" class="text-secondary small font-monospace">{{ typeLabel(doc, response.schema) }}</span>
            </div>
            <template v-if="response.schema && model(response.schema)">
              <p class="small mb-2">
                {{ shapes[model(response.schema)!.shape](model(response.schema)!.name) }}: see
                <a :href="`#${models[model(response.schema)!.name]}`">{{ model(response.schema)!.name }}'s properties</a>.
              </p>
              <TCodeBlock v-if="response.example !== undefined" :value="response.example" title="Example" max-height="20rem" />
            </template>
            <div v-else-if="response.schema" class="row g-3">
              <div :class="response.example !== undefined ? 'col-xl-7' : 'col-12'">
                <div class="border rounded">
                  <SchemaTable :doc="doc" :schema="response.schema" :label="`${operation.summary}: ${response.status} response`" />
                </div>
              </div>
              <div v-if="response.example !== undefined" class="col-xl-5">
                <TCodeBlock :value="response.example" title="Example" max-height="24rem" />
              </div>
            </div>
          </div>
        </div>
      </section>

      <section v-if="operation.problems.length">
        <h4 class="docs-subheading">When it fails <span class="fw-normal text-secondary small ms-1">problem details (<a href="#errors">Errors</a>)</span></h4>
        <div class="table-responsive border rounded">
          <TTable :rows="operation.problems" :columns="problemColumns" row-key="status" class="mb-0 table-sm">
            <template #status-cell="{ row }">
              <TBadge :color="statusColor(row.status)" :label="row.status" class="font-monospace me-1" />
              <span class="small">{{ statusText(row.status) }}</span>
            </template>
            <template #description-cell="{ row }"><span class="small text-secondary">{{ row.description }}</span></template>
          </TTable>
        </div>
      </section>
    </div>
  </div>
</template>

<style scoped>
.docs-operation-toggle {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--t-space-2, 0.5rem) var(--t-space-3, 0.75rem);
  width: 100%;
  padding: var(--t-space-3, 0.75rem) var(--t-space-4, 1rem);
  text-align: start;
  color: inherit;
  background: none;
  border: 0;
  border-radius: inherit;
}
.docs-operation-toggle:hover { background: var(--tblr-bg-surface-secondary); }
.docs-operation-toggle:focus-visible { outline: 2px solid var(--tblr-primary); outline-offset: -2px; }
.docs-operation-path { font-size: 0.875rem; font-weight: var(--tblr-font-weight-medium); overflow-wrap: anywhere; min-width: 0; }
.docs-operation-summary { font-size: 0.875rem; }
.docs-subheading { font-size: 0.875rem; font-weight: var(--tblr-font-weight-bold); margin-bottom: var(--t-space-2, 0.5rem); }
.docs-param-name { background: none; padding: 0; color: var(--tblr-body-color); font-weight: var(--tblr-font-weight-medium); }
</style>
