<script setup lang="ts">
// An environment's API documentation (/docs/{environment}/{stub}): what its Api Keys may do, from
// the OpenAPI document Gears keeps (Api-Documentation-Plan.md). Anyone reads it once it's
// published, signed in or not; members also read it before that, from the Studio's link, which
// names the project (?project=). There's nothing to call the API with: it only describes it.
// Each data source's models are listed on the left (a menu above on a phone); each model has its
// schema and its endpoints, which open in place. Links to endpoints (#create-product) open them.
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import type { PanelListItem } from '@ternarytech-io/gears-ui'
import { api } from '../api'
import DocText from '../components/docs/DocText.vue'
import OperationCard from '../components/docs/OperationCard.vue'
import SchemaTable from '../components/docs/SchemaTable.vue'
import { readDocument, type DocGroup, type DocModel, type OpenApiDocument } from '../openApi'

const props = defineProps<{ environment: string; stub: string }>()
const route = useRoute()

const densities = ['compact', 'comfortable', 'spacious'] as const
const density = densities.find(d => d === route.query.density) ?? 'comfortable'
const projectId = typeof route.query.project === 'string' ? route.query.project : undefined

const doc = ref<OpenApiDocument | null>(null)
const published = ref(true)
const builtAt = ref<Date | null>(null)
const missing = ref(false)
const loading = ref(true)
// Where it downloads from: the public address, or the members' one when it isn't published.
const downloads = ref({ json: '', yaml: '' })

async function load() {
  loading.value = true
  missing.value = false
  const base = `/docs/${encodeURIComponent(props.environment)}/${encodeURIComponent(props.stub)}/openapi`
  try {
    const response = await fetch(`${base}.json`, { headers: { Accept: 'application/json' } })
    if (response.ok) {
      doc.value = await response.json() as OpenApiDocument
      published.value = true
      const modified = response.headers.get('Last-Modified')
      builtAt.value = modified ? new Date(modified) : null
      downloads.value = { json: `${base}.json`, yaml: `${base}.yaml` }
      return
    }
    // Not published (or not there): a member may still read it, signed in.
    if (projectId) {
      const docs = await api.apiDocs(projectId, props.environment).catch(() => null)
      if (docs?.spec) {
        doc.value = docs.spec as unknown as OpenApiDocument
        published.value = docs.published
        builtAt.value = docs.builtAt ? new Date(docs.builtAt) : null
        const member = `/api/projects/${encodeURIComponent(projectId)}/environments/${encodeURIComponent(props.environment)}/api-docs/openapi`
        downloads.value = { json: `${member}.json`, yaml: `${member}.yaml` }
        return
      }
    }
    missing.value = true
  } catch {
    missing.value = true
  } finally {
    loading.value = false
  }
}

const groups = computed<DocGroup[]>(() => (doc.value ? readDocument(doc.value) : []))
// The models whose properties the page shows, by name: bodies and responses link to them.
const modelLinks = computed(() => Object.fromEntries(groups.value.flatMap(g => g.models.filter(m => m.schema).map(m => [m.name, m.anchor]))))
const title = computed(() => doc.value?.info.title ?? 'API documentation')
const server = computed(() => doc.value?.servers?.[0])
// The API's address: the document's server, which Gears writes relative to wherever it's served.
const address = computed(() => {
  const url = server.value?.url ?? ''
  return /^https?:\/\//.test(url) ? url : `${window.location.origin}${url}`
})
const scheme = computed(() => Object.values(doc.value?.components?.securitySchemes ?? {})[0])
const problem = computed(() => doc.value?.components?.schemas?.Problem)
const built = computed(() => builtAt.value && !Number.isNaN(builtAt.value.getTime())
  ? builtAt.value.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })
  : null)
watch(title, value => { document.title = `${value} · Documentation` }, { immediate: true })

// ---- Search ----
const search = ref('')
/** Each group's models that match the search, with only their matching endpoints (all of them when the model's name matches). */
const shown = computed<DocGroup[]>(() => {
  const text = search.value.trim().toLowerCase()
  if (!text) return groups.value
  return groups.value.map(g => ({
    name: g.name,
    models: g.models.flatMap<DocModel>(m => {
      if (m.name.toLowerCase().includes(text)) return [m]
      const operations = m.operations.filter(o => `${o.method} ${o.path} ${o.summary}`.toLowerCase().includes(text))
      return operations.length ? [{ ...m, operations }] : []
    })
  })).filter(g => g.models.length)
})
const modelCount = computed(() => shown.value.reduce((n, g) => n + g.models.length, 0))

// ---- Where the reader is ----
const active = ref('')
const navItems = (group: DocGroup): PanelListItem[] => group.models.map(m => ({ value: m.anchor, label: m.name, trailing: String(m.operations.length) }))
const jumpItems = computed(() => shown.value.flatMap(g => g.models.map(m => ({ value: m.anchor, label: m.name, description: g.name }))))
const opened = ref(new Set<string>())

function setOpen(anchor: string, value: boolean) {
  const next = new Set(opened.value)
  if (value) next.add(anchor)
  else next.delete(anchor)
  opened.value = next
}

function go(anchor: string) {
  active.value = anchor
  history.replaceState(history.state, '', `#${anchor}`)
  document.getElementById(anchor)?.scrollIntoView({ block: 'start' })
}

/** Opens the endpoint the address links to, and shows it. */
async function followHash() {
  const anchor = decodeURIComponent(window.location.hash.slice(1))
  if (!anchor) return
  if (groups.value.some(g => g.models.some(m => m.operations.some(o => o.anchor === anchor)))) setOpen(anchor, true)
  await nextTick()
  document.getElementById(anchor)?.scrollIntoView({ block: 'start' })
}

/** The model being read: the last whose top has passed 30% of the window; the first before any has. */
function spy() {
  const line = window.innerHeight * 0.3
  const sections = [...document.querySelectorAll<HTMLElement>('.docs-model')]
  const passed = sections.filter(s => s.getBoundingClientRect().top <= line)
  active.value = (passed.at(-1) ?? sections[0])?.id ?? ''
}
let frame = 0
const onScroll = () => {
  cancelAnimationFrame(frame)
  frame = requestAnimationFrame(spy)
}
watch(shown, () => nextTick(spy))

onMounted(async () => {
  await load()
  await nextTick()
  spy()
  await followHash()
  window.addEventListener('scroll', onScroll, { passive: true })
  window.addEventListener('hashchange', followHash)
})
onBeforeUnmount(() => {
  cancelAnimationFrame(frame)
  window.removeEventListener('scroll', onScroll)
  window.removeEventListener('hashchange', followHash)
})
</script>

<template>
  <div class="docs-page" :data-t-density="density">
    <header class="docs-header">
      <div class="container-xl docs-header-inner">
        <div class="min-w-0 me-auto">
          <div class="page-pretitle">API documentation</div>
          <h1 class="docs-title">{{ title }}</h1>
          <div v-if="doc" class="d-flex flex-wrap align-items-center gap-2 mt-2">
            <TBadge v-if="server?.description" color="primary" icon="stack-2" :label="server.description" />
            <TBadge color="neutral" :label="doc.info.version" />
            <TBadge v-if="!published" color="warning" icon="eye-off" label="Not published" />
            <span v-if="built" class="small text-secondary">Updated {{ built }}</span>
          </div>
        </div>
        <div class="d-flex flex-wrap align-items-center gap-2">
          <template v-if="doc">
            <TButton :href="downloads.json" variant="outline" color="neutral" icon="download" label="JSON" aria-label="Download openapi.json" />
            <TButton :href="downloads.yaml" variant="outline" color="neutral" icon="download" label="YAML" aria-label="Download openapi.yaml" />
          </template>
          <TColorModeButton />
        </div>
      </div>
    </header>

    <div v-if="loading" class="container-xl py-4">
      <TCard><TSkeleton :lines="8" /></TCard>
    </div>

    <div v-else-if="missing || !doc" class="container-xl py-5">
      <TCard>
        <TEmpty icon="file-off" title="No API documentation is published here."
          description="Its address may have changed, or it isn't published. Ask whoever shared it for a new link." />
      </TCard>
    </div>

    <div v-else class="container-xl docs-layout">
      <aside class="docs-nav" aria-label="Models">
        <TInput v-model="search" icon="search" placeholder="Search endpoints" aria-label="Search endpoints" class="mb-3" />
        <p v-if="!shown.length" class="small text-secondary">Nothing matches.</p>
        <TPanelList v-for="group in shown" :key="group.name" :model-value="active" :heading="group.name" :items="navItems(group)" class="mb-3"
          @select="item => go(item.value)" />
      </aside>

      <main class="docs-main min-w-0">
        <div class="docs-jump vstack gap-2 mb-3">
          <TInput v-model="search" icon="search" placeholder="Search endpoints" aria-label="Search endpoints" />
          <TSelect :model-value="active || undefined" :items="jumpItems" placeholder="Go to a model" aria-label="Go to a model"
            @update:model-value="value => value && go(String(value))" />
        </div>

        <TCard class="mb-4" title="Using the API">
          <div class="vstack gap-3">
            <p v-if="doc.info.description" class="mb-0 text-secondary"><DocText :text="doc.info.description" /></p>
            <div>
              <div class="docs-label">Address</div>
              <div class="d-flex align-items-center gap-2 min-w-0">
                <code class="docs-address">{{ address }}</code>
                <TCopyButton :text="address" icon-only variant="ghost" size="sm" label="Copy the address" />
              </div>
            </div>
            <div v-if="scheme">
              <div class="docs-label">Authentication</div>
              <TCodeBlock :code="`Authorization: Bearer ${scheme.bearerFormat?.includes('gak_') ? 'gak_…' : '…'}`" language="text" :copy="false" class="mb-2" />
              <p class="small text-secondary mb-0">{{ scheme.description }}</p>
            </div>
          </div>
        </TCard>

        <p v-if="search && !modelCount" class="text-secondary">No endpoints match “{{ search }}”.</p>

        <template v-for="group in shown" :key="group.name">
          <h2 class="docs-group">{{ group.name }}</h2>
          <section v-for="model in group.models" :id="model.anchor" :key="model.anchor" class="docs-model" :aria-labelledby="`${model.anchor}-title`">
            <div class="d-flex flex-wrap align-items-baseline gap-2 mb-2">
              <h3 :id="`${model.anchor}-title`" class="docs-model-title mb-0">{{ model.name }}</h3>
              <span class="small text-secondary">{{ model.operations.length }} {{ model.operations.length === 1 ? 'endpoint' : 'endpoints' }}</span>
            </div>
            <p v-if="model.description" class="text-secondary"><DocText :text="model.description" /></p>
            <TCard v-if="model.schema" flush class="mb-3">
              <template #header>
                <h4 class="card-title">{{ model.name }}'s properties</h4>
              </template>
              <SchemaTable :doc="doc" :schema="model.schema" :label="`${model.name}'s properties`" />
            </TCard>
            <OperationCard v-for="operation in model.operations" :key="operation.anchor" :doc="doc" :operation="operation" :models="modelLinks"
              :open="opened.has(operation.anchor)" @update:open="value => setOpen(operation.anchor, value)" @link="setOpen(operation.anchor, true)" />
          </section>
        </template>

        <section v-if="problem && !search" id="errors" class="docs-model">
          <h2 class="docs-group">Errors</h2>
          <p class="text-secondary">When a request fails, the answer is problem details (RFC 9457), as JSON.</p>
          <TCard flush>
            <SchemaTable :doc="doc" :schema="problem" label="Problem details" />
          </TCard>
        </section>
      </main>
    </div>
  </div>
</template>

<style scoped>
.docs-page { min-height: 100vh; background: var(--tblr-body-bg); }
.docs-header { background: var(--tblr-bg-surface); border-bottom: var(--tblr-border-width) solid var(--tblr-border-color); }
.docs-header-inner { display: flex; flex-wrap: wrap; align-items: center; gap: var(--t-space-3, 0.75rem); padding-block: var(--t-space-4, 1rem); }
.docs-title { font-size: 1.5rem; font-weight: var(--tblr-font-weight-bold); margin: 0; overflow-wrap: anywhere; }
.docs-layout { display: grid; grid-template-columns: 15rem minmax(0, 1fr); gap: var(--t-space-6, 1.5rem); padding-block: var(--t-space-5, 1.25rem); }
.docs-nav { position: sticky; top: var(--t-space-4, 1rem); align-self: start; max-height: calc(100vh - 2rem); overflow-y: auto; }
.docs-jump { display: none; }
.docs-label { font-size: 0.75rem; font-weight: var(--tblr-font-weight-medium); color: var(--tblr-secondary-color); text-transform: uppercase; letter-spacing: 0.04em; margin-bottom: var(--t-space-1, 0.25rem); }
.docs-address { padding: 0; background: none; color: var(--tblr-body-color); font-size: 0.875rem; overflow-wrap: anywhere; min-width: 0; }
.docs-group { font-size: 1.25rem; font-weight: var(--tblr-font-weight-bold); margin: var(--t-space-6, 1.5rem) 0 var(--t-space-3, 0.75rem); }
.docs-model { scroll-margin-top: var(--t-space-4, 1rem); margin-bottom: var(--t-space-6, 1.5rem); }
.docs-model-title { font-size: 1.125rem; font-weight: var(--tblr-font-weight-bold); }
.docs-main :deep(.docs-operation) { scroll-margin-top: var(--t-space-4, 1rem); }

/* Below a laptop's width the models are a menu above, not a column beside. */
@media (max-width: 991.98px) {
  .docs-layout { grid-template-columns: minmax(0, 1fr); }
  .docs-nav { display: none; }
  .docs-jump { display: flex; }
}
</style>
