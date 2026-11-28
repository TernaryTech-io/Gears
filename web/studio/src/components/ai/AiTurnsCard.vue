<script setup lang="ts">
// Administration › AI › Turns (AI-Build-Quality-Plan step 4): each AI turn of the last 30 days, a
// chat's, a plan's or a new project's, with how it ended; one opens whole, with what was asked,
// each tool call (what it was sent and what it gave back), the reply, and the error in full. For
// finding out why a provider fails.
import { onMounted, ref, watch } from 'vue'
import { api, errorText, formatDate, type AiTurnSummary, type AiTurnView } from '../../api'

const turns = ref<AiTurnSummary[]>([])
const outcome = ref<string>('all')
const error = ref('')
const loading = ref(true)
const open = ref<AiTurnView | null>(null)
const opening = ref<string | null>(null)

async function load() {
  loading.value = true
  try {
    turns.value = await api.aiTurns(outcome.value === 'all' ? null : outcome.value)
    error.value = ''
  } catch (e) {
    error.value = errorText(e, 'The turns couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
onMounted(load)
watch(outcome, load)

async function show(turn: AiTurnSummary) {
  opening.value = turn.id
  try {
    open.value = await api.aiTurn(turn.id)
  } catch (e) {
    error.value = errorText(e, 'The turn couldn\'t be read.')
  } finally {
    opening.value = null
  }
}

const outcomes = [
  { label: 'Every turn', value: 'all' }, { label: 'Failed', value: 'Failed' }, { label: 'Unsaved', value: 'Unsaved' },
  { label: 'Stopped', value: 'Stopped' }, { label: 'Done', value: 'Done' }, { label: 'Running', value: 'Running' }
]
const colors: Record<AiTurnSummary['outcome'], 'success' | 'error' | 'warning' | 'neutral' | 'info'> = {
  Done: 'success', Failed: 'error', Unsaved: 'warning', Stopped: 'neutral', Running: 'info'
}
const places: Record<string, string> = { plan: 'Planning', scaffold: 'New project', 'model-builder': 'Model Builder', 'app-builder': 'App Builder', automations: 'Automations' }
const tokens = (n: number) => (n >= 1_000_000 ? `${(n / 1_000_000).toFixed(1)}M` : n >= 1000 ? `${Math.round(n / 1000)}k` : String(n))
const took = (t: AiTurnSummary) => (t.ended ? `${Math.max(1, Math.round((Date.parse(t.ended) - Date.parse(t.at)) / 1000))}s` : '…')
const stepLabel = { text: 'Said', tool: 'Called', result: 'Got back', error: 'Error', note: 'Note' } as const
</script>

<template>
  <TCard class="mt-3" title="Turns" subtitle="Each AI turn of the last 30 days, with what it did: open one to see why it failed." data-testid="ai-turns">
    <template #actions>
      <TSelect v-model="outcome" :items="outcomes" size="sm" aria-label="Show" />
    </template>
    <TAlert v-if="error" color="error" :title="error" class="mb-3" />
    <p v-if="!loading && !turns.length" class="text-secondary small mb-0">No turns{{ outcome === 'all' ? '' : ' like that' }} in the last 30 days.</p>
    <div v-else class="table-responsive">
      <table class="table table-sm table-hover mb-0">
        <thead><tr><th>When</th><th>Who</th><th>Where</th><th>Asked</th><th>Model</th><th>Outcome</th><th class="text-end">Tools</th><th class="text-end">Tokens</th></tr></thead>
        <tbody>
          <tr v-for="t in turns" :key="t.id" class="ai-turn-row" @click="show(t)">
            <td class="text-nowrap small">{{ formatDate(t.at) }}<div class="text-secondary">{{ took(t) }}</div></td>
            <td class="small">{{ t.userName }}</td>
            <td class="small">{{ places[t.where] ?? t.where }}<div v-if="t.projectName" class="text-secondary">{{ t.projectName }}</div></td>
            <td class="small ai-turn-prompt">
              <button type="button" class="btn btn-link p-0 text-start text-reset" :aria-label="`Open the turn: ${t.prompt}`">{{ t.prompt }}</button>
              <div v-if="t.error" class="text-danger text-truncate">{{ t.error.split('\n')[0] }}</div>
            </td>
            <td class="small text-nowrap">{{ t.model ?? '—' }}</td>
            <td><TBadge :color="colors[t.outcome]" :label="t.outcome" /><TSpinner v-if="opening === t.id" size="sm" class="ms-1" /></td>
            <td class="text-end small">{{ t.toolCalls }}</td>
            <td class="text-end small text-nowrap">{{ tokens(t.inputTokens + t.outputTokens) }}</td>
          </tr>
        </tbody>
      </table>
    </div>

    <TModal :open="!!open" size="xl" scrollable :title="open ? `${places[open.turn.where] ?? open.turn.where}: ${open.turn.outcome}` : ''"
      :description="open ? `${open.turn.userName}, ${formatDate(open.turn.at)}${open.turn.projectName ? ` · ${open.turn.projectName}` : ''} · ${open.turn.model ?? ''}` : ''"
      @update:open="v => { if (!v) open = null }">
      <template v-if="open">
        <div class="fw-medium mb-1">Asked</div>
        <pre class="ai-turn-text mb-3">{{ open.turn.prompt }}</pre>
        <template v-if="open.turn.error">
          <div class="fw-medium mb-1 text-danger">The error</div>
          <pre class="ai-turn-text ai-turn-error mb-3">{{ open.turn.error }}</pre>
        </template>
        <div class="fw-medium mb-1">Steps ({{ open.steps.length }})</div>
        <ol class="ai-turn-steps mb-3">
          <li v-for="(s, i) in open.steps" :key="i" :class="`ai-turn-step-${s.kind}`">
            <div class="small"><span class="fw-medium">{{ stepLabel[s.kind] }}</span><code v-if="s.name" class="ms-1">{{ s.name }}</code></div>
            <pre v-if="s.text" class="ai-turn-text">{{ s.text }}</pre>
          </li>
        </ol>
        <template v-if="open.commit">
          <div class="small text-secondary">Saved as change <code>{{ open.commit.slice(0, 7) }}</code>.</div>
        </template>
      </template>
    </TModal>
  </TCard>
</template>

<style scoped>
.ai-turn-row { cursor: pointer; }
.ai-turn-prompt { max-width: 28rem; }
.ai-turn-prompt button { display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
.ai-turn-text { white-space: pre-wrap; word-break: break-word; max-height: 18rem; overflow: auto; font-size: 0.75rem; margin: 0.25rem 0 0;
  padding: 0.5rem; color: var(--tblr-body-color); background: var(--tblr-bg-surface-secondary); border-radius: var(--tblr-border-radius); }
.ai-turn-error { color: var(--tblr-danger); }
.ai-turn-steps { padding-left: 1.25rem; display: flex; flex-direction: column; gap: 0.5rem; }
.ai-turn-step-error .fw-medium { color: var(--tblr-danger); }
</style>
