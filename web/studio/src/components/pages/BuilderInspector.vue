<script setup lang="ts">
// The inspector: the selected component's properties (or the page's, when nothing is selected),
// grouped as the component types group them (Content, Interaction, Appearance, Spacing), with its
// name, its place on the grid, and the events and methods event handlers will use (phase 2).
import { computed, ref, watch } from 'vue'
import { PAGE, useBuilder } from './builder'
import PropertyField from './PropertyField.vue'

const props = defineProps<{ pageNameProblem: (name: string) => string | null }>()
const emit = defineEmits<{ renamePage: [name: string]; deletePage: [] }>()
const builder = useBuilder()

const location = computed(() => (builder.selected.value ? builder.locate(builder.selected.value) : null))
const component = computed(() => location.value?.component ?? null)
const type = computed(() => builder.typeOf(component.value))
const disabled = computed(() => !builder.canEdit.value)

const sections = computed(() => builder.catalog.sections
  .map(section => ({ section, properties: type.value.properties.filter(p => p.section === section) }))
  .filter(s => s.properties.length))

// The name, applied when it's valid (on Enter or leaving the field).
const name = ref('')
watch(() => component.value?.name ?? builder.page.value.name, value => { name.value = value }, { immediate: true })
const nameProblem = computed(() => {
  const value = name.value.trim()
  if (component.value) return value === component.value.name ? null : builder.nameProblem(value, component.value.id)
  return value === builder.page.value.name ? null : props.pageNameProblem(value)
})
function applyName() {
  const value = name.value.trim()
  if (nameProblem.value) return
  if (component.value) {
    if (value !== component.value.name) builder.rename(component.value.id, value)
  } else if (value !== builder.page.value.name) emit('renamePage', value)
}

// Its place on a grid, in columns and rows.
const onGrid = computed(() => location.value?.layout === 'Grid' && !!component.value?.layout)
function setPlace(key: 'x' | 'y' | 'w' | 'h', value: number | null | undefined) {
  const layout = component.value?.layout
  if (!layout || value == null) return
  const next = { ...layout, [key]: Math.round(value) }
  next.w = Math.max(1, Math.min(builder.catalog.columns, next.w))
  next.x = Math.max(0, Math.min(builder.catalog.columns - next.w, next.x))
  next.y = Math.max(0, next.y)
  next.h = Math.max(1, next.h)
  builder.place(component.value!.id, next)
}

const where = computed(() => {
  const at = location.value
  if (!at) return 'The page itself'
  if (at.layout === null) return 'A frame of the page'
  if (!at.owner) return 'On the page\'s canvas'
  return `In ${at.owner.name}`
})
</script>

<template>
  <div class="inspector">
    <div class="inspector-head">
      <div class="d-flex align-items-center gap-2">
        <span class="inspector-icon"><TIcon :name="type.icon" /></span>
        <div class="min-w-0 flex-fill">
          <div class="fw-medium text-truncate">{{ component ? component.name : (builder.page.value.name || 'New page') }}</div>
          <div class="small text-secondary text-truncate">{{ type.label }} · {{ where }}</div>
        </div>
        <TDropdown v-if="builder.canEdit.value" align="end" :items="component
          ? [[{ label: 'Duplicate', icon: 'copy', onSelect: () => builder.duplicate(component!.id) }],
             [{ label: 'Delete', icon: 'trash', color: 'error', onSelect: () => builder.remove(component!.id) }]]
          : [[{ label: 'Delete the page', icon: 'trash', color: 'error', onSelect: () => emit('deletePage') }]]">
          <TButton size="sm" variant="ghost" color="neutral" icon="dots" square aria-label="More" />
        </TDropdown>
      </div>
      <TFormField :label="component ? 'Name' : 'Page name'" :error="nameProblem ?? undefined" class="mt-2 mb-0"
        :description="component ? 'Event handlers name it by this.' : 'Its place in the menu and its address in the app.'">
        <TInput v-model="name" size="sm" :disabled="disabled" :invalid="!!nameProblem" :class="{ 'font-monospace': !!component }"
          @keydown.enter="applyName" @blur="applyName" />
      </TFormField>
    </div>

    <div class="inspector-body">
      <section v-for="{ section, properties } in sections" :key="section" class="inspector-section">
        <h4 class="inspector-section-title">{{ section }}</h4>
        <div class="vstack gap-2">
          <PropertyField v-for="definition in properties" :key="`${builder.selected.value ?? PAGE}.${definition.key}`" :definition="definition"
            :value="builder.prop(component, definition.key)" :disabled="disabled"
            @change="v => builder.setProp(component?.id ?? null, definition.key, v)" />
          <template v-if="section === 'Spacing' && onGrid">
            <div class="place-grid">
              <label>Column<TInputNumber :model-value="component!.layout!.x + 1" size="sm" :min="1" :max="12" :disabled="disabled" @update:model-value="v => setPlace('x', v == null ? v : v - 1)" /></label>
              <label>Width<TInputNumber :model-value="component!.layout!.w" size="sm" :min="1" :max="12" :disabled="disabled" @update:model-value="v => setPlace('w', v)" /></label>
              <label>Row<TInputNumber :model-value="component!.layout!.y + 1" size="sm" :min="1" :disabled="disabled" @update:model-value="v => setPlace('y', v == null ? v : v - 1)" /></label>
              <label>Height<TInputNumber :model-value="component!.layout!.h" size="sm" :min="1" :disabled="disabled" @update:model-value="v => setPlace('h', v)" /></label>
            </div>
            <div class="small text-secondary">Columns of 12, rows of {{ builder.catalog.rowHeight }} px.</div>
          </template>
        </div>
      </section>

      <section v-if="onGrid && !sections.some(s => s.section === 'Spacing')" class="inspector-section">
        <h4 class="inspector-section-title">Spacing</h4>
        <div class="place-grid">
          <label>Column<TInputNumber :model-value="component!.layout!.x + 1" size="sm" :min="1" :max="12" :disabled="disabled" @update:model-value="v => setPlace('x', v == null ? v : v - 1)" /></label>
          <label>Width<TInputNumber :model-value="component!.layout!.w" size="sm" :min="1" :max="12" :disabled="disabled" @update:model-value="v => setPlace('w', v)" /></label>
          <label>Row<TInputNumber :model-value="component!.layout!.y + 1" size="sm" :min="1" :disabled="disabled" @update:model-value="v => setPlace('y', v == null ? v : v - 1)" /></label>
          <label>Height<TInputNumber :model-value="component!.layout!.h" size="sm" :min="1" :disabled="disabled" @update:model-value="v => setPlace('h', v)" /></label>
        </div>
      </section>

      <section v-if="type.events.length || type.methods.length" class="inspector-section">
        <h4 class="inspector-section-title">Events <TBadge color="neutral" label="Phase 2" class="ms-1" /></h4>
        <p class="small text-secondary mb-2">Event handlers will run actions when these happen.</p>
        <ul class="event-list">
          <li v-for="event in type.events" :key="event.name"><code>{{ event.name }}</code> <span class="text-secondary">{{ event.description }}</span></li>
        </ul>
        <template v-if="type.methods.length">
          <p class="small text-secondary mb-1 mt-2">Other components' handlers can call:</p>
          <div class="d-flex flex-wrap gap-1">
            <TBadge v-for="method in type.methods" :key="method.name" color="neutral" :label="`${method.name}()`" :title="method.description" />
          </div>
        </template>
      </section>
    </div>
  </div>
</template>

<style scoped>
.inspector { display: flex; flex-direction: column; height: 100%; min-height: 0; }
.inspector-head { padding: 0.75rem; border-bottom: 1px solid var(--tblr-border-color); }
.inspector-icon { display: grid; place-items: center; width: 2rem; height: 2rem; border-radius: var(--tblr-border-radius); background: var(--tblr-bg-surface-secondary); color: var(--tblr-secondary); flex-shrink: 0; }
.inspector-body { flex: 1; min-height: 0; overflow-y: auto; }
.inspector-section { padding: 0.75rem; border-bottom: 1px solid var(--tblr-border-color); }
.inspector-section-title { display: flex; align-items: center; font-size: 0.8125rem; font-weight: 600; margin-bottom: 0.625rem; }
.place-grid { display: grid; grid-template-columns: 1fr 1fr; gap: 0.5rem; }
.place-grid label { display: flex; flex-direction: column; gap: 0.15rem; font-size: 0.75rem; color: var(--tblr-secondary); }
.event-list { list-style: none; padding: 0; margin: 0; display: flex; flex-direction: column; gap: 0.25rem; font-size: 0.8125rem; }
</style>
