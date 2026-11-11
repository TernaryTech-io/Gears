<script setup lang="ts">
// Data items in the inspector: the page's (the page selected), or a container's or panel's (read
// only by the components inside it). Each with what it reads and how many components read it,
// opened to edit. A data item can't be deleted while a component reads it.
import { computed, ref } from 'vue'
import type { DataItem, PageComponent } from '../../api'
import { useBuilder } from './builder'
import DataItemEditor from './DataItemEditor.vue'
import { usePageData } from './pageData'

const props = defineProps<{ disabled?: boolean; /** The container or panel; none for the page. */ owner?: PageComponent | null }>()
const builder = useBuilder()
const data = usePageData()
const items = computed(() => (props.owner ? props.owner.data ?? [] : builder.page.value.data ?? []))
const open = ref<string | null>(null)
const refused = ref<{ id: string; names: string[] } | null>(null)

function describe(item: DataItem) {
  if (item.query) return data?.schema.value?.queries.find(q => q.id === item.query)?.name ?? 'A saved query'
  if (item.model) return item.source ? `${item.model} · ${item.source}` : item.model
  return 'Reads nothing yet'
}
const users = (item: DataItem) => builder.usersOf(item.id).length

function add() {
  const item = builder.addItem({}, props.owner?.id ?? null)
  if (item) open.value = item.id
}
function remove(item: DataItem) {
  const readers = builder.removeItem(item.id)
  refused.value = readers.length ? { id: item.id, names: readers.map(c => c.name) } : null
}
</script>

<template>
  <div class="vstack gap-2">
    <p v-if="owner" class="small text-secondary mb-0">Data only the components inside {{ owner.name }} can read, as a module will have its own.</p>
    <p v-else class="small text-secondary mb-0">Data the page's tables, charts, cards and grids choose from. Each reads its own page, sort or totals from it.</p>
    <div v-for="item in items" :key="item.id" class="item" :class="{ open: open === item.id }">
      <div class="item-head">
        <button type="button" class="item-toggle" :aria-expanded="open === item.id" @click="open = open === item.id ? null : item.id">
          <TIcon :name="item.query ? 'list-search' : 'database'" class="text-secondary" />
          <span class="min-w-0 flex-fill text-start">
            <span class="d-block font-monospace small text-truncate">{{ item.name }}</span>
            <span class="d-block small text-secondary text-truncate">{{ describe(item) }} · {{ users(item) === 1 ? '1 component' : `${users(item)} components` }}</span>
          </span>
          <TIcon :name="open === item.id ? 'chevron-up' : 'chevron-down'" class="text-secondary" />
        </button>
        <TButton size="sm" variant="ghost" color="neutral" icon="trash" square :aria-label="`Delete ${item.name}`" :disabled="props.disabled" @click="remove(item)" />
      </div>
      <div v-if="refused?.id === item.id" class="small text-danger px-2 pb-2">
        {{ refused.names.join(', ') }} {{ refused.names.length === 1 ? 'reads' : 'read' }} it. Choose other data for {{ refused.names.length === 1 ? 'it' : 'them' }} first.
      </div>
      <div v-if="open === item.id" class="item-body">
        <DataItemEditor :item="item" :disabled="props.disabled" />
      </div>
    </div>
    <TButton size="sm" variant="outline" color="neutral" icon="plus" label="Add a data item" :disabled="props.disabled" @click="add" />
  </div>
</template>

<style scoped>
.item { border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.item-head { display: flex; align-items: center; gap: 0.25rem; padding-right: 0.25rem; }
.item-toggle { display: flex; align-items: center; gap: 0.5rem; flex: 1; min-width: 0; padding: 0.4rem 0.5rem; border: 0; background: none; color: inherit; }
.item-body { padding: 0.5rem; border-top: 1px solid var(--tblr-border-color); }
</style>
