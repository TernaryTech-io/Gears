<script setup lang="ts">
// The Page Builder at work: the toolbar (the page, new page, undo and redo, zoom), the Components,
// Modules and Outline tabs on the left, the canvas in the middle and the inspector on the right.
// Save and Discard sit in the top bar; each save is a commit to Development. Keyboard: Ctrl+Z and
// Ctrl+Y (or Ctrl+Shift+Z) undo and redo, Ctrl+S saves, Ctrl+D duplicates, Delete deletes, Escape
// selects the container of the selection.
import { computed, onBeforeUnmount, onMounted, provide, ref, toRef } from 'vue'
import { onBeforeRouteLeave, useRoute, useRouter } from 'vue-router'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type ComponentCatalog, type PageDocument, type PageIssue, type Project } from '../../api'
import { builderKey, createBuilder } from './builder'
import { draggingKey, useDragging } from './dragging'
import BuilderCanvas from './BuilderCanvas.vue'
import BuilderInspector from './BuilderInspector.vue'
import ComponentsTab from './ComponentsTab.vue'
import OutlineTab from './OutlineTab.vue'

const props = defineProps<{ project: Project; catalog: ComponentCatalog }>()
const route = useRoute()
const router = useRouter()
const toast = useToast()

const canEdit = computed(() => ['Builder', 'Developer', 'Owner'].includes(props.project.role))
const builder = createBuilder(props.catalog, canEdit)
const dragging = useDragging(builder)
provide(builderKey, builder)
provide(draggingKey, dragging)

const pages = ref<PageDocument[]>([])
const issues = ref<PageIssue[]>([])
const viewNames = ref<string[]>([])
const loaded = ref(false)
const error = ref('')
const busy = ref(false)

// The page open: `original` is its saved name (null for a new one), `saved` its saved text.
const open = ref(false)
const original = ref<string | null>(null)
const saved = ref('')
const dirty = computed(() => open.value && JSON.stringify(builder.page.value) !== saved.value)
const pageIssues = computed(() => issues.value.filter(i => i.page === original.value))

const tab = ref('components')
const tabs = [
  { label: 'Components', value: 'components' },
  { label: 'Modules', value: 'modules' },
  { label: 'Outline', value: 'outline' }
]

async function load() {
  try {
    const [set, views] = await Promise.all([api.pages(props.project.id), api.views(props.project.id)])
    pages.value = set.pages
    issues.value = set.issues
    viewNames.value = views.views.map(v => v.name)
    error.value = ''
  } catch (e) {
    error.value = errorText(e, 'The pages could not be loaded.')
  } finally {
    loaded.value = true
  }
}

function confirmDiscard() {
  return !dirty.value || confirm('Discard the unsaved changes to this page?')
}

/** Opens a saved page by name (any case), or the first one. */
function openPage(name: string | null, ask = true) {
  if (ask && !confirmDiscard()) return false
  const page = (name && pages.value.find(p => p.name.toLowerCase() === name.toLowerCase())) || (name === null ? pages.value[0] : undefined)
  if (!page) {
    open.value = false
    original.value = null
    if (route.query.page) router.replace({ query: { ...route.query, page: undefined } })
    return true
  }
  builder.load(JSON.parse(JSON.stringify(page)))
  saved.value = JSON.stringify(builder.page.value)
  original.value = page.name
  open.value = true
  if (route.query.page !== page.name) router.replace({ query: { ...route.query, page: page.name, new: undefined } })
  return true
}

function nameTaken(name: string, except: string | null) {
  const lower = name.toLowerCase()
  return pages.value.some(p => p.name.toLowerCase() === lower && p.name !== except) || viewNames.value.some(v => v.toLowerCase() === lower)
}
function pageNameProblem(name: string): string | null {
  if (!/^[\p{L}\p{Nd}][\p{L}\p{Nd} _-]{0,79}$/u.test(name)) return 'Start with a letter or digit; then letters, digits, spaces, - or _ (at most 80).'
  if (nameTaken(name, original.value)) return `There's already a page or view named ${name}.`
  return null
}

function newPage() {
  if (!canEdit.value || !confirmDiscard()) return
  let name = 'New page'
  for (let n = 2; nameTaken(name, null); n++) name = `New page ${n}`
  builder.load({ name, props: { title: name }, components: [], frames: [], events: [] })
  saved.value = ''
  original.value = null
  open.value = true
  tab.value = 'components'
  router.replace({ query: { ...route.query, page: undefined, new: undefined } })
}

async function save() {
  if (!dirty.value || busy.value || !canEdit.value) return
  busy.value = true
  error.value = ''
  try {
    const page = builder.page.value
    const set = await api.savePage(props.project.id, page, original.value ?? undefined)
    pages.value = set.pages
    issues.value = set.issues
    original.value = page.name
    saved.value = JSON.stringify(page)
    toast.add({ title: `Saved ${page.name} to Development.`, color: 'success', icon: 'check' })
    router.replace({ query: { ...route.query, page: page.name } })
  } catch (e) {
    error.value = errorText(e, 'The page could not be saved.')
  } finally {
    busy.value = false
  }
}

function discard() {
  if (!dirty.value || !confirm('Discard the unsaved changes to this page?')) return
  if (original.value) openPage(original.value, false)
  else openPage(null, false)
}

async function deletePage() {
  if (!original.value) {
    if (confirm('Discard this new page?')) openPage(null, false)
    return
  }
  if (!confirm(`Delete the page ${original.value}? It leaves the Application's menu too. This can't be undone here.`)) return
  busy.value = true
  try {
    const set = await api.deletePage(props.project.id, original.value)
    pages.value = set.pages
    issues.value = set.issues
    toast.add({ title: `Deleted ${original.value}.`, color: 'success', icon: 'check' })
    openPage(null, false)
  } catch (e) {
    error.value = errorText(e, 'The page could not be deleted.')
  } finally {
    busy.value = false
  }
}

function renamePage(name: string) {
  builder.change(p => { p.name = name })
}

const pageItems = computed(() => {
  const items = pages.value.map(p => ({ label: p.name, value: p.name }))
  return open.value && !original.value ? [{ label: `${builder.page.value.name} (new)`, value: '' }, ...items] : items
})
const zoomItems = [0.5, 0.75, 1, 1.25].map(z => ({ label: `${z * 100}%`, value: z }))

// ---- Keyboard ----
function key(event: KeyboardEvent) {
  if (!open.value) return
  const typing = (event.target as HTMLElement | null)?.closest('input, textarea, select, [contenteditable="true"]')
  const mod = event.ctrlKey || event.metaKey
  const lower = event.key.toLowerCase()
  if (mod && lower === 's') {
    event.preventDefault()
    save()
  } else if (typing) {
    return
  } else if (mod && lower === 'z') {
    event.preventDefault()
    if (event.shiftKey) builder.redo()
    else builder.undo()
  } else if (mod && lower === 'y') {
    event.preventDefault()
    builder.redo()
  } else if (mod && lower === 'd' && builder.selected.value) {
    event.preventDefault()
    builder.duplicate(builder.selected.value)
  } else if ((event.key === 'Delete' || event.key === 'Backspace') && builder.selected.value) {
    event.preventDefault()
    builder.remove(builder.selected.value)
  } else if (event.key === 'Escape' && builder.selected.value) {
    builder.select(builder.locate(builder.selected.value)?.owner?.id ?? null)
  }
}
const unload = (event: BeforeUnloadEvent) => { if (dirty.value) event.preventDefault() }

onMounted(async () => {
  window.addEventListener('keydown', key)
  window.addEventListener('beforeunload', unload)
  await load()
  // ?new=page starts a new page (the Navigation Builder's New page); ?page= opens one.
  if (route.query.new === 'page' && canEdit.value) newPage()
  else openPage(typeof route.query.page === 'string' ? route.query.page : null, false)
})
onBeforeUnmount(() => {
  window.removeEventListener('keydown', key)
  window.removeEventListener('beforeunload', unload)
  dragging.cancel()
})
onBeforeRouteLeave(to => to.path === route.path || confirmDiscard())

const zoom = toRef(builder.zoom)
</script>

<template>
  <Teleport defer to="#project-actions">
    <template v-if="canEdit && open">
      <span class="small text-secondary text-nowrap">{{ dirty ? 'Unsaved changes' : 'Saved' }}</span>
      <TButton color="neutral" icon="arrow-back-up" label="Discard" :disabled="!dirty || busy" @click="discard" />
      <TButton icon="device-floppy" label="Save" :loading="busy" :disabled="!dirty" @click="save" />
    </template>
  </Teleport>

  <div class="page-builder">
    <div class="builder-toolbar">
      <TIcon name="layout-dashboard" class="text-secondary" />
      <TSelect :model-value="original ?? ''" :items="pageItems" size="sm" placeholder="No pages yet" class="page-picker" aria-label="Page"
        :disabled="!pageItems.length" @update:model-value="v => v && v !== original && openPage(String(v))" />
      <TButton v-if="canEdit" size="sm" color="neutral" variant="outline" icon="plus" label="New page" @click="newPage" />
      <TBadge v-if="!canEdit" color="neutral" label="Read only" />
      <div class="ms-auto d-flex align-items-center gap-1">
        <template v-if="open && canEdit">
          <TTooltip text="Undo (Ctrl+Z)">
            <TButton size="sm" color="neutral" variant="ghost" icon="arrow-back-up" square aria-label="Undo" :disabled="!builder.undoStack.value.length" @click="builder.undo()" />
          </TTooltip>
          <TTooltip text="Redo (Ctrl+Y)">
            <TButton size="sm" color="neutral" variant="ghost" icon="arrow-forward-up" square aria-label="Redo" :disabled="!builder.redoStack.value.length" @click="builder.redo()" />
          </TTooltip>
        </template>
        <TSelect v-if="open" v-model="zoom" :items="zoomItems" size="sm" style="width: 6rem" aria-label="Zoom" />
      </div>
    </div>

    <TAlert v-if="error" color="error" :title="error" dismissible class="mb-0 rounded-0" @close="error = ''" />
    <TAlert v-if="pageIssues.length" color="warning" :title="`${original} has ${pageIssues.length === 1 ? 'a problem' : `${pageIssues.length} problems`}`"
      :description="pageIssues.map(i => (i.path ? `${i.path}: ` : '') + i.message).join(' ')" class="mb-0 rounded-0" />

    <div class="builder-panels">
      <aside class="builder-left">
        <TTabs v-model="tab" :items="tabs" variant="tabs" size="sm" class="builder-tabs" />
        <div class="builder-left-body">
          <ComponentsTab v-if="tab === 'components'" />
          <div v-else-if="tab === 'modules'" class="p-3">
            <TEmpty icon="packages" title="No modules yet"
              description="Modules are reusable collections of components, built in the Module Builder. It comes after the Page Builder; they'll be listed here to place on pages." />
          </div>
          <OutlineTab v-else-if="open" />
        </div>
      </aside>

      <main class="builder-center">
        <BuilderCanvas v-if="open" />
        <div v-else-if="loaded" class="builder-empty">
          <TEmpty icon="layout-dashboard" title="No pages yet"
            description="Pages are laid out from components on a 12-column grid, with side, modal and split panels. Each one joins the Application's menu.">
            <TButton v-if="canEdit" icon="plus" label="New page" @click="newPage" />
          </TEmpty>
        </div>
      </main>

      <aside class="builder-right">
        <BuilderInspector v-if="open" :page-name-problem="pageNameProblem" @rename-page="renamePage" @delete-page="deletePage" />
      </aside>
    </div>

    <!-- What's being dragged, beside the pointer. -->
    <div v-if="builder.drag.active && builder.drag.mode !== 'resize'" class="drag-chip"
      :style="{ left: `${builder.drag.pointerX + 14}px`, top: `${builder.drag.pointerY + 10}px` }">
      <TIcon :name="builder.types.get(builder.drag.type)?.icon ?? 'box'" />
      {{ builder.drag.mode === 'new' ? builder.types.get(builder.drag.type)?.label : builder.locate(builder.drag.id)?.component.name }}
      <span v-if="!builder.drag.target && builder.types.get(builder.drag.type)?.placement !== 'Frame'" class="text-secondary">· drop on a grid or panel</span>
    </div>
  </div>
</template>

<style scoped>
.page-builder { display: flex; flex-direction: column; height: 100%; min-height: 0; }
.builder-toolbar { display: flex; align-items: center; gap: 0.5rem; padding: 0.5rem 0.75rem; border-bottom: 1px solid var(--tblr-border-color); background: var(--tblr-bg-surface); }
.page-picker { width: 16rem; }
.builder-panels { flex: 1; min-height: 0; display: grid; grid-template-columns: 17rem minmax(0, 1fr) 20rem; }
.builder-left, .builder-right { min-height: 0; display: flex; flex-direction: column; background: var(--tblr-bg-surface); }
.builder-left { border-right: 1px solid var(--tblr-border-color); }
.builder-right { border-left: 1px solid var(--tblr-border-color); }
.builder-tabs { padding: 0.5rem 0.75rem 0; border-bottom: 1px solid var(--tblr-border-color); }
.builder-tabs :deep(.nav) { border-bottom: 0; flex-wrap: nowrap; }
.builder-tabs :deep(.nav-link) { padding-inline: 0.5rem; white-space: nowrap; }
.builder-left-body { flex: 1; min-height: 0; overflow-y: auto; }
.builder-center { min-width: 0; min-height: 0; }
.builder-empty { height: 100%; display: grid; place-items: center; padding: 2rem; background: var(--tblr-bg-surface-secondary); }
.drag-chip {
  position: fixed; z-index: 2000; pointer-events: none; display: inline-flex; align-items: center; gap: 0.35rem;
  padding: 0.2rem 0.5rem; border-radius: var(--tblr-border-radius); font-size: 0.8125rem; white-space: nowrap;
  background: var(--tblr-bg-surface); border: 1px solid var(--tblr-primary); box-shadow: var(--tblr-shadow-dropdown);
}
@media (max-width: 1100px) {
  .builder-panels { grid-template-columns: 14rem minmax(0, 1fr) 17rem; }
}
:global(body.t-page-dragging), :global(body.t-page-dragging *) { cursor: grabbing !important; user-select: none !important; }
</style>
