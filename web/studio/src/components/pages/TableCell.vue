<script setup lang="ts">
// A table cell's content, as its column's format shows it (cellFormat.ts): text, a tick, a tag, a
// link, or files. `chosen` marks the row selected by clicking, which the table shades.
import type { CellView } from './cellFormat'

// `fileHref`: where a File property's file downloads from (none in the builder).
defineProps<{ view: CellView; chosen?: boolean; fileHref?: (id: string) => string }>()
</script>

<template>
  <span v-if="chosen" class="page-table-chosen" />
  <TIcon v-if="view.kind === 'tick'" name="check" class="text-primary" :aria-label="view.text" />
  <span v-else-if="view.kind === 'tag'" :class="['badge', `bg-${view.color}-lt`]">{{ view.text }}</span>
  <a v-else-if="view.kind === 'link'" :href="view.href" :target="view.href?.startsWith('mailto:') ? undefined : '_blank'" rel="noopener" @click.stop>{{ view.text }}</a>
  <a v-else-if="view.kind === 'file' && fileHref && view.fileId" :href="fileHref(view.fileId)" :download="view.text" @click.stop>
    <TIcon name="file" class="me-1" />{{ view.text }}</a>
  <span v-else-if="view.kind === 'file'"><TIcon name="file" class="me-1" />{{ view.text }}</span>
  <span v-else-if="view.kind === 'files'" class="page-table-files" :title="view.text">
    <span v-for="(file, i) in view.files" :key="file.id"><template v-if="i > 0">, </template>
      <a v-if="fileHref" :href="fileHref(file.id)" :download="file.name" @click.stop><TIcon name="file" class="me-1" />{{ file.name }}</a>
      <template v-else><TIcon name="file" class="me-1" />{{ file.name }}</template></span>
  </span>
  <template v-else>{{ view.text }}</template>
</template>
