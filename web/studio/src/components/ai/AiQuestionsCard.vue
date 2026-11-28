<script setup lang="ts">
// The planner's questions (AI-Build-Quality-Plan step 5), as cards: each with its choices (one, or
// several), the one the AI recommends marked, and room for an answer in the builder's own words.
// Send answers says them as the builder's next message; once sent, they stay, read-only.
import { computed, reactive, ref } from 'vue'
import type { AiQuestion } from '../../api'

const props = defineProps<{ questions: AiQuestion[]; disabled?: boolean }>()
const emit = defineEmits<{ answer: [text: string] }>()

const picked = reactive<Record<number, string[]>>({})
const own = reactive<Record<number, string>>({})
const sent = ref(false)

function choose(at: number, label: string, multiple: boolean, on: boolean) {
  const now = picked[at] ?? []
  picked[at] = multiple ? (on ? [...now.filter(l => l !== label), label] : now.filter(l => l !== label)) : on ? [label] : []
}
const answerOf = (at: number) => [...(picked[at] ?? []), ...(own[at]?.trim() ? [own[at]!.trim()] : [])]
const ready = computed(() => props.questions.every((_, at) => answerOf(at).length > 0))
function send() {
  if (!ready.value || sent.value) return
  sent.value = true
  emit('answer', ['My answers:', ...props.questions.map((q, at) => `- ${q.question} ${answerOf(at).join('; ')}`)].join('\n'))
}
</script>

<template>
  <div class="ai-questions vstack gap-2" data-testid="ai-questions">
    <fieldset v-for="(q, at) in questions" :key="at" class="ai-question" :disabled="disabled || sent">
      <legend class="ai-question-text">
        <TBadge v-if="q.header" color="neutral" :label="q.header" class="me-1" />{{ q.question }}
      </legend>
      <label v-for="option in q.options" :key="option.label" class="ai-option">
        <input :type="q.multiple ? 'checkbox' : 'radio'" :name="`question-${at}`" class="form-check-input mt-1"
          :checked="(picked[at] ?? []).includes(option.label)" @change="choose(at, option.label, q.multiple, ($event.target as HTMLInputElement).checked)">
        <span>
          <span class="fw-medium">{{ option.label }}</span><span v-if="option.recommended" class="text-primary small"> (recommended)</span>
          <span v-if="option.description" class="d-block small text-secondary">{{ option.description }}</span>
        </span>
      </label>
      <TInput v-model="own[at]" size="sm" placeholder="Or in your own words…" :aria-label="`Your own answer: ${q.question}`" class="mt-1" />
    </fieldset>
    <div v-if="!sent" class="d-flex justify-content-end">
      <TButton size="sm" icon="send" label="Send answers" :disabled="!ready || disabled" @click="send" />
    </div>
    <div v-else class="small text-secondary">Answered.</div>
  </div>
</template>

<style scoped>
.ai-question { border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); padding: 0.5rem 0.75rem; margin: 0; }
.ai-question-text { float: none; width: auto; font-size: 0.875rem; font-weight: 500; margin-bottom: 0.25rem; padding: 0; }
.ai-option { display: flex; gap: 0.5rem; align-items: flex-start; padding: 0.25rem 0; cursor: pointer; font-size: 0.875rem; }
</style>
