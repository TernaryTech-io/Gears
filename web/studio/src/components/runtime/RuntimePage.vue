<script setup lang="ts">
// A page: its views top to bottom. A view with a master follows the row selected in that table:
// a table of related records (by the link's foreign key) or the selected record itself (Id) in a
// detail view or an edit form. A form without a master adds records.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { appData, errorText, type AppRecord, type PageItem, type PageView, type ViewDefinition } from '../../api'
import { canWrite, jsonName, type RuntimeContext } from '../../runtime'
import RuntimeDetail from './RuntimeDetail.vue'
import RuntimeForm from './RuntimeForm.vue'
import RuntimeTable from './RuntimeTable.vue'

const props = defineProps<{ context: RuntimeContext; page: PageView }>()
const toast = useToast()

// The row selected in each master table, by view name.
const selection = ref<Record<string, string | null>>({})
// Bumped when a form on the page saves, so its tables load again.
const refresh = ref(0)
// The records edit forms show, by item.
const records = ref<Record<number, AppRecord | null>>({})

watch(() => props.page, () => { selection.value = {}; records.value = {} })

interface Shown { item: PageItem; index: number; view: ViewDefinition | undefined; selected: string | null; waiting: boolean; drives: boolean }
const shown = computed<Shown[]>(() => props.page.items.map((item, index) => {
  const selected = item.master ? selection.value[item.master] ?? null : null
  return {
    item, index, view: props.context.view(item.view), selected,
    waiting: !!item.master && !selected,
    drives: props.page.items.some(other => other.master?.toLowerCase() === item.view.toLowerCase())
  }
}))

function masterModel(item: PageItem) {
  const master = props.context.view(item.master)
  return master && 'model' in master ? master.model : 'record'
}

function link(entry: Shown) {
  return entry.item.master && entry.selected ? { field: entry.item.link || 'Id', value: entry.selected } : null
}

// Forms that edit the master's selected record load it.
watch(shown, async entries => {
  for (const entry of entries) {
    if (entry.view?.kind !== 'form' || entry.item.link !== 'Id') continue
    const id = entry.selected
    if (!id) { records.value[entry.index] = null; continue }
    if (records.value[entry.index]?.id === id) continue
    const model = props.context.model(entry.view.model)
    try {
      records.value[entry.index] = model ? await appData.fetch(props.context.projectId, props.context.runtime.environment, model.route, id) : null
    } catch (e) {
      toast.add({ title: errorText(e, 'The record could not be loaded.'), color: 'error', icon: 'alert-circle' })
    }
  }
}, { immediate: true })

function saved(entry: Shown, record: AppRecord) {
  toast.add({ title: entry.item.link === 'Id' ? 'Saved.' : 'Created.', color: 'success', icon: 'check' })
  if (entry.item.link === 'Id') records.value[entry.index] = record
  refresh.value++
}
</script>

<template>
  <div class="d-flex flex-column gap-3">
    <template v-for="entry in shown" :key="`${entry.index}-${entry.item.view}`">
      <TAlert v-if="!entry.view" color="warning" :title="`There's no view named ${entry.item.view}.`" class="mb-0" />

      <TCard v-else-if="entry.waiting" class="mb-0">
        <p class="text-center text-secondary my-2">
          <strong class="text-body">{{ entry.view.title || entry.view.name }}</strong>: select a {{ masterModel(entry.item) }} above.
        </p>
      </TCard>

      <RuntimeTable v-else-if="entry.view.kind === 'table'" :key="`table-${entry.index}-${refresh}`" :context="context" :view="entry.view"
        :link="link(entry) && link(entry)!.field !== 'Id' ? link(entry) : null" :selectable="entry.drives" :selected="selection[entry.item.view] ?? null"
        @select="id => selection[entry.item.view] = id" />

      <RuntimeDetail v-else-if="entry.view.kind === 'detail' && entry.selected" :key="`detail-${entry.selected}-${refresh}`" :context="context" :view="entry.view"
        :record-id="entry.selected" @changed="refresh++" />

      <TCard v-else-if="entry.view.kind === 'form'" :title="entry.view.title || entry.view.name" class="mb-0">
        <p v-if="!canWrite(context.runtime.role)" class="text-secondary mb-0">You can view this app's data, but not change it.</p>
        <RuntimeForm v-else-if="entry.item.link !== 'Id' || records[entry.index]" :key="`form-${entry.index}-${entry.selected}-${refresh}`" :context="context" :view="entry.view"
          :record="entry.item.link === 'Id' ? records[entry.index] ?? null : null"
          :defaults="entry.item.link && entry.item.link !== 'Id' && entry.selected ? { [jsonName(entry.item.link)]: entry.selected } : undefined"
          @saved="record => saved(entry, record)" @cancel="refresh++" />
      </TCard>

      <TAlert v-else color="warning" :title="`${entry.view.name} needs a table above it to follow.`" class="mb-0" />
    </template>
  </div>
</template>
