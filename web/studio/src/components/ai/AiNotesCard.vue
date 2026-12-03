<script setup lang="ts">
// What the AI remembers (AI-Studio-Plan step 7): its notes about you (in every project) on your
// Account, or a project's (its conventions and decisions, for everyone building it) in its
// Settings. The AI writes them as it learns, and each one is yours to change or delete; you can
// add your own too. Shown while AI is available.
import { onMounted, ref } from 'vue'
import { api, errorText, type AiNote } from '../../api'

const props = defineProps<{ projectId?: string }>()
const notes = ref<AiNote[]>([])
const adding = ref('')
const editing = ref<string | null>(null)
const text = ref('')
const error = ref('')

async function load() {
  try {
    notes.value = props.projectId ? await api.projectAiNotes(props.projectId) : await api.aiNotes()
  } catch (e) {
    error.value = errorText(e, 'The notes couldn\'t be read.')
  }
}
onMounted(load)

async function run(act: () => Promise<unknown>, fallback: string) {
  error.value = ''
  try {
    await act()
    await load()
  } catch (e) {
    error.value = errorText(e, fallback)
  }
}
const add = () => run(async () => {
  await (props.projectId ? api.addProjectAiNote(props.projectId, adding.value) : api.addAiNote(adding.value))
  adding.value = ''
}, 'The note couldn\'t be added.')
const save = (note: AiNote) => run(async () => {
  await (props.projectId ? api.updateProjectAiNote(props.projectId, note.id, text.value) : api.updateAiNote(note.id, text.value))
  editing.value = null
}, 'The note couldn\'t be saved.')
const remove = (note: AiNote) => run(() => props.projectId ? api.deleteProjectAiNote(props.projectId, note.id) : api.deleteAiNote(note.id), 'The note couldn\'t be deleted.')
function edit(note: AiNote) {
  editing.value = note.id
  text.value = note.text
}
</script>

<template>
  <TCard :title="projectId ? 'What the AI remembers about this project' : 'What the AI remembers about you'"
    :subtitle="projectId ? 'Its conventions and decisions, for everyone building it. The AI follows them in every chat here.' : 'Your preferences, in every project. The AI follows them in your chats.'"
    class="mb-0" data-testid="ai-notes">
    <TAlert v-if="error" color="error" :title="error" class="mb-3" />
    <p v-if="!notes.length" class="text-secondary small">No notes yet. The AI keeps them as it learns, or add your own.</p>
    <ul v-else class="list-unstyled vstack gap-2 mb-3">
      <li v-for="note in notes" :key="note.id" class="d-flex gap-2 align-items-start">
        <template v-if="editing === note.id">
          <TTextarea v-model="text" class="flex-fill" :rows="1" autoresize aria-label="Note" />
          <TButton size="sm" icon="check" label="Save" :disabled="!text.trim()" @click="save(note)" />
          <TButton size="sm" variant="ghost" color="neutral" label="Cancel" @click="editing = null" />
        </template>
        <template v-else>
          <TIcon :name="note.byAi ? 'sparkles' : 'user'" class="text-secondary mt-1" :title="note.byAi ? `The AI, in ${note.writtenBy}'s chat` : note.writtenBy" />
          <span class="flex-fill">{{ note.text }}</span>
          <TButton size="sm" variant="ghost" color="neutral" icon="pencil" square :aria-label="`Change “${note.text}”`" @click="edit(note)" />
          <TButton size="sm" variant="ghost" color="error" icon="trash" square :aria-label="`Delete “${note.text}”`" @click="remove(note)" />
        </template>
      </li>
    </ul>
    <form class="d-flex gap-2" @submit.prevent="add">
      <TInput v-model="adding" class="flex-fill" :placeholder="projectId ? 'We call it Status, not State.' : 'I like short page titles.'" aria-label="A note to add" maxlength="500" />
      <TButton type="submit" variant="outline" icon="plus" label="Add" :disabled="!adding.trim()" />
    </form>
  </TCard>
</template>
