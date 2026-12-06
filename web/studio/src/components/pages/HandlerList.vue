<script setup lang="ts">
// A list of event handlers, in the order they run: an event's (the inspector's Event handlers), or
// those after an action (Then, If it fails), which have no event of their own. Each shows what it
// does in a line, opens to its settings, and can be turned off, moved, copied or deleted.
import { computed, ref } from 'vue'
import type { ComponentEventHandler, ComponentType, DataItem, JsonValue, PageComponent } from '../../api'
import { newId, useBuilder } from './builder'
import HandlerEditor from './HandlerEditor.vue'

const props = defineProps<{
  handlers: ComponentEventHandler[]
  /** Whose events (null after an action: the handlers have no event). */
  type: ComponentType | null
  /** The component they're on (for a panel's footer buttons). */
  component: PageComponent | null
  /** The data items they can name. */
  items: DataItem[]
  /** 0 for an event's handlers, 1 and 2 after actions. */
  level: number
  disabled?: boolean
}>()
const emit = defineEmits<{ change: [next: ComponentEventHandler[], coalesce?: string] }>()
const builder = useBuilder()
const open = ref<string | null>(null)

const actionLabel = (name: string) => builder.catalog.actions.find(a => a.name === name)?.label ?? name
const text = (v: JsonValue | undefined) => (typeof v === 'string' ? v : v === null || v === undefined ? '' : JSON.stringify(v))
const short = (s: string) => (s.length > 32 ? `${s.slice(0, 31)}…` : s)

/** What a handler does, in a few words. */
function summary(h: ComponentEventHandler) {
  const p = h.params ?? {}
  switch (h.action) {
    case 'controlComponent': return h.target ? `${h.target}.${h.method ?? '?'}()` : 'Control component'
    case 'refreshData': return `Refresh ${h.target ?? '?'}`
    case 'setVariable': return `Set ${h.target ?? '?'}`
    case 'goTo': return `Go to ${short(text(p.page) || text(p.url) || '?')}`
    case 'showNotification': return `Notify: ${short(text(p.title) || text(p.message))}`
    case 'confirm': return `Confirm: ${short(text(p.message) || text(p.title))}`
    case 'copyToClipboard': return `Copy ${short(text(p.text))}`
    case 'download': {
      const src = p.src && typeof p.src === 'object' && !Array.isArray(p.src) ? p.src : {}
      return `Download ${short(text(p.fileName) || text(src.name) || text(src.url))}`
    }
    default: return actionLabel(h.action)
  }
}
const eventLabel = (h: ComponentEventHandler) => {
  const event = props.type?.events.find(e => e.name === h.event)
  if (!event) return h.event
  if (!event.source) return event.name
  return `${event.name} (${builder.partsOf(props.component, event.source).find(p => p.id === h.source)?.label ?? '?'})`
}

function replace(index: number, next: ComponentEventHandler, coalesce?: string) {
  emit('change', props.handlers.map((h, i) => (i === index ? next : h)), coalesce && `${props.handlers[index]!.id}.${coalesce}`)
}
function move(index: number, by: number) {
  const list = [...props.handlers]
  const [h] = list.splice(index, 1)
  list.splice(index + by, 0, h!)
  emit('change', list)
}
/** A copy with new ids, throughout (ids are unique among a component's handlers). */
function copyOf(h: ComponentEventHandler): ComponentEventHandler {
  const fresh = (x: ComponentEventHandler): ComponentEventHandler => ({
    ...x, id: newId(), ...(x.onSuccess ? { onSuccess: x.onSuccess.map(fresh) } : {}), ...(x.onFailure ? { onFailure: x.onFailure.map(fresh) } : {})
  })
  return fresh(JSON.parse(JSON.stringify(h)))
}
function duplicate(index: number) {
  const list = [...props.handlers]
  const copy = copyOf(list[index]!)
  list.splice(index + 1, 0, copy)
  emit('change', list)
  open.value = copy.id
}
function remove(index: number) {
  emit('change', props.handlers.filter((_, i) => i !== index))
}
function add() {
  // Its click, or its first event; one from a part of it names its first part (a hero's click: any slide).
  const event = props.type ? props.type.events.find(e => e.name === 'click') ?? props.type.events[0] : undefined
  const source = event?.source && event.source !== 'slides' ? builder.partsOf(props.component, event.source)[0]?.id ?? null : null
  const handler: ComponentEventHandler = { id: newId(), event: event?.name ?? '', ...(source ? { source } : {}), action: 'showNotification', params: { title: 'Done' } }
  emit('change', [...props.handlers, handler])
  open.value = handler.id
}
const canAdd = computed(() => !props.type || props.type.events.some(e => !e.source || builder.partsOf(props.component, e.source).length > 0))
const menu = (index: number) => [[
  ...(index > 0 ? [{ label: 'Move up', icon: 'arrow-up', onSelect: () => move(index, -1) }] : []),
  ...(index < props.handlers.length - 1 ? [{ label: 'Move down', icon: 'arrow-down', onSelect: () => move(index, 1) }] : []),
  { label: 'Duplicate', icon: 'copy', onSelect: () => duplicate(index) }
], [{ label: 'Delete', icon: 'trash', color: 'error' as const, onSelect: () => remove(index) }]]
</script>

<template>
  <div class="handler-list">
    <div v-for="(h, i) in handlers" :key="h.id" :class="['handler', { off: h.disabled, open: open === h.id }]">
      <div class="handler-line">
        <TSwitch :model-value="!h.disabled" size="sm" class="mb-0 handler-switch" :disabled="disabled" :aria-label="h.disabled ? 'Turn it on' : 'Turn it off'"
          :title="h.disabled ? 'Off: it doesn\'t run' : 'On'" @update:model-value="on => replace(i, { ...h, disabled: !on })" />
        <button type="button" class="handler-summary" :aria-expanded="open === h.id" @click="open = open === h.id ? null : h.id">
          <code v-if="type" class="handler-event">{{ eventLabel(h) }}</code>
          <span class="text-truncate">{{ summary(h) }}</span>
          <span class="handler-marks">
            <TIcon v-if="h.when" name="filter" title="Only when" />
            <TIcon v-if="h.debounce" name="clock" :title="`Waits ${h.debounce} ms`" />
            <span v-if="h.onSuccess?.length || h.onFailure?.length" class="handler-count" title="Handlers after it">+{{ (h.onSuccess?.length ?? 0) + (h.onFailure?.length ?? 0) }}</span>
          </span>
          <TIcon :name="open === h.id ? 'chevron-up' : 'chevron-down'" class="text-secondary ms-auto flex-none" />
        </button>
        <TDropdown v-if="!disabled" align="end" :items="menu(i)">
          <TButton size="sm" variant="ghost" color="neutral" icon="dots" square :aria-label="`More for ${summary(h)}`" />
        </TDropdown>
      </div>
      <HandlerEditor v-if="open === h.id" :handler="h" :type="type" :component="component" :items="items" :level="level" :disabled="disabled"
        @change="(next, coalesce) => replace(i, next, coalesce)" />
    </div>
    <TButton v-if="!disabled && canAdd" size="sm" variant="outline" color="neutral" icon="plus" :label="level ? 'Add one' : 'Add an event handler'" @click="add" />
  </div>
</template>

<style scoped>
.handler-list { display: flex; flex-direction: column; gap: 0.375rem; }
.handler { border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); background: var(--tblr-bg-surface); }
.handler.off .handler-summary { opacity: 0.55; text-decoration: line-through; }
.handler-line { display: flex; align-items: center; gap: 0.25rem; padding: 0.125rem 0.25rem 0.125rem 0.5rem; }
.handler-switch { flex: none; }
.handler-summary { display: flex; align-items: center; gap: 0.375rem; flex: 1; min-width: 0; padding: 0.3rem 0.25rem; border: 0; background: none; color: inherit; font-size: 0.8125rem; text-align: start; }
.handler-event { flex: none; font-size: 0.75rem; }
.handler-marks { display: inline-flex; align-items: center; gap: 0.25rem; color: var(--tblr-secondary); flex: none; }
.handler-count { font-size: 0.6875rem; }
</style>
