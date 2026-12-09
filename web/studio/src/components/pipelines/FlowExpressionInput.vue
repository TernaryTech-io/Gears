<script setup lang="ts">
// A workflow or pipeline field that takes {{ }} (Trigger-Models-Plan step 8): typing {{ closes it,
// the input's names are completed inside it (into lists and objects too: rows[0].Name) with the
// functions, Insert field lists the input's fields, and under it shows its value worked out on the
// first input item, or what's wrong. The input is what the node gets: the last execution of the
// steps before it, else its trigger's test data, else its model's shape. Without one, only the
// functions are offered, and it says how to get one.
import { computed, nextTick, ref } from 'vue'
import { useRoute } from 'vue-router'
import type { DropdownItem } from '@ternarytech-io/gears-ui'
import type { PageDataSchema } from '../../api'
import { projectSchema } from '../pages/pageData'
import { vFloating } from '../../floating'
import { ExpressionError, FUNCTIONS, display, evaluateText, hasExpression, namesIn, read, recordCompletionAt } from '../pages/expressions'

const props = withDefaults(defineProps<{
  modelValue: string
  /** The first input item's values; null when there's none to go by. */
  sample?: Record<string, unknown> | null
  multiline?: boolean
  /** A long message (an email's body): plain text, taller. */
  message?: boolean
  rows?: number
  placeholder?: string
  disabled?: boolean
  ariaLabel?: string
  invalid?: boolean
  /** In the expand dialog: a tall field, without its own Expand. */
  expanded?: boolean
}>(), { sample: null, multiline: true, message: false, rows: 2, placeholder: undefined, disabled: false, ariaLabel: undefined, invalid: false, expanded: false })
const emit = defineEmits<{ 'update:modelValue': [value: string]; done: [] }>()
/** Expand: the same field in a dialog with room to write it, changing the value as it's typed. */
const expanding = ref(false)
const large = ref<{ focus: () => void } | null>(null)
const field = ref<HTMLTextAreaElement | null>(null)

interface Suggestion { label: string; detail: string; insert: string; description?: string }
const kindOf = (v: unknown) => v === null || v === undefined ? 'empty' : Array.isArray(v) ? 'list' : typeof v === 'object' ? 'object'
  : typeof v === 'boolean' ? 'yes/no' : typeof v === 'number' ? 'number' : 'text'

/** The item's value by name: exact, then ignoring case, as the server reads it. */
function named(name: string): unknown {
  const values = props.sample ?? {}
  if (name in values) return values[name]
  const key = Object.keys(values).find(k => k.toLowerCase() === name.toLowerCase())
  return key ? values[key] : undefined
}

// ---- Where the caret is: the path typed inside {{ }} (names, .name and [0]) and the name being typed ----
type Segment = string | number
function spotAt(text: string, caret: number): { path: Segment[]; partial: string; from: number } | null {
  const open = text.lastIndexOf('{{', caret)
  if (open < 0 || text.lastIndexOf('}}', caret - 1) > open) return null
  const before = text.slice(open + 2, caret)
  if ((before.match(/'/g)?.length ?? 0) % 2 || (before.match(/"/g)?.length ?? 0) % 2) return null
  const chain = /((?:[\p{L}_$][\p{L}\p{N}_$]*|\[\d+\]|\.)*)$/u.exec(before)?.[1] ?? ''
  if (/^[.[]/.test(chain)) return null
  const partial = /([\p{L}_$][\p{L}\p{N}_$]*)?$/u.exec(chain)?.[1] ?? ''
  const head = chain.slice(0, chain.length - partial.length)
  // After a name, a dot completes its members; anything else (rows[0] with no dot) isn't completed.
  if (head && !head.endsWith('.')) return null
  const path: Segment[] = []
  for (const m of head.matchAll(/([\p{L}_$][\p{L}\p{N}_$]*)|\[(\d+)\]/gu)) path.push(m[1] ?? Number(m[2]))
  return { path, partial, from: caret - partial.length }
}

/** What's at a path in the input's first item. */
function valueAt(path: Segment[]): unknown {
  let value: unknown = path.length ? named(String(path[0])) : props.sample
  for (const segment of path.slice(1)) {
    if (Array.isArray(value) && typeof segment === 'number') value = value[segment]
    else if (value && typeof value === 'object' && !Array.isArray(value)) value = (value as Record<string, unknown>)[String(segment)]
    else return undefined
  }
  return value
}

/** An object's members as suggestions; a list of objects also as its first item ("rows[0]"). */
function membersOf(value: unknown): Suggestion[] {
  if (!value || typeof value !== 'object' || Array.isArray(value)) return []
  return Object.entries(value as Record<string, unknown>).flatMap(([key, v]) => {
    const own: Suggestion = { label: key, detail: kindOf(v), insert: key, description: example(v) }
    return Array.isArray(v) && v.length && v[0] && typeof v[0] === 'object'
      ? [own, { label: `${key}[0]`, detail: 'its first', insert: `${key}[0]`, description: `The first of ${key}: ${key}[0].name` }]
      : [own]
  })
}
const example = (v: unknown) => {
  const shown = typeof v === 'string' ? JSON.stringify(v) : display(v)
  return shown.length > 80 ? `${shown.slice(0, 79)}…` : shown
}

// ---- record('Model', key) (Related-Records-Plan step 6): the project's models and their fields ----
// What the Page Builder's data offers (the Project Database's and its databases' models), read once
// per project for all the fields (projectSchema), the first time one completes inside record().
const route = useRoute()
const schema = ref<PageDataSchema | null>(null)
function loadSchema() {
  const id = String(route.params.id ?? '')
  if (!id || schema.value) return
  void projectSchema(id).then(found => {
    schema.value = found
    // Offered as soon as they're there.
    if (found && open.value === false && document.activeElement === field.value) update()
  })
}
function recordSuggestions(spot: NonNullable<ReturnType<typeof recordCompletionAt>>): Suggestion[] {
  loadSchema()
  const sources = (schema.value?.sources ?? []).filter(s => s.kind === 'Database')
  if (spot.kind === 'model')
    return sources.flatMap(s => s.models.map(m => ({ label: m.name, detail: s.label, insert: m.name,
      description: s.name ? `Add its data source as the third value: record('${m.name}', id, '${s.name}').` : undefined })))
  if (spot.kind === 'source')
    return sources.filter(s => s.name && s.models.some(m => m.name === spot.model)).map(s => ({ label: s.name!, detail: 'Database', insert: s.name! }))
  return (sources.find(s => s.name === spot.source)?.models.find(m => m.name === spot.model)?.fields ?? [])
    .map(f => ({ label: f.name, detail: String(f.type).toLowerCase(), insert: f.name }))
}

function suggestionsFor(path: Segment[]): Suggestion[] {
  if (!path.length)
    return [...membersOf(props.sample), ...FUNCTIONS.map(f => ({ label: f.signature, detail: 'function', insert: `${f.name}(`, description: f.description }))]
  const value = valueAt(path)
  if (Array.isArray(value)) return [{ label: 'length', detail: 'number', insert: 'length', description: 'How many there are.' }]
  return membersOf(value)
}

// ---- Completion ----
const open = ref(false)
const active = ref(0)
const at = ref<{ from: number; to: number } | null>(null)
const suggestions = ref<Suggestion[]>([])
/** Where the caret last was, for Insert field. */
let caretAt: number | null = null
function update() {
  const el = field.value
  if (!el || props.disabled) return close()
  caretAt = el.selectionStart
  const inRecord = recordCompletionAt(el.value, el.selectionStart ?? 0)
  const spot = inRecord ?? spotAt(el.value, el.selectionStart ?? 0)
  if (!spot) return close()
  const partial = spot.partial.toLowerCase()
  const found = (inRecord ? recordSuggestions(inRecord) : suggestionsFor((spot as { path: Segment[] }).path))
    .filter(s => s.insert.toLowerCase().startsWith(partial) || (partial.length > 1 && s.insert.toLowerCase().includes(partial)))
    .slice(0, 50)
  if (!found.length || (found.length === 1 && found[0]!.insert === spot.partial)) return close()
  suggestions.value = found
  at.value = { from: spot.from, to: el.selectionStart ?? 0 }
  active.value = Math.min(active.value, found.length - 1)
  open.value = true
}
function close() {
  open.value = false
  active.value = 0
}
async function replace(from: number, to: number, insert: string) {
  const el = field.value
  const text = el?.value ?? props.modelValue
  const next = text.slice(0, from) + insert + text.slice(to)
  const caret = from + insert.length
  emit('update:modelValue', next)
  close()
  await nextTick()
  if (!el) return
  el.value = next
  el.focus()
  el.setSelectionRange(caret, caret)
  caretAt = caret
}
const accept = (s: Suggestion) => at.value && replace(at.value.from, at.value.to, s.insert)

async function onInput(event: Event) {
  const el = event.target as HTMLTextAreaElement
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
    } else if (event.key === 'Enter' && event.ctrlKey && props.expanded) {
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
  caretAt = el.value.length
}
defineExpose({ focus })

// ---- Insert field: each of the input's values, by its path ----
const paths = computed(() => {
  const found: { path: string; value: unknown }[] = []
  const walk = (value: unknown, path: string, depth: number) => {
    if (found.length >= 60 || depth > 4) return
    if (value && typeof value === 'object' && !Array.isArray(value)) {
      for (const [k, v] of Object.entries(value as Record<string, unknown>)) walk(v, path ? `${path}.${k}` : k, depth + 1)
    } else if (Array.isArray(value) && value.length && value[0] && typeof value[0] === 'object') {
      walk(value[0], `${path}[0]`, depth + 1)
    } else if (path) found.push({ path, value })
  }
  walk(props.sample, '', 0)
  return found
})
const fieldItems = computed<DropdownItem[][]>(() => [[
  { type: 'label', label: 'Insert a value of the input' },
  ...paths.value.map(p => ({ label: p.path, description: example(p.value), onSelect: () => insertField(p.path) }))
]])
function insertField(path: string) {
  const text = field.value?.value ?? props.modelValue
  const caret = caretAt ?? text.length
  void replace(caret, caret, `{{ ${path} }}`)
}

// ---- Its value on the first input item, or what's wrong ----
const result = computed<{ problem: string } | { value: string; type: string } | { note: string } | null>(() => {
  const text = props.modelValue
  if (!hasExpression(text)) return null
  // Text that doesn't read: its form field says why.
  try { read(text) } catch { return null }
  try {
    if (!props.sample) return { note: 'Execute the steps before it, or give its trigger test data, to see its value here.' }
    const missing = namesIn(text).find(n => named(n) === undefined)
    if (missing)
      return { problem: FUNCTIONS.some(f => f.name === missing) ? `${missing} is a function: call it, as ${FUNCTIONS.find(f => f.name === missing)!.signature}.`
        : `The input has no value named ${missing}${Object.keys(props.sample).length ? `: it has ${Object.keys(props.sample).slice(0, 6).join(', ')}` : ''}.` }
    const v = evaluateText(text, named)
    const shown = typeof v === 'string' ? JSON.stringify(v) : display(v) || 'null'
    return { value: shown.length > 200 ? `${shown.slice(0, 199)}…` : shown, type: kindOf(v) }
  } catch (e) {
    return { problem: e instanceof ExpressionError ? e.message.charAt(0).toUpperCase() + e.message.slice(1) : String(e) }
  }
})
</script>

<template>
  <div class="flow-expression">
    <div class="position-relative">
      <textarea ref="field" :value="modelValue" :rows="expanded ? 14 : message ? 6 : rows" :placeholder="placeholder" :disabled="disabled" :aria-label="ariaLabel"
        :class="['form-control', message ? 'flow-expression-message' : 'font-monospace flow-expression-field', { 'is-invalid': invalid || (result && 'problem' in result), 'flow-expression-expandable': !expanded, 'flow-expression-expanded': expanded }]"
        spellcheck="false" autocomplete="off" role="combobox" :aria-expanded="open" @input="onInput" @keydown="onKeydown" @click="update" @keyup="caretAt = field?.selectionStart ?? null"
        @blur="close" />
      <button v-if="!expanded && !disabled" type="button" class="flow-expression-expand" :title="`Expand ${ariaLabel ?? 'the field'}`"
        :aria-label="`Expand ${ariaLabel ?? 'the field'}`" @mousedown.prevent @click="expanding = true">
        <TIcon name="arrows-maximize" />
      </button>
      <div v-if="open" v-floating class="dropdown-menu show flow-expression-menu" role="listbox">
        <button v-for="(s, i) in suggestions" :key="s.label" type="button" role="option" :aria-selected="i === active"
          :class="['dropdown-item flow-expression-option', { active: i === active }]" :title="s.description" @mousedown.prevent="accept(s)">
          <span class="font-monospace text-truncate">{{ s.label }}</span>
          <span class="flow-expression-detail">{{ s.detail }}</span>
        </button>
      </div>
    </div>
    <div class="d-flex align-items-start gap-2">
      <div v-if="result" :class="['flow-expression-result flex-fill', { 'text-danger': 'problem' in result }]" data-testid="expression-result">
        <template v-if="'problem' in result">{{ result.problem }}</template>
        <template v-else-if="'note' in result">{{ result.note }}</template>
        <template v-else><span class="flow-expression-type">{{ result.type }}</span> <code class="text-reset">{{ result.value }}</code></template>
      </div>
      <TDropdown v-if="paths.length && !disabled" :items="fieldItems" align="end" class="ms-auto flex-shrink-0">
        <TButton size="sm" variant="ghost" color="neutral" icon="code-plus" label="Insert field" class="flow-expression-insert" />
      </TDropdown>
    </div>
    <TModal v-if="!expanded" v-model:open="expanding" :title="ariaLabel ?? 'Expression'" size="lg" @after-enter="large?.focus()">
      <FlowExpressionInput v-if="expanding" ref="large" :model-value="modelValue" :sample="sample" :multiline="multiline" :message="message" :placeholder="placeholder"
        :aria-label="ariaLabel" :invalid="invalid" expanded @update:model-value="v => emit('update:modelValue', v)" @done="expanding = false" />
      <template #footer>
        <span class="me-auto small text-secondary">Ctrl+Space suggests names; Ctrl+Enter is Done.</span>
        <TButton label="Done" @click="expanding = false" />
      </template>
    </TModal>
  </div>
</template>

<style scoped>
.flow-expression { display: flex; flex-direction: column; gap: 0.2rem; min-width: 0; }
.flow-expression-field { font-size: 0.8125rem; resize: vertical; min-height: 2.5rem; }
.flow-expression-message { resize: vertical; min-height: 9rem; }
.flow-expression-expandable { padding-right: 1.75rem; }
/* The red border says it's wrong; its icon would sit under Expand. */
.flow-expression-expandable.is-invalid { background-image: none; }
.flow-expression-expand { position: absolute; top: 0.125rem; right: 0.125rem; display: flex; align-items: center; justify-content: center; width: 1.5rem; height: 1.5rem;
  padding: 0; border: 0; border-radius: var(--tblr-border-radius-sm); background: transparent; color: var(--tblr-secondary); font-size: 0.875rem; opacity: 0.6; }
.flow-expression-expand:hover, .flow-expression-expand:focus-visible, .flow-expression:focus-within .flow-expression-expand { opacity: 1; }
.flow-expression-expand:hover { background: var(--tblr-bg-surface-secondary); color: var(--tblr-body-color); }
textarea.flow-expression-expanded { min-height: 16rem; }
.flow-expression-menu { position: absolute; top: 100%; left: 0; min-width: 14rem; width: max-content; max-width: 22rem; max-height: 15rem; overflow-y: auto; z-index: 1060; margin-top: 2px; padding: 0.25rem 0; }
.flow-expression-option { display: flex; align-items: center; gap: 0.5rem; padding: 0.25rem 0.5rem; font-size: 0.75rem; }
.flow-expression-detail { margin-left: auto; color: var(--tblr-secondary); font-size: 0.6875rem; white-space: nowrap; }
.flow-expression-option.active .flow-expression-detail { color: inherit; }
.flow-expression-result { font-size: 0.6875rem; color: var(--tblr-secondary); overflow-wrap: anywhere; padding-top: 0.25rem; }
.flow-expression-type { text-transform: uppercase; letter-spacing: 0.02em; font-size: 0.625rem; }
.flow-expression-insert { --tblr-btn-font-size: 0.75rem; }
</style>
