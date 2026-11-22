<script setup lang="ts">
// A script (or other code) in the Page Builder's inspector: a small Monaco editor, with a button
// that opens the same code in a large one, in a modal, for writing more than a few lines. Both edit
// the same value, so what's typed in one is in the other. `reference` links to the App Builder's
// Documentation (its anchor, such as scripts), opened in a new tab.
import { computed, ref } from 'vue'
import { useRoute } from 'vue-router'
import type { CodeCompletion } from '@ternarytech-io/gears-ui'
import { TCodeEditor } from '@ternarytech-io/gears-ui/code-editor'

const props = withDefaults(defineProps<{
  language: string
  label: string
  /** The modal's title; the label otherwise. */
  title?: string
  completions?: CodeCompletion[]
  readOnly?: boolean
  /** The inline editor's height. */
  height?: string
  /** A section of the App Builder's Documentation to link to. */
  reference?: string
}>(), { completions: () => [], height: '10rem' })

const value = defineModel<string>({ default: '' })
const open = ref(false)

const route = useRoute()
const referenceHref = computed(() => props.reference && route.params.id ? `/projects/${route.params.id}/app-docs#${props.reference}` : null)
</script>

<template>
  <div class="code-field">
    <TCodeEditor v-model="value" :language="language" :completions="completions" :line-numbers="false" :label="label" :read-only="readOnly"
      :style="{ height }" />
    <TTooltip text="Open in a larger editor">
      <TButton size="sm" variant="ghost" color="neutral" icon="arrows-maximize" square class="code-field-expand" :aria-label="`Open ${label} in a larger editor`"
        @click="open = true" />
    </TTooltip>
    <TModal v-model:open="open" :title="title ?? label" size="full">
      <div class="code-field-large">
        <TCodeEditor v-if="open" v-model="value" :language="language" :completions="completions" :label="label" :read-only="readOnly" class="h-100" />
      </div>
      <template #footer>
        <a v-if="referenceHref" :href="referenceHref" target="_blank" rel="noopener" class="me-auto small">Reference: what a script can use</a>
        <TButton label="Done" @click="open = false" />
      </template>
    </TModal>
  </div>
</template>

<style scoped>
.code-field { position: relative; }
/* Over the editor's corner, clear of its scrollbar. */
.code-field-expand { position: absolute; top: 0.25rem; right: 1.25rem; z-index: 2; background: var(--tblr-bg-surface); }
.code-field-large { height: 70vh; }
</style>
