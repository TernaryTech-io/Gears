<script setup lang="ts">
// One property in the inspector, edited the way its kind needs (PropertyKind in ComponentCatalog.cs):
// text, Markdown, number, on/off, a choice (a switch of up to three, or a list), a size (a preset or
// a custom size in px or %), a color (the theme's or a custom one), an icon, or footer buttons.
import { vFloatingPanels } from '../../floating'
import { computed, getCurrentInstance, ref, watch, type Component } from 'vue'
import type { ContainerStep, FooterButton, JsonValue, PageComponent, PropertyDefinition, SelectOption, ValidationRule } from '../../api'
import { hasExpression } from './expressions'
import ExpressionInput from './ExpressionInput.vue'
// The code editor's own entry; Monaco loads the first time an editor is shown.
import { TCodeEditor } from '@ternarytech-io/gears-ui/code-editor'
import { patterns, ruleKinds, ruleMessage } from './validation'
// The date picker itself (a plugin component, not in Gears UI's main entry).
import TDatePicker from '@ternarytech-io/gears-ui/components/TDatePicker.vue'
import TTimeInput from '@ternarytech-io/gears-ui/components/TTimeInput.vue'
import DateTimeInput from './DateTimeInput.vue'
import { usesHour12 } from './dateTimes'
import { newId } from './builder'
import { columnPresets, columnsOf, type ColumnWidth, type PageColumn } from './columns'

// `horizontal`: the property runs left to right (a row's Distribute, a column's Align), so its
// up and down icons turn to point left and right.
const props = defineProps<{
  definition: PropertyDefinition; value: JsonValue | undefined; disabled?: boolean; horizontal?: boolean
  /** The component it's on (null: the page), for what its expressions can read. */
  component?: PageComponent | null
}>()
const emit = defineEmits<{ change: [value: JsonValue | undefined] }>()
const d = computed(() => props.definition)
// A time (or a date and time) is typed the way its component shows it: its hours and seconds.
const hour12 = computed(() => usesHour12(props.component?.props?.hours))
// (A date and time is kept with seconds always, so only a time's own value says it has them.)
const withSeconds = computed(() => props.component?.props?.seconds === true || (d.value.kind === 'Time' && /:\d{2}:\d{2}$/.test(String(props.value ?? ''))))

// ---- Expressions: a bindable text takes {{ }} as it's typed; the other kinds switch to one (fx). ----
// (HTML too: its expressions are typed in its code.)
const textKind = computed(() => d.value.kind === 'Text' || d.value.kind === 'Markdown' || d.value.kind === 'Html')
const bound = computed(() => d.value.bindable && hasExpression(props.value))
const fx = ref(false)
const expressionMode = computed(() => d.value.bindable && !textKind.value && (bound.value || fx.value))
function toggleFx() {
  if (expressionMode.value) {
    fx.value = false
    if (bound.value) emit('change', undefined)
  } else fx.value = true
}
const text = computed(() => (typeof props.value === 'string' ? props.value : props.value == null ? '' : String(props.value)))
// A size's preset shows its size (Medium (400px)); a choice's hint is just its tooltip.
const options = computed(() => (d.value.options ?? []).map(o => ({ label: o.hint && d.value.kind === 'Size' ? `${o.label} (${o.hint})` : o.label, value: o.value })))
// A choice whose options all have icons is a row of icon buttons.
// Up to three short choices side by side; longer ones (Pages, Load more, As it scrolls) in a list.
const segmented = computed(() => d.value.kind === 'Choice' && (d.value.options?.length ?? 0) <= 3
  && (d.value.options ?? []).reduce((n, o) => n + o.label.length, 0) <= 20)
const iconChoice = computed(() => d.value.kind === 'Choice' && !!d.value.options?.length && d.value.options.every(o => o.icon))
const turned: Record<string, string> = { 'arrow-bar-to-up': 'arrow-bar-to-left', 'arrow-bar-to-down': 'arrow-bar-to-right' }
const iconOf = (icon: string | null | undefined) => (props.horizontal ? turned[icon ?? ''] : undefined) ?? icon ?? 'point'
const isOption = (value: JsonValue | undefined) => typeof value === 'string' && (d.value.options ?? []).some(o => o.value === value)

// ---- Size: a preset, or Custom with a number and a unit. ----
const CUSTOM = '__custom'
const custom = ref(false)
const amount = ref<number | null>(null)
const unit = ref('px')
watch(() => props.value, value => {
  custom.value = d.value.kind === 'Size' && !isOption(value)
  const match = typeof value === 'string' ? /^(\d+(?:\.\d+)?)(px|%)$/.exec(value) : null
  if (match) {
    amount.value = Number(match[1])
    unit.value = match[2]!
  }
}, { immediate: true })
const sizeItems = computed(() => [...options.value, ...(d.value.units?.length ? [{ label: 'Custom…', value: CUSTOM }] : [])])
function chooseSize(value: string | null | undefined) {
  if (value === CUSTOM) {
    custom.value = true
    amount.value ??= unit.value === '%' ? 50 : 400
    emitSize()
  } else if (value) emit('change', value)
}
function emitSize() {
  if (amount.value != null && amount.value > 0) emit('change', `${amount.value}${unit.value}`)
}

// ---- Color: one of the theme's, or a custom one. ----
const colorItems = computed(() => [...options.value, { label: 'Custom…', value: CUSTOM }])
const customColor = computed(() => d.value.kind === 'Color' && typeof props.value === 'string' && props.value.startsWith('#'))
function chooseColor(value: string | null | undefined) {
  if (value === CUSTOM) emit('change', customColor.value ? props.value : '#206bc4')
  else if (value) emit('change', value)
}

// ---- Footer buttons ----
const buttons = computed<FooterButton[]>(() => (Array.isArray(props.value) ? props.value as unknown as FooterButton[] : []))
function setButtons(next: FooterButton[]) {
  emit('change', next as unknown as JsonValue)
}
function changeButton(index: number, change: Partial<FooterButton>) {
  setButtons(buttons.value.map((b, i) => (i === index ? { ...b, ...change } : b)))
}
// ---- Icons: Gears UI's icon picker (0.3.2 and later), or the icon's name typed. ----
const iconPicker = getCurrentInstance()?.appContext.components.TIconPicker as Component | undefined

// ---- A select's options ----
const optionList = computed<SelectOption[]>(() => (Array.isArray(props.value) ? props.value as unknown as SelectOption[] : []))
const setOptions = (next: SelectOption[]) => emit('change', next as unknown as JsonValue)
const changeOption = (index: number, change: Partial<SelectOption>) => setOptions(optionList.value.map((o, i) => (i === index ? { ...o, ...change } : o)))
function addOption() {
  const taken = new Set(optionList.value.map(o => o.value))
  let n = optionList.value.length + 1
  while (taken.has(`option${n}`)) n++
  setOptions([...optionList.value, { value: `option${n}`, label: `Option ${n}` }])
}
function moveOption(index: number, by: number) {
  const next = [...optionList.value]
  const [option] = next.splice(index, 1)
  next.splice(index + by, 0, option!)
  setOptions(next)
}

// ---- Validation rules ----
const rules = computed<ValidationRule[]>(() => (Array.isArray(props.value) ? props.value as unknown as ValidationRule[] : []))
const setRules = (next: ValidationRule[]) => emit('change', next as unknown as JsonValue)
const changeRule = (index: number, change: Partial<ValidationRule>) => setRules(rules.value.map((r, i) => (i === index ? { ...r, ...change } : r)))
// The rules that can still be added (each but Pattern once).
const ruleItems = computed(() => [ruleKinds
  .filter(k => !k.once || !rules.value.some(r => r.rule === k.rule))
  .map(k => ({
    label: k.label,
    onSelect: () => setRules([...rules.value, {
      id: newId(), rule: k.rule,
      ...(k.rule === 'minLength' ? { length: 1 } : k.rule === 'maxLength' ? { length: 100 } : k.rule === 'pattern' ? { pattern: 'email' as const } : {})
    }])
  }))])
const patternItems = [...Object.entries(patterns).map(([value, p]) => ({ label: p.label, value })), { label: 'Custom (regular expression)', value: 'custom' }]
const ruleLabel = (rule: ValidationRule) => ruleKinds.find(k => k.rule === rule.rule)?.label ?? rule.rule

// ---- Steps ----
const steps = computed<ContainerStep[]>(() => (Array.isArray(props.value) ? props.value as unknown as ContainerStep[] : []))
const setSteps = (next: ContainerStep[]) => emit('change', next as unknown as JsonValue)
// A Columns component's columns: each one's width on a desktop, a tablet (the desktop's unless set)
// and a phone (full unless set), and ready-made sets.
const columnList = computed(() => columnsOf(props.value))
const setColumns = (next: PageColumn[]) => emit('change', next.map(c => ({
  id: c.id, span: c.span, ...(c.tablet != null ? { tablet: c.tablet } : {}), ...(c.phone != null ? { phone: c.phone } : {})
})) as unknown as JsonValue)
const widthItems = [
  ...Array.from({ length: 12 }, (_, i) => ({ label: `${i + 1}/12`, value: String(i + 1) })),
  { label: 'Its content', value: 'auto' }, { label: 'The rest', value: 'fill' }
]
const asWidth = (v: string | number | null | undefined): ColumnWidth | null =>
  v === 'auto' || v === 'fill' ? v : v === '' || v == null ? null : Math.max(1, Math.min(12, Number(v) || 12))
function changeColumn(index: number, key: 'span' | 'tablet' | 'phone', v: string | number | null | undefined) {
  setColumns(columnList.value.map((c, i) => (i === index ? { ...c, [key]: key === 'span' ? asWidth(v) ?? 12 : asWidth(v) } : c)))
}
// A ready-made set keeps the columns there are (and what's in them), adding or dropping columns at the end.
function applyPreset(label: string | number | null | undefined) {
  const preset = columnPresets.find(p => p.label === label)
  if (!preset) return
  setColumns(preset.spans.map((span, i) => ({ id: columnList.value[i]?.id ?? newId(), span })))
}
const presetItems = columnPresets.map(p => ({ label: p.label, value: p.label }))

function moveStep(index: number, by: number) {
  const next = [...steps.value]
  const [step] = next.splice(index, 1)
  next.splice(index + by, 0, step!)
  setSteps(next)
}

const buttonVariants = [{ label: 'Solid', value: 'solid' }, { label: 'Outline', value: 'outline' }, { label: 'Ghost', value: 'ghost' }]
const buttonColors = [
  { label: 'Accent', value: 'primary' }, { label: 'Secondary', value: 'secondary' }, { label: 'Success', value: 'success' },
  { label: 'Warning', value: 'warning' }, { label: 'Danger', value: 'danger' }, { label: 'Info', value: 'info' }
]
</script>

<template>
  <div :class="['property-field', { stacked: expressionMode || bound || ['Markdown', 'Buttons', 'Steps', 'ColumnSpans', 'Rules', 'Options', 'TreeOptions', 'DateTime', 'Html', 'Css'].includes(d.kind) || (d.kind === 'Choice' && !iconChoice && (d.options?.length ?? 0) > 3) }]">
    <div class="d-flex align-items-center">
      <label class="property-label" :title="d.help ?? undefined">
        {{ d.label }}
        <TTooltip v-if="d.help" :text="d.help"><TIcon name="info-circle" class="text-secondary" /></TTooltip>
      </label>
      <TButton v-if="d.bindable && !textKind" size="sm" :variant="expressionMode ? 'soft' : 'ghost'" :color="expressionMode ? 'primary' : 'neutral'" icon="math-function"
        square class="ms-auto fx-toggle" :aria-pressed="expressionMode" :disabled="disabled"
        :title="expressionMode ? 'Back to a value' : 'Use an expression ({{ }})'" :aria-label="`${d.label}: ${expressionMode ? 'use a value' : 'use an expression'}`" @click="toggleFx" />
      <TDropdown v-if="d.kind === 'Rules'" align="end" :items="ruleItems" class="ms-auto">
        <TButton size="sm" variant="ghost" color="neutral" icon="plus" square aria-label="Add a rule" :disabled="disabled || !ruleItems[0]!.length || rules.length >= 10" />
      </TDropdown>
    </div>

    <div class="property-control">
      <ExpressionInput v-if="expressionMode" :model-value="bound ? text : ''" whole :kind="d.kind" :from="component ?? null" placeholder="{{ … }}"
        :disabled="disabled" :aria-label="d.label" @update:model-value="v => emit('change', v.trim() ? v : undefined)" />

      <TCodeEditor v-else-if="d.kind === 'Html' || d.kind === 'Css'" :model-value="text" :language="d.kind === 'Html' ? 'html' : 'css'" :read-only="disabled"
        :line-numbers="false" :label="d.label" class="property-code" @update:model-value="(v: string) => emit('change', v)" />

      <ExpressionInput v-else-if="d.bindable && textKind" :model-value="text" :multiline="d.kind === 'Markdown'" :kind="d.kind" :from="component ?? null"
        :disabled="disabled" :aria-label="d.label" @update:model-value="v => emit('change', v)" />

      <TInput v-else-if="d.kind === 'Text'" :model-value="text" size="sm" :disabled="disabled" :aria-label="d.label"
        @update:model-value="v => emit('change', String(v ?? ''))" />

      <TTextarea v-else-if="d.kind === 'Markdown'" :model-value="text" :rows="3" autoresize :disabled="disabled" :aria-label="d.label" class="font-monospace small"
        @update:model-value="v => emit('change', v ?? '')" />

      <div v-else-if="d.kind === 'Number'" class="d-flex align-items-center gap-2">
        <TInputNumber :model-value="typeof value === 'number' ? value : null" size="sm" :min="d.min ?? undefined" :max="d.max ?? undefined"
          :disabled="disabled" :aria-label="d.label" @update:model-value="v => emit('change', v ?? undefined)" />
        <span v-if="d.unit" class="small text-secondary">{{ d.unit }}</span>
      </div>

      <TSwitch v-else-if="d.kind === 'Boolean'" :model-value="value === true" :disabled="disabled" :aria-label="d.label" class="mb-0"
        @update:model-value="v => emit('change', v)" />

      <nav v-else-if="iconChoice" class="nav nav-segmented nav-segmented-sm icon-choice" role="radiogroup" :aria-label="d.label">
        <button v-for="o in d.options!" :key="o.value" type="button" role="radio" :class="['nav-link', { active: o.value === text }]" :aria-checked="o.value === text"
          :aria-label="o.label" :title="o.label" :disabled="disabled" @click="emit('change', o.value)">
          <TIcon :name="iconOf(o.icon)" />
        </button>
      </nav>

      <TTabs v-else-if="segmented" :model-value="text" :items="options" variant="segmented" size="sm"
        :class="{ 'pe-none opacity-50': disabled }" @update:model-value="v => emit('change', v)" />
      <TSelect v-else-if="d.kind === 'Choice'" :model-value="text" :items="options" size="sm" :disabled="disabled" :aria-label="d.label"
        @update:model-value="v => v && emit('change', v)" />

      <div v-else-if="d.kind === 'Size'" class="vstack gap-1">
        <TSelect :model-value="custom ? CUSTOM : text" :items="sizeItems" size="sm" :disabled="disabled" :aria-label="d.label" @update:model-value="chooseSize" />
        <div v-if="custom" class="d-flex gap-1">
          <TInputNumber v-model="amount" size="sm" :min="unit === '%' ? 1 : d.min ?? 0" :max="unit === '%' ? 100 : d.max ?? undefined" :disabled="disabled"
            :aria-label="`${d.label}, custom`" @update:model-value="emitSize" />
          <TSelect v-model="unit" :items="d.units ?? ['px']" size="sm" style="width: 5rem" :disabled="disabled" aria-label="Unit" @update:model-value="emitSize" />
        </div>
      </div>

      <div v-else-if="d.kind === 'Color'" class="d-flex gap-1 align-items-center">
        <TSelect :model-value="customColor ? CUSTOM : text" :items="colorItems" size="sm" :disabled="disabled" :aria-label="d.label" class="flex-fill"
          @update:model-value="chooseColor" />
        <input v-if="customColor" type="color" class="form-control form-control-color form-control-sm" :value="text" :disabled="disabled"
          :aria-label="`${d.label}, custom`" @input="e => emit('change', (e.target as HTMLInputElement).value)">
      </div>

      <component :is="iconPicker" v-floating-panels="'.t-icon-picker-panel'" v-else-if="d.kind === 'Icon' && iconPicker" :model-value="text || null" size="sm" placeholder="None" :disabled="disabled"
        :aria-label="d.label" @update:model-value="(v: string | null) => emit('change', v ?? '')" />
      <TInput v-else-if="d.kind === 'Icon'" :model-value="text" size="sm" :icon="text || 'icons'" placeholder="such as check" :disabled="disabled"
        :aria-label="d.label" @update:model-value="v => emit('change', String(v ?? '').trim().toLowerCase())" />

      <div v-else-if="d.kind === 'Date'" class="d-flex gap-1">
        <TDatePicker :model-value="text || null" size="sm" placeholder="None" format="iso" :disabled="disabled" class="flex-fill" :aria-label="d.label"
          @update:model-value="(v: string | string[] | null | undefined) => emit('change', (Array.isArray(v) ? v[0] : v) || undefined)" />
        <TButton v-if="text" size="sm" variant="ghost" color="neutral" icon="x" square :aria-label="`Clear ${d.label}`" :disabled="disabled" @click="emit('change', undefined)" />
      </div>
      <div v-else-if="d.kind === 'Time'" class="d-flex gap-1">
        <TTimeInput :model-value="text || null" size="sm" :hour12="hour12" :seconds="withSeconds" :step="30" placeholder="None" :disabled="disabled"
          class="flex-fill" :aria-label="d.label" @update:model-value="(v: string | null | undefined) => emit('change', v || undefined)" />
        <TButton v-if="text" size="sm" variant="ghost" color="neutral" icon="x" square :aria-label="`Clear ${d.label}`" :disabled="disabled" @click="emit('change', undefined)" />
      </div>
      <div v-else-if="d.kind === 'DateTime'" class="vstack gap-1">
        <div class="d-flex gap-1">
          <DateTimeInput :model-value="text || null" size="sm" :hour12="hour12" :seconds="withSeconds" :step="30" format="iso" placeholder="None"
            :disabled="disabled" class="flex-fill" :label="d.label" @update:model-value="(v: string | null | undefined) => emit('change', v || undefined)" />
          <TButton v-if="text" size="sm" variant="ghost" color="neutral" icon="x" square :aria-label="`Clear ${d.label}`" :disabled="disabled" @click="emit('change', undefined)" />
        </div>
        <span v-if="text" class="small text-secondary font-monospace">{{ text }}</span>
      </div>
      <TDatePicker v-else-if="d.kind === 'Dates'" :model-value="Array.isArray(value) ? value.map(String) : []" mode="multiple" size="sm" placeholder="None"
        format="iso" :disabled="disabled" :aria-label="d.label" @update:model-value="(v: string | string[] | null | undefined) => emit('change', Array.isArray(v) ? v : v ? [v] : [])" />

      <TInputTags v-else-if="d.kind === 'Tags'" :model-value="Array.isArray(value) ? value.map(String) : []" size="sm" placeholder="Add a tag…" :disabled="disabled"
        :aria-label="d.label" @update:model-value="(v: string[]) => emit('change', v)" />

      <div v-else-if="d.kind === 'Options' || d.kind === 'TreeOptions'" class="vstack gap-1">
        <div class="d-flex gap-1 small text-secondary option-head"><span class="flex-fill">Value</span><span class="flex-fill">Label</span></div>
        <div v-for="(option, index) in optionList" :key="index" :class="['vstack gap-1', { 'option-block': d.optionIcons || d.kind === 'TreeOptions' }]">
          <div class="d-flex align-items-center gap-1">
            <TInput :model-value="option.value" size="sm" class="flex-fill font-monospace" :disabled="disabled" :aria-label="`Option ${index + 1} value`"
              :invalid="!option.value || optionList.some((o, i) => i !== index && o.value === option.value)"
              @update:model-value="v => changeOption(index, { value: String(v ?? '') })" />
            <TInput :model-value="option.label" size="sm" class="flex-fill" :disabled="disabled" :aria-label="`Option ${index + 1} label`"
              @update:model-value="v => changeOption(index, { label: String(v ?? '') })" />
            <TButton size="sm" variant="ghost" color="neutral" icon="arrow-up" square aria-label="Move up" :disabled="disabled || index === 0" @click="moveOption(index, -1)" />
            <TButton size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the option" :disabled="disabled"
              @click="setOptions(optionList.filter((_, i) => i !== index))" />
          </div>
          <!-- A segment control's icon; a checkbox tree's parent. -->
          <component :is="iconPicker" v-floating-panels="'.t-icon-picker-panel'" v-if="d.optionIcons && iconPicker" :model-value="option.icon || null" size="sm" placeholder="No icon" :disabled="disabled"
            :aria-label="`Option ${index + 1} icon`" @update:model-value="(v: string | null) => changeOption(index, { icon: v || null })" />
          <div v-if="d.kind === 'TreeOptions'" class="d-flex align-items-center gap-2">
            <span class="small text-secondary text-nowrap">Under</span>
            <TSelect :model-value="option.parent ?? ''" size="sm" :disabled="disabled" :aria-label="`Option ${index + 1} parent`"
              :items="[{ label: 'The top', value: '' }, ...optionList.filter((o, i) => i !== index && o.value).map(o => ({ label: o.label || o.value, value: o.value }))]"
              @update:model-value="v => changeOption(index, { parent: v ? String(v) : null })" />
          </div>
        </div>
        <TButton size="sm" variant="outline" color="neutral" icon="plus" label="Add an option" :disabled="disabled || optionList.length >= 500" @click="addOption" />
      </div>

      <div v-else-if="d.kind === 'Rules'" class="vstack gap-2">
        <div v-for="(rule, index) in rules" :key="rule.id" class="rule">
          <div class="d-flex align-items-center gap-1">
            <span class="fw-medium small flex-fill">{{ ruleLabel(rule) }}</span>
            <TButton size="sm" variant="ghost" color="neutral" icon="trash" square :aria-label="`Remove ${ruleLabel(rule)}`" :disabled="disabled"
              @click="setRules(rules.filter((_, i) => i !== index))" />
          </div>
          <div v-if="rule.rule === 'minLength' || rule.rule === 'maxLength'" class="d-flex align-items-center gap-2">
            <TInputNumber :model-value="rule.length ?? 0" size="sm" :min="0" :max="100000" :disabled="disabled" :aria-label="`${ruleLabel(rule)}, characters`"
              @update:model-value="v => changeRule(index, { length: v ?? 0 })" />
            <span class="small text-secondary">characters</span>
          </div>
          <template v-if="rule.rule === 'pattern'">
            <TSelect :model-value="rule.pattern ?? 'email'" :items="patternItems" size="sm" :disabled="disabled" aria-label="Pattern"
              @update:model-value="v => v && changeRule(index, { pattern: v as ValidationRule['pattern'] })" />
            <TInput v-if="rule.pattern === 'custom'" :model-value="rule.regex ?? ''" size="sm" class="font-monospace" placeholder="^[A-Z]{2}\d{4}$"
              :disabled="disabled" aria-label="Regular expression" @update:model-value="v => changeRule(index, { regex: String(v ?? '') })" />
          </template>
          <TInput :model-value="rule.message ?? ''" size="sm" :placeholder="ruleMessage({ ...rule, message: null })" :disabled="disabled" aria-label="Message"
            @update:model-value="v => changeRule(index, { message: String(v ?? '') || null })" />
        </div>
        <p v-if="!rules.length" class="small text-secondary mb-0">No rules: anything can be typed.</p>
      </div>

      <div v-else-if="d.kind === 'Steps'" class="vstack gap-1">
        <div v-for="(step, index) in steps" :key="step.id" class="d-flex align-items-center gap-1">
          <span class="step-number">{{ index + 1 }}</span>
          <TInput :model-value="step.label" size="sm" :disabled="disabled" :aria-label="`Step ${index + 1} label`" class="flex-fill"
            @update:model-value="v => setSteps(steps.map((s, i) => (i === index ? { ...s, label: String(v ?? '') } : s)))" />
          <TButton size="sm" variant="ghost" color="neutral" icon="arrow-up" square aria-label="Move up" :disabled="disabled || index === 0" @click="moveStep(index, -1)" />
          <TButton size="sm" variant="ghost" color="neutral" icon="arrow-down" square aria-label="Move down" :disabled="disabled || index === steps.length - 1" @click="moveStep(index, 1)" />
          <TButton size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the step" :disabled="disabled || steps.length <= 1"
            @click="setSteps(steps.filter((_, i) => i !== index))" />
        </div>
        <TButton size="sm" variant="outline" color="neutral" icon="plus" label="Add a step" :disabled="disabled || steps.length >= 12"
          @click="setSteps([...steps, { id: newId(), label: `Step ${steps.length + 1}` }])" />
      </div>

      <div v-else-if="d.kind === 'ColumnSpans'" class="vstack gap-1">
        <TSelect :model-value="null" :items="presetItems" size="sm" placeholder="A ready-made set…" :disabled="disabled" aria-label="A ready-made set of columns"
          @update:model-value="applyPreset" />
        <div class="column-spans small text-secondary"><span /><span>Desktop</span><span>Tablet</span><span>Phone</span><span /></div>
        <div v-for="(c, index) in columnList" :key="c.id" class="column-spans">
          <span class="step-number">{{ index + 1 }}</span>
          <TSelect :model-value="String(c.span)" :items="widthItems" size="sm" :disabled="disabled" :aria-label="`Column ${index + 1} on a desktop`"
            @update:model-value="v => changeColumn(index, 'span', v)" />
          <TSelect :model-value="c.tablet == null ? '' : String(c.tablet)" :items="[{ label: 'As desktop', value: '' }, ...widthItems]" size="sm" :disabled="disabled"
            :aria-label="`Column ${index + 1} on a tablet`" @update:model-value="v => changeColumn(index, 'tablet', v)" />
          <TSelect :model-value="c.phone == null ? '' : String(c.phone)" :items="[{ label: 'Full width', value: '' }, ...widthItems]" size="sm" :disabled="disabled"
            :aria-label="`Column ${index + 1} on a phone`" @update:model-value="v => changeColumn(index, 'phone', v)" />
          <TButton size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the column" :disabled="disabled || columnList.length <= 1"
            @click="setColumns(columnList.filter((_, i) => i !== index))" />
        </div>
        <TButton size="sm" variant="outline" color="neutral" icon="plus" label="Add a column" :disabled="disabled || columnList.length >= 12"
          @click="setColumns([...columnList, { id: newId(), span: 'fill' }])" />
      </div>

      <div v-else-if="d.kind === 'Buttons'" class="vstack gap-2">
        <div v-for="(button, index) in buttons" :key="button.id" class="footer-button">
          <div class="d-flex gap-1">
            <TInput :model-value="button.label" size="sm" placeholder="Label" :disabled="disabled" aria-label="Button label" class="flex-fill"
              @update:model-value="v => changeButton(index, { label: String(v ?? '') })" />
            <TButton size="sm" variant="ghost" color="neutral" icon="trash" square aria-label="Remove the button" :disabled="disabled"
              @click="setButtons(buttons.filter((_, i) => i !== index))" />
          </div>
          <div class="d-flex gap-1">
            <TSelect :model-value="button.variant" :items="buttonVariants" size="sm" :disabled="disabled" aria-label="Button style"
              @update:model-value="v => v && changeButton(index, { variant: v as FooterButton['variant'] })" />
            <TSelect :model-value="button.color" :items="buttonColors" size="sm" :disabled="disabled" aria-label="Button color"
              @update:model-value="v => v && changeButton(index, { color: v })" />
          </div>
          <div class="small text-secondary">Its click: <code>footerButtonClick</code>, button <code>{{ button.id }}</code></div>
        </div>
        <TButton size="sm" variant="outline" color="neutral" icon="plus" label="Add a button" :disabled="disabled || buttons.length >= 6"
          @click="setButtons([...buttons, { id: newId(), label: buttons.length ? 'Cancel' : 'Save', variant: buttons.length ? 'outline' : 'solid', color: buttons.length ? 'secondary' : 'primary' }])" />
      </div>
    </div>
  </div>
</template>

<style scoped>
.property-field { display: grid; grid-template-columns: 8.75rem minmax(0, 1fr); align-items: center; gap: 0.5rem; }
.property-field.stacked { grid-template-columns: minmax(0, 1fr); gap: 0.25rem; }
.property-label { display: inline-flex; align-items: center; gap: 0.25rem; font-size: 0.8125rem; color: var(--tblr-secondary); margin: 0; }
.footer-button { display: flex; flex-direction: column; gap: 0.25rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.footer-button .d-flex > * { min-width: 0; }
.icon-choice .nav-link { font-size: 1rem; }
.property-code { height: 14rem; }
.fx-toggle { width: 1.5rem; height: 1.5rem; padding: 0; }
.rule { display: flex; flex-direction: column; gap: 0.35rem; padding: 0.5rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.option-head { padding-inline: 0.25rem 4.5rem; }
.option-block { padding: 0.375rem; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.column-spans { display: grid; grid-template-columns: 1.25rem repeat(3, minmax(0, 1fr)) 2rem; align-items: center; gap: 0.25rem; }
.step-number { width: 1.25rem; flex-shrink: 0; text-align: center; font-size: 0.75rem; color: var(--tblr-secondary); }
.property-control :deep(.nav-segmented) { display: flex; width: 100%; flex-wrap: nowrap; }
/* Switch buttons' text a size down, so it has room inside the button. */
.property-control :deep(.nav-segmented .nav-link) { flex: 1 1 0; justify-content: center; padding-inline: 0.25rem; white-space: nowrap; font-size: 0.625rem; }
</style>
