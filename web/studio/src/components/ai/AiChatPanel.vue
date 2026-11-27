<script setup lang="ts">
// A builder's chat with the AI (AI-Studio-Plan step 3), in a panel beside it. The builder says
// what they want; the AI works with Gears' own tools (each step shows as it happens, and what
// Gears refused and the AI then fixed), and what it changed is saved as one change, marked as
// the AI's, which Discard or rollback undoes. Nothing is built until the builder builds. The chat
// stays while the page is open, one per project and place.
import { computed, nextTick, ref, watch } from 'vue'
import { api, errorText, type AiChatMessage, type AiEvent, type AiPlace } from '../../api'

interface Step { tool: string; on: string | null; result: string | null; saved: boolean | null }
interface Entry {
  role: 'user' | 'assistant'
  text: string
  steps: Step[]
  saved: { message: string; changes: string[] } | null
  unsaved: { issues: string[] } | null
  error: string | null
  working: boolean
}

const props = defineProps<{
  projectId: string
  place: AiPlace
  /** What the builder has open, so "this" means something. */
  context?: string | null
  /** Why it can't change things now (unsaved changes), if it can't. */
  blocked?: string | null
}>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ saved: [commit: string] }>()

// One chat per project and place, kept while the Studio is open.
const chats = (globalThis as { __gearsAiChats?: Map<string, Entry[]> }).__gearsAiChats ??= new Map<string, Entry[]>()
const key = computed(() => `${props.projectId}:${props.place}`)
const entries = ref<Entry[]>(chats.get(key.value) ?? [])
watch(key, k => { entries.value = chats.get(k) ?? [] })
watch(entries, list => chats.set(key.value, list), { deep: true })

const draft = ref('')
const running = ref(false)
let stop: AbortController | null = null
const list = ref<HTMLElement>()

const placeLabel = computed(() => ({ 'model-builder': 'models and datasets', 'app-builder': 'pages, modules and the menu', automations: 'workflows', scaffold: 'the project' })[props.place])
const examples = computed(() => ({
  'model-builder': ['Add a Customer with a name, an email and a phone', 'Give Job a status: open, scheduled or done'],
  'app-builder': ['A page listing the jobs, newest first', 'Add the Customers page to the menu'],
  automations: ['Email the customer when a job is done'],
  scaffold: []
})[props.place])

/** A tool's step, as the builder would say it; a check or a warning beside it says how it went. */
const toolLabel = (tool: string) => ({
  gears_overview: 'Read the project', describe: 'Look up', check_project: 'Check the project',
  get_model: 'Read the model', save_model: 'Save the model', remove_model: 'Remove the model', rename_model: 'Rename the model', rename_property: 'Rename in',
  get_dataset: 'Read the dataset', save_dataset: 'Save the dataset', remove_dataset: 'Remove the dataset',
  get_page: 'Read the page', save_page: 'Save the page', remove_page: 'Remove the page', get_module: 'Read the module', save_module: 'Save the module',
  remove_module: 'Remove the module', get_menu: 'Read the menu', save_menu: 'Save the menu', get_footer: 'Read the footer', save_footer: 'Save the footer',
  get_workflow: 'Read the workflow', save_workflow: 'Save the workflow', remove_workflow: 'Remove the workflow'
} as Record<string, string>)[tool] ?? tool
const stepText = (step: Step) => step.on ? `${toolLabel(step.tool)} ${step.on}` : toolLabel(step.tool)

async function scrollDown() {
  await nextTick()
  list.value?.scrollTo({ top: list.value.scrollHeight })
}

function apply(entry: Entry, event: AiEvent) {
  switch (event.type) {
    case 'text': entry.text += event.text ?? ''; break
    case 'tool': entry.steps.push({ tool: event.tool ?? '', on: event.text ?? null, result: null, saved: null }); break
    case 'result': {
      const step = [...entry.steps].reverse().find(s => s.result === null)
      if (step) { step.result = event.text ?? null; step.saved = event.saved ?? null }
      break
    }
    case 'saved': entry.saved = { message: event.text ?? '', changes: event.changes ?? [] }; if (event.commit) emit('saved', event.commit); break
    case 'unsaved': entry.unsaved = { issues: event.issues ?? [] }; break
    case 'error': entry.error = event.text ?? 'Something went wrong.'; break
    case 'done': entry.working = false; break
  }
}

async function send(text = draft.value) {
  const message = text.trim()
  if (!message || running.value || props.blocked) return
  const history: AiChatMessage[] = entries.value.filter(e => e.text.trim()).map(e => ({ role: e.role, text: e.text }))
  entries.value.push({ role: 'user', text: message, steps: [], saved: null, unsaved: null, error: null, working: false })
  entries.value.push({ role: 'assistant', text: '', steps: [], saved: null, unsaved: null, error: null, working: true })
  // The reactive one, so what the events change shows.
  const entry = entries.value[entries.value.length - 1]!
  draft.value = ''
  running.value = true
  stop = new AbortController()
  await scrollDown()
  try {
    await api.aiChat(props.projectId, { place: props.place, history, message, context: props.context ?? null }, event => { apply(entry, event); void scrollDown() }, stop.signal)
  } catch (e) {
    entry.error = e instanceof DOMException && e.name === 'AbortError' ? 'Stopped. Nothing was saved.' : errorText(e, 'The AI couldn\'t be reached.')
  } finally {
    entry.working = false
    running.value = false
    stop = null
  }
}

function keydown(event: KeyboardEvent) {
  if (event.key === 'Enter' && !event.shiftKey) {
    event.preventDefault()
    void send()
  }
}
function clear() {
  entries.value = []
}
</script>

<template>
  <TSlideover v-model:open="open" side="end" title="Ask AI" :description="`It works on ${placeLabel} with Gears' own tools. What it changes is saved as one change you can undo; nothing is built until you build.`">
    <div class="d-flex flex-column h-100 gap-3">
      <div ref="list" class="ai-chat flex-fill overflow-auto vstack gap-3" aria-live="polite">
        <div v-if="!entries.length" class="text-secondary small">
          <p class="mb-2">Say what you'd like, in your own words. For example:</p>
          <div class="vstack gap-2">
            <TButton v-for="example in examples" :key="example" size="sm" variant="outline" color="neutral" class="text-start" :label="example"
              :disabled="!!blocked" @click="send(example)" />
          </div>
        </div>
        <div v-for="(entry, at) in entries" :key="at" :class="['ai-entry', entry.role]">
          <div v-if="entry.role === 'user'" class="ai-bubble ms-auto">{{ entry.text }}</div>
          <div v-else class="vstack gap-2">
            <ul v-if="entry.steps.length" class="ai-steps list-unstyled small mb-0">
              <li v-for="(step, s) in entry.steps" :key="s" :class="{ 'text-danger': step.saved === false }">
                <TIcon :name="step.result === null ? 'loader-2' : step.saved === false ? 'alert-triangle' : 'check'" :class="{ 'ai-spin': step.result === null }" />
                {{ stepText(step) }}
                <span v-if="step.saved === false" class="d-block ms-4 text-secondary">{{ step.result }}</span>
              </li>
            </ul>
            <div v-if="entry.text" class="ai-text">{{ entry.text }}</div>
            <div v-else-if="entry.working && !entry.steps.length" class="text-secondary small"><TSpinner size="sm" /> Thinking…</div>
            <TAlert v-if="entry.saved" color="success" icon="device-floppy" :title="entry.saved.message" description="Saved as one change. Discard or the history undoes it; build when you're ready." />
            <TAlert v-if="entry.unsaved" color="warning" title="These changes weren't saved: Gears found problems with them.">
              <ul class="mb-0 ps-3 small"><li v-for="issue in entry.unsaved.issues" :key="issue">{{ issue }}</li></ul>
            </TAlert>
            <TAlert v-if="entry.error" color="error" :title="entry.error" />
          </div>
        </div>
      </div>
      <TAlert v-if="blocked" color="info" :title="blocked" class="mb-0" />
      <div class="d-flex gap-2 align-items-end">
        <TTextarea v-model="draft" class="flex-fill" :rows="2" autoresize placeholder="What would you like?" aria-label="Message" :disabled="running || !!blocked"
          @keydown="keydown" />
        <TButton v-if="running" color="neutral" icon="player-stop" label="Stop" @click="stop?.abort()" />
        <TButton v-else icon="send" label="Send" :disabled="!draft.trim() || !!blocked" @click="send()" />
      </div>
      <div v-if="entries.length && !running" class="text-end">
        <TButton size="sm" variant="ghost" color="neutral" icon="eraser" label="New chat" @click="clear" />
      </div>
    </div>
  </TSlideover>
</template>

<style scoped>
.ai-bubble { max-width: 85%; padding: .5rem .75rem; border-radius: var(--tblr-border-radius-lg); background: var(--tblr-primary-lt); white-space: pre-wrap; }
.ai-text { white-space: pre-wrap; }
.ai-steps li { display: block; }
.ai-spin { animation: ai-spin 1s linear infinite; }
@keyframes ai-spin { to { transform: rotate(360deg); } }
</style>
