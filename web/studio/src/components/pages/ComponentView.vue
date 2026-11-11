<script setup lang="ts">
// How a component looks in the builder: Text and Button as the app shows them (look.ts), the
// containers (BuilderContainer) with their own grid or stack to drop into, and tables with a page
// of Development's rows.
import { computed } from 'vue'
import type { JsonValue, PageComponent } from '../../api'
import { useBuilder } from './builder'
import { usePageData } from './pageData'
import TableView from './TableView.vue'
import ChartView from './charts/ChartView.vue'
import PresentationView from './media/PresentationView.vue'
import CardView from './cards/CardView.vue'
import GridView from './media/GridView.vue'
import PdfView from './media/PdfView.vue'
import { isChart } from './charts/chartData'
import { buttonGroupLook, buttonLook, splitButtonLook, textLook } from './look'
import LinkView from './LinkView.vue'
import HtmlView from './HtmlView.vue'
import IframeView from './IframeView.vue'
import './look.css'
import BuilderContainer from './BuilderContainer.vue'
import BuilderListView from './BuilderListView.vue'
import BuilderModuleView from './BuilderModuleView.vue'
import InputView from './InputView.vue'

const props = defineProps<{ component: PageComponent }>()
const builder = useBuilder()
// Expressions show worked out, with the page as it opens.
const prop = (key: string) => builder.shown(props.component, key)
const text = computed(() => textLook(prop))
const button = computed(() => buttonLook(prop))
const group = computed(() => buttonGroupLook(prop))
const split = computed(() => splitButtonLook(prop))
const data = usePageData()
// A filter on another component's value takes, here, that component's starting value.
function valueOf(name: string): JsonValue | undefined {
  const other = [...builder.all()].find(l => l.component.name.toLowerCase() === name.toLowerCase())?.component
  return other ? builder.shown(other, 'value') : undefined
}
</script>

<template>
  <div v-if="component.type === 'text' || component.type === 'textBlock'" :class="[text.class, { 'page-text-block': component.type === 'textBlock' }]" :style="text.style"
    class="h-100 overflow-hidden">
    <div v-if="text.html !== null" class="page-markdown" v-html="text.html" />
    <div v-else class="page-plain">{{ text.plain }}</div>
  </div>

  <div v-else-if="component.type === 'button'" class="page-button builder-button">
    <TButton v-bind="button" tabindex="-1" />
  </div>

  <div v-else-if="component.type === 'buttonGroup'" class="page-button-group builder-button" :style="group.style">
    <TButtonGroup :items="group.items" :color="group.color" :variant="group.variant" :size="group.size" :vertical="group.vertical" :block="group.block" />
  </div>

  <div v-else-if="component.type === 'splitButton'" class="page-split-button builder-button">
    <TSplitButton :label="split.label" :icon="split.icon" :items="split.groups" :color="split.color" :style="split.style" :variant="split.variant"
      :disabled="split.disabled" :block="split.block" />
  </div>

  <LinkView v-else-if="component.type === 'link'" :prop="prop" preview class="builder-button" />

  <HtmlView v-else-if="component.type === 'html'" :html="String(prop('html') ?? '')" :css="String(prop('css') ?? '')" :scroll="prop('scroll') !== false" preview
    class="builder-html" />

  <IframeView v-else-if="component.type === 'iframe'" :prop="prop" :url="String(prop('url') ?? '').trim()" preview class="builder-iframe" />

  <InputView v-else-if="['textInput', 'textArea', 'codeEditor', 'richTextEditor', 'select', 'multiSelect', 'tags', 'numberInput', 'slider', 'rating', 'checkbox', 'checkboxGroup', 'checkboxTree', 'listBox', 'radioGroup', 'segmentedControl', 'switch', 'switchGroup', 'dateInput', 'dateRange', 'datePicker', 'timeInput', 'dateTimeInput', 'fileInput'].includes(component.type)" class="builder-input" :component="component" :prop="prop"
    :model-value="prop('value')" preview />

  <TableView v-else-if="['table', 'advancedTable', 'editableTable'].includes(component.type) && data" class="builder-table" :component="component" :prop="prop" :project-id="data.projectId"
    environment="development" :result-limit="200" :value-of="valueOf" preview />

  <ChartView v-else-if="isChart(component.type) && data" class="builder-chart" :component="component" :prop="prop" :project-id="data.projectId"
    environment="development" :value-of="valueOf" preview />

  <CardView v-else-if="['statCard', 'trendCard'].includes(component.type) && data" class="builder-presentation" :component="component" :prop="prop"
    :project-id="data.projectId" environment="development" :value-of="valueOf" preview />

  <GridView v-else-if="component.type === 'imageGrid' && data" class="builder-presentation" :component="component" :prop="prop"
    :project-id="data.projectId" environment="development" :value-of="valueOf" preview />

  <PdfView v-else-if="component.type === 'pdfViewer' && data" :component="component" :prop="prop" :project-id="data.projectId" environment="development" preview />

  <PresentationView v-else-if="['image', 'circularImage', 'icon', 'divider'].includes(component.type) && data" class="builder-presentation"
    :component="component" :prop="prop" :project-id="data.projectId" environment="development" preview />

  <BuilderModuleView v-else-if="component.type === 'module'" :component="component" />
  <BuilderListView v-else-if="component.type === 'listView' || component.type === 'gridView'" :component="component" />
  <BuilderContainer v-else-if="['container', 'collapsibleContainer', 'steppedContainer', 'tabbedContainer', 'form'].includes(component.type)" :component="component" />

  <div v-else class="page-unknown">
    <TIcon name="help-hexagon" /> {{ component.type }}
  </div>
</template>

<style scoped>
.builder-button :deep(.btn) { pointer-events: none; }
.builder-input { pointer-events: none; }
.builder-html, .builder-iframe { height: 100%; pointer-events: none; }
.builder-table { pointer-events: none; }
.builder-chart { pointer-events: none; }
.builder-presentation { pointer-events: none; }
.page-unknown { height: 100%; display: grid; place-items: center; border: 1px dashed var(--tblr-border-color); border-radius: var(--tblr-border-radius); color: var(--tblr-secondary); }
</style>
