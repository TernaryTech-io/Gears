<script setup lang="ts">
// What an editor says about a draft kept in this browser (editorDraft.ts): unsaved changes put
// back (Discard drops them), or ones made before the item was saved again, offered.
import { formatDate } from '../api'
import type { EditorDraft } from '../editorDraft'

const props = defineProps<{ draft: EditorDraft<unknown>; what?: string }>()
const emit = defineEmits<{ discard: [] }>()

function drop() {
  props.draft.clear()
}
</script>

<template>
  <TAlert v-if="draft.restored.value" color="info" icon="history" class="mb-0" dismissible @close="draft.restored.value = null"
    :title="`Your unsaved changes${what ? ` to ${what}` : ''} from ${formatDate(draft.restored.value)} are back.`"
    description="They're kept in this browser until you save or discard them.">
    <template #actions>
      <TButton size="sm" color="neutral" variant="outline" label="Discard them" @click="emit('discard')" />
    </template>
  </TAlert>
  <TAlert v-else-if="draft.stale.value" color="warning" icon="history" class="mb-0"
    :title="`You have unsaved changes${what ? ` to ${what}` : ''} from ${formatDate(draft.stale.value.at)}, made before it was saved again.`"
    description="Putting them back replaces what's saved now with them, once you save.">
    <template #actions>
      <TButton size="sm" color="neutral" variant="outline" label="Put them back" @click="draft.useStale()" />
      <TButton size="sm" color="neutral" variant="ghost" label="Drop them" @click="drop" />
    </template>
  </TAlert>
</template>
