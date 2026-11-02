<script setup lang="ts">
// Edits a page in place: its menu icon and position, and its views top to bottom. A view can
// follow a table above it (master-detail): by a foreign key that points to the table's model, or
// by Id to show the selected record itself.
import { computed } from 'vue'
import type { AdvancedSelectItem } from '@ternarytech-io/gears-ui'
import TAdvancedSelect from '@ternarytech-io/gears-ui/components/TAdvancedSelect.vue'
import type { PageItem, PageView, RuntimeModel, ViewDefinition } from '../../api'
import { kindIcon, pageIcon, pageIcons } from '../../viewIcons'

const props = defineProps<{ page: PageView; views: ViewDefinition[]; models: RuntimeModel[] }>()

const iconItems: AdvancedSelectItem<string>[] = pageIcons.map(stored => ({ label: pageIcon(stored).replace(/-/g, ' '), value: stored, icon: pageIcon(stored) }))
const viewItems = computed(() => props.views.filter(v => v.kind !== 'page').map(v => ({ label: v.name, value: v.name, description: v.kind })))

function viewOf(name: string | null | undefined) { return name ? props.views.find(v => v.name === name) : undefined }
function modelOf(name: string | null | undefined) {
  const view = viewOf(name)
  return view && 'model' in view ? view.model : undefined
}

function masters(index: number) {
  return [{ label: 'None: stands alone', value: null as string | null },
    ...props.page.items.slice(0, index).filter(i => viewOf(i.view)?.kind === 'table').map(i => ({ label: i.view, value: i.view as string | null }))]
}

/** How the item's model can follow the master's: Id for the same model, else its foreign keys to it. */
function links(item: PageItem) {
  const model = props.models.find(m => m.name === modelOf(item.view))
  const master = modelOf(item.master)
  if (!model || !master) return []
  if (model.name === master) return [{ label: 'The selected record (Id)', value: 'Id' }]
  return model.relations.filter(r => r.target === master && r.foreignKey).map(r => ({ label: `${r.name} (${r.foreignKey})`, value: r.foreignKey! }))
}

function setMaster(item: PageItem, master: string | null) {
  item.master = master
  item.link = master ? links(item)[0]?.value ?? null : null
}
function setView(item: PageItem, view: string) {
  item.view = view
  if (item.master) item.link = links(item)[0]?.value ?? null
}
function move(index: number, by: number) {
  const target = index + by
  if (target < 0 || target >= props.page.items.length) return
  const [item] = props.page.items.splice(index, 1)
  props.page.items.splice(target, 0, item)
}
</script>

<template>
  <TCard title="Menu" subtitle="Pages are listed in the app's menu, lowest position first." class="mb-0">
    <div class="row g-3">
      <div class="col-sm-6 col-lg-4">
        <TFormField label="Icon">
          <TAdvancedSelect :model-value="page.icon ?? pageIcons[0]" :items="iconItems" aria-label="Icon" @update:model-value="v => v && (page.icon = String(v))" />
        </TFormField>
      </div>
      <div class="col-sm-4 col-lg-2">
        <TFormField label="Position">
          <TInputNumber :model-value="page.order" :min="0" @update:model-value="v => page.order = v ?? 0" />
        </TFormField>
      </div>
    </div>
  </TCard>

  <TCard title="Views" subtitle="Top to bottom. A view can follow the row selected in a table above it." flush class="mb-0">
    <template #actions>
      <TButton size="sm" color="neutral" variant="ghost" icon="plus" label="View" :disabled="!viewItems.length"
        @click="page.items.push({ view: viewItems[0]!.value, master: null, link: null })" />
    </template>
    <p v-if="!page.items.length" class="card-body text-secondary mb-0">Add at least one view.</p>
    <div class="list-group list-group-flush">
      <div v-for="(item, i) in page.items" :key="i" class="list-group-item d-flex flex-wrap align-items-center gap-2">
        <div class="d-flex flex-column">
          <TButton size="xs" color="neutral" variant="ghost" icon="chevron-up" :disabled="i === 0" aria-label="Move up" @click="move(i, -1)" />
          <TButton size="xs" color="neutral" variant="ghost" icon="chevron-down" :disabled="i === page.items.length - 1" aria-label="Move down" @click="move(i, 1)" />
        </div>
        <TIcon :name="kindIcon[viewOf(item.view)?.kind ?? 'page'] ?? 'help'" class="text-secondary" />
        <TSelectMenu :model-value="item.view" :items="viewItems" size="sm" style="width: 13rem" aria-label="View" @update:model-value="v => setView(item, String(v))" />
        <span class="text-secondary">follows</span>
        <TSelect :model-value="item.master ?? null" :items="masters(i)" size="sm" style="width: 13rem" aria-label="Master"
          @update:model-value="v => setMaster(item, v ?? null)" />
        <template v-if="item.master">
          <span class="text-secondary">by</span>
          <TSelect v-if="links(item).length" :model-value="item.link ?? undefined" :items="links(item)" size="sm" style="width: 14rem" aria-label="Link"
            @update:model-value="v => item.link = String(v)" />
          <span v-else class="small text-danger">nothing: {{ modelOf(item.view) }} has no relation to {{ modelOf(item.master) }}</span>
        </template>
        <TButton size="sm" color="neutral" variant="ghost" icon="x" class="ms-auto" aria-label="Remove view" @click="page.items.splice(i, 1)" />
      </div>
    </div>
  </TCard>
</template>
