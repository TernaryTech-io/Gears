<script setup lang="ts">
// The view builder (D11c): the project's pages and views in the side panel (views grouped by
// model), the selected one's editor in the work area, and a live preview against the Development
// app. Saving commits the view to Development without a build; the app runtime reads views at
// each environment's commit, so they're promoted with the model.
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useToast, type DropdownItem, type PanelListItem } from '@ternarytech-io/gears-ui'
import {
  api, errorText, type DetailView, type FormView, type PageView, type Project, type QueryField, type Runtime,
  type TableView, type ViewDefinition, type ViewIssue
} from '../api'
import { humanize, runtimeContext } from '../runtime'
import { kindIcon, pageIcon } from '../viewIcons'
import RuntimePage from './runtime/RuntimePage.vue'
import PageEditor from './views/PageEditor.vue'
import SectionsEditor from './views/SectionsEditor.vue'
import TableEditor from './views/TableEditor.vue'

const props = defineProps<{ project: Project }>()
const route = useRoute()
const router = useRouter()
const toast = useToast()

const views = ref<ViewDefinition[]>([])
const issues = ref<ViewIssue[]>([])
const runtime = ref<Runtime | null>(null)
const queryFields = ref<Record<string, QueryField[]>>({})
const search = ref('')
const error = ref('')
const saving = ref(false)
const canEdit = computed(() => ['Builder', 'Developer', 'Owner'].includes(props.project.role))

// The selection is in the address (?view=…); a new, unsaved view is `draft` with no original.
const draft = ref<ViewDefinition | null>(null)
const original = ref<string | null>(null)
const saved = ref('')
const dirty = computed(() => !!draft.value && JSON.stringify(draft.value) !== saved.value)

const models = computed(() => runtime.value?.models ?? [])
const model = computed(() => {
  const view = draft.value
  return view && view.kind !== 'page' ? models.value.find(m => m.name === view.model) : undefined
})
const draftIssues = computed(() => issues.value.filter(i => i.view === original.value))

async function load() {
  try {
    const [set, rt, schema] = await Promise.all([
      api.views(props.project.id),
      api.runtime(props.project.id, 'development'),
      api.querySchema(props.project.id, 'development').catch(() => null)
    ])
    views.value = set.views
    issues.value = set.issues
    runtime.value = rt
    queryFields.value = Object.fromEntries((schema?.sources ?? []).map(s => [s.name, s.fields]))
    error.value = ''
  } catch (e) {
    error.value = errorText(e, 'The views could not be loaded.')
  }
}
onMounted(async () => {
  await load()
  // ?new=page starts a new page (the Navigation Builder's New page); ?view= opens one.
  if (route.query.new === 'page') {
    create('page')
    router.replace({ query: { ...route.query, new: undefined } })
  } else open(typeof route.query.view === 'string' ? route.query.view : null)
})

function open(name: string | null) {
  if (dirty.value && !confirm('Discard the unsaved changes?')) return
  const view = name ? views.value.find(v => v.name === name) : undefined
  draft.value = view ? JSON.parse(JSON.stringify(view)) : null
  original.value = view?.name ?? null
  saved.value = view ? JSON.stringify(view) : ''
  if (route.query.view !== (view?.name ?? undefined)) router.replace({ query: { ...route.query, view: view?.name } })
}

// Side panel: pages, then each model's views; models without views offer their defaults.
const term = computed(() => search.value.trim().toLowerCase())
const matches = (v: ViewDefinition) => !term.value || v.name.toLowerCase().includes(term.value)
const issueCount = (name: string) => issues.value.filter(i => i.view === name).length
const pages = computed(() => views.value.filter((v): v is PageView => v.kind === 'page' && matches(v)).sort((a, b) => a.order - b.order || a.name.localeCompare(b.name)))
const pageItems = computed<PanelListItem[]>(() => pages.value.map(p => ({
  value: p.name, label: p.title || p.name, icon: pageIcon(p.icon), invalid: issueCount(p.name) > 0,
  title: issueCount(p.name) ? 'Has problems: open it to see them' : undefined
})))
const groups = computed(() => models.value.map(m => ({
  model: m.name,
  items: views.value.filter(v => v.kind !== 'page' && v.model === m.name && matches(v)).map<PanelListItem>(v => ({
    value: v.name, label: v.name, icon: kindIcon[v.kind], invalid: issueCount(v.name) > 0,
    title: issueCount(v.name) ? 'Has problems: open it to see them' : undefined
  })),
  empty: !views.value.some(v => v.kind !== 'page' && v.model === m.name)
})).filter(g => g.items.length || (g.empty && !term.value)))

// New views start from the first model's fields; the Builder picks the model.
function uniqueName(base: string) {
  let name = base
  for (let n = 2; views.value.some(v => v.name.toLowerCase() === name.toLowerCase()); n++) name = `${base} ${n}`
  return name
}
function create(kind: ViewDefinition['kind'], modelName?: string) {
  if (dirty.value && !confirm('Discard the unsaved changes?')) return
  const target = models.value.find(m => m.name === modelName) ?? models.value[0]
  const fields = target ? [...target.properties.map(p => p.name), ...target.relations.filter(r => r.foreignKey).map(r => r.name)] : []
  const base = target?.name ?? 'New'
  let view: ViewDefinition
  switch (kind) {
    case 'table':
      view = { kind, name: uniqueName(`${base} table`), model: base, columns: fields.slice(0, 5).map(field => ({ field, label: null })), sort: [], filter: null, pageSize: 25,
        form: views.value.find(v => v.kind === 'form' && v.model === base)?.name ?? null, detail: views.value.find(v => v.kind === 'detail' && v.model === base)?.name ?? null,
        allowCreate: true, allowEdit: true, allowDelete: true }
      break
    case 'form':
      view = { kind, name: uniqueName(`${base} form`), model: base, sections: [{ title: null, columns: fields.length > 4 ? 2 : 1, fields: fields.map(field => ({ field, label: null, readOnly: false })) }] }
      break
    case 'detail':
      view = { kind, name: uniqueName(`${base} detail`), model: base, sections: [{ title: null, columns: 2, fields: fields.map(field => ({ field, label: null })) }], related: [],
        form: views.value.find(v => v.kind === 'form' && v.model === base)?.name ?? null }
      break
    default:
      view = { kind: 'page', name: uniqueName('New page'), icon: 'i-lucide-file-text', order: pages.value.length, items: [] }
  }
  draft.value = view
  original.value = null
  saved.value = ''
  router.replace({ query: { ...route.query, view: undefined } })
}
const newItems: DropdownItem[][] = [
  [{ label: 'Page', icon: kindIcon.page, onSelect: () => create('page') }],
  [
    { label: 'Table', icon: kindIcon.table, onSelect: () => create('table') },
    { label: 'Form', icon: kindIcon.form, onSelect: () => create('form') },
    { label: 'Detail view', icon: kindIcon.detail, onSelect: () => create('detail') }
  ]
]

// Changing a view's model starts its fields over.
function setModel(name: string) {
  if (!draft.value || draft.value.kind === 'page') return
  const fresh = JSON.parse(JSON.stringify(draft.value))
  const kept = { name: fresh.name, title: fresh.title }
  draft.value = null
  const before = original.value
  create(fresh.kind, name)
  Object.assign(draft.value!, kept)
  original.value = before
}

async function save() {
  if (!draft.value) return
  saving.value = true
  error.value = ''
  try {
    const set = await api.saveView(props.project.id, draft.value, original.value)
    views.value = set.views
    issues.value = set.issues
    toast.add({ title: `Saved ${draft.value.name} to Development.`, color: 'success', icon: 'check' })
    original.value = draft.value.name
    saved.value = JSON.stringify(draft.value)
    router.replace({ query: { ...route.query, view: draft.value.name } })
  } catch (e) {
    error.value = errorText(e, 'The view could not be saved.')
  } finally {
    saving.value = false
  }
}

async function remove() {
  if (!original.value || !confirm(`Delete ${original.value}?`)) return
  try {
    const set = await api.deleteView(props.project.id, original.value)
    views.value = set.views
    issues.value = set.issues
    saved.value = ''
    draft.value = null
    original.value = null
    router.replace({ query: { ...route.query, view: undefined } })
  } catch (e) {
    error.value = errorText(e, 'The view could not be deleted.')
  }
}

async function addDefaults(name: string) {
  try {
    const set = await api.addDefaultViews(props.project.id, name)
    views.value = set.views
    issues.value = set.issues
    toast.add({ title: `Added ${name}'s table, form, detail view and page.`, color: 'success', icon: 'check' })
  } catch (e) {
    error.value = errorText(e, 'The views could not be added.')
  }
}

// The preview renders the draft with the Development app, as if it were saved.
const preview = computed(() => {
  if (!runtime.value || !draft.value) return null
  const rest = runtime.value.views.filter(v => v.name !== original.value && v.name !== draft.value!.name)
  const context = runtimeContext(props.project.id, { ...runtime.value, views: [...rest, draft.value] })
  const page: PageView = draft.value.kind === 'page' ? draft.value : { kind: 'page', name: draft.value.name, order: 0, items: [{ view: draft.value.name }] }
  return { context, page, needsMaster: draft.value.kind === 'detail' }
})
const previewKey = ref(0)
watch(saved, () => previewKey.value++)
const appRunning = computed(() => runtime.value?.app.status === 'Running')

const detailForms = computed(() => [{ label: 'None', value: null as string | null },
  ...views.value.filter(v => v.kind === 'form' && v.model === model.value?.name).map(v => ({ label: v.name, value: v.name as string | null }))])
const relatedRelations = computed(() => model.value?.relations.filter(r => r.kind === 'HasMany' && r.inverseKey) ?? [])
function relatedTables(relation: string) {
  const target = model.value?.relations.find(r => r.name === relation)?.target
  return views.value.filter(v => v.kind === 'table' && v.model === target).map(v => v.name)
}
</script>

<template>
  <TSectionLayout title="Page Builder">
    <template #panel-actions>
      <TDropdown v-if="canEdit" :items="newItems">
        <TButton icon="plus" size="sm" color="neutral" variant="ghost" aria-label="New page or view" />
      </TDropdown>
    </template>
    <template #panel-header>
      <div class="p-3 border-bottom">
        <TInput v-model="search" icon="search" size="sm" placeholder="Search views…" aria-label="Search views" />
      </div>
    </template>
    <template #panel>
      <TPanelList :model-value="original ?? undefined" heading="Pages" :items="pageItems" :empty="term ? 'No pages match.' : 'No pages yet.'"
        @update:model-value="name => name && open(name)" />
      <template v-for="group in groups" :key="group.model">
        <div v-if="group.empty" class="t-panel-list">
          <div class="t-panel-list-heading">{{ humanize(group.model) }}</div>
          <div class="px-2 pb-2">
            <TButton v-if="canEdit" size="sm" color="neutral" variant="outline" icon="wand" label="Add default views" @click="addDefaults(group.model)" />
            <p v-else class="t-panel-list-empty mb-0">No views.</p>
          </div>
        </div>
        <TPanelList v-else :model-value="original ?? undefined" :heading="humanize(group.model)" :items="group.items"
          @update:model-value="name => name && open(name)" />
      </template>
    </template>

    <div class="view-work">
      <TAlert v-if="error" color="error" :title="error" class="mb-0" />

      <TCard v-if="!draft" class="mb-0">
        <TEmpty icon="layout-dashboard" title="Pages and views">
          <template #description>
            Views show one model: a <strong>table</strong> of records, a <strong>form</strong> to create and edit them, or a <strong>detail</strong> view with
            related lists. <strong>Pages</strong> stack views, and a view can follow the row selected in a table above it. Pages make up the app's menu.
            <template v-if="!models.length"><br><br>Save a model first: each new model gets a table, a form, a detail view and a page.</template>
          </template>
          <template v-if="models.length && canEdit">
            <TButton icon="file-plus" label="New page" @click="create('page')" />
            <TButton color="neutral" icon="table" label="New table" @click="create('table')" />
          </template>
        </TEmpty>
      </TCard>

      <template v-else>
        <TCard class="mb-0">
          <template #header>
            <div class="d-flex flex-wrap align-items-center gap-2 w-100">
              <TIcon :name="kindIcon[draft.kind]" class="text-secondary" />
              <h3 class="card-title text-truncate flex-fill mb-0" style="min-width: 0">{{ original ?? 'New ' + (draft.kind === 'detail' ? 'detail view' : draft.kind) }}</h3>
              <TBadge v-if="dirty" color="warning" label="Unsaved" />
              <TButton v-if="draft.kind === 'page' && original" size="sm" color="neutral" variant="ghost" icon="external-link" label="Open in app"
                :to="{ name: 'app', params: { id: project.id, environment: 'development', page: original } }" />
              <template v-if="canEdit">
                <TButton v-if="original" size="sm" color="error" variant="ghost" icon="trash" label="Delete" @click="remove" />
                <TButton size="sm" icon="device-floppy" label="Save" :loading="saving" :disabled="!dirty" @click="save" />
              </template>
            </div>
          </template>
          <div class="row g-3">
            <div class="col-sm-4">
              <TFormField label="Name" hint="Unique; the file's name">
                <TInput v-model="draft.name" :disabled="!canEdit" />
              </TFormField>
            </div>
            <div class="col-sm-4">
              <TFormField :label="draft.kind === 'page' ? 'Title in the menu' : 'Heading'">
                <TInput :model-value="draft.title ?? ''" :placeholder="draft.kind === 'page' ? draft.name : 'None'" :disabled="!canEdit"
                  @update:model-value="v => draft!.title = v ? String(v) : null" />
              </TFormField>
            </div>
            <div v-if="draft.kind !== 'page'" class="col-sm-4">
              <TFormField label="Model">
                <TSelect :model-value="draft.model" :items="models.map(m => m.name)" :disabled="!canEdit" @update:model-value="v => setModel(String(v))" />
              </TFormField>
            </div>
          </div>
          <div v-if="draftIssues.length" class="d-flex flex-column gap-2 mt-3">
            <TAlert v-for="issue in draftIssues" :key="issue.path + issue.message" color="warning" :title="issue.message" :description="issue.path || undefined" class="mb-0" />
          </div>
        </TCard>

        <fieldset :disabled="!canEdit" class="d-contents">
          <TableEditor v-if="draft.kind === 'table' && model" :view="draft as TableView" :model="model" :views="views" :query-fields="queryFields[model.name] ?? []" />
          <SectionsEditor v-else-if="draft.kind === 'form' && model" :sections="(draft as FormView).sections" :model="model" form />
          <template v-else-if="draft.kind === 'detail' && model">
            <SectionsEditor :sections="(draft as DetailView).sections" :model="model" />
            <TCard title="Related lists and actions" :subtitle="`Tables of related records under the fields. A relation needs a has-one back to ${model.name}.`" class="mb-0">
              <template #actions>
                <TButton size="sm" color="neutral" variant="ghost" icon="plus" label="List" :disabled="!relatedRelations.length"
                  @click="(draft as DetailView).related.push({ relation: relatedRelations[0]!.name, view: '' })" />
              </template>
              <div class="d-flex flex-column gap-2">
                <div class="d-flex align-items-center gap-3">
                  <span class="text-secondary" style="width: 7rem">Edit with</span>
                  <TSelect :model-value="(draft as DetailView).form" :items="detailForms" size="sm" style="width: 16rem" aria-label="Form"
                    @update:model-value="v => (draft as DetailView).form = v ?? null" />
                </div>
                <div v-for="(list, i) in (draft as DetailView).related" :key="i" class="d-flex flex-wrap align-items-center gap-2">
                  <TSelect v-model="list.relation" :items="relatedRelations.map(r => r.name)" size="sm" style="width: 12rem" aria-label="Relation" />
                  <span class="text-secondary">shown as</span>
                  <TSelect v-model="list.view" :items="relatedTables(list.relation)" placeholder="Choose a table…" size="sm" style="width: 14rem" aria-label="Table" />
                  <TButton size="sm" color="neutral" variant="ghost" icon="x" aria-label="Remove list" @click="(draft as DetailView).related.splice(i, 1)" />
                </div>
              </div>
            </TCard>
          </template>
          <PageEditor v-else-if="draft.kind === 'page'" :page="draft as PageView" :views="views" :models="models" />
          <TAlert v-else color="warning" :title="`There's no model ${'model' in draft ? draft.model : ''} in the saved model.`" class="mb-0" />
        </fieldset>

        <TCard class="mb-0">
          <template #header>
            <div class="min-w-0">
              <h3 class="card-title">Preview</h3>
              <p class="card-subtitle mb-0">With Development's data, as it looks now{{ dirty ? ', unsaved changes included' : '' }}. Changes made here are real.</p>
            </div>
          </template>
          <template #actions>
            <TButton size="sm" color="neutral" variant="ghost" icon="refresh" label="Reload" @click="previewKey++" />
          </template>
          <div class="preview">
            <p v-if="!appRunning" class="text-secondary mb-0">
              The Development app isn't running. Start it on the
              <RouterLink :to="`/projects/${project.id}/environments`">Overview</RouterLink> page (Environment) to preview with data.
            </p>
            <p v-else-if="preview?.needsMaster" class="text-secondary mb-0">Detail views show a selected record: preview them on a page, under the table they follow.</p>
            <RuntimePage v-else-if="preview" :key="previewKey" :context="preview.context" :page="preview.page" />
          </div>
        </TCard>
      </template>
    </div>
  </TSectionLayout>
</template>

<style scoped>
.view-work { display: flex; flex: 1 1 auto; flex-direction: column; gap: 1rem; min-height: 0; overflow-y: auto; }
.view-work > * { flex-shrink: 0; }
.d-contents { display: contents; }
.preview { margin: -1rem; padding: 1rem; background: var(--tblr-bg-surface-secondary); border-end-start-radius: inherit; border-end-end-radius: inherit; }
</style>
