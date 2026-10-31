<script setup lang="ts">
// Edits the sections of a form or detail view in place: each a title, one or two columns, and its
// fields (properties and has-one relations) with labels, and read-only for forms.
import { computed } from 'vue'
import type { RuntimeModel, ViewSection } from '../../api'
import { fieldInfo } from '../../runtime'

const props = defineProps<{ sections: ViewSection[]; model: RuntimeModel; form?: boolean }>()

const fields = computed(() => [...props.model.properties.map(p => p.name), ...props.model.relations.filter(r => r.foreignKey).map(r => r.name)])
const used = computed(() => new Set(props.sections.flatMap(s => s.fields.map(f => f.field))))
const unused = computed(() => fields.value.filter(f => !used.value.has(f)).map(f => ({ label: fieldInfo(props.model, f)?.label ?? f, value: f })))
const missingRequired = computed(() => props.form
  ? props.model.properties.filter(p => p.required && !used.value.has(p.name)).map(p => p.name)
  : [])
const columnItems = [{ label: 'One column', value: 1 }, { label: 'Two columns', value: 2 }]

function move<T>(list: T[], index: number, by: number) {
  const target = index + by
  if (target < 0 || target >= list.length) return
  const [item] = list.splice(index, 1)
  list.splice(target, 0, item)
}
</script>

<template>
  <TAlert v-if="missingRequired.length" color="warning" class="mb-0"
    :title="`Required, but not on the form: ${missingRequired.join(', ')}. New records will fail without them.`" />

  <TCard v-for="(section, s) in sections" :key="s" flush class="mb-0">
    <template #header>
      <div class="d-flex flex-wrap align-items-center gap-2 w-100">
        <div class="flex-fill" style="min-width: 12rem">
          <TInput :model-value="section.title ?? ''" placeholder="Section title (optional)" size="sm" aria-label="Section title"
            @update:model-value="v => section.title = v ? String(v) : null" />
        </div>
        <TSelect v-model="section.columns" :items="columnItems" size="sm" style="width: 9rem" aria-label="Columns" />
        <TSelectMenu :items="unused" placeholder="Add a field…" size="sm" style="width: 11rem" :model-value="null" aria-label="Add a field"
          @update:model-value="v => v && section.fields.push({ field: String(v), label: null, readOnly: false })" />
        <TButton size="sm" color="neutral" variant="ghost" icon="arrow-up" :disabled="s === 0" aria-label="Move section up" @click="move(sections, s, -1)" />
        <TButton size="sm" color="neutral" variant="ghost" icon="trash" aria-label="Remove section" @click="sections.splice(s, 1)" />
      </div>
    </template>
    <p v-if="!section.fields.length" class="card-body text-secondary mb-0">No fields yet.</p>
    <ul :class="['section-fields', { two: section.columns === 2 }]">
      <li v-for="(field, f) in section.fields" :key="field.field">
        <div class="d-flex flex-column">
          <TButton size="xs" color="neutral" variant="ghost" icon="chevron-up" :disabled="f === 0" aria-label="Move up" @click="move(section.fields, f, -1)" />
          <TButton size="xs" color="neutral" variant="ghost" icon="chevron-down" :disabled="f === section.fields.length - 1" aria-label="Move down" @click="move(section.fields, f, 1)" />
        </div>
        <div class="flex-fill" style="min-width: 0">
          <code class="d-block text-truncate small text-secondary">{{ field.field }}</code>
          <TInput :model-value="field.label ?? ''" :placeholder="fieldInfo(model, field.field)?.label ?? field.field" size="sm" aria-label="Label"
            @update:model-value="v => field.label = v ? String(v) : null" />
        </div>
        <TCheckbox v-if="form" v-model="field.readOnly" label="Read-only" class="mb-0 text-nowrap" />
        <TButton size="sm" color="neutral" variant="ghost" icon="x" aria-label="Remove field" @click="section.fields.splice(f, 1)" />
      </li>
    </ul>
  </TCard>

  <div>
    <TButton size="sm" color="neutral" icon="plus" label="Section" @click="sections.push({ title: null, columns: 1, fields: [] })" />
  </div>
</template>

<style scoped>
/* The fields in one or two columns, with hairlines between them. */
.section-fields {
  display: grid;
  gap: var(--tblr-border-width);
  margin: 0;
  padding: 0;
  list-style: none;
  background: var(--tblr-border-color);
}
@media (min-width: 576px) {
  .section-fields.two { grid-template-columns: 1fr 1fr; }
}
.section-fields > li {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  padding: 0.5rem 0.75rem;
  background: var(--tblr-bg-surface);
}
</style>
