<script setup lang="ts">
// One event handler's settings: its event (an event's handler), its action and what the action
// needs (a target, a method, its values), Only when, Debounce (an event's handler), and the
// handlers after its action: Then, and If it fails (for actions that can fail). Each change is
// emitted as the whole handler.
import { computed, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { api, kindOf, type ComponentEventHandler, type ComponentType, type DataItem, type JsonValue, type MethodParameter, type PageActionInfo, type PageComponent, type PropertyDefinition } from '../../api'
import { useBuilder } from './builder'
import MediaSourceField from './media/MediaSourceField.vue'
import ExpressionInput from './ExpressionInput.vue'
import { hasExpression } from './expressions'
import HandlerList from './HandlerList.vue'
import PropertyField from './PropertyField.vue'
// The code editor's own entry; Monaco loads the first time an editor is shown.
import CodeField from './CodeField.vue'
import { scriptCompletionsFor } from './scriptReference'
import type { CodeCompletion } from '@ternarytech-io/gears-ui'

const props = defineProps<{
  handler: ComponentEventHandler
  type: ComponentType | null
  component: PageComponent | null
  items: DataItem[]
  level: number
  disabled?: boolean
}>()
const emit = defineEmits<{ change: [next: ComponentEventHandler, coalesce?: string] }>()
const builder = useBuilder()
const h = computed(() => props.handler)
const params = computed(() => h.value.params ?? {})
const set = (change: Partial<ComponentEventHandler>, coalesce?: string) => emit('change', { ...h.value, ...change }, coalesce)
const setParam = (key: string, value: JsonValue | undefined, coalesce?: boolean) => {
  const next = { ...params.value }
  if (value === undefined || value === null || value === '') delete next[key]
  else next[key] = value
  set({ params: next }, coalesce ? `param.${key}` : undefined)
}
const text = (v: JsonValue | undefined) => (typeof v === 'string' ? v : v === null || v === undefined ? '' : JSON.stringify(v))

// ---- The event ----
const events = computed(() => props.type?.events ?? [])
const eventItems = computed(() => events.value.map(e => ({ label: `${e.name} · ${e.label}`, value: e.name })))
const event = computed(() => events.value.find(e => e.name === h.value.event))
// An event from part of the component (a footer button, a button of a group, a menu item) names the part.
// A hero's click can be any slide's (no source).
const ANY = '\u0000any'
const anyPart = computed(() => event.value?.source === 'slides')
const partItems = computed(() => [
  ...(anyPart.value ? [{ label: 'Any slide', value: ANY }] : []),
  ...(event.value?.source ? builder.partsOf(props.component, event.value.source) : []).map(p => ({ label: p.label, value: p.id }))
])
function chooseEvent(name: string | number | null | undefined) {
  const next = events.value.find(e => e.name === name)
  if (!next) return
  set({ event: next.name, source: next.source && next.source !== 'slides' ? (builder.partsOf(props.component, next.source)[0]?.id ?? null) : null })
}

// ---- The action ----
const actions = computed(() => builder.catalog.actions)
const action = computed(() => actions.value.find(a => a.name === h.value.action))
const actionItems = computed(() => actions.value.map(a => ({ label: a.label, value: a.name })))
function chooseAction(name: string | number | null | undefined) {
  const next = actions.value.find(a => a.name === name)
  if (!next || next.name === h.value.action) return
  const start: Record<string, JsonValue> = next.name === 'showNotification' ? { title: 'Done' } : next.name === 'confirm' ? { message: 'Are you sure?' } : {}
  set({ action: next.name, target: null, method: null, params: start, ...(next.canFail ? {} : { onFailure: [] }) })
}

// ---- Its target ----
const components = computed(() => [...builder.all()].map(l => l.component))
const targetItems = computed(() => {
  switch (action.value?.target) {
    case 'component': return [
      ...components.value.map(c => ({ label: `${c.name} · ${builder.types.get(c.type)?.label ?? c.type}`, value: c.name, group: 'Components' })),
      ...props.items.map(i => ({ label: i.name, value: i.name, group: 'Data items' }))
    ]
    case 'dataItem': return props.items.map(i => ({ label: i.name, value: i.name }))
    case 'variable': return (builder.page.value.variables ?? []).map(v => ({ label: `${v.name} · ${v.type}`, value: v.name }))
    default: return []
  }
})
const targetComponent = computed(() => components.value.find(c => c.name === h.value.target) ?? null)
/** A data item's methods: setRecord is a Record item's (not a child's, whose record is its parent's). */
function itemType(name: string | number | null | undefined): ComponentType | null {
  const item = props.items.find(i => i.name === name)
  if (!item) return null
  const own = kindOf(item) === 'record' && !item.parent
  return { ...builder.catalog.dataItem, methods: builder.catalog.dataItem.methods.filter(m => m.name !== 'setRecord' || own) }
}
const targetType = computed<ComponentType | null>(() => targetComponent.value
  ? builder.types.get(targetComponent.value.type) ?? null
  : itemType(h.value.target))
const method = computed(() => targetType.value?.methods.find(m => m.name === h.value.method))
const methodItems = computed(() => (targetType.value?.methods ?? []).map(m => ({ label: `${m.name}() · ${m.label}`, value: m.name })))
function chooseTarget(name: string | number | null | undefined) {
  if (name === undefined || name === null || name === h.value.target) return
  if (action.value?.target !== 'component') return set({ target: String(name), ...(action.value?.name === 'setVariable' ? { params: {} } : {}) })
  const type = components.value.some(c => c.name === name)
    ? builder.types.get(components.value.find(c => c.name === name)!.type)
    : itemType(name)
  const keep = type?.methods.some(m => m.name === h.value.method)
  set({ target: String(name), method: keep ? h.value.method : (type?.methods[0]?.name ?? null), params: keep ? params.value : {} })
}

// A method's values: steps and tabs are chosen from the container's.
const stepItems = computed(() => {
  const steps = builder.prop(targetComponent.value, 'steps')
  return (Array.isArray(steps) ? steps : []).flatMap(s => (s && typeof s === 'object' && !Array.isArray(s) ? [{ label: text(s.label) || text(s.id), value: text(s.id) }] : []))
})
const choosesStep = (p: MethodParameter) => (p.name === 'step' || p.name === 'tab') && stepItems.value.length > 0

// ---- Set variable's value, by the variable's type ----
const variable = computed(() => (builder.page.value.variables ?? []).find(v => v.name === h.value.target))
const jsonText = computed(() => (params.value.value === undefined ? '' : JSON.stringify(params.value.value)))
const jsonProblem = (raw: string) => {
  if (!raw.trim()) return null
  try {
    const v = JSON.parse(raw)
    if (variable.value?.type === 'list' && !Array.isArray(v)) return 'It must be a list: [ … ].'
    if (variable.value?.type === 'object' && (typeof v !== 'object' || v === null || Array.isArray(v))) return 'It must be an object: { … }.'
    return null
  } catch {
    return 'It isn\'t JSON.'
  }
}
// What's typed, kept while it isn't JSON yet.
const rawJson = ref(jsonText.value)
watch(() => h.value.target, () => { rawJson.value = jsonText.value })
function setJson(raw: string) {
  rawJson.value = raw
  if (jsonProblem(raw)) return
  setParam('value', raw.trim() ? JSON.parse(raw) : undefined, true)
}

// ---- Go to ----
const goesTo = computed(() => (text(params.value.url) ? 'url' : 'page'))
const pageItems = computed(() => {
  const names = new Set([builder.page.value.name, ...builder.otherPages.value.map(p => p.name)].filter(Boolean))
  return [...names].sort((a, b) => a.localeCompare(b)).map(n => ({ label: n, value: n }))
})
const targetPage = computed(() => {
  const name = text(params.value.page).toLowerCase()
  if (!name) return null
  return name === builder.page.value.name.toLowerCase() ? builder.page.value : builder.otherPages.value.find(p => p.name.toLowerCase() === name) ?? null
})
const addressValues = computed<Record<string, JsonValue>>(() => {
  const v = params.value.values
  return v && typeof v === 'object' && !Array.isArray(v) ? v : {}
})
function chooseGoTo(kind: string | number | null | undefined) {
  if (kind === goesTo.value) return
  const { page: _p, url: _u, values: _v, ...rest } = params.value
  set({ params: kind === 'url' ? { ...rest, url: 'https://' } : rest })
}
function setAddressValue(name: string, value: string) {
  const next = { ...addressValues.value }
  if (value === '') delete next[name]
  else next[name] = value
  setParam('values', Object.keys(next).length ? next : undefined, true)
}
const typeHint: Record<string, string> = { text: 'Text', number: 'A number', boolean: 'true or false', date: 'A date, YYYY-MM-DD' }
const urlProblem = computed(() => {
  const url = text(params.value.url)
  return url && !url.includes('{{') && !(/^https:\/\//i.test(url) || (url.startsWith('/') && !url.startsWith('//'))) ? 'It must start with https://, or be a path on the app (/…).' : null
})

// ---- Show notification ----
// ---- Run script: its code (with hints for gears and the page's names), and the variable its result goes in. ----
const scriptCompletions = computed<CodeCompletion[]>(() => [
  ...scriptCompletionsFor('handler'),
  ...[...builder.all()].map(l => ({ label: l.component.name, kind: 'field' as const, detail: builder.types.get(l.component.type)?.label ?? l.component.type })),
  ...(props.items ?? []).map(i => ({ label: i.name, kind: 'table' as const, detail: 'Data item' })),
  ...(builder.page.value.variables ?? []).map(v => ({ label: v.name, kind: 'value' as const, detail: v.input ? 'Input' : 'Variable' })),
])
// ---- Run automation: Development's pipelines and workflows with a Page action trigger ----
const route = useRoute()
const pageActions = ref<PageActionInfo[] | null>(null)
watch(() => h.value.action, async action => {
  if (action !== 'runAutomation' || pageActions.value) return
  try {
    pageActions.value = await api.pageActions(String(route.params.id), 'development')
  } catch {
    pageActions.value = []
  }
}, { immediate: true })
const automationItems = computed(() => {
  const items = (pageActions.value ?? []).map(a => ({ label: a.automation, value: `${a.kind}:${a.automation}`,
    description: `${a.kind === 'pipeline' ? 'Pipeline' : 'Workflow'} · ${a.role} and above` }))
  const current = text(params.value.name) ? `${text(params.value.kind) || 'workflow'}:${text(params.value.name)}` : null
  if (current && !items.some(i => i.value === current))
    items.unshift({ label: text(params.value.name), value: current, description: pageActions.value ? 'Has no Page action trigger on Development' : 'Loading…' })
  return items
})
function chooseAutomation(value: string | number | null | undefined) {
  const [kind, ...name] = String(value ?? '').split(':')
  const next: Record<string, JsonValue> = { ...params.value, kind: kind ?? 'workflow', name: name.join(':') }
  if (kind === 'pipeline') delete next.result
  set({ params: next })
}

const resultItems = computed(() => (builder.page.value.variables ?? []).filter(v => !v.input).map(v => ({ label: v.name, value: v.name })))

const lookItems = [{ label: 'Neutral', value: 'neutral' }, { label: 'Success', value: 'success' }, { label: 'Warning', value: 'warning' }, { label: 'Error', value: 'error' },
  { label: 'Custom', value: 'custom' }]
// Custom's icon and color are edited as a Toast's are (its property definitions).
const customField = (key: 'icon' | 'color') => builder.types.get('toast')?.properties.find(p => p.key === key) ?? null
function chooseLook(v: string | number | null | undefined) {
  const next = { ...params.value }
  delete next.look
  if (v !== 'custom') { delete next.icon; delete next.color }
  if (v && v !== 'neutral') next.look = String(v)
  if (v === 'custom') next.icon ??= 'bell'
  set({ params: next })
}
const durationItems = [{ label: '3 seconds', value: 3 }, { label: '5 seconds', value: 5 }, { label: '10 seconds', value: 10 }, { label: 'Until it\'s closed', value: 0 }]

// ---- Download ----
const fileDefinition: PropertyDefinition = {
  key: 'src', label: 'File', section: 'Content', kind: 'Pdf', default: null, options: null, units: null, min: null, max: null,
  maxLength: null, bindable: false, help: null, showWhen: null, unit: null
}

// ---- Set variable's value as an expression (fx), for a variable that isn't text ----
const variableFx = ref(false)
const variableBound = computed(() => hasExpression(params.value.value))
const variableExpression = computed(() => variable.value?.type !== 'text' && (variableBound.value || variableFx.value))
const variableKind = computed(() => ({ number: 'Number', boolean: 'Boolean' } as Record<string, string>)[variable.value?.type ?? ''])
function toggleVariableFx() {
  if (variableExpression.value) {
    variableFx.value = false
    if (variableBound.value) setParam('value', undefined)
  } else variableFx.value = true
}

// ---- Only when and Debounce ----
const showsDebounce = computed(() => props.level === 0)

// ---- Then and If it fails ----
const nests = computed(() => props.level < 2)
const isConfirm = computed(() => h.value.action === 'confirm')
</script>

<template>
  <div class="handler-editor">
    <template v-if="type">
      <TFormField label="Event" :description="event?.description" class="mb-0">
        <TSelect :model-value="h.event" :items="eventItems" size="sm" :disabled="disabled" @update:model-value="chooseEvent" />
      </TFormField>
      <TFormField v-if="event?.source" :label="builder.partNoun(event.source)" class="mb-0">
        <TSelect :model-value="h.source ?? (anyPart ? ANY : null)" :items="partItems" size="sm" :disabled="disabled" :placeholder="partItems.length ? undefined : `No ${builder.partNoun(event.source).toLowerCase()}s yet`"
          :aria-label="builder.partNoun(event.source)" @update:model-value="v => set({ source: v == null || v === ANY ? null : String(v) })" />
      </TFormField>
    </template>

    <TFormField label="Action" :description="action?.description" class="mb-0">
      <TSelect :model-value="h.action" :items="actionItems" size="sm" :disabled="disabled" @update:model-value="chooseAction" />
    </TFormField>

    <TFormField v-if="action?.target" :label="action.target === 'variable' ? 'Variable' : action.target === 'dataItem' ? 'Data item' : 'Component'" class="mb-0">
      <TSelect :model-value="h.target ?? null" :items="targetItems" size="sm" :disabled="disabled"
        :placeholder="targetItems.length ? 'Choose one' : action.target === 'variable' ? 'No page variables yet' : action.target === 'dataItem' ? 'No data items it can read' : 'No components'"
        @update:model-value="chooseTarget" />
    </TFormField>

    <!-- Control component: the method and its values. -->
    <template v-if="h.action === 'controlComponent' && targetType">
      <TFormField label="Method" :description="method?.description" class="mb-0">
        <TSelect :model-value="h.method ?? null" :items="methodItems" size="sm" :disabled="disabled" placeholder="Choose one"
          @update:model-value="m => set({ method: m == null ? null : String(m), params: {} })" />
      </TFormField>
      <TFormField v-for="p in method?.parameters ?? []" :key="p.name" :label="p.label" :required="p.required" class="mb-0">
        <TSelect v-if="choosesStep(p)" :model-value="text(params[p.name]) || null" :items="stepItems" size="sm" :disabled="disabled"
          @update:model-value="v => setParam(p.name, v == null ? undefined : String(v))" />
        <TInputNumber v-else-if="p.kind === 'Number'" :model-value="typeof params[p.name] === 'number' ? params[p.name] as number : null" size="sm" :disabled="disabled"
          @update:model-value="v => setParam(p.name, v ?? undefined, true)" />
        <TSwitch v-else-if="p.kind === 'Boolean'" :model-value="params[p.name] === true" :disabled="disabled" class="mb-0"
          @update:model-value="v => setParam(p.name, v ? true : undefined)" />
        <ExpressionInput v-else :model-value="text(params[p.name])" :from="component" :multiline="p.kind === 'Markdown'" :disabled="disabled"
          :aria-label="p.label" @update:model-value="v => setParam(p.name, v, true)" />
      </TFormField>
    </template>

    <!-- Set variable: a value of the variable's type. -->
    <TFormField v-if="h.action === 'setVariable' && variable" label="Value" class="mb-0"
      :error="!variableExpression && (variable.type === 'list' || variable.type === 'object') ? jsonProblem(rawJson) ?? undefined : undefined">
      <template #label>
        <span class="d-flex align-items-center">Value<TButton v-if="variable.type !== 'text'" size="sm" :variant="variableExpression ? 'soft' : 'ghost'" :color="variableExpression ? 'primary' : 'neutral'" icon="math-function" square
          class="fx-toggle ms-auto" :title="variableExpression ? 'Back to a value' : 'Use an expression ({{ }})'" :aria-pressed="variableExpression" :disabled="disabled"
          @click.prevent="toggleVariableFx" /></span>
      </template>
      <ExpressionInput v-if="variableExpression" :model-value="variableBound ? text(params.value) : ''" :from="component" whole :kind="variableKind"
        placeholder="{{ … }}" :disabled="disabled" aria-label="Value" @update:model-value="v => setParam('value', v.trim() ? v : undefined, true)" />
      <TInputNumber v-else-if="variable.type === 'number'" :model-value="typeof params.value === 'number' ? params.value : null" size="sm" :disabled="disabled"
        @update:model-value="v => setParam('value', v ?? undefined, true)" />
      <TSwitch v-else-if="variable.type === 'boolean'" :model-value="params.value === true" :disabled="disabled" class="mb-0"
        :label="params.value === true ? 'Yes' : 'No'" @update:model-value="v => set({ params: { value: !!v } })" />
      <TInput v-else-if="variable.type === 'list' || variable.type === 'object'" :model-value="rawJson" size="sm" class="font-monospace" :disabled="disabled"
        :placeholder="variable.type === 'list' ? '[1, 2, 3]' : '{ &quot;id&quot;: 42 }'" @update:model-value="v => setJson(String(v ?? ''))" />
      <ExpressionInput v-else :model-value="text(params.value)" :from="component" :disabled="disabled" aria-label="Value"
        @update:model-value="v => setParam('value', v, true)" />
    </TFormField>

    <!-- Go to: a page (with its address values) or a URL. -->
    <template v-if="h.action === 'goTo'">
      <TTabs :model-value="goesTo" :items="[{ label: 'A page', value: 'page' }, { label: 'A URL', value: 'url' }]" variant="segmented" size="sm"
        :class="{ 'pe-none opacity-50': disabled }" @update:model-value="chooseGoTo" />
      <template v-if="goesTo === 'page'">
        <TFormField label="Page" class="mb-0">
          <TSelect :model-value="text(params.page) || null" :items="pageItems" size="sm" :disabled="disabled" placeholder="Choose a page"
            @update:model-value="v => set({ params: { ...(params.newTab === true ? { newTab: true } : {}), ...(v == null ? {} : { page: String(v) }) } })" />
        </TFormField>
        <TFormField v-for="p in targetPage?.params ?? []" :key="p.name" :label="`?${p.name}=`" :description="`${typeHint[p.type] ?? p.type}${p.default ? `; ${p.default} when left empty` : ''}`" class="mb-0">
          <ExpressionInput :model-value="text(addressValues[p.name])" :from="component" :disabled="disabled" :aria-label="p.name"
            @update:model-value="v => setAddressValue(p.name, v)" />
        </TFormField>
        <div v-for="name in Object.keys(addressValues).filter(k => !(targetPage?.params ?? []).some(p => p.name.toLowerCase() === k.toLowerCase()))" :key="name"
          class="small text-danger">{{ targetPage?.name ?? 'The page' }}'s address takes no value {{ name }}.
          <TButton size="sm" variant="link" label="Remove it" :disabled="disabled" @click="setAddressValue(name, '')" /></div>
      </template>
      <TFormField v-else label="URL" :error="urlProblem ?? undefined" class="mb-0">
        <ExpressionInput :model-value="text(params.url)" :from="component" :disabled="disabled" placeholder="https://… or /apps/…" aria-label="URL"
          @update:model-value="(v: string) => setParam('url', v, true)" />
      </TFormField>
      <TSwitch :model-value="params.newTab === true" label="In a new tab" :disabled="disabled" class="mb-0" @update:model-value="v => setParam('newTab', v ? true : undefined)" />
    </template>

    <!-- Show notification. -->
    <template v-if="h.action === 'showNotification'">
      <TFormField label="Title" class="mb-0">
        <ExpressionInput :model-value="text(params.title)" :from="component" aria-label="Title" :disabled="disabled" @update:model-value="v => setParam('title', v, true)" />
      </TFormField>
      <TFormField label="Message" class="mb-0">
        <ExpressionInput :model-value="text(params.message)" :from="component" multiline aria-label="Message" :disabled="disabled" @update:model-value="v => setParam('message', v, true)" />
      </TFormField>
      <div class="d-flex gap-2">
        <TFormField label="Look" class="mb-0 flex-fill">
          <TSelect :model-value="text(params.look) || 'neutral'" :items="lookItems" size="sm" :disabled="disabled" @update:model-value="chooseLook" />
        </TFormField>
        <TFormField label="Stays" class="mb-0 flex-fill">
          <TSelect :model-value="typeof params.duration === 'number' ? params.duration : 5" :items="durationItems" size="sm" :disabled="disabled"
            @update:model-value="v => setParam('duration', v === 5 ? undefined : Number(v))" />
        </TFormField>
      </div>
      <template v-if="params.look === 'custom'">
        <PropertyField v-if="customField('icon')" :definition="customField('icon')!" :value="params.icon" :component="component" :disabled="disabled"
          @change="v => setParam('icon', v)" />
        <PropertyField v-if="customField('color')" :definition="customField('color')!" :value="params.color ?? 'primary'" :component="component" :disabled="disabled"
          @change="v => setParam('color', v === 'primary' ? undefined : v)" />
      </template>
    </template>

    <!-- Run script. -->
    <template v-if="h.action === 'runScript'">
      <TFormField label="Script" required class="mb-0"
        description="JavaScript, run in a sandbox (the body of an async function): await gears.get, call, set, refresh, read, notify and goTo; return a value for Then.">
        <CodeField :model-value="text(params.script)" language="javascript" :completions="scriptCompletions" label="Script"
          :title="`${component?.name ?? 'The page'}: ${h.event || 'handler'} script`" height="14rem" reference="scripts"
          :read-only="disabled" @update:model-value="(v: string) => setParam('script', v, true)" />
      </TFormField>
      <TFormField label="Result in" class="mb-0" description="A variable its return value goes in, before Then runs.">
        <TSelect :model-value="text(params.result) || null" :items="resultItems" size="sm" placeholder="None" :disabled="disabled"
          @update:model-value="v => setParam('result', v == null ? undefined : String(v))" />
      </TFormField>
    </template>

    <!-- Run automation (decision 42). -->
    <template v-if="h.action === 'runAutomation'">
      <TFormField label="Automation" required class="mb-0"
        description="A pipeline or workflow with a Page action trigger, as built to Development (one started by a file or a schedule needs a Page action trigger too). The server runs it as the person, if their role is at least the trigger's.">
        <TSelect :model-value="text(params.name) ? `${text(params.kind) || 'workflow'}:${text(params.name)}` : null" :items="automationItems" size="sm"
          placeholder="Choose one" :disabled="disabled" aria-label="Automation" @update:model-value="chooseAutomation" />
      </TFormField>
      <TFormField label="Rows" class="mb-0" description="The rows it runs on, such as a table's selected rows. A pipeline gets an item per row.">
        <ExpressionInput :model-value="text(params.rows)" :from="component" placeholder="{{ table1.selectedRows }}" aria-label="Rows" :disabled="disabled"
          @update:model-value="v => setParam('rows', v, true)" />
      </TFormField>
      <TFormField label="The rows' model" class="mb-0" description="For a pipeline: each row's Id is then its source record, for lineage.">
        <TInput :model-value="text(params.model)" size="sm" placeholder="Order" :disabled="disabled" aria-label="The rows' model"
          @update:model-value="v => setParam('model', String(v ?? ''), true)" />
      </TFormField>
      <TFormField v-if="text(params.kind) !== 'pipeline'" label="Result in" class="mb-0" description="A variable the workflow's result goes in, before Then runs.">
        <TSelect :model-value="text(params.result) || null" :items="resultItems" size="sm" placeholder="None" :disabled="disabled"
          @update:model-value="v => setParam('result', v == null ? undefined : String(v))" />
      </TFormField>
    </template>

    <!-- Confirm. -->
    <template v-if="h.action === 'confirm'">
      <TFormField label="Title" class="mb-0">
        <ExpressionInput :model-value="text(params.title)" :from="component" placeholder="Are you sure?" aria-label="Title" :disabled="disabled" @update:model-value="v => setParam('title', v, true)" />
      </TFormField>
      <TFormField label="Message" required class="mb-0">
        <ExpressionInput :model-value="text(params.message)" :from="component" multiline aria-label="Message" :disabled="disabled" @update:model-value="v => setParam('message', v, true)" />
      </TFormField>
      <div class="d-flex gap-2">
        <TFormField label="OK label" class="mb-0 flex-fill">
          <TInput :model-value="text(params.okLabel)" size="sm" placeholder="OK" :disabled="disabled" @update:model-value="v => setParam('okLabel', String(v ?? ''), true)" />
        </TFormField>
        <TFormField label="Cancel label" class="mb-0 flex-fill">
          <TInput :model-value="text(params.cancelLabel)" size="sm" placeholder="Cancel" :disabled="disabled" @update:model-value="v => setParam('cancelLabel', String(v ?? ''), true)" />
        </TFormField>
      </div>
    </template>

    <!-- Copy to clipboard. -->
    <TFormField v-if="h.action === 'copyToClipboard'" label="Text" required class="mb-0">
<ExpressionInput :model-value="text(params.text)" :from="component" multiline aria-label="Text" :disabled="disabled" @update:model-value="v => setParam('text', v, true)" />
    </TFormField>

    <!-- Download. -->
    <template v-if="h.action === 'download'">
      <MediaSourceField :definition="fileDefinition" :value="params.src" any-file :disabled="disabled" @change="v => setParam('src', v)" />
      <TFormField label="File name" description="What it's saved as; the file's own name when left empty." class="mb-0">
        <ExpressionInput :model-value="text(params.fileName)" :from="component" aria-label="File name" :disabled="disabled" @update:model-value="v => setParam('fileName', v, true)" />
      </TFormField>
    </template>

    <TFormField label="Only when" class="mb-0" description="An expression: it runs only when its value is set (not empty, 0, false or null).">
      <ExpressionInput :model-value="h.when ?? ''" :from="component" whole kind="Boolean" placeholder="{{ ordersTable.selectedRow }}" :disabled="disabled"
        aria-label="Only when" @update:model-value="v => set({ when: v.trim() || null }, 'when')" />
    </TFormField>
    <TFormField v-if="showsDebounce" label="Debounce" class="mb-0"
      description="Waits for this many milliseconds of quiet, then runs once (for typing). It runs apart from the handlers around it.">
      <TInputNumber :model-value="h.debounce ?? null" size="sm" :min="0" :max="10000" :step="100" placeholder="None" :disabled="disabled"
        @update:model-value="v => set({ debounce: v ? Math.round(v) : null }, 'debounce')" />
    </TFormField>

    <template v-if="nests && action">
      <div class="handler-after">
        <div class="handler-after-title">Then<span v-if="isConfirm" class="text-secondary fw-normal"> (on OK)</span></div>
        <HandlerList :handlers="h.onSuccess ?? []" :type="null" :component="component" :items="items" :level="level + 1" :disabled="disabled"
          @change="(next, coalesce) => set({ onSuccess: next }, coalesce && `then.${coalesce}`)" />
      </div>
      <div v-if="action.canFail" class="handler-after">
        <div class="handler-after-title">If it fails<span v-if="isConfirm" class="text-secondary fw-normal"> (on Cancel)</span></div>
        <HandlerList :handlers="h.onFailure ?? []" :type="null" :component="component" :items="items" :level="level + 1" :disabled="disabled"
          @change="(next, coalesce) => set({ onFailure: next }, coalesce && `failed.${coalesce}`)" />
      </div>
    </template>
  </div>
</template>

<style scoped>
.handler-editor { display: flex; flex-direction: column; gap: 0.5rem; padding: 0.5rem; border-top: 1px solid var(--tblr-border-color); background: var(--tblr-bg-surface-secondary); }
.handler-after { display: flex; flex-direction: column; gap: 0.375rem; padding-left: 0.5rem; border-left: 2px solid var(--tblr-border-color); }
.handler-after-title { font-size: 0.75rem; font-weight: 600; }
.fx-toggle { width: 1.5rem; height: 1.5rem; padding: 0; }
</style>
