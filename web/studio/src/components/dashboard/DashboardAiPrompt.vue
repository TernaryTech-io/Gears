<script setup lang="ts">
// Ask AI about the models, from the dashboard: the Model Builder's AI (place model-builder), inline.
// The builder says what they want; the AI works with Gears' own tools, each step showing as it
// happens, and what it changed is saved as one change, marked as the AI's. Nothing is built until
// the builder builds. The conversation is the Model Builder's Ask AI one: it carries on there.
// Like the Model Builder, it waits while Models has unsaved changes (a draft in this browser).
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { api, errorText, type AiChatMessage } from '../../api'
import { readDraft } from '../../modelDraft'
import AiReply from '../ai/AiReply.vue'
import { applyEvent, replyEntry, userEntry, type AiEntry } from '../ai/aiEntries'

const props = defineProps<{ projectId: string }>()
const emit = defineEmits<{ saved: [commit: string] }>()
const router = useRouter()

// The same store as the Model Builder's panel (AiChatPanel), so the chat follows them there.
const chats = (globalThis as { __gearsAiChats?: Map<string, AiEntry[]> }).__gearsAiChats ??= new Map<string, AiEntry[]>()
const key = computed(() => `${props.projectId}:model-builder`)
const entries = ref<AiEntry[]>(chats.get(key.value) ?? [])
watch(key, k => { entries.value = chats.get(k) ?? [] })
watch(entries, list => chats.set(key.value, list), { deep: true })

const draft = ref('')
const running = ref(false)
const savedCommit = ref<string | null>(null)
let stop: AbortController | null = null
const list = ref<HTMLElement>()
const modelsHref = computed(() => router.resolve({ name: 'project', params: { id: props.projectId, section: 'model' } }).href)

// Unsaved changes in Models (another tab may make or clear them, so it's read again on focus).
const hasDraft = ref(false)
const checkDraft = () => { hasDraft.value = !!readDraft(props.projectId) }
onMounted(() => { checkDraft(); window.addEventListener('focus', checkDraft) })
onBeforeUnmount(() => window.removeEventListener('focus', checkDraft))
const blocked = computed(() => hasDraft.value ? 'Models has unsaved changes: save or discard them first, since the AI works on what\'s saved.' : null)

const examples = ['Add a Customer with a name, an email and a phone', 'Give Job a status: open, scheduled or done', 'What models does this project have?']

async function scrollDown() {
  await nextTick()
  list.value?.scrollTo({ top: list.value.scrollHeight })
}

async function send(text = draft.value) {
  const message = text.trim()
  checkDraft()
  if (!message || running.value || blocked.value) return
  const history: AiChatMessage[] = entries.value.filter(e => e.text.trim()).map(e => ({ role: e.role, text: e.text }))
  entries.value.push(userEntry(message))
  entries.value.push(replyEntry())
  // The reactive one, so what the events change shows.
  const entry = entries.value[entries.value.length - 1]!
  draft.value = ''
  running.value = true
  stop = new AbortController()
  await scrollDown()
  try {
    await api.aiChat(props.projectId, { place: 'model-builder', history, message, context: null }, event => {
      applyEvent(entry, event)
      if (event.type === 'saved' && event.commit) {
        savedCommit.value = event.commit
        emit('saved', event.commit)
      }
      void scrollDown()
    }, stop.signal)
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
  savedCommit.value = null
}
</script>

<template>
  <TCard class="mb-0" data-testid="dashboard-ai">
    <template #header>
      <div class="d-flex align-items-center gap-2">
        <TIcon name="sparkles" class="text-secondary" />
        <h3 class="card-title">Ask AI about your models</h3>
      </div>
    </template>
    <template #actions>
      <TButton v-if="entries.length && !running" size="sm" variant="ghost" color="neutral" icon="eraser" label="New chat" @click="clear" />
      <TButton size="sm" variant="ghost" color="neutral" icon="arrow-right" label="Models" :to="modelsHref" />
    </template>

    <div class="vstack gap-3">
      <div v-if="!entries.length" class="vstack gap-2">
        <div class="text-secondary small">
          Say what you'd like, in your own words. The AI changes Development's models with Gears' own tools and saves it as one
          change you can undo; nothing is built until you build.
        </div>
        <div class="d-flex flex-wrap gap-2">
          <TButton v-for="example in examples" :key="example" size="sm" variant="outline" color="neutral" :label="example"
            :disabled="!!blocked || running" @click="send(example)" />
        </div>
      </div>
      <div v-else ref="list" class="dashboard-ai-chat vstack gap-3" aria-live="polite">
        <div v-for="(entry, at) in entries" :key="at">
          <div v-if="entry.role === 'user'" class="ai-bubble ms-auto">{{ entry.text }}</div>
          <AiReply v-else :entry="entry" />
        </div>
      </div>

      <TAlert v-if="savedCommit && !running" color="success" icon="device-floppy" class="mb-0"
        :title="`Saved as ${savedCommit.slice(0, 7)}. Build it from Models to update the Development database.`" />
      <TAlert v-if="blocked" color="info" :title="blocked" class="mb-0" />

      <div class="d-flex gap-2 align-items-end">
        <TTextarea v-model="draft" class="flex-fill" :rows="1" autoresize placeholder="Add a model, change a property, ask about the schema…"
          aria-label="Message to the AI" :disabled="running || !!blocked" @keydown="keydown" />
        <TButton v-if="running" color="neutral" icon="player-stop" label="Stop" @click="stop?.abort()" />
        <TButton v-else icon="send" label="Send" :disabled="!draft.trim() || !!blocked" @click="send()" />
      </div>
    </div>
  </TCard>
</template>

<style scoped>
.dashboard-ai-chat { max-height: 24rem; overflow: auto; }
.ai-bubble { max-width: 85%; width: fit-content; padding: .5rem .75rem; border-radius: var(--tblr-border-radius-lg); background: var(--tblr-primary-lt); white-space: pre-wrap; }
</style>
