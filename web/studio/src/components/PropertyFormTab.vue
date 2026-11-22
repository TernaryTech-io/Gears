<script setup lang="ts">
// The Model Builder's Form tab for a property: what forms check (kept in the spec as
// DataAnnotations, so the generated API can check them too) and how forms show it (kept in
// .gears/model-forms.json). The forms Gears makes from the model follow them; an input bound to the
// field in a builder's own form starts with them, and its own settings win.
import { computed } from 'vue'
import type { DatabaseConnection, PropertyForm, PropertyModel, TextCheck } from '../api'
import { kindOf } from '../propertyKinds'

const props = defineProps<{
  property: PropertyModel; canEdit: boolean; issue: (path: string) => string | undefined; path: string
  /** For a Database Data Source's property: its connection, for whether forms can change it. */
  database?: DatabaseConnection | null
}>()
const p = computed(() => props.property)
const kind = computed(() => kindOf(p.value))
const whole = computed(() => p.value.type === 'Int' || p.value.type === 'Long')
const shortText = computed(() => kind.value === 'Text')
const textArea = computed(() => p.value.form?.input === 'textArea')

function setForm<K extends keyof PropertyForm>(key: K, value: PropertyForm[K] | '' | undefined) {
  const next: PropertyForm = { ...p.value.form, [key]: value === '' || value === undefined ? null : value }
  p.value.form = next
}
const blank = (v: unknown) => (String(v ?? '').trim() === '' ? null : String(v).trim())

const checkItems = [
  { label: 'Anything', value: '' }, { label: 'An email address', value: 'Email' }, { label: 'A phone number', value: 'Phone' },
  { label: 'A URL', value: 'Url' }, { label: 'A pattern…', value: 'Pattern' }
]
function setCheck(value: string) {
  p.value.check = (value || null) as TextCheck | null
  if (value !== 'Pattern') { p.value.pattern = null; p.value.patternMessage = null }
}
const textInputs = [{ label: 'Text input', value: '' }, { label: 'Text area', value: 'textArea' }]
const numberInputs = computed(() => [
  { label: whole.value ? 'Stepper (− and +)' : 'Number', value: '' },
  ...(whole.value ? [{ label: 'Number', value: 'number' }] : []),
  { label: 'Currency', value: 'currency' }, { label: 'Percent', value: 'percent' }
])
// A date and time's least and most are UTC, typed as the browser's date-and-time field gives them.
const rangeType = computed(() => ({ Date: 'date', DateTime: 'datetime-local', Time: 'time' } as Record<string, string>)[p.value.type] ?? 'text')
const rangeShown = (v: string | null | undefined) => (p.value.type === 'DateTime' && v ? v.replace(/Z$/, '').slice(0, 16) : v ?? '')
function setRange(key: 'minimum' | 'maximum', v: unknown) {
  const value = blank(v)
  p.value[key] = value && p.value.type === 'DateTime' && value.length === 16 ? `${value}:00` : value
}
const decimalsShown = computed(() => kind.value === 'Number' && !(whole.value && !p.value.form?.input))
</script>

<template>
  <div class="vstack gap-3 p-3">
    <div v-if="kind === 'Array'" class="small text-secondary">Lists aren't on forms yet.</div>
    <template v-else>
      <!-- What forms (and the generated API) check. -->
      <h4 class="form-tab-title mb-0">Checks</h4>
      <div class="small text-secondary">Kept in the model, so the app's API can check them too. Required is set on Properties (Value).</div>
      <template v-if="shortText">
        <TFormField label="Least length" :error="issue(`${path}.minLength`)">
          <TInput type="number" min="0" :model-value="p.minLength ?? null" placeholder="None" :disabled="!canEdit" class="form-tab-length"
            @update:model-value="v => p.minLength = v == null || v === '' ? null : Number(v)">
            <template #trailing><span class="small text-secondary">chars</span></template>
          </TInput>
        </TFormField>
        <TFormField label="Must be" :error="issue(`${path}.check`)">
          <TSelect :model-value="p.check ?? ''" :items="checkItems" :disabled="!canEdit" aria-label="Must be" @update:model-value="v => setCheck(String(v ?? ''))" />
        </TFormField>
        <template v-if="p.check === 'Pattern'">
          <TFormField label="Pattern" description="A regular expression the whole value matches, such as [A-Z]{3}-\d{4}." :error="issue(`${path}.pattern`)">
            <TInput :model-value="p.pattern ?? ''" :disabled="!canEdit" class="font-monospace" placeholder="[A-Z]{3}-\d{4}"
              @update:model-value="v => p.pattern = blank(v)" />
          </TFormField>
          <TFormField label="Message" description="What forms say when it doesn't match." :error="issue(`${path}.patternMessage`)">
            <TInput :model-value="p.patternMessage ?? ''" :disabled="!canEdit" placeholder="Doesn't match the pattern."
              @update:model-value="v => p.patternMessage = blank(v)" />
          </TFormField>
        </template>
      </template>
      <div v-else-if="kind === 'Number' || kind === 'Date'" class="row g-2">
        <div class="col-6">
          <TFormField :label="kind === 'Date' ? 'Earliest' : 'Least'" :error="issue(`${path}.minimum`)">
            <TInput :type="kind === 'Date' ? rangeType : 'text'" :inputmode="kind === 'Number' ? 'decimal' : undefined" :model-value="rangeShown(p.minimum)"
              placeholder="None" :disabled="!canEdit" :aria-label="kind === 'Date' ? 'Earliest' : 'Least'" @update:model-value="v => setRange('minimum', v)" />
          </TFormField>
        </div>
        <div class="col-6">
          <TFormField :label="kind === 'Date' ? 'Latest' : 'Most'" :error="issue(`${path}.maximum`)">
            <TInput :type="kind === 'Date' ? rangeType : 'text'" :inputmode="kind === 'Number' ? 'decimal' : undefined" :model-value="rangeShown(p.maximum)"
              placeholder="None" :disabled="!canEdit" :aria-label="kind === 'Date' ? 'Latest' : 'Most'" @update:model-value="v => setRange('maximum', v)" />
          </TFormField>
        </div>
        <div v-if="p.type === 'DateTime'" class="col-12 small text-secondary">In UTC, as date and time values are kept.</div>
      </div>
      <div v-else-if="kind === 'File' || kind === 'Files'" class="small text-secondary">Its accepted files and largest size are on Properties.</div>
      <div v-else class="small text-secondary">Nothing more to check for {{ kind === 'Boolean' ? 'yes/no' : kind === 'LongText' ? 'long text' : 'an identifier' }}.</div>

      <!-- How forms show it. -->
      <h4 class="form-tab-title mb-0 mt-2">On forms</h4>
      <div class="small text-secondary">Gears' forms for this model follow these. An input bound to it in your own form starts with them.</div>
      <TFormField v-if="shortText" label="Input" :error="issue(`${path}.form.input`)">
        <TSelect :model-value="p.form?.input ?? ''" :items="textInputs" :disabled="!canEdit" aria-label="Input" @update:model-value="v => setForm('input', String(v ?? ''))" />
      </TFormField>
      <TFormField v-else-if="kind === 'Number'" label="Input" :error="issue(`${path}.form.input`)">
        <TSelect :model-value="p.form?.input ?? ''" :items="numberInputs" :disabled="!canEdit" aria-label="Input" @update:model-value="v => setForm('input', String(v ?? ''))" />
      </TFormField>
      <TFormField v-if="kind !== 'Boolean'" label="Placeholder" :error="issue(`${path}.form.placeholder`)">
        <TInput :model-value="p.form?.placeholder ?? ''" :disabled="!canEdit" placeholder="None" @update:model-value="v => setForm('placeholder', blank(v))" />
      </TFormField>
      <TFormField label="Help text" description="A line under the input." :error="issue(`${path}.form.help`)">
        <TInput :model-value="p.form?.help ?? ''" :disabled="!canEdit" placeholder="None" @update:model-value="v => setForm('help', blank(v))" />
      </TFormField>
      <TFormField v-if="shortText && !textArea" label="Mask" description="0 a digit, a a letter, * either; other characters are typed for you, as in (000) 000-0000."
        :error="issue(`${path}.form.mask`)">
        <TInput :model-value="p.form?.mask ?? ''" :disabled="!canEdit" class="font-monospace" placeholder="None" @update:model-value="v => setForm('mask', blank(v))" />
      </TFormField>
      <TFormField v-if="decimalsShown" label="Decimals" :error="issue(`${path}.form.decimals`)"
        :description="p.type === 'Decimal' || p.type === 'Double' ? 'Empty: the scale (2 without one).' : undefined">
        <TInput type="number" min="0" max="10" :model-value="p.form?.decimals ?? null" placeholder="Default" :disabled="!canEdit"
          @update:model-value="v => setForm('decimals', v == null || v === '' ? null : Number(v))" />
      </TFormField>
      <template v-if="database">
        <TAlert v-if="database.readOnly" color="info" icon="lock" class="mb-0" title="Read-only on forms"
          description="The connection is read-only, so forms show its values and never change them." />
        <TAlert v-else-if="p.key != null && p.generated === 'Database'" color="info" icon="lock" class="mb-0" title="Read-only on forms"
          description="The database makes this key when a record is added." />
        <TFormField v-else label="On forms" description="Whether forms can change it. A column the other application keeps up to date is best read-only.">
          <TSelect :model-value="p.form?.readOnly ? 'read' : 'write'" :disabled="!canEdit" aria-label="On forms"
            :items="[{ label: 'Read and write', value: 'write' }, { label: 'Read-only', value: 'read' }]"
            @update:model-value="v => setForm('readOnly', v === 'read')" />
        </TFormField>
      </template>
      <TCheckbox :model-value="p.form?.hidden === true" label="Leave it off Gears' forms" :disabled="!canEdit" class="mb-0"
        @update:model-value="v => setForm('hidden', v === true)" />
    </template>
  </div>
</template>

<style scoped>
/* Room for "chars" at the end, without the number arrows (as on the Models list). */
:deep(.form-tab-length) { padding-inline-end: 3.75rem; appearance: textfield; -moz-appearance: textfield; }
:deep(.form-tab-length ~ .input-icon-addon) { padding-inline-end: 0.75rem; }
.form-tab-title { font-size: 0.75rem; font-weight: 600; text-transform: uppercase; letter-spacing: 0.04em; color: var(--tblr-secondary); }
</style>
