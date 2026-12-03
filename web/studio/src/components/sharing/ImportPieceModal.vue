<script setup lang="ts">
// Import into a project (Project-Export-Plan step 5): an export file (a piece, or a whole project),
// what it would do item by item (new, the same as here, or clashing by name), an answer for each
// clash (Skip, the default, Replace, or Keep both with the import's renamed, which what refers to it
// in the import follows), then the import as one commit to Development, saved for
// Build. A change that affects existing data (a replaced model's columns) is confirmed first.
// What it needs (credentials, secrets, locations) is set in the project's Vault and Storages.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { ApiError, api, errorText, type GearsExportDocument, type ImportChoice, type ImportPlan, type ImportPlanItem } from '../../api'
import { kindName } from './sharing'

const props = defineProps<{ projectId: string }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ imported: [] }>()
const toast = useToast()

const input = ref<HTMLInputElement | null>(null)
const document = ref<GearsExportDocument | null>(null)
const fileName = ref('')
const plan = ref<ImportPlan | null>(null)
const choices = ref<Record<string, ImportChoice>>({})
/** Keep both's new names, by item. */
const newNames = ref<Record<string, string>>({})
const confirming = ref<{ target: string; description: string }[] | null>(null)
const error = ref('')
const busy = ref(false)
const log = ref('')

watch(open, value => {
  if (!value) return
  document.value = null
  plan.value = null
  choices.value = {}
  newNames.value = {}
  confirming.value = null
  error.value = ''
  log.value = ''
})

const key = (i: ImportPlanItem) => `${i.kind}:${i.name}`

async function choose(event: Event) {
  const chosen = (event.target as HTMLInputElement).files?.[0]
  if (input.value) input.value.value = ''
  if (!chosen) return
  error.value = ''
  plan.value = null
  try {
    const parsed = JSON.parse(await chosen.text()) as GearsExportDocument
    if (typeof parsed?.format !== 'string' || !parsed.format.startsWith('gears-export/'))
      throw new Error('It isn\'t a Gears export.')
    document.value = parsed
    fileName.value = chosen.name
    busy.value = true
    plan.value = await api.planImport(props.projectId, parsed)
    choices.value = Object.fromEntries(plan.value.items.filter(i => i.status === 'Clash').map(i => [key(i), 'Skip' as ImportChoice]))
    newNames.value = Object.fromEntries(plan.value.items.filter(i => i.status === 'Clash').map(i => [key(i), `${i.name} 2`]))
  } catch (e) {
    error.value = e instanceof SyntaxError ? `${chosen.name} isn't JSON.` : errorText(e, 'The export couldn\'t be read.')
    document.value = null
  } finally {
    busy.value = false
  }
}

const groups = computed(() => {
  const by = new Map<string, ImportPlanItem[]>()
  for (const item of plan.value?.items ?? []) by.set(item.kind, [...(by.get(item.kind) ?? []), item])
  return [...by.entries()].map(([kind, items]) => ({ kind, label: kindName(kind, items.length), items }))
})
const counts = computed(() => {
  const items = plan.value?.items ?? []
  return { added: items.filter(i => i.status === 'New').length, same: items.filter(i => i.status === 'Same').length, clashes: items.filter(i => i.status === 'Clash').length }
})
const replacing = computed(() => Object.values(choices.value).filter(c => c !== 'Skip').length)
const unnamed = computed(() => Object.entries(choices.value).some(([k, c]) => c === 'KeepBoth' && !newNames.value[k]?.trim()))
const writes = computed(() => counts.value.added + replacing.value)
// The one-of-a-kind items (the theme, the menu, the logo…) can't be kept twice.
const single = new Set(['theme', 'navigation', 'footer', 'api', 'application', 'modelAccess', 'automationGroups', 'logo', 'file'])
const choiceItems = (i: ImportPlanItem) => [
  { label: "Keep this project's", value: 'Skip' },
  { label: "Replace it with the import's", value: 'Replace' },
  { label: "Keep both, the import's renamed", value: 'KeepBoth', disabled: single.has(i.kind) }
]
const needs = computed(() => plan.value?.needs ?? null)
const needLines = computed(() => {
  const n = needs.value
  if (!n) return []
  return [
    ...n.credentials.map(c => `Credential ${c.name} (${c.usedBy.join(', ')})`),
    ...n.secrets.map(s => `Secret ${s.name} (${s.usedBy.join(', ')})`),
    ...n.storages.map(s => `${s.name}'s location (${s.kind})`),
    ...(n.mail ? ['A mail server'] : []),
    ...n.groups.map(g => `User Group ${g}`),
    ...n.nodePackages.map(p => `Node package ${p.id} ${p.version}, fetched from ${p.feed ?? 'the package feeds'} as it imports`)
  ]
})

async function run(confirmed: boolean) {
  if (!document.value) return
  busy.value = true
  error.value = ''
  log.value = ''
  try {
    const answers = Object.entries(choices.value).map(([k, choice]) => {
      const at = k.indexOf(':')
      return { kind: k.slice(0, at), name: k.slice(at + 1), choice, newName: choice === 'KeepBoth' ? newNames.value[k]?.trim() ?? null : null }
    })
    const started = await api.importInto(props.projectId, document.value, answers, false, confirmed)
    if (started.run) {
      let current = started.run
      while (current.status === 'Running' || current.status === 'Queued') {
        await new Promise(resolve => setTimeout(resolve, 1000))
        current = await api.build(props.projectId, current.id)
      }
      if (current.status !== 'Succeeded') {
        log.value = current.log ?? ''
        throw new Error('The import failed, and nothing was changed. Its log is below.')
      }
    }
    toast.add({ title: `Imported ${document.value.name}.`, description: 'Saved to Development: build it from Models.', color: 'success', icon: 'check' })
    open.value = false
    emit('imported')
  } catch (e) {
    if (e instanceof ApiError && e.code === 'confirmation_required')
      confirming.value = (e.body?.changes ?? []) as { target: string; description: string }[]
    else
      error.value = errorText(e, 'It couldn\'t be imported.')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" title="Import" size="lg"
    description="From a Gears export: a piece of a project, or a whole one. It's saved to Development as one commit, for Build.">
    <TAlert v-if="error" color="error" :title="error" class="mb-3" />
    <pre v-if="log" class="small bg-body-tertiary p-2 rounded mb-3 import-log">{{ log }}</pre>
    <input ref="input" type="file" accept=".json,application/json" class="d-none" @change="choose" />
    <div class="d-flex align-items-center gap-2 mb-3">
      <TButton variant="outline" icon="file-upload" :label="document ? 'Choose another' : 'Choose a file'" :loading="busy && !plan" @click="input?.click()" />
      <span v-if="document" class="small"><strong>{{ document.name }}</strong> · {{ fileName }}</span>
    </div>

    <template v-if="plan">
      <TAlert v-for="w in plan.warnings" :key="w" color="warning" :title="w" class="mb-2" />
      <p class="small text-secondary">
        {{ counts.added }} new, {{ counts.same }} the same as here<template v-if="counts.clashes">, {{ counts.clashes }} with a name this project has already: choose for each</template>.
      </p>
      <div class="vstack gap-2 import-items">
        <section v-for="g in groups" :key="g.kind">
          <div class="small fw-medium text-secondary mb-1">{{ g.label }}</div>
          <div v-for="i in g.items" :key="key(i)" class="d-flex align-items-center gap-2 py-1 border-bottom">
            <span class="flex-fill text-truncate" :class="{ 'text-secondary': i.status === 'Same' }">{{ i.name }}</span>
            <TBadge v-if="i.status === 'New'" color="success" label="New" />
            <TBadge v-else-if="i.status === 'Same'" color="neutral" label="The same" />
            <template v-else>
              <TInput v-if="choices[key(i)] === 'KeepBoth'" v-model="newNames[key(i)]" size="sm" class="import-name" :aria-label="`${kindName(i.kind, 1)} ${i.name}, imported as`" />
              <TSelect v-model="choices[key(i)]" :items="choiceItems(i)" size="sm" class="import-choice" :aria-label="`${kindName(i.kind, 1)} ${i.name}`" />
            </template>
          </div>
        </section>
      </div>
      <template v-if="needLines.length">
        <div class="small fw-medium mt-3 mb-1">What it needs</div>
        <ul class="small text-secondary mb-0 ps-3">
          <li v-for="line in needLines" :key="line">{{ line }}</li>
        </ul>
        <p class="small text-secondary mt-1 mb-0">Set them in each environment's Vault, Storages, Mail and Members.</p>
      </template>
      <TAlert v-if="confirming" color="warning" title="Some changes affect existing data. Import anyway?" class="mt-3 mb-0">
        <ul class="mb-0 mt-1 ps-3 small">
          <li v-for="c in confirming" :key="c.target + c.description">{{ c.target }}: {{ c.description }}</li>
        </ul>
      </TAlert>
    </template>

    <template #footer="{ close }">
      <TButton color="neutral" label="Cancel" @click="close" />
      <TButton v-if="confirming" color="warning" icon="alert-triangle" label="Confirm and import" :loading="busy" @click="run(true)" />
      <TButton v-else icon="package-import" :label="writes ? `Import ${writes} item${writes === 1 ? '' : 's'}` : 'Nothing to import'" :loading="busy && !!plan"
        :disabled="!plan || !writes || unnamed" @click="run(false)" />
    </template>
  </TModal>
</template>

<style scoped>
.import-items { max-height: 24rem; overflow: auto; }
.import-choice { width: 15rem; }
.import-name { width: 11rem; }
.import-log { max-height: 12rem; overflow: auto; white-space: pre-wrap; }
</style>
