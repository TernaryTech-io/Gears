<script setup lang="ts">
// The side list of pipelines or workflows, in their groups (.gears/groups.json): System first
// (Gears' own pre-built ones go there; it's fixed, and nothing is moved into or out of it), then
// the project's groups in their order, then the ones in no group. Groups fold (remembered in this
// browser); a search by name shows the matches in every group. Builders on Development add,
// rename and remove groups and move items between them, by dragging or with Move to: each change
// is committed at once, as organizing needs no build.
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import Sortable from 'sortablejs'
import type { PanelListItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type AutomationGroup, type EnvironmentSlug } from '../../api'

const props = defineProps<{
  projectId: string
  folder: 'pipelines' | 'workflows'
  /** The items as the list shows them; a new one that isn't saved yet has the value ''. */
  items: PanelListItem[]
  selected: string | null
  /** Whether groups can be changed (a Builder, on Development). */
  editable: boolean
  environment: EnvironmentSlug
  noun: string
  empty?: string
}>()
const emit = defineEmits<{ select: [name: string]; error: [message: string] }>()

const Ungrouped = '\u0000ungrouped'
const groups = ref<AutomationGroup[]>([])
const search = ref('')
const files = computed(() => api.automation(props.folder))
const names = computed(() => props.items.filter(i => i.value !== '').map(i => String(i.value)))
const byName = computed(() => new Map(props.items.map(i => [String(i.value), i])))

async function load() {
  try {
    groups.value = (await files.value.groups(props.projectId, props.environment === 'development' ? undefined : props.environment)).groups
  } catch {
    groups.value = [{ name: 'System', items: [], system: true }]
  }
}
// Read again when the items change (one added, renamed or deleted) or the environment does.
watch(() => [props.projectId, props.folder, props.environment, names.value.join('\n')], load, { immediate: true })

// ---- What's shown ----
interface Shown { name: string; label: string; system: boolean; ungrouped: boolean; items: string[] }
const grouped = computed(() => new Set(groups.value.flatMap(g => g.items)))
const all = computed<Shown[]>(() => [
  ...groups.value.map(g => ({ name: g.name, label: g.name, system: g.system, ungrouped: false, items: g.items.filter(n => byName.value.has(n)) })),
  {
    name: Ungrouped, label: 'Ungrouped', system: false, ungrouped: true,
    items: names.value.filter(n => !grouped.value.has(n)).sort((a, b) => a.localeCompare(b))
  }
])
const query = computed(() => search.value.trim().toLowerCase())
const matches = (name: string) => !query.value || name.toLowerCase().includes(query.value)
const shown = computed(() => all.value
  .map(g => ({ ...g, items: g.items.filter(matches) }))
  // While searching, only the groups with matches; otherwise every group but an empty Ungrouped.
  .filter(g => query.value ? g.items.length > 0 : !(g.ungrouped && g.items.length === 0)))
const newItem = computed(() => props.items.find(i => i.value === ''))
const nothing = computed(() => !names.value.length && !newItem.value)

// ---- Folding, remembered in this browser ----
const foldKey = computed(() => `gears.groups.${props.projectId}.${props.folder}.folded`)
const folded = ref<Set<string>>(new Set())
watch(foldKey, key => {
  try { folded.value = new Set(JSON.parse(localStorage.getItem(key) ?? '[]')) } catch { folded.value = new Set() }
}, { immediate: true })
function toggle(name: string) {
  const next = new Set(folded.value)
  if (next.has(name)) next.delete(name)
  else next.add(name)
  folded.value = next
  try { localStorage.setItem(foldKey.value, JSON.stringify([...next])) } catch { /* storage blocked */ }
}
const isOpen = (name: string) => !!query.value || !folded.value.has(name)

// ---- Changing them: each change saved at once ----
const saving = ref(false)
async function save(next: AutomationGroup[]) {
  const before = groups.value
  groups.value = next
  saving.value = true
  try {
    groups.value = (await files.value.saveGroups(props.projectId, next.map(g => ({ name: g.name, items: g.items })))).groups
  } catch (e) {
    groups.value = before
    emit('error', errorText(e, 'The groups couldn\'t be saved.'))
  } finally {
    saving.value = false
  }
}
const copy = () => groups.value.map(g => ({ ...g, items: [...g.items] }))

/** Moves an item into a group (or out of every group), at a place in it (the end by default). */
function move(name: string, to: string, index?: number) {
  const next = copy()
  for (const g of next) g.items = g.items.filter(i => i !== name)
  if (to !== Ungrouped) {
    const target = next.find(g => g.name === to)
    if (!target || target.system) return
    target.items.splice(index ?? target.items.length, 0, name)
  }
  save(next)
}
const moveTargets = (name: string, from: string) => [[
  { type: 'label' as const, label: 'Move to' },
  ...groups.value.filter(g => !g.system && g.name !== from).map(g => ({ label: g.name, icon: 'folder', onSelect: () => move(name, g.name) })),
  ...(from !== Ungrouped ? [{ label: 'No group', icon: 'folder-off', onSelect: () => move(name, Ungrouped) }] : [])
]]

// A group's name, new or renamed.
const naming = ref<{ from: string | null; name: string } | null>(null)
const namingOpen = computed({ get: () => !!naming.value, set: v => { if (!v) naming.value = null } })
const nameProblem = computed(() => {
  const n = naming.value?.name.trim() ?? ''
  if (!n) return 'Give it a name.'
  if (n.length > 50) return 'At most 50 characters.'
  if (['system', 'ungrouped'].includes(n.toLowerCase())) return `'${n}' is taken by Gears.`
  if (groups.value.some(g => g.name.toLowerCase() === n.toLowerCase() && g.name !== naming.value?.from)) return 'There\'s a group with that name.'
  return null
})
function saveName() {
  if (!naming.value || nameProblem.value) return
  const name = naming.value.name.trim()
  const next = copy()
  if (naming.value.from === null) next.push({ name, items: [], system: false })
  else {
    const group = next.find(g => g.name === naming.value!.from)
    if (group) group.name = name
    if (folded.value.has(naming.value.from)) { toggle(naming.value.from); toggle(name) }
  }
  naming.value = null
  save(next)
}
function removeGroup(name: string) {
  if (!confirm(`Remove the group ${name}? Its ${props.noun}s stay, in no group.`)) return
  save(copy().filter(g => g.name !== name))
}
const groupMenu = (g: Shown) => [[
  { label: 'Rename', icon: 'pencil', onSelect: () => { naming.value = { from: g.name, name: g.name } } },
  { label: 'Remove the group', icon: 'trash', color: 'error' as const, onSelect: () => removeGroup(g.name) }
]]

// ---- Dragging between groups ----
const root = ref<HTMLElement | null>(null)
let sortables: Sortable[] = []
function setUpDragging() {
  sortables.forEach(s => s.destroy())
  sortables = []
  if (!props.editable || query.value) return
  for (const el of Array.from(root.value?.querySelectorAll<HTMLElement>('.automation-items') ?? [])) {
    const system = el.dataset.system === 'true'
    sortables.push(Sortable.create(el, {
      group: { name: `automation-${props.folder}`, pull: !system, put: !system },
      sort: !system && el.dataset.group !== Ungrouped,
      draggable: '.automation-item',
      // Dragged with the mouse (not the browser's own drag and drop): the same in every browser.
      forceFallback: true,
      animation: 120,
      onEnd: evt => {
        const name = (evt.item as HTMLElement).dataset.name!
        const to = (evt.to as HTMLElement).dataset.group!
        const from = (evt.from as HTMLElement).dataset.group!
        const index = evt.newDraggableIndex ?? 0
        // Vue draws the list: the item goes back where it was, then the groups change.
        evt.item.remove()
        evt.from.insertBefore(evt.item, evt.from.children[evt.oldIndex ?? 0] ?? null)
        if (from === to && (from === Ungrouped || evt.oldDraggableIndex === index)) return
        move(name, to, to === Ungrouped ? undefined : index)
      }
    }))
  }
}
watch(() => [shown.value.map(g => `${g.name}:${g.items.join(',')}`).join('|'), props.editable, query.value, [...folded.value].join(',')],
  () => nextTick(setUpDragging), { immediate: true })
onBeforeUnmount(() => sortables.forEach(s => s.destroy()))

function select(name: string) {
  emit('select', name)
}
</script>

<template>
  <div ref="root" class="automation-list">
    <div class="d-flex gap-1 px-2 pt-2 pb-1">
      <TInput v-model="search" size="sm" icon="search" :placeholder="`Search ${noun}s by name`" :aria-label="`Search ${noun}s by name`" class="flex-fill" />
      <TButton v-if="editable" size="sm" color="neutral" variant="ghost" icon="folder-plus" aria-label="New group" title="New group"
        @click="naming = { from: null, name: '' }" />
    </div>

    <button v-if="newItem && matches(String(newItem.label))" type="button" class="automation-item" :class="{ active: selected === '' }" @click="select('')">
      <TIcon :name="newItem.icon ?? 'file'" class="text-secondary flex-shrink-0" />
      <span class="text-truncate flex-fill">{{ newItem.label }}</span>
      <span class="automation-trailing">new</span>
    </button>

    <p v-if="nothing" class="small text-secondary px-3 py-2 mb-0">{{ empty }}</p>
    <p v-else-if="query && !shown.length && !(newItem && matches(String(newItem.label)))" class="small text-secondary px-3 py-2 mb-0">No {{ noun }} matches “{{ search }}”.</p>

    <section v-for="g in shown" :key="g.name" class="automation-group">
      <div class="automation-group-head">
        <button type="button" class="automation-group-toggle" :aria-expanded="isOpen(g.name)" @click="toggle(g.name)">
          <TIcon :name="isOpen(g.name) ? 'chevron-down' : 'chevron-right'" class="flex-shrink-0" />
          <TIcon v-if="g.system" name="lock" class="flex-shrink-0" title="Gears' own" />
          <span class="text-truncate">{{ g.label }}</span>
          <span class="automation-count">{{ g.items.length }}</span>
        </button>
        <TDropdown v-if="editable && !g.system && !g.ungrouped" :items="groupMenu(g)">
          <TButton size="sm" color="neutral" variant="ghost" icon="dots" :aria-label="`The group ${g.label}`" />
        </TDropdown>
      </div>
      <div v-show="isOpen(g.name)" class="automation-items" :data-group="g.name" :data-system="g.system">
        <div v-for="name in g.items" :key="name" class="automation-item" :class="{ active: selected === name, locked: g.system }" :data-name="name"
          role="button" tabindex="0" :aria-label="name" :aria-current="selected === name ? 'true' : undefined" :title="byName.get(name)?.title" @click="select(name)" @keydown.enter="select(name)">
          <TIcon :name="byName.get(name)?.icon ?? 'file'" class="text-secondary flex-shrink-0" />
          <span class="text-truncate flex-fill" :class="{ 'text-danger': byName.get(name)?.invalid }">{{ byName.get(name)?.label ?? name }}</span>
          <span class="automation-trailing">{{ byName.get(name)?.trailing }}</span>
          <TDropdown v-if="editable && !g.system" :items="moveTargets(name, g.name)" @click.stop>
            <TButton size="sm" color="neutral" variant="ghost" icon="folder-symlink" class="automation-move" :aria-label="`Move ${name} to a group`" @click.stop />
          </TDropdown>
        </div>
        <p v-if="!g.items.length && !query" class="small text-secondary px-3 py-1 mb-0">
          {{ g.system ? `Gears' own ${noun}s go here.` : `Empty: drag ${noun}s here, or use Move to.` }}
        </p>
      </div>
    </section>
  </div>

  <TModal v-model:open="namingOpen" :title="naming?.from === null ? 'New group' : `Rename ${naming?.from}`" size="sm">
    <form v-if="naming" @submit.prevent="saveName">
      <TFormField label="Name" :error="naming.name ? nameProblem ?? undefined : undefined">
        <TInput v-model="naming.name" autofocus placeholder="Imports" />
      </TFormField>
    </form>
    <template #footer>
      <TButton color="neutral" variant="ghost" label="Cancel" @click="naming = null" />
      <TButton :label="naming?.from === null ? 'Add' : 'Rename'" :disabled="!!nameProblem" :loading="saving" @click="saveName" />
    </template>
  </TModal>
</template>

<style scoped>
.automation-list { display: flex; flex-direction: column; min-height: 0; }
.automation-group-head { display: flex; align-items: center; padding: 0 0.25rem 0 0.25rem; }
.automation-group-toggle {
  display: flex; align-items: center; gap: 0.35rem; flex: 1; min-width: 0; border: 0; background: none; color: var(--tblr-secondary);
  font-size: 0.75rem; font-weight: 600; text-transform: uppercase; letter-spacing: 0.04em; padding: 0.5rem 0.5rem 0.25rem;
}
.automation-count { margin-left: auto; font-weight: 400; }
.automation-items { min-height: 0.5rem; }
.automation-item {
  display: flex; align-items: center; gap: 0.5rem; width: 100%; border: 0; background: none; text-align: left; cursor: pointer;
  padding: 0.35rem 0.5rem 0.35rem 1.5rem; border-radius: var(--tblr-border-radius); color: inherit;
}
.automation-item:hover, .automation-item:focus-visible { background: var(--tblr-bg-surface-secondary); }
.automation-item.active { background: var(--tblr-primary-lt); color: var(--tblr-primary); }
.automation-trailing { font-size: 0.7rem; color: var(--tblr-secondary); text-transform: uppercase; }
.automation-move { opacity: 0; }
.automation-item:hover .automation-move, .automation-item:focus-within .automation-move { opacity: 1; }
:global(.sortable-ghost) { opacity: 0.4; }
</style>
