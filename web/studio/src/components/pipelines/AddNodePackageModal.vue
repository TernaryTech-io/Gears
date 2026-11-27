<script setup lang="ts">
// Add a node package (Project-Export-Plan step 6): by its id, from the install's package feeds
// (Administration › Package feeds): a version, or the newest stable; a feed, or the first that has
// it. It's checked as a pushed one is and kept in .gears/nodes with its feed, as one commit; the
// Worker's next build lists its node types.
import { computed, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, type PackageFeed } from '../../api'

const props = defineProps<{ projectId: string }>()
const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ added: [] }>()
const toast = useToast()

const form = ref({ id: '', version: '', feed: '' })
const feeds = ref<PackageFeed[]>([])
const error = ref('')
const busy = ref(false)

watch(open, async value => {
  if (!value) return
  form.value = { id: '', version: '', feed: '' }
  error.value = ''
  try {
    feeds.value = await api.packageFeeds()
  } catch (e) {
    error.value = errorText(e, 'The package feeds couldn\'t be read.')
  }
})
const feedItems = computed(() => [{ label: 'The first that has it', value: '' }, ...feeds.value.map(f => ({ label: f.name, value: f.name, description: f.source }))])

async function add() {
  busy.value = true
  error.value = ''
  try {
    const added = await api.addNodePackage(props.projectId, form.value.id.trim(), form.value.version.trim() || null, form.value.feed || null)
    toast.add({ title: `Added ${added.id} ${added.version} from ${added.feed}.`, description: 'Read the node types (or build the Worker) to use its nodes.', color: 'success', icon: 'check' })
    open.value = false
    emit('added')
  } catch (e) {
    error.value = errorText(e, 'It couldn\'t be added.')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <TModal v-model:open="open" title="Add a node package" size="sm"
    description="From the package feeds, by its id: kept in .gears/nodes with the feed it came from.">
    <TAlert v-if="error" color="error" :title="error" class="mb-3" />
    <TFormField label="Package id" required>
      <TInput v-model="form.id" placeholder="Acme.Gears.Nodes" aria-label="Package id" @keydown.enter="form.id.trim() && add()" />
    </TFormField>
    <TFormField label="Version" description="Empty for the newest stable one.">
      <TInput v-model="form.version" placeholder="1.2.0" aria-label="Version" />
    </TFormField>
    <TFormField label="Feed" description="Feeds are set in Administration › Package feeds.">
      <TSelect v-model="form.feed" :items="feedItems" aria-label="Feed" />
    </TFormField>
    <template #footer="{ close }">
      <TButton color="neutral" label="Cancel" @click="close" />
      <TButton icon="package" label="Add" :loading="busy" :disabled="!form.id.trim()" @click="add" />
    </template>
  </TModal>
</template>
