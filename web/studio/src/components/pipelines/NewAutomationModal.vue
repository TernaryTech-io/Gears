<script setup lang="ts">
// New pipeline and New workflow (File-Storage-Plan S8 step 6): a blank one, or one started from
// a template, Gears' own. A template asks for its values (storages, file types, days, an email),
// and the server builds an ordinary definition from them, which goes to the editor unsaved:
// nothing ties it to the template afterwards.
import { computed, ref, watch } from 'vue'
import { api, errorText, type AutomationTemplateView, type PipelineDefinition, type PipelineIssue } from '../../api'
import { session } from '../../session'

const props = defineProps<{ projectId: string; kind: 'pipeline' | 'workflow'; name: string }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ blank: []; created: [pipeline: PipelineDefinition, issues: PipelineIssue[]] }>()

const templates = ref<AutomationTemplateView[]>([])
const chosen = ref<AutomationTemplateView | null>(null)
const values = ref<Record<string, string>>({})
const name = ref('')
const error = ref('')
const busy = ref(false)
const storages = ref<string[]>([])
/** The connected storages (not managed): what an Index pipeline scans. */
const connected = ref<string[]>([])
const models = ref<{ name: string; fileType: boolean }[]>([])

watch(open, async now => {
  if (!now) return
  chosen.value = null
  error.value = ''
  try {
    const [list, defined, model] = await Promise.all([
      api.automationTemplates(props.projectId, props.kind),
      api.storages(props.projectId, session.environment).catch(() => null),
      api.model(props.projectId).catch(() => null)
    ])
    templates.value = list
    storages.value = ['App files', ...(defined?.storages ?? []).map(s => s.storage.name)]
    connected.value = (defined?.storages ?? []).filter(s => !s.storage.managed).map(s => s.storage.name)
    models.value = (model?.document.models ?? []).filter(m => m.name && !m.shape && !m.embedded).map(m => ({ name: m.name, fileType: !!m.fileType }))
  } catch (e) {
    error.value = errorText(e, 'The templates couldn\'t be read.')
  }
})

function pick(template: AutomationTemplateView) {
  chosen.value = template
  values.value = Object.fromEntries(template.parameters.map(p => [p.name, p.default ?? '']))
  name.value = template.id + (props.name.match(/-\d+$/)?.[0] ?? '')
  error.value = ''
}
function blank() {
  open.value = false
  emit('blank')
}
const missing = computed(() => chosen.value?.parameters.find(p => p.required && !String(values.value[p.name] ?? '').trim()) ?? null)
const itemsFor = (type: string) => type === 'Storage'
  // Only a connected storage is scanned: the Index template offers those.
  ? (chosen.value?.id === 'index' ? connected.value : storages.value).map(s => ({ label: s, value: s }))
  : (type === 'FileType' ? models.value.filter(m => m.fileType) : models.value).map(m => ({ label: m.name, value: m.name }))

// The Index template's time of day is for a daily scan only.
const shown = (p: AutomationTemplateView['parameters'][number]) => !(chosen.value?.id === 'index' && p.name === 'at' && values.value.schedule !== 'daily')

async function create() {
  if (!chosen.value || missing.value || !name.value.trim()) return
  busy.value = true
  error.value = ''
  try {
    // Every value goes as text (a number field gives a number); the server reads them by the template's parameters.
    const given = Object.fromEntries(Object.entries(values.value).map(([k, v]) => [k, v == null ? '' : String(v)]))
    const built = await api.buildAutomationTemplate(props.projectId, chosen.value.id, name.value.trim(), given)
    open.value = false
    emit('created', built.pipeline, built.issues)
  } catch (e) {
    error.value = errorText(e, 'It couldn\'t be made.')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" :title="chosen ? chosen.title : `New ${kind}`" size="lg">
    <TAlert v-if="error" color="error" :title="error" class="mb-3" />
    <div v-if="!chosen" class="vstack gap-2">
      <button type="button" class="new-choice" @click="blank">
        <TIcon name="file-plus" class="text-secondary" />
        <span><span class="fw-medium d-block">Blank</span><span class="small text-secondary">{{ kind === 'workflow' ? 'A Manual trigger, then your own steps.' : 'An empty canvas.' }}</span></span>
      </button>
      <div v-if="templates.length" class="small text-secondary mt-2">Start from a template</div>
      <button v-for="t in templates" :key="t.id" type="button" class="new-choice" @click="pick(t)">
        <TIcon name="template" class="text-primary" />
        <span><span class="fw-medium d-block">{{ t.title }}</span><span class="small text-secondary">{{ t.description }}</span></span>
      </button>
    </div>
    <div v-else class="vstack gap-3">
      <p class="small text-secondary mb-0">{{ chosen.description }}</p>
      <TFormField label="Name" required>
        <TInput v-model="name" aria-label="Name" />
      </TFormField>
      <TFormField v-for="p in chosen.parameters.filter(shown)" :key="p.name" :label="p.label" :description="p.description ?? undefined" :required="p.required">
        <TSelect v-if="p.type === 'Storage' || p.type === 'FileType' || p.type === 'Model'" v-model="values[p.name]" :items="itemsFor(p.type)" :aria-label="p.label"
          :placeholder="p.required ? 'Choose…' : 'Any'" />
        <TSelect v-else-if="p.type === 'Choice'" v-model="values[p.name]" :items="(p.choices ?? []).map(c => ({ label: c.label, value: c.value }))" :aria-label="p.label" />
        <TSwitch v-else-if="p.type === 'Boolean'" :model-value="values[p.name] === 'true'" :aria-label="p.label" class="mb-0"
          @update:model-value="v => values[p.name] = v ? 'true' : 'false'" />
        <TInput v-else v-model="values[p.name]" :type="p.type === 'Number' ? 'number' : p.type === 'Email' ? 'email' : 'text'"
          :placeholder="p.type === 'Time' ? '08:00' : undefined" :aria-label="p.label" />
      </TFormField>
    </div>
    <template #footer>
      <TButton v-if="chosen" color="neutral" variant="ghost" icon="arrow-left" label="Templates" class="me-auto" @click="chosen = null" />
      <TButton color="neutral" variant="ghost" label="Cancel" @click="open = false" />
      <TButton v-if="chosen" icon="check" label="Create" :loading="busy" :disabled="!!missing || !name.trim()" @click="create" />
    </template>
  </TModal>
</template>

<style scoped>
.new-choice {
  display: flex; align-items: flex-start; gap: .75rem; width: 100%; text-align: start; padding: .75rem;
  background: var(--tblr-bg-surface); border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius);
}
.new-choice:hover { border-color: var(--tblr-primary); }
</style>
