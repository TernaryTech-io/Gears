<script setup lang="ts">
// The signed-in user's sessions (Authentication plan, AU2): where they're signed in, and signing
// out of one or all the others.
import { onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import type { TableColumn } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate, type Session } from '../api'
import { describeAgent } from '../format'
import { session as current } from '../session'

const router = useRouter()
const sessions = ref<Session[]>([])
const error = ref('')
const notice = ref('')

const columns: TableColumn<Session>[] = [
  { key: 'device', label: 'Browser' },
  { key: 'created', label: 'Signed in' },
  { key: 'lastSeen', label: 'Last active' },
  { key: 'ip', label: 'From' },
  { key: 'actions', label: '', align: 'end' }
]

async function load() {
  try {
    sessions.value = await api.sessions()
  } catch (e) {
    error.value = errorText(e, 'Sessions could not be loaded.')
  }
}
onMounted(load)

async function end(row: Session) {
  if (row.current && !confirm('Sign out of this browser?')) return
  error.value = ''
  try {
    await api.endSession(row.id)
    if (row.current) {
      current.user = null
      await router.push({ name: 'login' })
      return
    }
    await load()
  } catch (e) {
    error.value = errorText(e, 'The session could not be ended.')
  }
}

async function endOthers() {
  error.value = ''
  try {
    const { ended } = await api.endOtherSessions()
    notice.value = ended ? `Signed out of ${ended} other session${ended === 1 ? '' : 's'}.` : 'You weren’t signed in anywhere else.'
    await load()
  } catch (e) {
    error.value = errorText(e, 'The other sessions could not be ended.')
  }
}
</script>

<template>
  <TCard flush>
    <template #header>
      <div class="w-100">
        <div class="d-flex flex-wrap align-items-start justify-content-between gap-2">
          <div>
            <h3 class="card-title">Sessions</h3>
            <p class="card-subtitle mb-0">Where you're signed in to the Studio. Changing your password signs out the others.</p>
          </div>
          <TButton color="neutral" icon="logout" label="Sign out other sessions" :disabled="sessions.length < 2" @click="endOthers" />
        </div>
        <div v-if="error || notice" class="vstack gap-3 mt-3">
          <TAlert v-if="error" color="error" :title="error" class="mb-0" />
          <TAlert v-if="notice" color="success" :title="notice" dismissible class="mb-0" @close="notice = ''" />
        </div>
      </div>
    </template>

    <TTable card :rows="sessions" :columns="columns" empty="No sessions.">
      <template #device-cell="{ row }">
        <div class="d-flex align-items-center gap-2">
          <span class="fw-medium" :title="row.userAgent ?? undefined">{{ describeAgent(row.userAgent) }}</span>
          <TBadge v-if="row.provider" :label="`Through ${row.provider}`" />
          <TBadge v-if="row.current" color="success" label="This browser" />
        </div>
      </template>
      <template #created-cell="{ row }"><span class="text-nowrap">{{ formatDate(row.created) }}</span></template>
      <template #lastSeen-cell="{ row }"><span class="text-nowrap">{{ formatDate(row.lastSeen) }}</span></template>
      <template #ip-cell="{ row }"><span class="text-secondary">{{ row.ip ?? '—' }}</span></template>
      <template #actions-cell="{ row }">
        <TButton size="sm" color="neutral" variant="ghost" icon="logout" :label="row.current ? 'Sign out' : 'End'"
          :aria-label="`End the session from ${describeAgent(row.userAgent)}`" @click="end(row)" />
      </template>
    </TTable>
  </TCard>
</template>
