<script setup lang="ts">
// A page built in the Page Builder, in the app: its canvas at its max width, its split panels
// beside it (below it on a phone; with "Resize handle" on, their edge can be dragged), and its side
// and modal panels, shown when something shows them. The page's load event runs when it opens.
import { computed, onBeforeUnmount, onMounted, provide, reactive, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useColorMode } from '@ternarytech-io/gears-ui'
import { session } from '../../../session'
import type { ComponentCatalog, EnvironmentSlug, ModuleDocument, PageComponent, PageDocument, RuntimeModel } from '../../../api'
import { cssSize } from '../../pages/builder'
import { createPageRuntime, pageRuntimeKey } from './pageRuntime'
import { dataScopeKey, visibleItems } from '../../pages/pageData'
import PageStack from './PageStack.vue'
import PagePanel from './PagePanel.vue'

// `projectId`, `environment` and `resultLimit`: where its tables read their rows.
const props = defineProps<{
  page: PageDocument; catalog: ComponentCatalog; projectId: string; environment: EnvironmentSlug; resultLimit: number
  /** The environment's models, and why its rows can't be changed here (Editable tables). */
  models?: RuntimeModel[]; readOnly?: string | null
  /** The environment's modules (Module components). */
  modules?: ModuleDocument[]
  /** Whether Run script handlers run, and how long one may (the project's Settings). */
  scripts?: boolean; scriptSeconds?: number
  /** The signed-in user's User Groups in the environment, by name (`{{ user.groups }}`). */
  groups?: string[]
  /** For the app's footer: the shown page's record ({{ page.record }}). */
  pageRecord?: Record<string, unknown> | null
  /** It's the app's footer: its record() calls are read as the footer's. */
  footer?: boolean
}>()
/** `heading`: the page's Title, worked out (it can read the page's values), for the app's header; null for none. */
const emit = defineEmits<{ heading: [title: string | null]; record: [record: Record<string, unknown> | null] }>()
const route = useRoute()
const router = useRouter()
const colorMode = useColorMode()
const runtime = createPageRuntime(props.page, props.catalog, {
  // For expressions' user and app.
  user: () => (session.user ? { name: session.user.name, email: session.user.email, groups: props.groups ?? [] } : null),
  theme: () => colorMode.resolved.value,
  href: to => router.resolve({ name: 'app', params: { id: props.projectId, environment: props.environment, page: to.page }, query: to.values ?? {} }).href,
  projectId: props.projectId, environment: props.environment, resultLimit: props.resultLimit, models: props.models, readOnly: props.readOnly ?? null,
  modules: props.modules ?? [], scripts: props.scripts !== false, scriptSeconds: props.scriptSeconds ?? 5,
  pageRecord: () => props.pageRecord ?? null,
  footer: props.footer,
  // The address's values, and Go to: a page of the app (its values in the address), or a URL; here or in a new tab.
  query: () => Object.fromEntries(Object.entries(route.query).map(([k, v]) => [k, String(Array.isArray(v) ? v[0] ?? '' : v ?? '')])),
  navigate: to => {
    const href = to.page
      ? router.resolve({ name: 'app', params: { id: props.projectId, environment: props.environment, page: to.page }, query: to.values ?? {} }).href
      : to.url!
    if (to.newTab) window.open(href, '_blank', 'noopener')
    // A page of the app, or a path the Studio knows (an HTML component's link), opens in the app.
    else if (to.page || (href.startsWith('/') && !href.startsWith('//') && router.resolve(href).name != null)) void router.push(href)
    else window.location.assign(href)
  }
})
provide(pageRuntimeKey, runtime)
// The saved page's data items: the server reads each by the page's name and the item's.
provide(dataScopeKey, {
  visible: computed(() => visibleItems(props.page)), pageItems: computed(() => props.page.data ?? []), page: computed(() => props.page.name),
  version: id => runtime.versions[id] ?? 0, reading: runtime.reading, transform: (item, result) => runtime.transform(item, result)
})

// The page and its split panels: components one under another (Columns put them side by side).
const column = { flexDirection: 'column' }
const maxWidth = computed(() => cssSize(runtime.definition(null, 'maxWidth'), runtime.prop(null, 'maxWidth')) ?? '100%')
const flush = computed(() => runtime.prop(null, 'padding') === 'none')
const frames = computed(() => props.page.frames ?? [])
const panels = computed(() => frames.value.filter(f => f.type === 'sidePanel' || f.type === 'modalPanel'))
const split = (side: 'left' | 'right') => frames.value.find(f => f.type === 'splitPanel' && (runtime.prop(f, 'position') === 'left' ? 'left' : 'right') === side && !runtime.hidden(f)) ?? null

// Split panels' widths after dragging their edge, in pixels, by id.
const dragged = reactive<Record<string, number>>({})
const widthOf = (frame: PageComponent) => dragged[frame.id] != null ? `${dragged[frame.id]}px` : cssSize(runtime.definition(frame, 'width'), runtime.prop(frame, 'width')) ?? '50%'
function resize(event: PointerEvent, frame: PageComponent, side: 'left' | 'right') {
  const panel = (event.currentTarget as HTMLElement).parentElement!
  const start = panel.getBoundingClientRect().width
  const from = event.clientX
  const row = panel.parentElement!.getBoundingClientRect().width
  const move = (e: PointerEvent) => {
    const delta = side === 'left' ? e.clientX - from : from - e.clientX
    dragged[frame.id] = Math.round(Math.max(160, Math.min(row * 0.75, start + delta)))
  }
  const up = () => {
    window.removeEventListener('pointermove', move)
    window.removeEventListener('pointerup', up)
    document.body.style.cursor = ''
  }
  window.addEventListener('pointermove', move)
  window.addEventListener('pointerup', up)
  document.body.style.cursor = 'col-resize'
  event.preventDefault()
}

// The page's record, for the app's footer.
watch(() => JSON.stringify(runtime.pageRecord()), () => emit('record', runtime.pageRecord()), { immediate: true })
watch(() => runtime.prop(null, 'title'), title => emit('heading', typeof title === 'string' && title.trim() ? title.trim() : null), { immediate: true })

onMounted(() => runtime.fire(null, 'load'))
onBeforeUnmount(() => runtime.dispose())
</script>

<template>
  <div :class="['rt-page', { flush }]">
    <div class="rt-row">
      <template v-for="side in (['left', 'right'] as const)" :key="side">
        <aside v-if="split(side)" :class="['rt-split card mb-0', side]" :style="{ width: widthOf(split(side)!) }">
          <div :class="['rt-split-body', { 'p-0': runtime.prop(split(side), 'padding') === 'none', expands: runtime.prop(split(side), 'expandToFit') === true }]">
            <PageStack :list="split(side)!.slots?.body ?? []" :stack-style="column" :row="false" />
          </div>
          <div v-if="runtime.prop(split(side), 'resizable') === true" class="rt-split-handle" role="separator" aria-orientation="vertical"
            :aria-label="`Resize ${split(side)!.name}`" @pointerdown="e => resize(e, split(side)!, side)" />
        </aside>
      </template>
      <main class="rt-main" :style="{ maxWidth }">
        <PageStack :list="page.components ?? []" :stack-style="column" :row="false" />
      </main>
    </div>
    <PagePanel v-for="panel in panels" :key="panel.id" :panel="panel" />
    <!-- Confirm: the handlers after it wait for the answer. -->
    <TModal :open="!!runtime.confirming.current" :title="runtime.confirming.current?.title" size="sm"
      @update:open="(open: boolean) => { if (!open) runtime.confirming.current?.answer(false) }">
      <p class="mb-0" style="white-space: pre-line">{{ runtime.confirming.current?.message }}</p>
      <template #footer>
        <TButton variant="outline" color="neutral" :label="runtime.confirming.current?.cancelLabel" @click="runtime.confirming.current?.answer(false)" />
        <TButton :label="runtime.confirming.current?.okLabel" @click="runtime.confirming.current?.answer(true)" />
      </template>
    </TModal>
  </div>
</template>

<style scoped>
.rt-page.flush { margin: calc(-1 * var(--tblr-page-padding-y)) calc(-0.5 * var(--tblr-gutter-x, 1.5rem)); } /* size-ok: Tabler's gutter, where no container sets it */
.rt-row { display: flex; align-items: flex-start; gap: var(--t-gap); }
/* The split panels keep their width (at most 75% of the row); the canvas takes the rest. */
/* The page's width decides its Columns' (a container query: the canvas shows a device's width the same way). */
/* Its width is the row's (up to its max width): a query container takes no width from its content. */
.rt-main { order: 1; flex: 1 1 0; width: 100%; min-width: 12rem; margin-inline: auto; container: page / inline-size; }
.rt-split { position: relative; flex: 0 0 auto; min-width: 10rem; max-width: 75%; align-self: stretch; }
.rt-split.left { order: 0; }
.rt-split.right { order: 2; }
.rt-split-body { padding: var(--tblr-card-spacer-y) var(--tblr-card-spacer-x); height: 100%; overflow: auto; }
.rt-split-body.expands { overflow: visible; height: auto; }
.rt-split-handle { position: absolute; top: 0; bottom: 0; width: 8px; cursor: col-resize; touch-action: none; }
.rt-split.left .rt-split-handle { right: -4px; }
.rt-split.right .rt-split-handle { left: -4px; }
.rt-split-handle:hover, .rt-split-handle:active { background: color-mix(in srgb, var(--tblr-primary) 35%, transparent); }
@media (max-width: 767.98px) {
  .rt-row { flex-direction: column; align-items: stretch; }
  .rt-split { width: auto !important; order: 2; }
  .rt-split-handle { display: none; }
}
</style>
