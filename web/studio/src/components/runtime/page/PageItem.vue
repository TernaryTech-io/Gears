<script setup lang="ts">
// A component in the app, and on the Page Builder's canvas (under its design host, previewing):
// Text, Button, an input, a table or one of the containers (PageContainer), as look.ts draws them.
// A button's click runs its click handlers; a table reports its row clicks, pages and loads, and
// the runtime can refresh it or change its page.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import type { JsonValue, PageComponent } from '../../../api'
import { buttonGroupLook, buttonLook, splitButtonLook, textLook } from '../../pages/look'
import LinkView from '../../pages/LinkView.vue'
import HtmlView from '../../pages/HtmlView.vue'
import IframeView from '../../pages/IframeView.vue'
import '../../pages/look.css'
import { usePageRuntime } from './pageRuntime'
import { useDesign } from './design'
import PageContainer from './PageContainer.vue'
import PageListView from './PageListView.vue'
import PageForm from './PageForm.vue'
import PageModule from './PageModule.vue'
import PageColumns from './PageColumns.vue'
import PageHero from './PageHero.vue'
import InputView from '../../pages/InputView.vue'
import TableView from '../../pages/TableView.vue'
import ChartView from '../../pages/charts/ChartView.vue'
import PresentationView from '../../pages/media/PresentationView.vue'
import CardView from '../../pages/cards/CardView.vue'
import GridView from '../../pages/media/GridView.vue'
import PdfView from '../../pages/media/PdfView.vue'
import RecordFilesView from '../../pages/RecordFilesView.vue'
import { isChart } from '../../pages/charts/chartData'

const props = defineProps<{ component: PageComponent; stacked?: boolean }>()
const runtime = usePageRuntime()
// On the Page Builder's canvas: Development's rows, read-only, and no clicks.
const preview = !!useDesign()
const prop = (key: string) => runtime.prop(props.component, key)
const text = computed(() => textLook(prop))
const button = computed(() => buttonLook(prop))
// A button group's click names the button; a split button's item click, the item.
const group = computed(() => buttonGroupLook(prop))
const split = computed(() => splitButtonLook(prop))
const menu = computed(() => split.value.groups.map(g => g.map(item => ({ ...item, onSelect: () => void runtime.fire(props.component, 'itemClick', item.id) }))))
// A link: a new tab, or a click with Ctrl, ⌘ or Shift, is the browser's (the handlers run beside it);
// otherwise its click handlers run first, then it goes.
const link = computed(() => (props.component.type === 'link' ? runtime.linkOf(props.component) : null))
function linkClick(event: MouseEvent) {
  if (link.value?.href && (link.value.newTab || event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0)) {
    void runtime.fire(props.component, 'click')
    return
  }
  event.preventDefault()
  void runtime.follow(props.component)
}
// Its place's height, less the 4 px around it (none with Margin None).
// An input: its value lives in the runtime; leaving it checks it (and so does any change after
// that); Enter in a text input reports submit. Text areas and code editors fill their place.
const isInput = computed(() => ['textInput', 'textArea', 'codeEditor', 'richTextEditor', 'select', 'multiSelect', 'tags', 'numberInput', 'slider', 'rating', 'checkbox', 'checkboxGroup', 'checkboxTree', 'listBox', 'radioGroup', 'segmentedControl', 'switch', 'switchGroup', 'dateInput', 'dateRange', 'datePicker', 'timeInput', 'dateTimeInput', 'fileInput'].includes(props.component.type))
const fills = computed(() => ['textArea', 'codeEditor', 'richTextEditor', 'listBox'].includes(props.component.type))
const input = ref<HTMLElement | null>(null)
const inputValue = computed({
  get: () => runtime.value(props.component),
  set: (next: JsonValue | undefined) => runtime.setValue(props.component, next ?? '')
})
function left() {
  runtime.check(props.component)
  runtime.fire(props.component, 'blur')
}
watch(input, element => {
  runtime.registerFocus(props.component, element ? () => element.querySelector<HTMLElement>('input, textarea, button, [tabindex]')?.focus() : null)
})
onBeforeUnmount(() => runtime.registerFocus(props.component, null))

const table = ref<InstanceType<typeof TableView> | null>(null)
watch(table, view => runtime.registerTable(props.component, view
  ? {
      refresh: () => view.refresh(), setPage: n => view.setPage(n), selectRow: row => view.selectRow(row), clearSelection: () => view.clearSelection(),
      setSort: (field, descending) => view.setSort(field, descending), setFilter: value => view.setFilter(value), clearFilter: () => view.clearFilter(),
      setSearch: text => view.setSearch(text), clearFilters: () => view.clearFilters(), download: () => void view.download(),
      save: () => view.save(), discard: () => view.discard(), addRow: () => view.addRow(), hasEdits: () => view.hasEdits()
    }
  : null))
onBeforeUnmount(() => runtime.registerTable(props.component, null))
const chart = ref<InstanceType<typeof ChartView> | null>(null)
watch(chart, view => runtime.registerChart(props.component, view ? { refresh: () => void view.refresh() } : null))
onBeforeUnmount(() => runtime.registerChart(props.component, null))
const card = ref<InstanceType<typeof CardView> | null>(null)
watch(card, view => runtime.registerChart(props.component, view ? { refresh: () => void view.refresh() } : null))
const grid = ref<InstanceType<typeof GridView> | null>(null)
watch(grid, view => runtime.registerChart(props.component, view ? { refresh: () => void view.refresh(), setPage: n => view.setPage(n) } : null))
const pdf = ref<InstanceType<typeof PdfView> | null>(null)
watch(pdf, view => runtime.registerChart(props.component, view ? { setPage: n => view.setPage(n), download: () => view.download() } : null))
const recordFiles = ref<InstanceType<typeof RecordFilesView> | null>(null)
watch(recordFiles, view => runtime.registerChart(props.component, view ? { refresh: () => void view.refresh() } : null))

// Its place's height: its rows (the density's, --page-row), less the space around it (none with Margin None).
const rows = computed(() => props.component.layout?.h ?? runtime.types.get(props.component.type)?.height ?? 5)
const height = computed(() => (prop('margin') === 'none' ? `calc(${rows.value} * var(--page-row))` : `calc(${rows.value} * var(--page-row) - 2 * var(--page-gutter))`))
// A row's pixels at the density here (for the rich text editor, which takes a height in pixels).
const rowPixels = ref(runtime.catalog.rowHeight)
watch(input, element => {
  if (!element) return
  const scale = parseFloat(getComputedStyle(element).getPropertyValue('--t-scale')) || 1
  rowPixels.value = runtime.catalog.rowHeight * scale
})
// Its sizing (the catalog's): its place is the height of a Fixed one (and of a container whose
// Height is Fixed), and the least height of the others, which grow with their content. In a
// panel's stack, a Hug one takes just its content's height.
const sizing = computed(() => runtime.types.get(props.component.type)?.sizing ?? 'Hug')
const fixed = computed(() => sizing.value === 'Fixed' || (sizing.value === 'Container' && prop('height') === 'fixed'))
const box = computed(() => (fixed.value ? { height: height.value } : props.stacked && sizing.value === 'Hug' ? {} : { minHeight: height.value }))
</script>

<template>
  <div v-if="component.type === 'text' || component.type === 'textBlock'" :class="[text.class, { 'page-text-block': component.type === 'textBlock' }]" :style="[text.style, box]">
    <div v-if="text.html !== null" class="page-markdown" v-html="text.html" />
    <div v-else class="page-plain">{{ text.plain }}</div>
  </div>

  <div v-else-if="component.type === 'button'" class="page-button" :style="box">
    <TButton v-bind="button" @click="runtime.fire(component, 'click')" />
  </div>

  <div v-else-if="component.type === 'buttonGroup'" class="page-button-group" :style="[box, group.style]">
    <TButtonGroup :items="group.items" :color="group.color" :variant="group.variant" :size="group.size" :vertical="group.vertical" :block="group.block"
      :label="component.name" @click="item => runtime.fire(component, 'click', item.value)" />
  </div>

  <div v-else-if="component.type === 'splitButton'" class="page-split-button" :style="box">
    <TSplitButton :label="split.label" :icon="split.icon" :items="menu" :color="split.color" :style="split.style" :variant="split.variant"
      :disabled="split.disabled" :block="split.block" @click="runtime.fire(component, 'click')" />
  </div>

  <HtmlView :preview="preview" v-else-if="component.type === 'html'" :html="String(prop('html') ?? '')" :css="String(prop('css') ?? '')" :scroll="prop('scroll') !== false"
    :style="stacked ? undefined : box" @action="a => runtime.htmlClick(component, a)" @navigate="runtime.goToPath" />

  <IframeView :preview="preview" v-else-if="component.type === 'iframe'" :key="runtime.reloads[component.id] ?? 0" :prop="prop" :url="String(prop('url') ?? '').trim()"
    :style="box" @load="runtime.fire(component, 'load')" />

  <LinkView :preview="preview" v-else-if="component.type === 'link'" :prop="prop" :href="link?.href" :new-tab="link?.newTab" :style="box"
    @click="linkClick" />

  <div v-else-if="isInput" ref="input" :style="fills ? box : undefined" @focusin="runtime.fire(component, 'focus')" @focusout="left"
    @keydown.enter="component.type === 'textInput' && runtime.fire(component, 'submit')">
    <InputView :preview="preview" v-model="inputValue" :component="component" :prop="prop" :error="runtime.problem(component)" :row-height="rowPixels" :files="runtime.files"
      @focus="runtime.fire(component, 'focus')" @blur="left" />
  </div>

  <!-- A table's height: as tall as its rows, at least its place's (Fit content), or its place's (Fixed). -->
  <div v-else-if="['table', 'advancedTable', 'editableTable'].includes(component.type)" :style="box">
    <TableView :preview="preview" ref="table" :component="component" :prop="prop" :project-id="runtime.data.projectId" :environment="runtime.data.environment"
      :result-limit="runtime.data.resultLimit" :value-of="runtime.valueOfName" :models="runtime.data.models" :read-only="runtime.data.readOnly"
      @row-click="runtime.fire(component, 'rowClick')" @change="runtime.fire(component, 'change')" @save="runtime.fire(component, 'save')"
      @save-error="runtime.fire(component, 'saveError')"
      @selection-change="runtime.fire(component, 'selectionChange')" @sort-change="runtime.fire(component, 'sortChange')"
      @search="runtime.fire(component, 'search')" @filter-change="runtime.fire(component, 'filterChange')"
      @page-change="runtime.fire(component, 'pageChange')" @load="runtime.fire(component, 'load')" @error="runtime.fire(component, 'error')"
      @state="state => (runtime.tableState[component.id] = state as unknown as Record<string, unknown>)" />
  </div>

  <!-- An image grid and a PDF viewer fill their place. -->
  <div v-else-if="component.type === 'imageGrid'" :style="box">
    <GridView :preview="preview" ref="grid" :component="component" :prop="prop" :project-id="runtime.data.projectId" :environment="runtime.data.environment"
      :value-of="runtime.valueOfName" @image-click="runtime.fire(component, 'imageClick')" @load="runtime.fire(component, 'load')"
      @error="runtime.fire(component, 'error')" @state="state => (runtime.tableState[component.id] = state as unknown as Record<string, unknown>)" />
  </div>
  <div v-else-if="component.type === 'recordFiles'" :style="box">
    <RecordFilesView ref="recordFiles" :preview="preview" :prop="prop" :project-id="runtime.data.projectId" :environment="runtime.data.environment"
      @add="runtime.fire(component, 'add')" @unlink="runtime.fire(component, 'unlink')"
      @state="state => (runtime.tableState[component.id] = state as unknown as Record<string, unknown>)" />
  </div>
  <div v-else-if="component.type === 'pdfViewer'" :style="box">
    <PdfView :preview="preview" ref="pdf" :component="component" :prop="prop" :project-id="runtime.data.projectId" :environment="runtime.data.environment"
      @load="runtime.fire(component, 'load')" @error="runtime.fire(component, 'error')" @page-change="runtime.fire(component, 'pageChange')"
      @state="state => (runtime.tableState[component.id] = state as unknown as Record<string, unknown>)" />
  </div>

  <!-- A stat or trend card: as tall as its content, at least its place. -->
  <div v-else-if="['statCard', 'trendCard'].includes(component.type)" :style="box" class="d-flex flex-column">
    <CardView :preview="preview" ref="card" :component="component" :prop="prop" :project-id="runtime.data.projectId" :environment="runtime.data.environment"
      :value-of="runtime.valueOfName" @click="runtime.fire(component, 'click')" @load="runtime.fire(component, 'load')" @error="runtime.fire(component, 'error')"
      @state="state => (runtime.tableState[component.id] = state as unknown as Record<string, unknown>)" />
  </div>

  <!-- An image, icon or divider fills its place (a stacked one keeps its own height). -->
  <div v-else-if="['image', 'circularImage', 'icon', 'divider'].includes(component.type)" :style="box">
    <PresentationView :preview="preview" :component="component" :prop="prop" :project-id="runtime.data.projectId" :environment="runtime.data.environment"
      @click="runtime.fire(component, 'click')" @load="runtime.fire(component, 'load')" @error="runtime.fire(component, 'error')" />
  </div>

  <!-- A chart fills its place. -->
  <div v-else-if="isChart(component.type)" :style="box">
    <ChartView :preview="preview" ref="chart" :component="component" :prop="prop" :project-id="runtime.data.projectId" :environment="runtime.data.environment"
      :value-of="runtime.valueOfName" @point-click="runtime.fire(component, 'pointClick')" @load="runtime.fire(component, 'load')"
      @error="runtime.fire(component, 'error')" @state="state => (runtime.tableState[component.id] = state as unknown as Record<string, unknown>)" />
  </div>

  <PageColumns v-else-if="component.type === 'columns'" :component="component" :style="box" />
  <PageForm v-else-if="component.type === 'form'" :component="component" :height="height" />
  <PageModule v-else-if="component.type === 'module'" :component="component" :height="height" />
  <PageListView v-else-if="component.type === 'listView' || component.type === 'gridView'" :component="component" :height="height" />
  <PageContainer v-else-if="['container', 'collapsibleContainer', 'steppedContainer', 'tabbedContainer'].includes(component.type)" :component="component" :height="height" />
  <PageHero v-else-if="component.type === 'hero'" :component="component" :height="height" />
</template>
