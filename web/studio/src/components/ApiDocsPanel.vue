<script setup lang="ts">
// API Builder › Documentation: the API documentation of the environment selected in the top bar.
// It opens the documentation page in a new tab (members read it whether or not it's published) and
// downloads it. Whether it's published follows .gears/api.json at the environment's commit: the
// switch is on Api Endpoints, and other environments get it when they're promoted.
import { computed, ref, watch } from 'vue'
import { api, errorText, formatDate, type ApiDocs } from '../api'
import { readDocument, type OpenApiDocument } from '../openApi'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string }>()

const docs = ref<ApiDocs | null>(null)
const loading = ref(false)
const error = ref('')

async function load() {
  loading.value = true
  error.value = ''
  try {
    docs.value = await api.apiDocs(props.projectId, session.environment)
  } catch (e) {
    docs.value = null
    error.value = errorText(e, 'The API documentation couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
watch(() => [props.projectId, session.environment], load, { immediate: true })

const environment = computed(() => environmentName(session.environment))
const publicAddress = computed(() => (docs.value ? `${window.location.origin}${docs.value.address}` : ''))
// The page, for members: it reads the members' copy when it isn't published.
const pageHref = computed(() => (docs.value ? `${docs.value.address}?project=${encodeURIComponent(props.projectId)}` : ''))
const download = (format: 'json' | 'yaml') =>
  `/api/projects/${encodeURIComponent(props.projectId)}/environments/${encodeURIComponent(session.environment)}/api-docs/openapi.${format}`
const counts = computed(() => {
  if (!docs.value?.spec) return null
  const groups = readDocument(docs.value.spec as unknown as OpenApiDocument)
  const models = groups.flatMap(g => g.models)
  return { sources: groups.length, models: models.length, endpoints: models.reduce((n, m) => n + m.operations.length, 0) }
})
const endpointsTo = computed(() => ({ name: 'project', params: { id: props.projectId, section: 'api-endpoints' } }))
</script>

<template>
  <div class="vstack gap-3">
    <TAlert v-if="error" color="error" :title="error" class="mb-0" />

    <TCard v-if="loading && !docs" class="mb-0"><TSkeleton :lines="4" /></TCard>

    <TCard v-else-if="docs && !docs.spec" class="mb-0">
      <TEmpty icon="file-description" :title="`${environment} has no commit yet`"
        description="Its documentation is built once the environment has a model: save one in Models, or promote to it." />
    </TCard>

    <template v-else-if="docs">
      <TAlert v-if="!docs.published" color="info" icon="eye-off" class="mb-0" :title="`Not published in ${environment}`">
        Members can open it while signed in; anyone else gets “not found”. A Builder publishes it with
        <RouterLink :to="endpointsTo">Publish documentation on Api Endpoints</RouterLink>; other environments get the setting when they're promoted.
      </TAlert>

      <TCard class="mb-0" :title="`${environment}'s API documentation`" subtitle="What its Api Keys may do, from the API Builder's settings.">
        <template #actions>
          <TButton :href="pageHref" target="_blank" icon="external-link" label="Open documentation" />
        </template>
        <div class="vstack gap-3">
          <div class="d-flex flex-wrap align-items-center gap-2">
            <TBadge :color="docs.published ? 'success' : 'warning'" :icon="docs.published ? 'world' : 'eye-off'" :label="docs.published ? 'Published' : 'Not published'" />
            <TBadge v-if="docs.release" color="neutral" :label="docs.release" />
            <span v-if="docs.builtAt" class="small text-secondary">Updated {{ formatDate(docs.builtAt) }}</span>
            <span v-if="counts" class="small text-secondary">
              · {{ counts.models }} {{ counts.models === 1 ? 'model' : 'models' }}, {{ counts.endpoints }} {{ counts.endpoints === 1 ? 'endpoint' : 'endpoints' }}
            </span>
          </div>
          <div v-if="docs.published">
            <div class="small text-secondary mb-1">Its address, to share: anyone with it can read the documentation.</div>
            <div class="d-flex align-items-center gap-2 min-w-0">
              <code class="text-break">{{ publicAddress }}</code>
              <TCopyButton :text="publicAddress" icon-only variant="ghost" size="sm" label="Copy the address" />
            </div>
          </div>
          <div class="d-flex flex-wrap gap-2">
            <TButton :href="download('json')" variant="outline" color="neutral" icon="download" label="openapi.json" />
            <TButton :href="download('yaml')" variant="outline" color="neutral" icon="download" label="openapi.yaml" />
          </div>
        </div>
      </TCard>
    </template>
  </div>
</template>
