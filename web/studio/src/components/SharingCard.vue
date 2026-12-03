<script setup lang="ts">
// Project › Settings › File sharing (File-Viewer-Plan step 4): whether files can be shared by
// public links (Builders switch it; saved in .gears/sharing.json, the same in every environment),
// and the project's share links: everyone's for Builders and Owners, your own otherwise, each with
// Revoke while it still opens.
import { computed, onMounted, ref } from 'vue'
import { useToast, type TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type FileShare } from '../api'
import { environmentName } from '../session'

const props = defineProps<{ projectId: string; isBuilder: boolean }>()
const toast = useToast()

const publicLinks = ref<boolean | null>(null)
const shares = ref<FileShare[]>([])
const loading = ref(true)
const error = ref('')
const busy = ref<string | null>(null)

async function load() {
  loading.value = true
  try {
    const [sharing, list] = await Promise.all([api.sharing(props.projectId), api.projectShares(props.projectId)])
    publicLinks.value = sharing.publicLinks
    shares.value = list
    error.value = ''
  } catch (e) {
    error.value = errorText(e, 'The share links couldn\'t be read.')
  } finally {
    loading.value = false
  }
}
onMounted(load)

async function setPublic(on: boolean) {
  busy.value = 'switch'
  try {
    publicLinks.value = (await api.setSharing(props.projectId, on)).publicLinks
    shares.value = await api.projectShares(props.projectId)
    toast.add({ title: on ? 'Public links are on.' : 'Public links are off: they stop until they\'re switched on again.', color: 'success', icon: 'check' })
  } catch (e) {
    toast.add({ title: errorText(e, 'Public links couldn\'t be switched.'), color: 'error', icon: 'alert-triangle' })
  } finally {
    busy.value = null
  }
}

async function revoke(share: FileShare) {
  busy.value = share.id
  try {
    const revoked = await api.revokeShare(props.projectId, share.id)
    shares.value = shares.value.map(s => (s.id === revoked.id ? revoked : s))
    toast.add({ title: `The link to ${share.fileName} is revoked.`, color: 'success', icon: 'check' })
  } catch (e) {
    toast.add({ title: errorText(e, 'The link couldn\'t be revoked.'), color: 'error', icon: 'alert-triangle' })
  } finally {
    busy.value = null
  }
}

const columns: TableColumn[] = [
  { key: 'fileName', label: 'File' },
  { key: 'public', label: 'Who can open it' },
  { key: 'createdBy', label: 'Shared' },
  { key: 'expires', label: 'Expires' },
  { key: 'opens', label: 'Opened' },
  { key: 'state', label: 'State' },
  { key: 'actions', label: '' }
]
const states: Record<FileShare['state'], { label: string; color: 'success' | 'neutral' | 'warning' | 'error' }> = {
  Active: { label: 'Active', color: 'success' },
  Expired: { label: 'Expired', color: 'neutral' },
  Revoked: { label: 'Revoked', color: 'neutral' },
  Off: { label: 'Off: public links are off', color: 'warning' }
}
const revocable = (s: FileShare) => (s.state === 'Active' || s.state === 'Off') && (s.mine || props.isBuilder)
const empty = computed(() => (props.isBuilder ? 'No files are shared yet.' : 'You haven\'t shared any files.'))
</script>

<template>
  <TCard title="File sharing" class="mb-0" data-testid="sharing"
    :subtitle="isBuilder ? 'Links to files, made from the file viewer\'s Share. You see everyone\'s.' : 'Links to files you\'ve shared, from the file viewer\'s Share.'">
    <TAlert v-if="error" color="error" :title="error" class="mb-3" />
    <TSwitch :model-value="publicLinks ?? true" :disabled="!isBuilder || publicLinks === null || busy === 'switch'" label="Public links"
      description="Anyone with a public link opens the file without signing in. Off, every public link stops at once, and opens again when it's switched back on; signed-in links work either way. Saved with the project's files."
      class="mb-0" @update:model-value="v => setPublic(!!v)" />
    <TSeparator class="my-3" />
    <div class="table-responsive">
      <TTable :rows="shares" :columns="columns" row-key="id" :loading="loading" :empty="empty" class="mb-0">
        <template #fileName-cell="{ row }">
          <div class="fw-medium text-break">{{ row.fileName }}</div>
          <div class="small text-secondary">{{ environmentName(row.environment) }}</div>
        </template>
        <template #public-cell="{ row }">
          <span class="text-nowrap"><TIcon :name="row.public ? 'world' : 'lock'" class="me-1 text-secondary" />{{ row.public ? 'Anyone with the link' : 'People signed in' }}</span>
        </template>
        <template #createdBy-cell="{ row }">
          <div class="small text-nowrap">{{ formatDate(row.created) }}</div>
          <div class="small text-secondary">{{ row.mine ? 'You' : row.createdBy }}</div>
        </template>
        <template #expires-cell="{ row }"><span class="small text-nowrap">{{ row.expires ? formatDate(row.expires) : 'Never' }}</span></template>
        <template #opens-cell="{ row }">
          <div class="small text-nowrap">{{ row.opens === 1 ? 'Once' : `${row.opens.toLocaleString()} times` }}</div>
          <div v-if="row.lastOpened" class="small text-secondary text-nowrap">Last {{ formatDate(row.lastOpened) }}</div>
        </template>
        <template #state-cell="{ row }">
          <TBadge :color="states[row.state as FileShare['state']].color" :label="states[row.state as FileShare['state']].label" />
          <div v-if="row.revokedBy" class="small text-secondary">by {{ row.revokedBy }}</div>
        </template>
        <template #actions-cell="{ row }">
          <div class="d-flex justify-content-end">
            <TButton v-if="revocable(row)" size="sm" variant="ghost" color="error" icon="link-off" label="Revoke" :loading="busy === row.id"
              :aria-label="`Revoke the link to ${row.fileName}`" @click="revoke(row)" />
          </div>
        </template>
      </TTable>
    </div>
  </TCard>
</template>
