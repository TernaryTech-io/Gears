<script setup lang="ts">
// The Page Builder's Modules tab: the project's modules, each with its description, size and
// inputs, to place on the page (into the selected container, or at the bottom of the canvas). In
// the Module Builder it says modules don't go inside modules yet.
import { computed, ref } from 'vue'
import { useRouter } from 'vue-router'
import { useBuilder } from './builder'
import { inputsOf } from './modules'

const props = defineProps<{ projectId: string }>()
const builder = useBuilder()
const router = useRouter()
const search = ref('')
const shown = computed(() => builder.modules.value.filter(m => m.name.toLowerCase().includes(search.value.trim().toLowerCase())))
// Gears' forms for each model in a group of their own, after the others.
const groups = computed(() => [
  { label: '', list: shown.value.filter(m => !m.generated) },
  { label: 'Made from models', list: shown.value.filter(m => m.generated) }
].filter(g => g.list.length))
const open = (name: string) => router.push({ path: `/projects/${props.projectId}/modules`, query: { page: name } })
</script>

<template>
  <div v-if="builder.kind.value === 'module'" class="p-3">
    <TEmpty icon="packages" title="Modules go on pages" description="A module can't hold another module yet. Place modules on pages in the Page Builder." />
  </div>
  <div v-else class="vstack gap-2 p-2">
    <TInput v-if="builder.modules.value.length > 4" v-model="search" icon="search" size="sm" placeholder="Search modules" aria-label="Search modules" />
    <TEmpty v-if="!builder.modules.value.length" icon="packages" title="No modules yet"
      description="Make one in the Module Builder, or with Save as module on a container's menu (…)." />
    <template v-for="g in groups" :key="g.label">
    <h4 v-if="g.label" class="modules-group">{{ g.label }}</h4>
    <div v-for="m in g.list" :key="m.name" class="module-tile">
      <div class="d-flex align-items-center gap-2">
        <TIcon :name="m.generated ? 'forms' : 'packages'" class="text-secondary" />
        <span class="fw-medium text-truncate flex-fill">{{ m.name }}</span>
        <TBadge v-if="m.generated?.gone" color="error" :label="`${m.generated.model} is gone`" />
        <TBadge v-else-if="m.generated?.edited" color="neutral" label="Edited" />
        <TButton size="sm" variant="ghost" color="neutral" icon="pencil" square :aria-label="`Edit ${m.name} in the Module Builder`" @click="open(m.name)" />
        <TButton size="sm" variant="outline" color="primary" icon="plus" label="Add" :disabled="!builder.canEdit.value" @click="builder.addModule(m)" />
      </div>
      <div v-if="m.description" class="small text-secondary">{{ m.description }}</div>
      <div class="small text-secondary">
        {{ m.width }} × {{ m.height }}{{ inputsOf(m).length ? ` · inputs: ${inputsOf(m).map(i => i.name + (i.required ? '*' : '')).join(', ')}` : '' }}
      </div>
    </div>
    </template>
  </div>
</template>

<style scoped>
.modules-group { font-size: 0.75rem; font-weight: 600; color: var(--tblr-secondary); margin: 0.5rem 0 0; }
.module-tile { display: flex; flex-direction: column; gap: 0.25rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
</style>
