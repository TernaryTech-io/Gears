<script setup lang="ts">
// A dataset's values in the environment selected in the top bar, as its database holds them: drag
// to reorder, change one in place, add, remove. Each change is written at once through the
// environment's API (as the app writes records), so that API must be running, and the dataset
// must be deployed there (saved, for Development; promoted, for the others).
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import TSortable from '@ternarytech-io/gears-ui/components/TSortable.vue'
import { api, appData, errorText, type AppRecord, type Runtime, type RuntimeModel } from '../api'
import { datasetValues, runtimeContext } from '../runtime'
import { environmentName, session } from '../session'

const props = defineProps<{ projectId: string; name: string; canEdit: boolean }>()
const toast = useToast()

const runtime = ref<Runtime | null>(null)
const values = ref<AppRecord[]>([])
const drafts = ref<Record<string, string>>({})
const adding = ref('')
const error = ref('')
const loading = ref(true)
const starting = ref(false)

const environment = computed(() => session.environment)
const target = computed<RuntimeModel | undefined>(() => runtime.value?.models.find(m => m.name === props.name))
const running = computed(() => runtime.value?.app.status === 'Running')
const isNumber = computed(() => (target.value?.properties.find(p => p.name === 'Value')?.type ?? 'String') !== 'String')
const writable = computed(() => props.canEdit && running.value && !!target.value)

let timer: ReturnType<typeof setTimeout> | undefined
async function load() {
  clearTimeout(timer)
  error.value = ''
  try {
    runtime.value = await api.runtime(props.projectId, environment.value)
    if (target.value && running.value) {
      values.value = await datasetValues(runtimeContext(props.projectId, runtime.value), target.value)
      drafts.value = Object.fromEntries(values.value.map(v => [v.id, String(v.value ?? '')]))
    } else {
      values.value = []
    }
  } catch (e) {
    error.value = errorText(e, 'The values could not be loaded.')
  } finally {
    loading.value = false
  }
  if (runtime.value?.app.status === 'Starting') timer = setTimeout(load, 3000)
}
watch(() => [props.name, environment.value], () => { loading.value = true; load() }, { immediate: true })
onBeforeUnmount(() => clearTimeout(timer))

async function start() {
  starting.value = true
  try {
    await api.startApp(props.projectId, environment.value)
    timer = setTimeout(load, 2000)
  } catch (e) {
    error.value = errorText(e, 'The API could not start.')
  } finally {
    starting.value = false
  }
}

function parse(text: string): string | number | null {
  const trimmed = text.trim()
  if (!trimmed) return null
  if (!isNumber.value) return trimmed
  const number = Number(trimmed)
  return Number.isFinite(number) ? number : null
}

async function write(action: () => Promise<unknown>, failure: string) {
  error.value = ''
  try {
    await action()
  } catch (e) {
    error.value = errorText(e, failure)
  }
  await load()
}

function add() {
  const value = parse(adding.value)
  if (value === null) {
    error.value = isNumber.value ? 'Enter a number.' : 'Enter a value.'
    return
  }
  const order = Math.max(0, ...values.value.map(v => Number(v.order) || 0)) + 1
  adding.value = ''
  write(() => appData.insert(props.projectId, environment.value, target.value!.route, { order, value }), `${value} couldn't be added.`)
}

function change(record: AppRecord) {
  const value = parse(drafts.value[record.id] ?? '')
  if (value === null || value === record.value) {
    drafts.value[record.id] = String(record.value ?? '')
    return
  }
  write(() => appData.update(props.projectId, environment.value, target.value!.route, record.id, { ...record, value }), `${value} couldn't be saved.`)
}

function remove(record: AppRecord) {
  if (!confirm(`Remove ${record.value}?`)) return
  write(async () => {
    try {
      await appData.remove(props.projectId, environment.value, target.value!.route, record.id)
    } catch (e) {
      // A value records still use can't be removed (the database keeps their link).
      throw new Error(`${record.value} is in use by records. Change them to another value first. (${errorText(e, '')})`.replace(' ()', ''))
    }
    toast.add({ title: `Removed ${record.value}.`, color: 'neutral', icon: 'trash' })
  }, `${record.value} couldn't be removed.`)
}

// Dragging renumbers the values; only those whose place changed are written.
const ordered = computed({
  get: () => values.value,
  set: list => {
    values.value = list
    const moved = list.map((v, i) => ({ v, order: i + 1 })).filter(({ v, order }) => Number(v.order) !== order)
    if (!moved.length) return
    write(() => Promise.all(moved.map(({ v, order }) => appData.update(props.projectId, environment.value, target.value!.route, v.id, { ...v, order }))),
      'The new order couldn\'t be saved.')
  }
})
</script>

<template>
  <TCard :title="`Values in ${environmentName(environment)}`" subtitle="In order: drag to move one. Changes are saved at once." flush class="mb-0">
    <TAlert v-if="error" color="error" :title="error" class="m-3 mb-0" />
    <div v-if="loading" class="p-3"><TSkeleton :lines="3" /></div>

    <TEmpty v-else-if="!target" icon="database-off" class="py-4"
      :title="environment === 'development' ? 'Not created yet' : `Not in ${environmentName(environment)} yet`"
      :description="environment === 'development' ? 'Save and build to create the dataset\'s table, then enter its values here.' : 'Promote the change that adds it, then enter its values here.'" />

    <div v-else-if="!running" class="d-flex flex-wrap align-items-center justify-content-between gap-3 p-3">
      <span class="text-secondary small">
        {{ runtime?.app.status === 'Starting' ? `The ${environmentName(environment)} API is starting…` : `Values are read and written through the ${environmentName(environment)} API, which isn't running.` }}
      </span>
      <TButton v-if="canEdit && runtime?.app.status !== 'Starting'" size="sm" icon="player-play" :loading="starting" label="Start it" @click="start" />
    </div>

    <template v-else>
      <p v-if="!values.length" class="p-3 small text-secondary mb-0">No values yet.</p>
      <TSortable v-model="ordered" item-key="id" handle :disabled="!writable" class="list-group list-group-flush" role="list">
        <template #item="{ item }">
          <div class="list-group-item d-flex align-items-center gap-2 py-2" role="listitem">
            <TIcon name="grip-vertical" :class="['text-secondary', { 'sortable-handle cursor-move': writable }]" aria-label="Drag to reorder" />
            <span class="small text-secondary" style="width: 1.5rem">{{ item.order }}</span>
            <TInput v-model="drafts[item.id]" size="sm" class="flex-fill" :type="isNumber ? 'number' : 'text'" :disabled="!writable"
              :aria-label="`Value ${item.order}`" @blur="change(item)" @keydown.enter="($event.target as HTMLInputElement).blur()" />
            <TButton v-if="writable" size="sm" color="error" variant="ghost" icon="trash" :aria-label="`Remove ${item.value}`" @click="remove(item)" />
          </div>
        </template>
      </TSortable>
      <form v-if="writable" class="d-flex gap-2 p-3 border-top" @submit.prevent="add">
        <TInput v-model="adding" size="sm" class="flex-fill" :type="isNumber ? 'number' : 'text'" placeholder="New value" aria-label="New value" />
        <TButton type="submit" size="sm" icon="plus" label="Add" :disabled="!adding.trim()" />
      </form>
    </template>
  </TCard>
</template>
