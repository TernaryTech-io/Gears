<script setup lang="ts">
// How an input looks, in the builder and the app: its label (above it or to its left, or none),
// the control, and the help text or what's wrong under it. The controls are Gears UI's: a text
// input (with an icon and a mask, TInputMask), a text area, a code editor (Monaco, JSON, SQL or C#,
// or detected), a rich text editor (HugeRTE, kept as HTML), a select menu (one choice, or several),
// tags; choices: a checkbox, a switch, checkbox and switch groups, a checkbox tree, a list box, a
// radio group and a segment control; and numbers: a number input (Gears UI's stepper, or a mask formatting it as a number, a
// currency or a percentage), a slider (one handle or two) and a rating. In the builder (`preview`)
// they can't be typed in, and the code and rich text editors are their content as text (Monaco and
// HugeRTE load only in the app).
import { computed } from 'vue'
import type { AddableFileType, FileAnswer, FileValue, JsonValue, PageComponent, SelectOption } from '../../api'
import { classifyOf } from '../../files'
// The component itself, not the plugins entry (which would bring every plugin's library).
import TInputMask from '@ternarytech-io/gears-ui/components/TInputMask.vue'
// The code editor's own entry; Monaco loads the first time an editor is shown.
import { TCodeEditor } from '@ternarytech-io/gears-ui/code-editor'
import TRichEditor from '@ternarytech-io/gears-ui/components/TRichEditor.vue'
import TRangeSlider from '@ternarytech-io/gears-ui/components/TRangeSlider.vue'
import TDatePicker from '@ternarytech-io/gears-ui/components/TDatePicker.vue'
import TTimeInput from '@ternarytech-io/gears-ui/components/TTimeInput.vue'
import DateTimeInput from './DateTimeInput.vue'
import FileInputControl from './FileInputControl.vue'
import { timeStep, usesHour12 } from './dateTimes'
import { getCurrentInstance, type Component } from 'vue'
import { languageLabels, languageOf } from './code'
import type { PropReader } from './look'
import { rulesOf } from './validation'

// `rowHeight`: a grid row's pixels, for the rich text editor's height (its place's, less the label and help).
// `files`: in the app, how a File input stores a file and where one downloads from.
const props = withDefaults(defineProps<{ component: PageComponent; prop: PropReader; error?: string | null; preview?: boolean; rowHeight?: number
  files?: {
    upload: (file: File, component: PageComponent, answer?: FileAnswer | null) => Promise<FileValue>
    href: (file: FileValue) => string
    /** The file types the person may add, for classifying uploads (File-Storage-Plan S6b step 5). */
    addable?: () => Promise<AddableFileType[]>
  } }>(),
  { rowHeight: 8 })
const model = defineModel<JsonValue | undefined>()
// The rich text editor's focus and blur: it edits in an iframe, so the page's focus events don't see
// it (Gears UI 0.3.3 and later report them).
const emit = defineEmits<{ focus: []; blur: [] }>()

const type = computed(() => props.component.type)
const text = (key: string) => String(props.prop(key) ?? '')
const label = computed(() => text('label'))
// A checkbox and a switch carry their label beside them, not above.
const ownLabel = computed(() => type.value === 'checkbox' || type.value === 'switch')
const showLabel = computed(() => !ownLabel.value && props.prop('showLabel') !== false)
const left = computed(() => showLabel.value && props.prop('labelPosition') === 'left')
const required = computed(() => props.prop('required') === true || rulesOf(props.prop('rules')).some(r => r.rule === 'required'))
const disabled = computed(() => props.prop('disabled') === true)
const readOnly = computed(() => props.prop('readOnly') === true || !!props.preview)
// Text areas and code editors fill their place's height.
const fills = computed(() => ['textArea', 'codeEditor', 'richTextEditor', 'listBox'].includes(type.value))

const textValue = computed({
  get: () => (typeof model.value === 'string' ? model.value : model.value == null ? '' : String(model.value)),
  set: (value: string) => { model.value = value }
})
const tagsValue = computed({
  get: () => (Array.isArray(model.value) ? model.value.map(String) : []),
  set: (value: string[]) => { model.value = value }
})
const allOptions = computed(() => (Array.isArray(props.prop('options')) ? props.prop('options') as unknown as SelectOption[] : []))
const options = computed(() => allOptions.value.map(o => ({ label: o.label || o.value, value: o.value })))
const selected = computed({
  get: () => (typeof model.value === 'string' && model.value ? model.value : null),
  set: (value: string | null | undefined) => { model.value = value ?? '' }
})
const chosen = computed({
  get: () => (Array.isArray(model.value) ? model.value.map(String) : []),
  set: (value: string | string[] | null | undefined) => { model.value = Array.isArray(value) ? value : value ? [value] : [] }
})
// The rich text editor: its toolbar, its height in pixels, and its content as text for the preview.
const toolbars: Record<string, string> = {
  full: 'undo redo | blocks | bold italic underline | bullist numlist | link image table | code',
  basic: 'undo redo | blocks | bold italic underline | bullist numlist | link',
  minimal: 'bold italic | bullist numlist'
}
const toolbar = computed(() => toolbars[text('toolbar')] ?? toolbars.full!)
const editorHeight = computed(() => {
  const rows = props.component.layout?.h ?? 36
  const around = (props.prop('margin') === 'none' ? 0 : props.rowHeight) + (showLabel.value ? 26 : 0) + (text('helpText') || props.error ? 22 : 0)
  return Math.max(120, rows * props.rowHeight - around)
})
// Each block (paragraph, heading, list item, row) on its own line.
const plainText = computed(() => new DOMParser()
  .parseFromString(textValue.value.replace(/<\/(p|h[1-6]|li|div|tr|blockquote)>|<br\s*\/?>/gi, '$&\n'), 'text/html')
  .body.textContent?.trim() ?? '')

// ---- Numbers ----
// Gears UI 0.3.3 brings the rating (TRating) and number masks (TInputMask's options); before it, a
// formatted number input is a stepper and a rating a number.
const ratingComponent = getCurrentInstance()?.appContext.components.TRating as Component | undefined
const numberValue = computed({
  get: () => (typeof model.value === 'number' ? model.value : null),
  set: (value: number | null | undefined) => { model.value = value ?? null }
})
const num = (key: string) => (typeof props.prop(key) === 'number' ? props.prop(key) as number : undefined)
const format = computed(() => text('format') || 'stepper')
const formatted = computed(() => format.value !== 'stepper' && !!ratingComponent)
const decimals = computed(() => Math.max(0, Math.min(6, num('decimals') ?? 0)))
// IMask's options for a formatted number: thousands separators, the decimals, and a currency symbol or % sign.
const maskOptions = computed(() => {
  const number = { mask: Number, scale: decimals.value, thousandsSeparator: ',', radix: '.', mapToRadix: ['.'], normalizeZeros: true,
    padFractionalZeros: format.value === 'currency' && decimals.value > 0, min: num('min'), max: num('max') }
  if (format.value === 'currency') return { mask: `${text('currencySymbol') || '$'}num`.replace(/[0a*]/g, c => `\\${c}`), blocks: { num: number }, lazy: true }
  if (format.value === 'percent') return { mask: 'num%', blocks: { num: number }, lazy: true }
  return number
})
const maskedNumber = computed({
  get: () => (typeof model.value === 'number' ? String(model.value) : ''),
  set: (value: string) => { model.value = value === '' || isNaN(Number(value)) ? null : Number(value) }
})
// The builder shows a formatted number's default as the app would.
const formattedText = computed(() => {
  const value = num('value')
  if (value == null) return ''
  const text = value.toLocaleString('en-US', { minimumFractionDigits: format.value === 'currency' ? decimals.value : 0, maximumFractionDigits: decimals.value })
  return format.value === 'currency' ? `${props.prop('currencySymbol') || '$'}${text}` : format.value === 'percent' ? `${text}%` : text
})
// A slider: one number, or [from, to] for a range.
const range = computed(() => props.prop('range') === true)
const sliderValue = computed({
  get: () => (range.value
    ? (Array.isArray(model.value) && model.value.length === 2 ? [Number(model.value[0]), Number(model.value[1])] as [number, number] : [num('from') ?? 20, num('to') ?? 80] as [number, number])
    : typeof model.value === 'number' ? model.value : num('value') ?? 50),
  set: (value: number | [number, number] | null | undefined) => { model.value = Array.isArray(value) ? [...value] : value ?? null }
})

// ---- Choices ----
// Gears UI 0.3.4 brings the list box (TListBox) and the checkbox tree (TCheckboxTree); before it, a
// list box is a select menu and a tree a group of its leaves.
const app = getCurrentInstance()?.appContext.components
const listBoxComponent = app?.TListBox as Component | undefined
const treeComponent = app?.TCheckboxTree as Component | undefined
const checked = computed({
  get: () => model.value === true,
  set: (value: boolean) => { model.value = value }
})
function toggleChosen(value: string, on: boolean) {
  const current = chosen.value.filter(v => v !== value)
  chosen.value = on ? [...current, value] : current
}
const groupItems = computed(() => (type.value === 'checkboxTree' ? allOptions.value.filter(o => !allOptions.value.some(c => c.parent === o.value)) : allOptions.value))
interface TreeNode { label: string; value: string; children?: TreeNode[] }
const treeItems = computed(() => {
  const build = (parent: string | null): TreeNode[] => allOptions.value.filter(o => (o.parent ?? null) === parent).map(o => {
    const children = build(o.value)
    return { label: o.label || o.value, value: o.value, ...(children.length ? { children } : {}) }
  })
  return build(null)
})
const horizontal = computed(() => props.prop('orientation') === 'horizontal')
const multiple = computed(() => props.prop('multiple') === true)
const listBoxModel = computed({
  get: () => (multiple.value ? chosen.value : selected.value),
  set: (value: string | string[] | null | undefined) => { model.value = Array.isArray(value) ? value : value ?? '' }
})
const segment = computed(() => (typeof model.value === 'string' && model.value ? model.value : allOptions.value[0]?.value ?? ''))
const iconOnly = computed(() => props.prop('iconOnly') === true)

// ---- Dates: YYYY-MM-DD; one, a range [from, to], or several. ----
const dateMode = computed(() => (type.value === 'dateRange' ? 'range' : type.value === 'datePicker' ? 'multiple' : 'single'))
const dateValue = computed({
  get: () => {
    if (type.value === 'dateInput') return typeof model.value === 'string' && model.value ? model.value : null
    return Array.isArray(model.value) ? model.value.map(String) : []
  },
  set: (value: string | string[] | null | undefined) => {
    const list = Array.isArray(value) ? value : value ? [value] : []
    // A range is kept as its two ends, whatever the calendar reports (it can list every day between).
    if (type.value === 'dateRange') model.value = list.length > 1 ? [[...list].sort()[0]!, [...list].sort().at(-1)!] : list
    else model.value = type.value === 'dateInput' ? list[0] ?? '' : list
  }
})
const dateFormat = computed(() => (text('format') && text('format') !== 'locale' ? text('format') : undefined))
// ---- Times: "HH:mm" (or with seconds); a date and time: UTC, shown where the user is. ----
const hour12 = computed(() => usesHour12(props.prop('hours')))
const step = computed(() => timeStep(props.prop('step')))
const timeValue = computed({
  get: () => (typeof model.value === 'string' && model.value ? model.value : null),
  set: (value: string | null | undefined) => { model.value = value ?? '' }
})

const language = computed(() => languageOf(text('language') || 'auto', textValue.value))
</script>

<template>
  <TFormField :class="['page-input', { left, fills }]" :label="showLabel ? label : undefined" :required="required" :error="error ?? undefined"
    :description="text('helpText') || undefined">
    <FileInputControl v-if="type === 'fileInput'" v-model="textValue" :placeholder="text('placeholder') || undefined" :accept="text('accept') || null"
      :max-size="typeof prop('maxSize') === 'number' ? prop('maxSize') as number : null" :storage="typeof prop('storage') === 'string' ? prop('storage') as string : null" :multiple="prop('multiple') === true" :disabled="disabled" :read-only="prop('readOnly') === true"
      :preview="preview" :invalid="!!error" :label="label" :upload="files ? (f: File, a?: FileAnswer | null) => files!.upload(f, component, a) : undefined" :href="files?.href"
      :classify="classifyOf(prop)" :addable="files?.addable" />
    <template v-else-if="type === 'textInput'">
      <TInput v-if="preview || !text('mask')" v-model="textValue" :icon="text('icon') || undefined" :placeholder="text('placeholder') || (preview ? text('mask') : '') || undefined"
        :disabled="disabled" :readonly="readOnly" :tabindex="preview ? -1 : undefined" :aria-label="showLabel ? undefined : label" />
      <TInputMask v-else v-model="textValue" :mask="text('mask')" :icon="text('icon') || undefined" :placeholder="text('placeholder') || undefined"
        :disabled="disabled || readOnly" :aria-label="showLabel ? undefined : label" />
    </template>

    <TTextarea v-else-if="type === 'textArea'" v-model="textValue" class="page-input-fill" :placeholder="text('placeholder') || undefined" :disabled="disabled"
      :readonly="readOnly" :tabindex="preview ? -1 : undefined" :aria-label="showLabel ? undefined : label" />

    <template v-else-if="type === 'codeEditor'">
      <div v-if="preview" class="page-input-fill page-code-preview">
        <span class="page-code-language">{{ languageLabels[language] ?? language }}</span>
        <pre class="mb-0"><code>{{ textValue || ' ' }}</code></pre>
      </div>
      <TCodeEditor v-else v-model="textValue" class="page-input-fill" :language="language" :read-only="readOnly" :line-numbers="prop('lineNumbers') !== false"
        :label="label || 'Code editor'" />
    </template>

    <template v-else-if="type === 'richTextEditor'">
      <div v-if="preview" class="page-input-fill page-rich-preview">
        <div class="page-rich-toolbar"><TIcon v-for="i in ['bold', 'italic', 'underline', 'list', 'list-numbers', 'link']" :key="i" :name="i" /></div>
        <div class="page-rich-text" :class="{ 'text-secondary': !plainText }">{{ plainText || text('placeholder') || 'Rich text' }}</div>
      </div>
      <TRichEditor v-else v-model="textValue" :height="editorHeight" :toolbar="toolbar" :menubar="prop('menubar') === true" :statusbar="prop('statusbar') === true"
        :placeholder="text('placeholder') || undefined" :disabled="disabled" @focus="emit('focus')" @blur="emit('blur')" />
    </template>

    <template v-else-if="type === 'numberInput'">
      <TInput v-if="preview && format !== 'stepper'" :model-value="formattedText" :icon="text('icon') || undefined" :placeholder="text('placeholder') || undefined"
        readonly tabindex="-1" :aria-label="showLabel ? undefined : label" />
      <TInputMask v-else-if="formatted" v-model="maskedNumber" mask="" :options="maskOptions" unmasked :icon="text('icon') || undefined"
        :placeholder="text('placeholder') || undefined" :disabled="disabled" :aria-label="showLabel ? undefined : label" />
      <TInputNumber v-else v-model="numberValue" :min="num('min')" :max="num('max')" :step="num('step') ?? 1" :placeholder="text('placeholder') || undefined"
        :disabled="disabled || !!preview" :aria-label="showLabel ? undefined : label" />
    </template>

    <TRangeSlider v-else-if="type === 'slider'" :key="`${range}-${num('min')}-${num('max')}`" v-model="sliderValue" :class="['page-slider', { tooltips: prop('tooltips') !== false }]"
      :min="num('min') ?? 0" :max="num('max') ?? 100" :step="num('step') ?? 1" :tooltips="prop('tooltips') !== false" :disabled="disabled" :label="label" />

    <template v-else-if="type === 'rating'">
      <component :is="ratingComponent" v-if="ratingComponent" v-model="numberValue" :max="num('max') ?? 5" :shape="text('shape') || 'star'"
        :color="text('color') || 'yellow'" :size="text('size') || 'md'" :clearable="prop('clearable') !== false" :readonly="readOnly" :disabled="disabled"
        :label="label || 'Rating'" />
      <TInputNumber v-else v-model="numberValue" :min="0" :max="num('max') ?? 5" :disabled="disabled || readOnly" :aria-label="label || 'Rating'" />
    </template>

    <TCheckbox v-else-if="type === 'checkbox'" v-model="checked" :label="label" :disabled="disabled" class="mb-0" />
    <TSwitch v-else-if="type === 'switch'" v-model="checked" :label="label" :disabled="disabled" class="mb-0" />

    <component :is="treeComponent" v-else-if="type === 'checkboxTree' && treeComponent" v-model="chosen" :items="treeItems" :collapsed="prop('collapsed') === true"
      :disabled="disabled" :label="label" />
    <div v-else-if="['checkboxGroup', 'switchGroup', 'checkboxTree'].includes(type)" :class="['page-choices', { horizontal }]" role="group" :aria-label="label">
      <component :is="type === 'switchGroup' ? 'TSwitch' : 'TCheckbox'" v-for="o in groupItems" :key="o.value" :model-value="chosen.includes(o.value)"
        :label="o.label || o.value" :disabled="disabled" class="mb-0" @update:model-value="(on: boolean) => toggleChosen(o.value, on)" />
    </div>

    <component :is="listBoxComponent" v-else-if="type === 'listBox' && listBoxComponent" v-model="listBoxModel" class="page-input-fill" :items="options"
      :multiple="multiple" :searchable="prop('searchable') === true" height="none" :disabled="disabled" :label="label" />
    <TSelectMenu v-else-if="type === 'listBox'" v-model="listBoxModel" :items="options" :multiple="multiple" :searchable="prop('searchable') === true"
      :disabled="disabled" :aria-label="label" />

    <TRadioGroup v-else-if="type === 'radioGroup'" v-model="selected" :items="options" :orientation="horizontal ? 'horizontal' : 'vertical'"
      :variant="prop('variant') === 'cards' ? 'cards' : 'list'" :columns="prop('variant') === 'cards' && horizontal ? (Math.min(3, Math.max(1, options.length)) as 1 | 2 | 3) : 1"
      :disabled="disabled" :legend="showLabel ? undefined : label" />

    <nav v-else-if="type === 'segmentedControl'" :class="['nav nav-segmented page-segmented', { 'nav-segmented-sm': prop('size') === 'sm', full: prop('fullWidth') !== false }]"
      role="radiogroup" :aria-label="label">
      <button v-for="o in allOptions" :key="o.value" type="button" role="radio" :aria-checked="o.value === segment" :class="['nav-link', { active: o.value === segment }]"
        :title="iconOnly ? o.label : undefined" :aria-label="iconOnly && o.icon ? o.label : undefined" :disabled="disabled" @click="model = o.value">
        <TIcon v-if="o.icon" :name="o.icon" :class="{ 't-me-1': !iconOnly }" />
        <span v-if="!iconOnly || !o.icon">{{ o.label || o.value }}</span>
      </button>
    </nav>

    <TDatePicker v-else-if="['dateInput', 'dateRange', 'datePicker'].includes(type)" :key="`${prop('inline') === true}-${dateMode}`" v-model="dateValue"
      :mode="dateMode" :inline="prop('inline') === true" :months="num('months') ?? (dateMode === 'range' ? 2 : 1)" :first-weekday="text('firstWeekday') === '1' ? 1 : 0"
      :week-numbers="prop('weekNumbers') === true" :format="dateFormat" :min="text('min') || undefined" :max="text('max') || undefined"
      :placeholder="text('placeholder') || undefined" :disabled="disabled" :aria-label="showLabel ? undefined : label" />

    <TTimeInput v-else-if="type === 'timeInput'" v-model="timeValue" :hour12="hour12" :seconds="prop('seconds') === true" :step="step"
      :min="text('min') || null" :max="text('max') || null" :placeholder="text('placeholder') || undefined" :disabled="disabled"
      :invalid="!!error" :aria-label="showLabel ? undefined : label" />

    <DateTimeInput v-else-if="type === 'dateTimeInput'" v-model="timeValue" :hour12="hour12" :seconds="prop('seconds') === true" :step="step"
      :min="text('min') || null" :max="text('max') || null" :format="dateFormat" :first-weekday="text('firstWeekday') === '1' ? 1 : 0"
      :week-numbers="prop('weekNumbers') === true" :placeholder="text('placeholder') || undefined" :disabled="disabled" :label="label" />

    <TSelectMenu v-else-if="type === 'select'" v-model="selected" :items="options" :placeholder="text('placeholder') || undefined"
      :searchable="prop('searchable') !== false" :disabled="disabled" :aria-label="showLabel ? undefined : label" />

    <TSelectMenu v-else-if="type === 'multiSelect'" v-model="chosen" :items="options" multiple :placeholder="text('placeholder') || undefined"
      :searchable="prop('searchable') !== false" :disabled="disabled" :aria-label="showLabel ? undefined : label" />

    <TInputTags v-else-if="type === 'tags'" v-model="tagsValue" :placeholder="text('placeholder') || undefined" :duplicates="prop('allowDuplicates') === true"
      :disabled="disabled" :aria-label="showLabel ? undefined : label" />
  </TFormField>
</template>

<style scoped>
.page-input :deep(.form-label) { margin-bottom: var(--t-space-1); }
/* A label to the left takes a third of the width; the help or error sits under the input. */
.page-input.left { display: grid; grid-template-columns: minmax(4rem, 33%) minmax(0, 1fr); column-gap: var(--t-space-3); align-items: center; }
.page-input.left :deep(.form-label) { margin: 0; }
.page-input.left > :deep(:not(.form-label)) { grid-column: 2; }
/* Text areas and code editors take the height left under the label. */
.page-input.fills { display: flex; flex-direction: column; height: 100%; }
.page-input.fills.left { display: grid; grid-template-rows: minmax(0, 1fr) auto; align-items: stretch; }
.page-input.fills.left :deep(.form-label) { grid-row: 1 / span 2; align-self: start; padding-top: var(--t-control-padding-y); }
.page-input :deep(.page-input-fill) { flex: 1 1 auto; min-height: 4rem; }
.page-input.fills :deep(textarea.page-input-fill) { resize: none; height: 100%; }
.page-code-preview {
  position: relative; overflow: hidden; padding: var(--t-control-padding-y) var(--t-control-padding-x); font-size: 0.8125rem;
  border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); background: var(--tblr-bg-surface-secondary);
}
.page-code-preview pre { background: none; padding: 0; color: var(--tblr-body-color); white-space: pre; }
.page-rich-preview { display: flex; flex-direction: column; overflow: hidden; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); background: var(--tblr-bg-forms, var(--tblr-bg-surface)); }
.page-rich-toolbar { display: flex; gap: var(--t-space-3); padding: var(--t-space-2) var(--t-control-padding-x); border-bottom: 1px solid var(--tblr-border-color); color: var(--tblr-secondary); }
.page-rich-text { flex: 1; min-height: 0; overflow: hidden; padding: var(--t-control-padding-y) var(--t-control-padding-x); white-space: pre-wrap; font-size: 0.875rem; }
/* Room above a slider for the values over its handles. */
.page-slider { margin-top: var(--t-space-2); }
.page-slider.tooltips { margin-top: 2.25rem; } /* size-ok: room for the handle's tooltip, which is text */
/* Groups of checkboxes or switches: one under another, or side by side. */
.page-choices { display: flex; flex-direction: column; gap: var(--t-space-1); }
.page-choices.horizontal { flex-direction: row; flex-wrap: wrap; column-gap: var(--t-space-5); }
.page-segmented.full { display: flex; width: 100%; }
.page-segmented.full .nav-link { flex: 1 1 0; justify-content: center; }
.page-code-language { position: absolute; top: 0.35rem; right: 0.5rem; font-size: 0.6875rem; color: var(--tblr-secondary); }
</style>
