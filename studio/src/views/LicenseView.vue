<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { api, ApiError, formatDate } from '../api'
import { loadLicense, session } from '../session'

const error = ref('')
const notice = ref('')
const busy = ref(false)
const fileText = ref('')

const license = computed(() => session.license)
const stateBadge = computed(() => {
  switch (license.value?.state) {
    case 'Valid': return { label: 'Active', kind: 'success' }
    case 'Warning': return { label: 'Check-ins failing', kind: 'warning' }
    case 'Expired': return { label: 'Expired', kind: 'danger' }
    case 'Invalid': return { label: "Doesn't verify", kind: 'danger' }
    default: return { label: 'None', kind: '' }
  }
})
const meters = computed(() => {
  const l = license.value
  if (!l?.limits) return []
  return [
    { label: 'Projects', used: l.usage.projects, max: l.limits.maxProjects },
    { label: 'Seats', used: l.usage.seats, max: l.limits.maxSeats, detail: `${l.usage.builderSeats} builder · ${l.usage.editorSeats} editor` },
    { label: 'Viewers', used: l.usage.viewers, max: l.limits.maxViewers }
  ]
})

onMounted(loadLicense)

async function run(action: () => Promise<unknown>, success: string) {
  error.value = ''
  notice.value = ''
  busy.value = true
  try {
    await action()
    await loadLicense()
    notice.value = success
  } catch (e) {
    error.value = e instanceof ApiError ? e.message : 'That didn’t work.'
  } finally {
    busy.value = false
  }
}

const refresh = () => run(() => api.refreshLicense(), 'Checked in; the license is up to date.')
const upload = () => run(async () => { await api.uploadLicense(fileText.value); fileText.value = '' }, 'License file applied.')

async function readFile(event: Event) {
  const file = (event.target as HTMLInputElement).files?.[0]
  if (file) fileText.value = (await file.text()).trim()
}
</script>

<template>
  <div class="page-header">
    <div>
      <h1>License</h1>
      <p class="muted">{{ license?.instanceName }} · instance <span class="mono">{{ license?.instanceId }}</span></p>
    </div>
    <span class="badge" :class="stateBadge.kind">{{ stateBadge.label }}</span>
  </div>
  <div v-if="error" class="alert error" role="alert">{{ error }}</div>
  <div v-if="notice" class="alert success" role="status">{{ notice }}</div>
  <div v-if="license?.readOnly" class="alert error">The license has expired, so this instance is read-only. Refresh it or upload a new license file.</div>
  <div v-else-if="license?.growthBlocked && license.state !== 'Missing'" class="alert warning">
    The license has expired. Existing work keeps running; new projects and seats wait for a renewed license.
  </div>
  <div v-if="license?.mode === 'Dev'" class="alert info">Dev licensing stub: licenses are signed locally and only valid in development.</div>

  <div v-if="license" class="stack">
    <section class="card">
      <h2>{{ license.edition ?? 'No' }} edition</h2>
      <dl class="details">
        <dt>Organization</dt><dd>{{ license.organization ?? '—' }}</dd>
        <dt>Type</dt><dd>{{ license.offline ? 'Offline license file' : 'Activated' }}</dd>
        <dt>Valid until</dt><dd>{{ formatDate(license.expires) }}</dd>
        <dt>Last check-in</dt><dd>{{ formatDate(license.lastCheckIn) }}</dd>
        <template v-if="license.error"><dt>Last error</dt><dd class="danger">{{ license.error }}</dd></template>
      </dl>
    </section>

    <section class="card">
      <h2>Usage</h2>
      <div class="meters">
        <div v-for="meter in meters" :key="meter.label">
          <div class="row between">
            <strong>{{ meter.label }}</strong>
            <span class="muted">{{ meter.used }} / {{ meter.max === -1 ? 'unlimited' : meter.max }}</span>
          </div>
          <div class="meter" :class="{ full: meter.max !== -1 && meter.used >= meter.max }" role="meter"
            :aria-label="meter.label" :aria-valuenow="meter.used" aria-valuemin="0" :aria-valuemax="meter.max === -1 ? undefined : meter.max">
            <div :style="{ width: meter.max === -1 ? '4%' : `${Math.min(100, (meter.used / Math.max(meter.max, 1)) * 100)}%` }" />
          </div>
          <div v-if="meter.detail" class="hint">{{ meter.detail }}</div>
        </div>
      </div>
    </section>

    <section v-if="session.user?.isAdmin" class="card stack">
      <h2>Renew</h2>
      <div v-if="!license.offline">
        <p class="muted">Gears checks in daily. Check in now to pick up a plan change from the portal.</p>
        <button class="btn primary" type="button" :disabled="busy" @click="refresh">Check in now</button>
      </div>
      <form class="stack" @submit.prevent="upload">
        <p class="muted">Or apply an offline license file for this instance.</p>
        <input type="file" accept=".ternary-license,.txt" aria-label="License file" @change="readFile" />
        <textarea v-model="fileText" placeholder="…or paste the license here" aria-label="License text" />
        <div><button class="btn" type="submit" :disabled="busy || !fileText">Apply license file</button></div>
      </form>
    </section>
  </div>
</template>

<style scoped>
.details { display: grid; grid-template-columns: 160px 1fr; gap: 6px 16px; margin: 0; }
.details dt { color: var(--text-muted); }
.details dd { margin: 0; }
.danger { color: var(--danger); }
.meters { display: grid; gap: 18px; grid-template-columns: repeat(auto-fit, minmax(200px, 1fr)); }
.between { justify-content: space-between; margin-bottom: 6px; }
</style>
