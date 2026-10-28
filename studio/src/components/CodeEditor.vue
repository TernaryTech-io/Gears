<script setup lang="ts">
// A code editor (Monaco) for any language: queries, generated code, and later workflow step
// settings, conversions and JSON specs. It follows the Studio's light and dark theme, offers the
// completions it's given, and emits `run` on Ctrl+Enter. Monaco loads the first time one is shown.
import { onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue'
import { useDark } from '@vueuse/core'
import type * as Monaco from 'monaco-editor'

/** A suggestion offered while typing. */
export interface Completion {
  label: string
  kind?: 'keyword' | 'table' | 'field' | 'function' | 'value' | 'snippet'
  /** What's inserted; the label when omitted. */
  insertText?: string
  detail?: string
}

const props = withDefaults(defineProps<{
  language: string
  readOnly?: boolean
  completions?: Completion[]
  /** Accessible name of the editor. */
  label?: string
}>(), { readOnly: false, completions: () => [], label: 'Code editor' })
const value = defineModel<string>({ default: '' })
const emit = defineEmits<{ run: [] }>()

const host = ref<HTMLDivElement>()
const loading = ref(true)
const dark = useDark()
let monaco: typeof Monaco | undefined
const editor = shallowRef<Monaco.editor.IStandaloneCodeEditor>()
let completionProvider: Monaco.IDisposable | undefined

onMounted(async () => {
  monaco = (await import('../monaco')).default
  if (!host.value) return
  editor.value = monaco.editor.create(host.value, {
    value: value.value,
    language: props.language,
    readOnly: props.readOnly,
    theme: dark.value ? 'gears-dark' : 'gears-light',
    automaticLayout: true,
    minimap: { enabled: false },
    overviewRulerLanes: 0,
    hideCursorInOverviewRuler: true,
    scrollBeyondLastLine: false,
    fontSize: 13,
    fontFamily: "ui-monospace, 'Cascadia Code', Consolas, monospace",
    tabSize: 2,
    wordWrap: 'on',
    ariaLabel: props.label,
    padding: { top: 8, bottom: 8 }
  })
  editor.value.onDidChangeModelContent(() => {
    const text = editor.value!.getValue()
    if (text !== value.value) value.value = text
  })
  editor.value.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter, () => emit('run'))
  registerCompletions()
  loading.value = false
})

onBeforeUnmount(() => {
  completionProvider?.dispose()
  editor.value?.getModel()?.dispose()
  editor.value?.dispose()
})

watch(value, text => {
  if (editor.value && text !== editor.value.getValue()) editor.value.setValue(text)
})
watch(() => props.readOnly, readOnly => editor.value?.updateOptions({ readOnly }))
watch(() => props.language, language => {
  const model = editor.value?.getModel()
  if (monaco && model) monaco.editor.setModelLanguage(model, language)
  registerCompletions()
})
watch(dark, isDark => monaco?.editor.setTheme(isDark ? 'gears-dark' : 'gears-light'))
watch(() => props.completions, registerCompletions)

/** Offers this editor's completions, only in this editor's model. */
function registerCompletions() {
  completionProvider?.dispose()
  completionProvider = undefined
  if (!monaco || !editor.value || props.completions.length === 0) return
  const m = monaco
  const kinds = {
    keyword: m.languages.CompletionItemKind.Keyword, table: m.languages.CompletionItemKind.Class,
    field: m.languages.CompletionItemKind.Field, function: m.languages.CompletionItemKind.Function,
    value: m.languages.CompletionItemKind.Value, snippet: m.languages.CompletionItemKind.Snippet
  }
  const own = editor.value.getModel()
  completionProvider = m.languages.registerCompletionItemProvider(props.language, {
    provideCompletionItems(model, position) {
      if (model !== own) return { suggestions: [] }
      const word = model.getWordUntilPosition(position)
      const range = { startLineNumber: position.lineNumber, endLineNumber: position.lineNumber, startColumn: word.startColumn, endColumn: word.endColumn }
      return {
        suggestions: props.completions.map(c => ({
          label: c.label,
          kind: kinds[c.kind ?? 'keyword'],
          insertText: c.insertText ?? c.label,
          detail: c.detail,
          range
        }))
      }
    }
  })
}

/** Focuses the editor. */
function focus() {
  editor.value?.focus()
}
defineExpose({ focus })
</script>

<template>
  <div class="relative min-h-40 overflow-hidden rounded-lg border border-default">
    <div ref="host" class="absolute inset-0" />
    <div v-if="loading" class="absolute inset-0 grid place-items-center text-sm text-muted">
      <span class="flex items-center gap-2"><UIcon name="i-lucide-loader-circle" class="size-4 animate-spin" /> Loading editor…</span>
    </div>
  </div>
</template>
