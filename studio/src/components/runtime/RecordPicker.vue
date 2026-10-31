<script setup lang="ts">
// Picks a related record for a has-one field: searches the target model by its display property
// (through the app's query route) and holds the chosen record's key.
import { onMounted, ref, watch } from 'vue'
import { appData, type FilterGroup, type RuntimeModel } from '../../api'
import { humanize, recordLabel, type RuntimeContext } from '../../runtime'

const props = defineProps<{ context: RuntimeContext; target: RuntimeModel; disabled?: boolean; required?: boolean }>()
const value = defineModel<string | null>({ required: true })

const items = ref<{ label: string; value: string | null }[]>([])
const search = ref('')
const loading = ref(false)
let timer: ReturnType<typeof setTimeout> | undefined

async function load() {
  loading.value = true
  try {
    const term = search.value.trim()
    const filter: FilterGroup | null = term && props.target.display !== 'Id'
      ? { kind: 'group', logic: 'And', children: [{ kind: 'condition', field: props.target.display, operator: 'Contains', value: term }] }
      : null
    const sort = props.target.display === 'Id' ? [] : [{ field: props.target.display, descending: false }]
    const { items: found } = await appData.query(props.context.projectId, props.context.runtime.environment, props.target.route, { filter, sort, skip: 0, take: 20 })
    const options = found.map(r => ({ label: recordLabel(props.target, r), value: r.id as string | null }))
    // Keep the current choice listed even when the search doesn't find it.
    if (value.value && !options.some(o => o.value === value.value)) {
      const [current] = await appData.fetchMany(props.context.projectId, props.context.runtime.environment, props.target.route, [value.value])
      options.unshift({ label: current ? recordLabel(props.target, current) : value.value, value: value.value })
    }
    items.value = props.required ? options : [{ label: 'None', value: null }, ...options]
  } catch {
    items.value = []
  } finally {
    loading.value = false
  }
}

watch(search, () => { clearTimeout(timer); timer = setTimeout(load, 250) })
onMounted(load)
</script>

<template>
  <TSelectMenu :model-value="value" v-model:search="search" :items="items" :filter="false" :loading="loading" :disabled="disabled"
    :placeholder="`Choose ${humanize(target.name).toLowerCase()}…`" @update:model-value="v => value = (v as string | null) ?? null" />
</template>
