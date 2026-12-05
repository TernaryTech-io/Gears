<script setup lang="ts">
// A field that takes {{ }} expressions, in the inspector: typing {{ closes it, names are completed
// inside it (the page's components and their values, data items, variables, page, user, app, and
// the functions), and the current value shows under it, worked out with the page as it opens (as
// the canvas shows it), or what's wrong with it.
import { computed, nextTick, ref } from 'vue'
import type { DataItem, ModuleDocument, PageComponent } from '../../api'
import { useBuilder } from './builder'
import { vFloating } from '../../floating'
import { fieldsFor, usePageData, visibleItems } from './pageData'
import { ExpressionError, FUNCTIONS, GLOBALS, asKind, completionAt, display, evaluateText, hasExpression, namesIn, read, recordCompletionAt } from './expressions'

const props = withDefaults(defineProps<{
  modelValue: string
  /** Where it's used: the data items it can read are this component's (the page's when null). */
  from?: PageComponent | null
  /** One expression and nothing else (a yes/no, a number, Only when). */
  whole?: boolean
  /** The property's kind, for its current value (a yes/no shows true or false). */
  kind?: string
  multiline?: boolean
  placeholder?: string
  disabled?: boolean
  ariaLabel?: string
  /** Show the current value even without {{ }} (no: plain text is just text). */
  alwaysPreview?: boolean
  /** In the expand dialog: a tall field, without its own Expand. */
  expanded?: boolean
}>(), { from: null, whole: false, kind: undefined, multiline: false, placeholder: undefined, disabled: false, ariaLabel: undefined, alwaysPreview: false, expanded: false })
const emit = defineEmits<{ 'update:modelValue': [value: string]; done: [] }>()
/** Expand: the same field in a dialog with room to write it, changing the value as it's typed. */
const expanding = ref(false)
const large = ref<{ focus: () => void } | null>(null)
const builder = useBuilder()
const data = usePageData()
const field = ref<HTMLInputElement | HTMLTextAreaElement | null>(null)

// ---- What names there are ----
interface Suggestion { label: string; detail: string; insert: string; description?: string }
const items = computed(() => (props.from ? visibleItems(builder.page.value).get(props.from.id) : null) ?? builder.page.value.data ?? [])
const components = computed(() => [...builder.all()].map(l => l.component))
const typeLabel: Record<string, string> = { text: 'text', number: 'number', boolean: 'yes/no', date: 'date', list: 'list', object: 'object' }

// In a List view's template (or its own handlers): its row, item and index, and the row's fields.
const list = computed(() => (props.from ? builder.listAround(props.from.id) : null))
const listItem = computed(() => {
  const binding = list.value?.props?.data
  const name = binding && typeof binding === 'object' && !Array.isArray(binding) && typeof binding.item === 'string' ? binding.item : null
  return name && list.value ? (visibleItems(builder.page.value).get(list.value.id) ?? []).find(i => i.name === name) ?? null : null
})

// ---- Records, forms and modules (Page-Records-Plan step 5): what their values hold ----
/** A data item's (or a model's) fields, as suggestions. */
const fieldSuggestions = (item: Pick<DataItem, 'source' | 'model' | 'query'> | null | undefined): Suggestion[] =>
  item ? fieldsFor(data?.schema.value ?? null, item).map(f => ({ label: f.name, detail: String(f.type).toLowerCase(), insert: f.name })) : []
/**
 * What a row of a data item holds, `rest` deep: its fields and the relations it includes
 * (Related-Records-Plan step 3); then an included record's fields, or a list's length.
 */
function recordPath(item: DataItem | null | undefined, rest: string[]): Suggestion[] {
  if (!item) return []
  const includes = item.query ? [] : data?.schema.value?.sources.find(s => s.name === (item.source ?? null))?.models.find(m => m.name === item.model)?.includes ?? []
  const chosen = includes.filter(i => (item.include ?? []).includes(i.name))
  if (!rest.length)
    return [...fieldSuggestions(item), ...chosen.flatMap(i => i.many
      ? [{ label: i.name, detail: `${i.target} list`, insert: i.name, description: `Its ${i.target} records, at most 100.` },
        { label: `${i.name}More`, detail: 'yes/no', insert: `${i.name}More`, description: `Whether it has more ${i.target} records than ${i.name} holds.` }]
      : [{ label: i.name, detail: i.target, insert: i.name, description: `Its ${i.target} record (null when there's none).` }])]
  const relation = rest.length === 1 ? chosen.find(i => i.name === rest[0]) : null
  if (!relation) return []
  return relation.many ? [{ label: 'length', detail: 'number', insert: 'length' }]
    : fieldSuggestions({ source: item.source ?? null, model: relation.target, query: null })
}
/** The data item a component reads (a table, a form, a list), among the items it can read. */
function boundItem(component: PageComponent, readable: DataItem[]): DataItem | null {
  const binding = component.props?.data
  const name = binding && typeof binding === 'object' && !Array.isArray(binding) && typeof binding.item === 'string' ? binding.item : null
  return name ? readable.find(i => i.name === name) ?? null : null
}
/** A module's components, inside containers too. */
function moduleComponents(module: ModuleDocument): PageComponent[] {
  const found: PageComponent[] = []
  const walk = (list: PageComponent[] | undefined) => {
    for (const c of list ?? []) {
      found.push(c)
      Object.values(c.slots ?? {}).forEach(walk)
    }
  }
  walk(module.components)
  return found
}
/** The values a row, a point, a form's values or record are: the fields of what the component reads. */
const ROW_MEMBERS = ['selectedRow', 'selectedPoint', 'selectedItem', 'values', 'record']
/**
 * What's under a component's name: its state; a row's (or a form's values' and record's) fields; a
 * module's components, and then theirs. `readable` are the data items it can read; `named` finds
 * the components where it is (the page's, or a module's).
 */
function componentPath(component: PageComponent, rest: string[], readable: DataItem[], depth = 0): Suggestion[] {
  if (component.type === 'module') {
    const module = builder.moduleNamed(component.props?.module)
    if (!module || depth > 3) return rest.length ? [] : [{ label: 'hidden', detail: 'yes/no', insert: 'hidden' }]
    const inside = moduleComponents(module)
    if (!rest.length)
      return [{ label: 'hidden', detail: 'yes/no', insert: 'hidden', description: 'Whether it\'s hidden.' },
        ...inside.map(c => ({ label: c.name, detail: `${builder.types.get(c.type)?.label ?? c.type} in ${module.name}`, insert: c.name }))]
    const child = inside.find(c => c.name.toLowerCase() === rest[0]!.toLowerCase())
    return child ? componentPath(child, rest.slice(1), module.data ?? [], depth + 1) : []
  }
  const state = builder.types.get(component.type)?.state ?? []
  if (!rest.length) return state.map(s => ({ label: s.name, detail: typeLabel[s.type] ?? s.type, insert: s.name, description: s.description }))
  if (rest.length >= 1 && ROW_MEMBERS.includes(rest[0]!)) return recordPath(boundItem(component, readable), rest.slice(1))
  return []
}

function suggestionsFor(path: string[]): Suggestion[] {
  if (path.length >= 1 && path[0] === 'item' && list.value) return recordPath(listItem.value, path.slice(1))
  if (!path.length) {
    return [
      ...(list.value ? [
        { label: 'item', detail: `${list.value.name}'s row`, insert: 'item', description: 'The row this repetition shows: item.Subject.' },
        { label: 'index', detail: 'number', insert: 'index', description: 'Its place on the page, 0 first.' }
      ] : []),
      ...components.value.map(c => ({ label: c.name, detail: builder.types.get(c.type)?.label ?? c.type, insert: c.name })),
      ...items.value.map(i => ({ label: i.name, detail: 'Data item', insert: i.name })),
      ...(builder.page.value.variables ?? []).map(v => ({ label: v.name, detail: `Variable · ${typeLabel[v.type] ?? v.type}`, insert: v.name })),
      ...Object.entries(GLOBALS).map(([name, g]) => ({ label: name, detail: 'Gears', insert: name, description: g.description })),
      ...FUNCTIONS.map(f => ({ label: f.signature, detail: 'Function', insert: `${f.name}(`, description: f.description }))
    ]
  }
  const [root, ...rest] = path as [string, ...string[]]
  const global = GLOBALS[root]
  if (global) {
    if (!rest.length) return global.members.map(m => ({ label: m.name, detail: '', insert: m.name, description: m.description }))
    if (root === 'page' && rest.length === 1 && rest[0] === 'params')
      return (builder.page.value.params ?? []).map(p => ({ label: p.name, detail: typeLabel[p.type] ?? p.type, insert: p.name }))
    // The page's record: its item's fields.
    if (root === 'page' && rest.length >= 1 && rest[0] === 'record')
      return recordPath((builder.page.value.data ?? []).find(i => i.one && i.pageRecord), rest.slice(1))
    return []
  }
  const component = components.value.find(c => c.name.toLowerCase() === root.toLowerCase())
  // A component: its state, a row's or a form's fields, a module's components.
  if (component) return componentPath(component, rest, visibleItems(builder.page.value).get(component.id) ?? builder.page.value.data ?? [])
  const item = items.value.find(i => i.name === root)
  if (item) {
    if (!rest.length) return builder.catalog.dataItem.state.map(s => ({ label: s.name, detail: typeLabel[s.type] ?? s.type, insert: s.name, description: s.description }))
    // One record's: its fields.
    if (rest.length >= 1 && rest[0] === 'record' && item.one) return recordPath(item, rest.slice(1))
    return []
  }
  // A variable (or deeper in anything): the keys its value has as the page opens.
  let value: unknown = builder.previewName(root, props.from)
  for (const key of rest) value = value && typeof value === 'object' && !Array.isArray(value) ? (value as Record<string, unknown>)[key] : undefined
  if (Array.isArray(value)) return [{ label: 'length', detail: 'number', insert: 'length' }]
  return value && typeof value === 'object' ? Object.keys(value).map(k => ({ label: k, detail: '', insert: k })) : []
}

/**
 * Inside a record() call (Related-Records-Plan step 4): a model's name (the Project Database's,
 * then its databases'), a database's name for its third value, or after it, the model's fields.
 */
function recordSuggestions(spot: NonNullable<ReturnType<typeof recordCompletionAt>>): Suggestion[] {
  const sources = (data?.schema.value?.sources ?? []).filter(s => s.kind === 'Database')
  if (spot.kind === 'model')
    return sources.flatMap(s => s.models.map(m => ({ label: m.name, detail: s.label, insert: m.name,
      description: s.name ? `Add its data source as the third value: record('${m.name}', id, '${s.name}').` : undefined })))
  if (spot.kind === 'source')
    return sources.filter(s => s.name && s.models.some(m => m.name === spot.model)).map(s => ({ label: s.name!, detail: 'Database', insert: s.name! }))
  return fieldSuggestions({ source: spot.source, model: spot.model, query: null })
}

// ---- Completion ----
const open = ref(false)
const active = ref(0)
const at = ref<{ from: number; to: number } | null>(null)
const suggestions = ref<Suggestion[]>([])
function update() {
  const el = field.value
  if (!el || props.disabled) return close()
  const caret = el.selectionStart ?? 0
  const inRecord = recordCompletionAt(el.value, caret)
  const spot = inRecord ?? completionAt(el.value, caret)
  if (!spot) return close()
  const partial = spot.partial.toLowerCase()
  const found = (inRecord ? recordSuggestions(inRecord) : suggestionsFor((spot as { path: string[] }).path))
    .filter(s => s.insert.toLowerCase().startsWith(partial) || (partial.length > 1 && s.insert.toLowerCase().includes(partial)))
    .sort((a, b) => Number(!a.insert.toLowerCase().startsWith(partial)) - Number(!b.insert.toLowerCase().startsWith(partial)) || (partial ? a.insert.length - b.insert.length : 0))
    .slice(0, 50)
  // Nothing to offer, or the name is typed out already.
  if (!found.length || (found.length === 1 && found[0]!.insert === spot.partial)) return close()
  suggestions.value = found
  at.value = { from: spot.from, to: caret }
  active.value = Math.min(active.value, found.length - 1)
  open.value = true
}
function close() {
  open.value = false
  active.value = 0
}
async function accept(s: Suggestion) {
  const el = field.value
  if (!el || !at.value) return
  const text = el.value
  const next = text.slice(0, at.value.from) + s.insert + text.slice(at.value.to)
  const caret = at.value.from + s.insert.length
  emit('update:modelValue', next)
  close()
  await nextTick()
  el.value = next
  el.focus()
  el.setSelectionRange(caret, caret)
}

async function onInput(event: Event) {
  const el = event.target as HTMLInputElement | HTMLTextAreaElement
  let text = el.value
  let caret = el.selectionStart ?? text.length
  // {{ typed: it's closed, with the caret inside.
  if (text.slice(caret - 2, caret) === '{{' && (event as InputEvent).inputType?.startsWith('insert') && !/^\s*}}/.test(text.slice(caret))) {
    text = `${text.slice(0, caret)}  }}${text.slice(caret)}`
    caret += 1
    el.value = text
    el.setSelectionRange(caret, caret)
  }
  emit('update:modelValue', text)
  await nextTick()
  update()
}
function onKeydown(event: KeyboardEvent) {
  if (!open.value) {
    if (event.key === ' ' && event.ctrlKey) {
      event.preventDefault()
      update()
    } else if (event.key === 'Enter' && props.expanded && (!props.multiline || event.ctrlKey)) {
      // Expanded from a one-line field, Enter is Done (it takes no new lines); Ctrl+Enter always is.
      event.preventDefault()
      emit('done')
    }
    return
  }
  if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
    event.preventDefault()
    const n = suggestions.value.length
    active.value = (active.value + (event.key === 'ArrowDown' ? 1 : n - 1)) % n
  } else if (event.key === 'Enter' || event.key === 'Tab') {
    event.preventDefault()
    void accept(suggestions.value[active.value]!)
  } else if (event.key === 'Escape') {
    event.preventDefault()
    // Closes the suggestions, not the dialog around it.
    event.stopPropagation()
    close()
  }
}

/** The caret to the end of the field (the dialog's, as it opens). */
function focus() {
  const el = field.value
  if (!el) return
  el.focus()
  el.setSelectionRange(el.value.length, el.value.length)
}
defineExpose({ focus })

// ---- The current value, or what's wrong ----
const known = computed(() => new Set([
  ...components.value.map(c => c.name.toLowerCase()), ...items.value.map(i => i.name.toLowerCase()),
  ...(builder.page.value.variables ?? []).map(v => v.name.toLowerCase()), ...Object.keys(GLOBALS),
  // In a List or Grid view's template (or its own handlers): its row.
  ...(list.value ? ['item', 'index'] : [])
]))
const result = computed<{ problem: string } | { value: string; type: string } | null>(() => {
  const text = props.modelValue
  if (!hasExpression(text) && !(props.alwaysPreview && text)) return null
  try {
    const template = read(text)
    if (props.whole && !template.whole) return { problem: 'It must be one expression and nothing else, such as {{ ordersTable.selectedRow }}.' }
    const missing = namesIn(text).find(n => !known.value.has(n.toLowerCase()))
    if (missing) {
      const elsewhere = [...builder.page.value.data ?? [], ...components.value.flatMap(c => c.data ?? [])].some(i => i.name === missing)
      return { problem: elsewhere ? `${missing} isn't available here: it's in another container's data.` : FUNCTIONS.some(f => f.name === missing)
        ? `${missing} is a function: call it, as ${FUNCTIONS.find(f => f.name === missing)!.signature}.` : `There's no component, data item or variable named ${missing}.` }
    }
    let v = evaluateText(text, name => builder.previewName(name, props.from))
    if (props.kind) v = asKind(props.kind, v)
    const type = v === null || v === undefined ? 'null' : Array.isArray(v) ? 'list' : typeof v === 'object' ? 'object' : typeof v === 'boolean' ? 'yes/no' : typeof v
    const shown = typeof v === 'string' ? JSON.stringify(v) : display(v) || 'null'
    return { value: shown.length > 200 ? `${shown.slice(0, 199)}…` : shown, type }
  } catch (e) {
    return { problem: e instanceof ExpressionError ? e.message.charAt(0).toUpperCase() + e.message.slice(1) : String(e) }
  }
})
</script>

<template>
  <div class="expression-input">
    <div class="position-relative">
      <textarea v-if="multiline || expanded" ref="field" :value="modelValue" :rows="expanded ? 12 : 2" :placeholder="placeholder" :disabled="disabled" :aria-label="ariaLabel"
        :class="['form-control form-control-sm font-monospace expression-field', { 'is-invalid': result && 'problem' in result, 'expression-expanded': expanded, 'expression-expandable': !expanded }]"
        spellcheck="false" autocomplete="off" role="combobox" :aria-expanded="open" @input="onInput" @keydown="onKeydown" @click="update" @blur="close" />
      <input v-else ref="field" type="text" :value="modelValue" :placeholder="placeholder" :disabled="disabled" :aria-label="ariaLabel"
        :class="['form-control form-control-sm font-monospace expression-field expression-expandable', { 'is-invalid': result && 'problem' in result }]" spellcheck="false" autocomplete="off"
        role="combobox" :aria-expanded="open" @input="onInput" @keydown="onKeydown" @click="update" @blur="close">
      <button v-if="!expanded && !disabled" type="button" class="expression-expand" :title="`Expand ${ariaLabel ?? 'the field'}`"
        :aria-label="`Expand ${ariaLabel ?? 'the field'}`" @mousedown.prevent @click="expanding = true">
        <TIcon name="arrows-maximize" />
      </button>
      <div v-if="open" v-floating="'end'" class="dropdown-menu show expression-menu" role="listbox">
        <button v-for="(s, i) in suggestions" :key="s.label" type="button" role="option" :aria-selected="i === active"
          :class="['dropdown-item expression-option', { active: i === active }]" :title="s.description" @mousedown.prevent="accept(s)">
          <span class="font-monospace text-truncate">{{ s.label }}</span>
          <span class="expression-detail">{{ s.detail }}</span>
        </button>
      </div>
    </div>
    <div v-if="result" :class="['expression-result', { 'text-danger': 'problem' in result }]">
      <template v-if="'problem' in result">{{ result.problem }}</template>
      <template v-else><span class="expression-type">{{ result.type }}</span> <code class="text-reset">{{ result.value }}</code></template>
    </div>
    <TModal v-if="!expanded" v-model:open="expanding" :title="ariaLabel ?? 'Expression'" size="lg" @after-enter="large?.focus()">
      <ExpressionInput v-if="expanding" :model-value="modelValue" :from="from" :whole="whole" :kind="kind" :multiline="multiline" :placeholder="placeholder"
        :aria-label="ariaLabel" :always-preview="alwaysPreview" ref="large" expanded @update:model-value="v => emit('update:modelValue', v)" @done="expanding = false" />
      <template #footer>
        <span class="me-auto small text-secondary">Ctrl+Space suggests names; {{ multiline ? 'Ctrl+Enter' : 'Enter' }} is Done.</span>
        <TButton label="Done" @click="expanding = false" />
      </template>
    </TModal>
  </div>
</template>

<style scoped>
.expression-input { display: flex; flex-direction: column; gap: 0.2rem; min-width: 0; }
.expression-field { font-size: 0.75rem; }
textarea.expression-field { resize: vertical; min-height: 3.5rem; }
.expression-expandable { padding-right: 1.75rem; }
/* The red border says it's wrong; its icon would sit under Expand. */
.expression-expandable.is-invalid { background-image: none; }
.expression-expand { position: absolute; top: 0.125rem; right: 0.125rem; display: flex; align-items: center; justify-content: center; width: 1.5rem; height: 1.5rem;
  padding: 0; border: 0; border-radius: var(--tblr-border-radius-sm); background: transparent; color: var(--tblr-secondary); font-size: 0.875rem; opacity: 0.6; }
.expression-expand:hover, .expression-expand:focus-visible, .expression-input:focus-within .expression-expand { opacity: 1; }
.expression-expand:hover { background: var(--tblr-bg-surface-secondary); color: var(--tblr-body-color); }
textarea.expression-expanded { font-size: 0.8125rem; min-height: 14rem; }
.expression-menu { position: absolute; top: 100%; right: 0; left: auto; min-width: 100%; width: max-content; max-width: 20rem; max-height: 15rem; overflow-y: auto; z-index: 1060; margin-top: 2px; padding: 0.25rem 0; }
.expression-option { display: flex; align-items: center; gap: 0.5rem; padding: 0.25rem 0.5rem; font-size: 0.75rem; }
.expression-detail { margin-left: auto; color: var(--tblr-secondary); font-size: 0.6875rem; white-space: nowrap; }
.expression-option.active .expression-detail { color: inherit; }
.expression-result { font-size: 0.6875rem; color: var(--tblr-secondary); overflow-wrap: anywhere; }
.expression-type { text-transform: uppercase; letter-spacing: 0.02em; font-size: 0.625rem; }
</style>
