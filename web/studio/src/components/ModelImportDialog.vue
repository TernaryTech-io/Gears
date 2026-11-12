<script setup lang="ts">
// Models › New from file: drop or pick a file (CSV, XLSX, JSON, YAML or DBML), or paste text, and
// the server reads the models in it with each field's type inferred from its values (ModelImport);
// nested records (or DBML's Refs) make related models, and DBML's Enums datasets. Each model, property and relation can be left out, renamed
// or (a property) given another kind before they're added to the draft; nothing is saved until the
// model is. Relations follow their model's new name, and go with it when it's left out.
import { computed, ref, watch } from 'vue'
import { api, errorText, type DatasetModel, type ImportFormat, type ModelParseResult, type PropertyModel, type RecordModel, type RelationModel } from '../api'
import { applyKind, kindItems, kindOf, type ValueKind } from '../propertyKinds'
import { typeLabel } from '../values'
import { identifierProblem } from '../casing'

const props = defineProps<{ projectId: string; taken: string[] }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ add: [models: RecordModel[], datasets: DatasetModel[]] }>()

/** A model read: the name it was read with (relations point to that), whether it's added, and its members left out (p:0, r:1…). */
interface Entry { model: RecordModel; read: string; included: boolean; skipped: Set<string> }
/** A dataset read (a DBML Enum): the name it was read with, and whether it's added. */
interface SetEntry { dataset: DatasetModel; read: string; included: boolean }
/** A model's members in the file's order: its properties and relations. */
type Member = { kind: 'p'; index: number; property: PropertyModel } | { kind: 'r'; index: number; relation: RelationModel }

const file = ref<File | null>(null)
const pasted = ref('')
const pastedAs = ref<'' | ImportFormat>('')
const separator = ref('')
const header = ref(true)
const headerRow = ref(1)
const reading = ref(false)
const error = ref('')
const result = ref<ModelParseResult | null>(null)
const chosen = ref<Entry[]>([])
const chosenSets = ref<SetEntry[]>([])
const picker = ref<HTMLInputElement | null>(null)
const over = ref(false)

const formats: Record<string, ImportFormat> = { csv: 'csv', tsv: 'csv', txt: 'csv', xlsx: 'xlsx', json: 'json', yaml: 'yaml', yml: 'yaml', dbml: 'dbml' }
const readableFormats: ImportFormat[] = ['csv', 'xlsx', 'json', 'yaml', 'dbml']
/** Pasted text's format: DBML when a line starts Table, Ref, Enum or Project; JSON when it starts { or [; YAML when it starts with a list item or a key; otherwise CSV. */
function pastedFormat(text: string): ImportFormat {
  const t = text.trim()
  if (/^\s*(Table|Ref|Enum|Project)\b[^:\n]*[{:]/im.test(t)) return 'dbml'
  if (t.startsWith('{') || t.startsWith('[')) return 'json'
  const first = t.split('\n', 1)[0] ?? ''
  return /^-\s|^[\w"'][\w "'-]*:(\s|$)/.test(first) ? 'yaml' : 'csv'
}
const format = computed<ImportFormat | null>(() => {
  if (file.value) return formats[file.value.name.split('.').pop()?.toLowerCase() ?? ''] ?? null
  return pasted.value.trim() ? pastedAs.value || pastedFormat(pasted.value) : null
})
const readable = computed(() => !!format.value && readableFormats.includes(format.value))
const separators = [
  { label: 'Worked out', value: '' }, { label: 'Comma', value: ',' }, { label: 'Semicolon', value: ';' }, { label: 'Tab', value: 'tab' }, { label: 'Pipe', value: '|' }
]
const pasteFormats = [{ label: 'Worked out', value: '' }, { label: 'CSV', value: 'csv' }, { label: 'JSON', value: 'json' }, { label: 'YAML', value: 'yaml' }, { label: 'DBML', value: 'dbml' }]
const valueKinds = kindItems.filter(k => k.group === 'Values' && k.value !== 'Array')
const formatNames: Record<ImportFormat, string> = { csv: 'CSV', xlsx: 'XLSX', json: 'JSON', yaml: 'YAML', dbml: 'DBML' }

watch(open, now => { if (now) reset() })
function reset() {
  file.value = null
  pasted.value = ''
  pastedAs.value = ''
  error.value = ''
  result.value = null
  chosen.value = []
  chosenSets.value = []
}
function take(f: File | undefined) {
  if (!f) return
  file.value = f
  pasted.value = ''
  result.value = null
  error.value = !format.value ? `${f.name} isn't a file models can be read from (CSV, XLSX, JSON, YAML or DBML).` : ''
  if (picker.value) picker.value.value = ''
}

async function read() {
  if (!format.value || !readable.value) return
  reading.value = true
  error.value = ''
  try {
    const body = file.value ?? new Blob([pasted.value], { type: 'text/plain' })
    const read = await api.parseModels(props.projectId, format.value, body, {
      fileName: file.value?.name ?? 'Pasted', separator: separator.value || undefined, header: header.value, headerRow: headerRow.value
    })
    result.value = read
    error.value = read.error ?? ''
    chosen.value = read.models.map(model => ({ model, read: model.name, included: true, skipped: new Set<string>() }))
    chosenSets.value = (read.datasets ?? []).map(dataset => ({ dataset, read: dataset.name, included: true }))
  } catch (e) {
    error.value = errorText(e, 'The file could not be read.')
  } finally {
    reading.value = false
  }
}

function membersOf(model: RecordModel): Member[] {
  const all: (Member & { at: number })[] = [
    ...model.properties.map((property, index) => ({ kind: 'p' as const, index, property, at: property.position ?? index })),
    ...(model.relations ?? []).map((relation, index) => ({ kind: 'r' as const, index, relation, at: relation.position ?? 1000 + index }))
  ]
  return all.sort((a, b) => a.at - b.at)
}
const keyOf = (m: Member) => `${m.kind}:${m.index}`
function toggle(entry: Entry, key: string, on: boolean) {
  if (on) entry.skipped.delete(key)
  else entry.skipped.add(key)
}
/** The model or dataset a relation points to (by the name it was read with), as it is now. */
function targetOf(relation: RelationModel): { name: string; included: boolean; dataset: boolean } | null {
  const model = chosen.value.find(c => c.read === relation.target)
  if (model) return { name: model.model.name, included: model.included, dataset: false }
  const set = chosenSets.value.find(c => c.read === relation.target)
  return set ? { name: set.dataset.name, included: set.included, dataset: true } : null
}
/** A model's or dataset's name problem: not a name, or one the project (or another here) has. */
function nameProblem(entry: Entry | SetEntry) {
  const name = 'model' in entry ? entry.model.name : entry.dataset.name
  const problem = identifierProblem(name)
  if (problem) return problem
  if (props.taken.some(t => t.toLowerCase() === name.toLowerCase())) return `There's a model or dataset named ${name} already.`
  const others = [...chosen.value.filter(c => c !== entry && c.included).map(c => c.model.name), ...chosenSets.value.filter(c => c !== entry && c.included).map(c => c.dataset.name)]
  if (others.some(o => o.toLowerCase() === name.toLowerCase())) return `Two here are named ${name}.`
  return null
}
const kept = (entry: Entry) => membersOf(entry.model).filter(m => !entry.skipped.has(keyOf(m)) && (m.kind === 'p' || targetOf(m.relation)?.included))
const adding = computed(() => chosen.value.filter(c => c.included))
const addingSets = computed(() => chosenSets.value.filter(c => c.included))
/**
 * Why the models can't be added yet, each naming its model or dataset (shown beside the button, as
 * the cards are many). A model keeps at least one field: a property, or a relation to a model
 * being added (a link table keeps only its relations).
 */
const problems = computed(() => {
  if (!adding.value.length) return ['Choose at least one model to add.']
  return [
    ...adding.value.flatMap(c => {
      const name = nameProblem(c)
      if (name) return [`${c.model.name || c.read}: ${name}`]
      return kept(c).length ? [] : [`${c.model.name}: keep at least one field.`]
    }),
    ...addingSets.value.flatMap(c => {
      const name = nameProblem(c)
      return name ? [`${c.dataset.name || c.read}: ${name}`] : []
    })
  ]
})
const blocked = computed(() => problems.value.length > 0)
const addLabel = computed(() => {
  const models = `${adding.value.length} ${adding.value.length === 1 ? 'model' : 'models'}`
  return addingSets.value.length ? `Add ${models} and ${addingSets.value.length} ${addingSets.value.length === 1 ? 'dataset' : 'datasets'}` : `Add ${models}`
})

function add() {
  if (blocked.value) return
  emit('add', adding.value.map(entry => {
    const members = kept(entry)
    return {
      ...entry.model, originalName: null, storedName: null, description: entry.model.description ?? null,
      properties: members.flatMap((m, position) => (m.kind === 'p' ? [{ ...m.property, originalName: null, position }] : [])),
      relations: members.flatMap((m, position) => (m.kind === 'r' ? [{ ...m.relation, originalName: null, position, target: targetOf(m.relation)!.name }] : []))
    }
  }), addingSets.value.map(c => ({ ...c.dataset, originalName: null, values: c.dataset.values.map(v => ({ ...v, originalValue: null })) })))
  open.value = false
}
</script>

<template>
  <TModal v-model:open="open" title="New from file" description="Models made from a file's fields, each typed by its values; nested records make related models. Review them, then add them to the draft." size="xl">
    <div class="vstack gap-3">
      <!-- The file, or pasted text. -->
      <template v-if="!result || !chosen.length">
        <input ref="picker" type="file" class="visually-hidden" accept=".csv,.tsv,.txt,.xlsx,.json,.yaml,.yml,.dbml" tabindex="-1" aria-hidden="true"
          @change="take(($event.target as HTMLInputElement).files?.[0])">
        <button type="button" :class="['import-drop', { over }]" @click="picker?.click()" @dragover.prevent="over = true" @dragleave="over = false"
          @drop.prevent="over = false; take($event.dataTransfer?.files?.[0])">
          <TIcon name="file-import" class="fs-2" />
          <span v-if="file" class="fw-medium">{{ file.name }}</span>
          <span v-else>Drop a CSV, XLSX, JSON, YAML or DBML file here, or choose one</span>
        </button>
        <template v-if="!file">
          <TFormField label="Or paste CSV, JSON, YAML or DBML" class="mb-0">
            <TTextarea v-model="pasted" :rows="6" class="font-monospace" placeholder="[ { &quot;name&quot;: &quot;Mug&quot;, &quot;price&quot;: 12.5 } ]" />
          </TFormField>
          <TFormField v-if="pasted.trim()" label="Read as" :description="pastedAs ? undefined : `Worked out: ${formatNames[pastedFormat(pasted)]}.`" class="mb-0">
            <TSelect v-model="pastedAs" :items="pasteFormats" size="sm" aria-label="Read as" class="import-as" />
          </TFormField>
        </template>
        <div v-if="format === 'csv'" class="d-flex flex-wrap gap-3 align-items-end">
          <TFormField label="Separator" class="mb-0">
            <TSelect v-model="separator" :items="separators" size="sm" aria-label="Separator" />
          </TFormField>
          <TCheckbox v-model="header" label="The first row is the headers" class="mb-1" />
        </div>
        <TFormField v-else-if="format === 'xlsx'" label="Header row" description="The row each sheet's headers are on." class="mb-0">
          <TInput v-model="headerRow" type="number" min="1" size="sm" class="import-row" />
        </TFormField>
        <div v-else-if="format === 'json' || format === 'yaml'" class="small text-secondary">
          A list of objects is a model's records (an object of lists, a model per list). Nested objects become models with Has one,
          lists of objects models with Has many, and lists of values Array properties.
        </div>
        <div v-else-if="format === 'dbml'" class="small text-secondary">
          Each Table is a model and each Enum a dataset; a Ref is a relation on the table holding the key (user_id becomes User). An id primary
          key is the model's own Id.
        </div>
      </template>

      <TAlert v-if="error" color="error" :title="error" class="mb-0" />

      <!-- What was read: each model, its properties and relations. -->
      <template v-if="result && chosen.length">
        <div class="d-flex align-items-center gap-2">
          <span class="small text-secondary flex-fill">{{ file?.name ?? `Pasted ${format ? formatNames[format] : ''}` }}: {{ chosen.length }} {{ chosen.length === 1 ? 'model' : 'models' }}<template v-if="chosenSets.length"> and {{ chosenSets.length }} {{ chosenSets.length === 1 ? 'dataset' : 'datasets' }}</template>{{ format === 'dbml' ? ', typed as the schema has them.' : ', typed from up to 1,000 records each.' }}</span>
          <TButton size="sm" variant="ghost" color="neutral" icon="arrow-back-up" label="Another file" @click="reset" />
        </div>
        <ul v-if="result.warnings.length" class="small text-warning mb-0 ps-3">
          <li v-for="(w, i) in result.warnings" :key="i">{{ w }}</li>
        </ul>
        <section v-for="(entry, m) in chosen" :key="m" :class="['card mb-0 import-model', { off: !entry.included }]">
          <div class="card-header gap-2">
            <TCheckbox v-model="entry.included" :aria-label="`Add ${entry.model.name}`" class="mb-0" />
            <TInput v-model="entry.model.name" size="sm" class="import-name" :disabled="!entry.included" aria-label="Model name"
              :invalid="entry.included && !!nameProblem(entry)" />
            <span v-if="entry.included && nameProblem(entry)" class="small text-danger">{{ nameProblem(entry) }}</span>
            <span class="small text-secondary ms-auto">{{ kept(entry).length }} of {{ membersOf(entry.model).length }} fields</span>
          </div>
          <div v-if="entry.included" class="table-responsive">
            <table class="table table-sm table-vcenter mb-0 import-table">
              <thead>
                <tr><th class="w-1" /><th>Field</th><th>Name</th><th>Kind</th><th>Type</th><th>Value</th></tr>
              </thead>
              <tbody>
                <template v-for="member in membersOf(entry.model)" :key="keyOf(member)">
                  <tr v-if="member.kind === 'p'" :class="{ 'text-secondary': entry.skipped.has(keyOf(member)) }">
                    <td><TCheckbox :model-value="!entry.skipped.has(keyOf(member))" :aria-label="`Keep ${member.property.name}`" class="mb-0"
                      @update:model-value="v => toggle(entry, keyOf(member), v === true)" /></td>
                    <td class="text-truncate import-column" :title="member.property.label ?? member.property.name">{{ member.property.label ?? member.property.name }}</td>
                    <td><TInput v-model="member.property.name" size="sm" class="font-monospace" :disabled="entry.skipped.has(keyOf(member))"
                      :aria-label="`${member.property.label ?? member.property.name}'s name`" /></td>
                    <td class="import-kind">
                      <span v-if="member.property.array" class="small">Array</span>
                      <TSelect v-else :model-value="kindOf(member.property)" :items="valueKinds" size="sm" :disabled="entry.skipped.has(keyOf(member))" aria-label="Kind"
                        @update:model-value="v => applyKind(member.property, String(v) as ValueKind)" />
                    </td>
                    <td class="font-monospace small">{{ typeLabel(member.property) }}</td>
                    <td class="small">{{ member.property.array ? 'List' : member.property.nullable ? 'Optional' : 'Not null' }}</td>
                  </tr>
                  <tr v-else :class="{ 'text-secondary': entry.skipped.has(keyOf(member)) || !targetOf(member.relation)?.included }">
                    <td><TCheckbox :model-value="!entry.skipped.has(keyOf(member)) && !!targetOf(member.relation)?.included" :disabled="!targetOf(member.relation)?.included"
                      :aria-label="`Keep ${member.relation.name}`" class="mb-0" @update:model-value="v => toggle(entry, keyOf(member), v === true)" /></td>
                    <td class="text-truncate import-column">{{ member.relation.name }}</td>
                    <td><TInput v-model="member.relation.name" size="sm" class="font-monospace" :disabled="entry.skipped.has(keyOf(member))"
                      :aria-label="`${member.relation.name}'s name`" /></td>
                    <td class="small"><TIcon :name="targetOf(member.relation)?.dataset ? 'list-details' : member.relation.kind === 'HasMany' ? 'list-tree' : 'link'" class="me-1" />{{ targetOf(member.relation)?.dataset ? 'Dataset' : member.relation.kind === 'HasMany' ? 'Has many' : 'Has one' }}</td>
                    <td class="font-monospace small">{{ targetOf(member.relation)?.name ?? member.relation.target }}</td>
                    <td class="small">{{ targetOf(member.relation)?.included ? '' : targetOf(member.relation)?.dataset ? 'Its dataset is left out' : 'Its model is left out' }}</td>
                  </tr>
                </template>
              </tbody>
            </table>
          </div>
        </section>
        <!-- Datasets (a DBML Enum's values). -->
        <section v-for="(entry, d) in chosenSets" :key="`set-${d}`" :class="['card mb-0 import-model', { off: !entry.included }]">
          <div class="card-header gap-2">
            <TCheckbox v-model="entry.included" :aria-label="`Add ${entry.dataset.name}`" class="mb-0" />
            <TBadge color="neutral" label="Dataset" />
            <TInput v-model="entry.dataset.name" size="sm" class="import-name" :disabled="!entry.included" aria-label="Dataset name"
              :invalid="entry.included && !!nameProblem(entry)" />
            <span v-if="entry.included && nameProblem(entry)" class="small text-danger">{{ nameProblem(entry) }}</span>
            <span class="small text-secondary ms-auto">{{ entry.dataset.values.length }} values</span>
          </div>
          <div v-if="entry.included" class="card-body py-2 d-flex flex-wrap gap-1">
            <TBadge v-for="v in entry.dataset.values" :key="v.value" color="neutral" :label="v.display && v.display !== v.value ? `${v.display} (${v.value})` : v.value" />
          </div>
        </section>
      </template>
    </div>
    <template #footer>
      <div v-if="result && chosen.length && blocked" class="import-problems small text-danger me-auto" role="alert">
        <TIcon name="alert-circle" class="me-1" />{{ problems[0] }}<template v-if="problems.length > 1"> (and {{ problems.length - 1 }} more)</template>
      </div>
      <TButton color="neutral" variant="ghost" label="Cancel" @click="open = false" />
      <TButton v-if="!result || !chosen.length" :loading="reading" :disabled="!readable" icon="file-search" label="Read" @click="read" />
      <TButton v-else :disabled="blocked" icon="plus" :label="addLabel" @click="add" />
    </template>
  </TModal>
</template>

<style scoped>
.import-drop {
  display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 0.25rem; width: 100%; min-height: 7rem; padding: 1rem;
  border: 1px dashed var(--tblr-border-color); border-radius: var(--tblr-border-radius); background: transparent; color: var(--tblr-secondary);
}
.import-drop:hover, .import-drop.over { border-color: var(--tblr-primary); color: var(--tblr-primary); }
.import-row { max-width: 6rem; }
.import-as { max-width: 12rem; }
.import-name { max-width: 16rem; }
.import-model.off .card-header { opacity: 0.7; }
.import-column { max-width: 12rem; }
.import-kind { min-width: 9rem; }
.import-table td { vertical-align: middle; }
</style>
