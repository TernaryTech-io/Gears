<script setup lang="ts">
// The inspector: the selected component (or the page, or the module, when nothing is selected),
// under its name, in tabs:
// - Properties: its properties as the component types group them (Content, Interaction,
//   Appearance, Spacing), its place on the grid or its size in a stack, and a module's settings;
// - Events, when it has any: its event handlers, and the methods other handlers can call;
// - Data, when it has any: the properties choosing its data (a data item, a form's field), its
//   own data items, and a page's variables and address values (a module's inputs).
// A page's icon (its icon in the app's menu) is under its name. The tab chosen stays while the
// selection changes, and shows Properties for a selection without it.
import { computed, ref, watch } from 'vue'
import type { PageComponent, PropertyDefinition } from '../../api'
import { PAGE, useBuilder } from './builder'
import PropertyField from './PropertyField.vue'
import PickField from './PickField.vue'
import ColumnsField from './ColumnsField.vue'
import DataField from './DataField.vue'
import ChartField from './charts/ChartField.vue'
import JsonField from './charts/JsonField.vue'
import MediaSourceField from './media/MediaSourceField.vue'
import TotalField from './cards/TotalField.vue'
import ImagesField from './media/ImagesField.vue'
import GalleryField from './media/GalleryField.vue'
import DataItemsSection from './DataItemsSection.vue'
import VariablesSection from './VariablesSection.vue'
import ParamsSection from './ParamsSection.vue'
import HandlerList from './HandlerList.vue'
import ItemsField from './ItemsField.vue'
import LinkField from './LinkField.vue'
import FieldsField from './FieldsField.vue'
import FormFieldField from './FormFieldField.vue'
import ModuleInputsField from './ModuleInputsField.vue'
import ModuleDataInputsField from './ModuleDataInputsField.vue'
import ContainerFiltersField from './ContainerFiltersField.vue'
import SlidesField from './SlidesField.vue'
import { api, errorText } from '../../api'
import { fieldsFor, savesTo, usePageData } from './pageData'

const props = defineProps<{ pageNameProblem: (name: string) => string | null }>()
const emit = defineEmits<{ renamePage: [name: string]; deletePage: []; error: [message: string] }>()
const builder = useBuilder()

const location = computed(() => (builder.selected.value ? builder.locate(builder.selected.value) : null))
const component = computed(() => location.value?.component ?? null)
const type = computed(() => builder.typeOf(component.value))
const disabled = computed(() => !builder.canEdit.value)

// A stack's Distribute runs along its direction and Align across it: left to right for a row's
// Distribute and a column's Align, so their icons point that way.
const horizontal = (key: string) => {
  const row = builder.prop(component.value, 'direction') === 'row'
  return key === 'distribute' ? row : key === 'align' ? !row : false
}

// Properties whose condition isn't met (the stack's settings while it's a grid) aren't shown.
const applies = (definition: PropertyDefinition) => {
  const when = definition.showWhen
  return !when || when.values.includes(String(builder.prop(component.value, when.key)))
}
// An iframe whose page could leave its sandbox: same origin on, and an address on the app's own site (or one an expression gives).
const sameOriginRisk = computed(() => {
  const c = component.value
  if (c?.type !== 'iframe' || builder.prop(c, 'allowSameOrigin') !== true) return false
  const url = String(builder.prop(c, 'url') ?? '')
  if (url.includes('{{') || (url.startsWith('/') && !url.startsWith('//'))) return true
  try {
    return new URL(url).host === window.location.host
  } catch {
    return false
  }
})
// A form's model's fields, for Generate fields.
const pageData = usePageData()
const formItem = computed(() => {
  const c = component.value
  if (c?.type !== 'form') return null
  const binding = c.props?.data
  const name = binding && typeof binding === 'object' && !Array.isArray(binding) && typeof binding.item === 'string' ? binding.item : null
  const item = name ? (builder.page.value.data ?? []).find(i => i.name === name) : null
  return item && savesTo(pageData?.schema.value ?? null, item) ? item : null
})
const formModelName = computed(() => formItem.value?.model ?? '')
const formFields = computed(() => (formItem.value ? fieldsFor(pageData?.schema.value ?? null, formItem.value) : []))
function generate() {
  if (component.value) builder.generateFormFields(component.value.id, formFields.value)
}
// ---- Modules ----
const moduleMode = computed(() => builder.kind.value === 'module')
// The footer: components only, so no events or data, and of the page's properties only its own.
const footerMode = computed(() => builder.kind.value === 'footer')
// A module Gears made from a model: what it was made from, its form, and the model's fields no input edits.
const made = computed(() => {
  const g = builder.page.value.props?.generated
  return moduleMode.value && g && typeof g === 'object' && !Array.isArray(g) ? g as unknown as { model: string; kind: string; edited?: boolean; gone?: boolean } : null
})
const madeForm = computed(() => [...builder.all()].map(l => l.component).find(c => c.type === 'form') ?? null)
const missingFields = computed(() => {
  if (!made.value || !madeForm.value) return []
  const fields = pageData?.schema.value?.sources.find(s => !s.name)?.models.find(m => m.name === made.value!.model)?.fields ?? []
  const used = new Set<string>()
  const walk = (list: PageComponent[] | undefined) => list?.forEach(c => {
    if (typeof c.props?.field === 'string') used.add(c.props.field)
    Object.values(c.slots ?? {}).forEach(walk)
  })
  walk(madeForm.value.slots?.body)
  return fields.filter(f => f.name !== 'Id' && (f.type !== 'Key' || f.relation) && !used.has(f.name))
})
function setModuleProp(key: 'description' | 'width' | 'height', value: string | number) {
  builder.change(p => { p.props = { ...(p.props ?? {}), [key]: value } }, `module.${key}`)
}
/** Saves a container's contents as a new module, and puts a Module component showing it in its place. */
async function saveAsModule() {
  const c = component.value
  if (!c || !pageData) return
  const name = prompt('Name the module (it\'s saved now, to Development):', c.props?.title && typeof c.props.title === 'string' ? c.props.title : '')?.trim()
  if (!name) return
  const module = builder.moduleFrom(c.id, name)
  if (!module) return
  try {
    const set = await api.saveModule(pageData.projectId, module)
    builder.modules.value = set.modules
    builder.placeModule(c.id, set.modules.find(m => m.name.toLowerCase() === name.toLowerCase()) ?? module)
  } catch (e) {
    emit('error', errorText(e, 'The module could not be saved.'))
  }
}
function detach() {
  const c = component.value
  if (!c) return
  const problem = builder.detachModule(c.id)
  if (problem) emit('error', problem)
}
// ---- Tabs ----
type InspectorTab = 'properties' | 'events' | 'data'
/** A property choosing the component's data (a data item, a form's field): it's under Data. */
const isDataProperty = (d: PropertyDefinition) => d.kind === 'Data' || d.kind === 'FormField' || d.kind === 'ContainerFilters'
const dataProperties = computed(() => (component.value ? type.value.properties.filter(p => isDataProperty(p) && applies(p)) : []))
const hasEvents = computed(() => !footerMode.value && (type.value.events.length > 0 || type.value.methods.length > 0) && !(moduleMode.value && !component.value))
const hasData = computed(() => !footerMode.value && (!component.value || dataProperties.value.length > 0))
const tab = ref<InspectorTab>('properties')
const tabs = computed(() => [
  { label: 'Properties', value: 'properties' },
  ...(hasEvents.value ? [{ label: 'Events', value: 'events' }] : []),
  ...(hasData.value ? [{ label: 'Data', value: 'data' }] : [])
])
/** The tab shown: the one chosen, while the selection has it; otherwise Properties. */
const shownTab = computed<InspectorTab>(() => (tabs.value.some(t => t.value === tab.value) ? tab.value : 'properties'))
/** A page's Icon, shown under its name rather than with its other properties. */
const pageIcon = computed(() => (!component.value && !moduleMode.value && !footerMode.value ? type.value.properties.find(p => p.key === 'icon') ?? null : null))

const sections = computed(() => builder.catalog.sections
  .map(section => ({
    section,
    properties: type.value.properties.filter(p => p.section === section && applies(p) && !(component.value && isDataProperty(p)) && !(pageIcon.value && p.key === 'icon')
      && (component.value || !footerMode.value || builder.catalog.footer.props.includes(p.key)))
  }))
  .filter(s => s.properties.length))

// The name, applied when it's valid (on Enter or leaving the field).
const name = ref('')
watch(() => component.value?.name ?? builder.page.value.name, value => { name.value = value }, { immediate: true })
const nameProblem = computed(() => {
  const value = name.value.trim()
  if (component.value) return value === component.value.name ? null : builder.nameProblem(value, component.value.id)
  return value === builder.page.value.name ? null : props.pageNameProblem(value)
})
function applyName() {
  const value = name.value.trim()
  if (nameProblem.value) return
  if (component.value) {
    if (value !== component.value.name) builder.rename(component.value.id, value)
  } else if (value !== builder.page.value.name) emit('renamePage', value)
}

// Its place on a grid, in columns and rows; in a stack, only its width and height.
const onGrid = computed(() => location.value?.layout === 'Grid' && !!component.value?.layout)
const inStack = computed(() => location.value?.layout === 'Stack' && !!component.value)
/** A hero: always 12 columns wide, from the first. */
const wholeWidth = computed(() => !!component.value && builder.types.get(component.value.type)?.wholeWidth === true)
function setSize(key: 'w' | 'h', value: number | null | undefined) {
  const target = component.value
  if (!target || value == null) return
  builder.change(() => {
    const layout = target.layout ?? { x: 0, y: 0, w: 12, h: builder.types.get(target.type)?.height ?? 5 }
    target.layout = { ...layout, [key]: key === 'w' ? Math.max(1, Math.min(builder.catalog.columns, Math.round(value))) : Math.max(1, Math.round(value)) }
  }, `${target.id}.${key}`)
}
function setPlace(key: 'x' | 'y' | 'w' | 'h', value: number | null | undefined) {
  const layout = component.value?.layout
  if (!layout || value == null) return
  const next = { ...layout, [key]: Math.round(value) }
  next.w = Math.max(1, Math.min(builder.catalog.columns, next.w))
  next.x = Math.max(0, Math.min(builder.catalog.columns - next.w, next.x))
  next.y = Math.max(0, next.y)
  next.h = Math.max(1, next.h)
  builder.place(component.value!.id, next)
}

// Its event handlers: the component's, or the page's.
const owner = computed(() => (component.value ? { kind: 'component' as const, id: component.value.id } : { kind: 'page' as const }))
const handlers = computed(() => (component.value ? component.value.events : builder.page.value.events) ?? [])

const where = computed(() => {
  const at = location.value
  if (!at) return builder.kind.value === 'module' ? 'The module itself' : builder.kind.value === 'footer' ? 'Under every page' : 'The page itself'
  if (at.layout === null) return 'A frame of the page'
  if (!at.owner) return footerMode.value ? 'In the footer' : 'On the page\'s canvas'
  return `In ${at.owner.name}`
})
</script>

<template>
  <div class="inspector">
    <div class="inspector-head">
      <div class="d-flex align-items-center gap-2">
        <span class="inspector-icon"><TIcon :name="type.icon" /></span>
        <div class="min-w-0 flex-fill">
          <div class="fw-medium text-truncate">{{ component ? component.name : (builder.page.value.name || 'New page') }}</div>
          <div class="small text-secondary text-truncate">{{ moduleMode && !component ? 'Module' : footerMode && !component ? 'Footer' : type.label }} · {{ where }}</div>
        </div>
        <TDropdown v-if="builder.canEdit.value" align="end" :items="component
          ? [[{ label: 'Duplicate', icon: 'copy', onSelect: () => builder.duplicate(component!.id) }],
             ...(component.type === 'container' && moduleMode === false ? [[{ label: 'Save as module…', icon: 'packages', onSelect: saveAsModule }]] : []),
             ...(component.type === 'module' ? [[{ label: 'Detach (a copy on the page)', icon: 'unlink', onSelect: detach }]] : []),
             [{ label: 'Delete', icon: 'trash', color: 'error', onSelect: () => builder.remove(component!.id) }]]
          : [[{ label: moduleMode ? 'Delete the module' : footerMode ? 'Delete the footer' : 'Delete the page', icon: 'trash', color: 'error', onSelect: () => emit('deletePage') }]]">
          <TButton size="sm" variant="ghost" color="neutral" icon="dots" square aria-label="More" />
        </TDropdown>
      </div>
      <p v-if="footerMode && !component" class="small text-secondary mt-2 mb-0">
        Shown under every page while the theme has a footer (Theme Designer › Layout), unless a page turns it off.
        It holds text, pictures, links and containers for them; a link can look like a button.
      </p>
      <TFormField v-else :label="component ? 'Name' : moduleMode ? 'Module name' : 'Page name'" :error="nameProblem ?? undefined" class="mt-2 mb-0"
        :description="component ? (footerMode ? 'Its name in the footer.' : 'Event handlers name it by this.') : moduleMode ? 'Pages place it by this name; renaming it renames it there.' : 'Its place in the menu and its address in the app.'">
        <TInput v-model="name" size="sm" :disabled="disabled" :invalid="!!nameProblem" :class="{ 'font-monospace': !!component }"
          @keydown.enter="applyName" @blur="applyName" />
      </TFormField>
      <PropertyField v-if="pageIcon" :key="`${builder.page.value.name}.icon`" :definition="pageIcon" :value="builder.prop(null, 'icon')" :component="null"
        :disabled="disabled" class="mt-2" @change="v => builder.setProp(null, 'icon', v)" />
    </div>
    <TTabs v-if="tabs.length > 1" :model-value="shownTab" :items="tabs" variant="tabs" size="sm" class="inspector-tabs"
      @update:model-value="v => tab = v as InspectorTab" />

    <div class="inspector-body">
      <template v-if="shownTab === 'data'">
      <section v-if="dataProperties.length" class="inspector-section">
        <h4 class="inspector-section-title">Its data</h4>
        <div class="vstack gap-2">
          <template v-for="definition in dataProperties" :key="`${builder.selected.value ?? PAGE}.${definition.key}`">
            <DataField v-if="definition.kind === 'Data'" :definition="definition" :component="component!"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <ContainerFiltersField v-else-if="definition.kind === 'ContainerFilters'" :definition="definition" :component="component!"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <FormFieldField v-else :definition="definition" :component="component!" :value="builder.prop(component, definition.key)" :disabled="disabled" />
          </template>
          <div v-if="component?.type === 'form'" class="vstack gap-1">
            <TButton size="sm" variant="outline" color="neutral" icon="wand" label="Generate fields" :disabled="disabled || !formFields.length"
              class="align-self-start" @click="generate" />
            <div class="small text-secondary">{{ formFields.length ? `An input for each field of ${formModelName} that no input edits yet.` : 'Choose its data (a model of the Project Database) first.' }}</div>
          </div>
        </div>
      </section>
      <section v-if="!component" class="inspector-section">
        <h4 class="inspector-section-title">Data items</h4>
        <DataItemsSection :disabled="disabled" />
      </section>
      <section v-if="!component" class="inspector-section">
        <h4 class="inspector-section-title">Variables</h4>
        <VariablesSection :disabled="disabled" />
      </section>
      <section v-if="!component && moduleMode" class="inspector-section">
        <h4 class="inspector-section-title">Inputs</h4>
        <VariablesSection inputs :disabled="disabled" />
      </section>
      <section v-if="!component && !moduleMode" class="inspector-section">
        <h4 class="inspector-section-title">Address values</h4>
        <ParamsSection :disabled="disabled" />
      </section>
      </template>
      <template v-else-if="shownTab === 'events'">
      <section v-if="(type.events.length || type.methods.length) && !(moduleMode && !component)" class="inspector-section">
        <h4 class="inspector-section-title">Event handlers</h4>
        <template v-if="type.events.length">
          <p class="small text-secondary mb-2">They run in order when {{ component ? 'it' : 'the page' }} reports
            <code v-for="(event, i) in type.events" :key="event.name" :title="event.description">{{ event.name }}{{ i < type.events.length - 1 ? ', ' : '' }}</code>.</p>
          <HandlerList :key="component?.id ?? 'page'" :handlers="handlers" :type="type" :component="component" :items="builder.itemsFor(owner)" :level="0"
            :disabled="disabled" @change="(next, coalesce) => builder.setHandlers(owner, next, coalesce)" />
        </template>
        <p v-else class="small text-secondary mb-0">A {{ type.label.toLowerCase() }} reports no events.</p>
        <template v-if="type.methods.length">
          <p class="small text-secondary mb-1 mt-2">Other components' handlers can call:</p>
          <div class="d-flex flex-wrap gap-1">
            <TBadge v-for="method in type.methods" :key="method.name" color="neutral" :label="`${method.name}()`" :title="method.description" />
          </div>
        </template>
      </section>
      </template>
      <template v-else>
      <section v-if="!component && moduleMode" class="inspector-section">
        <h4 class="inspector-section-title">Module</h4>
        <div class="vstack gap-2">
          <TAlert v-if="made?.gone" color="error" :title="`${made.model} is gone`" class="mb-0"
            description="The model it was made from was deleted. It's kept because it was edited or a page places it." />
          <div v-else-if="made && !made.edited" class="small text-secondary">
            Made by Gears from {{ made.model }}. It follows the model (fields added, removed and renamed) until you save a change here; then it's yours.
          </div>
          <div v-else-if="made" class="vstack gap-1">
            <div class="small text-secondary">Made from {{ made.model }}, and edited: it's yours, and no longer follows the model.</div>
            <template v-if="missingFields.length">
              <div class="small">{{ made.model }} has {{ missingFields.length === 1 ? 'a field' : 'fields' }} it lacks: {{ missingFields.map(f => f.name).join(', ') }}.</div>
              <TButton size="sm" variant="outline" color="neutral" icon="plus" label="Add them" :disabled="disabled || !madeForm" class="align-self-start"
                @click="madeForm && builder.generateFormFields(madeForm.id, missingFields)" />
            </template>
          </div>
          <TFormField label="Description" class="mb-0" description="Shown in the Modules tab.">
            <TTextarea :model-value="String(builder.page.value.props?.description ?? '')" :rows="2" :disabled="disabled" aria-label="Description"
              @update:model-value="v => setModuleProp('description', String(v ?? ''))" />
          </TFormField>
          <div class="place-grid">
            <label for="place-width">Width<TInputNumber id="place-width" :model-value="Number(builder.page.value.props?.width ?? 12)" size="sm" :min="1" :max="12" :disabled="disabled"
              @update:model-value="v => v != null && setModuleProp('width', Math.max(1, Math.min(12, Math.round(v))))" /></label>
            <label for="place-height">Height<TInputNumber id="place-height" :model-value="Number(builder.page.value.props?.height ?? 30)" size="sm" :min="1" :max="400" :disabled="disabled"
              @update:model-value="v => v != null && setModuleProp('height', Math.max(1, Math.min(400, Math.round(v))))" /></label>
          </div>
          <div class="small text-secondary">The columns and rows a Module component takes when it's placed.</div>
        </div>
      </section>
      <section v-for="{ section, properties } in (moduleMode && !component ? [] : sections)" :key="section" class="inspector-section">
        <h4 class="inspector-section-title">{{ section }}</h4>
        <div class="vstack gap-2">
          <template v-for="definition in properties" :key="`${builder.selected.value ?? PAGE}.${definition.key}`">
            <DataField v-if="definition.kind === 'Data' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <ColumnsField v-else-if="definition.kind === 'Columns' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <ChartField v-else-if="definition.kind === 'Chart' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <MediaSourceField v-else-if="(definition.kind === 'Image' || definition.kind === 'Pdf') && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <SlidesField v-else-if="definition.kind === 'Slides' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <ImagesField v-else-if="definition.kind === 'Images' && component" :definition="definition"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <GalleryField v-else-if="definition.kind === 'Gallery' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <TotalField v-else-if="definition.kind === 'Total' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <ItemsField v-else-if="(definition.kind === 'ButtonItems' || definition.kind === 'MenuItems') && component" :definition="definition"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <LinkField v-else-if="definition.kind === 'Link' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <template v-else-if="definition.key === 'module' && component?.type === 'module'" />
            <ModuleInputsField v-else-if="definition.kind === 'ModuleInputs' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" />
            <ModuleDataInputsField v-else-if="definition.kind === 'ModuleDataInputs' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" />
            <FormFieldField v-else-if="definition.kind === 'FormField' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" />
            <FieldsField v-else-if="definition.kind === 'Fields' && component" :definition="definition" :component="component"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <JsonField v-else-if="definition.kind === 'Json' && component" :definition="definition"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <PickField v-else-if="definition.picker && component" :definition="definition"
              :value="builder.prop(component, definition.key)" :disabled="disabled" @change="v => builder.setProp(component!.id, definition.key, v)" />
            <PropertyField v-else :definition="definition" :value="builder.prop(component, definition.key)" :component="component" :disabled="disabled"
              :horizontal="horizontal(definition.key)" @change="v => builder.setProp(component?.id ?? null, definition.key, v)" />
          </template>
          <div v-if="section === 'Interaction' && sameOriginRisk" class="alert alert-warning small mb-0 py-2" role="alert">
            Scripts with same origin let a page from the app's own address leave the sandbox: it could act as the person using the app.
            Turn Same origin off unless you trust that page.
          </div>
          <template v-if="section === 'Spacing' && onGrid">
            <div class="place-grid">
              <label for="place-column">Column<TInputNumber id="place-column" :model-value="component!.layout!.x + 1" size="sm" :min="1" :max="12" :disabled="disabled || wholeWidth" @update:model-value="v => setPlace('x', v == null ? v : v - 1)" /></label>
              <label for="place-width">Width<TInputNumber id="place-width" :model-value="component!.layout!.w" size="sm" :min="1" :max="12" :disabled="disabled || wholeWidth" @update:model-value="v => setPlace('w', v)" /></label>
              <label for="place-row">Row<TInputNumber id="place-row" :model-value="component!.layout!.y + 1" size="sm" :min="1" :disabled="disabled" @update:model-value="v => setPlace('y', v == null ? v : v - 1)" /></label>
              <label for="place-height">Height<TInputNumber id="place-height" :model-value="component!.layout!.h" size="sm" :min="1" :disabled="disabled" @update:model-value="v => setPlace('h', v)" /></label>
            </div>
            <div class="small text-secondary">Columns of 12; rows of {{ builder.catalog.rowHeight }} px at comfortable density, smaller or larger with the theme's density, and taller where the content needs it.</div>
          </template>
        </div>
      </section>

      <section v-if="inStack" class="inspector-section">
        <h4 class="inspector-section-title">Size</h4>
        <div class="place-grid">
          <label for="place-width">Width<TInputNumber id="place-width" :model-value="component!.layout?.w ?? 12" size="sm" :min="1" :max="12" :disabled="disabled || wholeWidth" @update:model-value="v => setSize('w', v)" /></label>
          <label for="place-height">Height<TInputNumber id="place-height" :model-value="component!.layout?.h ?? builder.types.get(component!.type)?.height ?? 5" size="sm" :min="1" :disabled="disabled" @update:model-value="v => setSize('h', v)" /></label>
        </div>
        <div class="small text-secondary">In a stack: columns of 12 wide, rows high (rows of {{ builder.catalog.rowHeight }} px at comfortable density).{{ wholeWidth ? ` A ${builder.types.get(component!.type)?.label.toLowerCase()} is always the whole width.` : '' }}</div>
      </section>

      <section v-if="onGrid && !sections.some(s => s.section === 'Spacing')" class="inspector-section">
        <h4 class="inspector-section-title">Spacing</h4>
        <div class="place-grid">
          <label for="place-column">Column<TInputNumber id="place-column" :model-value="component!.layout!.x + 1" size="sm" :min="1" :max="12" :disabled="disabled || wholeWidth" @update:model-value="v => setPlace('x', v == null ? v : v - 1)" /></label>
          <label for="place-width">Width<TInputNumber id="place-width" :model-value="component!.layout!.w" size="sm" :min="1" :max="12" :disabled="disabled || wholeWidth" @update:model-value="v => setPlace('w', v)" /></label>
          <label for="place-row">Row<TInputNumber id="place-row" :model-value="component!.layout!.y + 1" size="sm" :min="1" :disabled="disabled" @update:model-value="v => setPlace('y', v == null ? v : v - 1)" /></label>
          <label for="place-height">Height<TInputNumber id="place-height" :model-value="component!.layout!.h" size="sm" :min="1" :disabled="disabled" @update:model-value="v => setPlace('h', v)" /></label>
        </div>
      </section>

      </template>
    </div>
  </div>
</template>

<style scoped>
.inspector { display: flex; flex-direction: column; height: 100%; min-height: 0; }
.inspector-head { padding: 0.75rem; border-bottom: 1px solid var(--tblr-border-color); }
.inspector-icon { display: grid; place-items: center; width: 2rem; height: 2rem; border-radius: var(--tblr-border-radius); background: var(--tblr-bg-surface-secondary); color: var(--tblr-secondary); flex-shrink: 0; }
.inspector-tabs :deep(.nav) { padding-inline: 0.75rem; flex-wrap: nowrap; }
.inspector-body { flex: 1; min-height: 0; overflow-y: auto; }
.inspector-section { padding: 0.75rem; border-bottom: 1px solid var(--tblr-border-color); }
.inspector-section-title { display: flex; align-items: center; font-size: 0.8125rem; font-weight: 600; margin-bottom: 0.625rem; }
.place-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 0.5rem; }
.place-grid label { display: flex; flex-direction: column; gap: 0.15rem; font-size: 0.75rem; color: var(--tblr-secondary); }
</style>
