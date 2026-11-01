<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useToast } from '@ternarytech-io/gears-ui'
import { api, errorText, formatDate } from '../api'
import StudioPage from '../components/StudioPage.vue'
import { loadLicense, session } from '../session'

const toast = useToast()
const error = ref('')
const busy = ref(false)
const fileText = ref('')
const licenseFile = ref<File | null>(null)

const license = computed(() => session.license)
const state = computed(() => {
  switch (license.value?.state) {
    case 'Valid': return { label: 'Active', color: 'success' as const }
    case 'Warning': return { label: 'Check-ins failing', color: 'warning' as const }
    case 'Expired': return { label: 'Expired', color: 'error' as const }
    case 'Invalid': return { label: "Doesn't verify", color: 'error' as const }
    default: return { label: 'None', color: 'neutral' as const }
  }
})
const meters = computed(() => {
  const l = license.value
  if (!l?.limits) return []
  return [
    { label: 'Projects', used: l.usage.projects, max: l.limits.maxProjects },
    { label: 'Seats', used: l.usage.seats, max: l.limits.maxSeats, detail: `${l.usage.builderSeats} builder · ${l.usage.editorSeats} editor` },
    { label: 'Viewers', used: l.usage.viewers, max: l.limits.maxViewers }
  ].map(m => ({ ...m, full: m.max !== -1 && m.used >= m.max, percent: m.max === -1 ? 0 : Math.round(Math.min(100, (m.used / Math.max(m.max, 1)) * 100)) }))
})

onMounted(loadLicense)

async function run(action: () => Promise<unknown>, success: string) {
  error.value = ''
  busy.value = true
  try {
    await action()
    await loadLicense()
    toast.add({ title: success, color: 'success', icon: 'check' })
  } catch (e) {
    error.value = errorText(e, 'That didn’t work.')
  } finally {
    busy.value = false
  }
}

const refresh = () => run(() => api.refreshLicense(), 'Checked in; the license is up to date.')
const upload = () => run(async () => {
  await api.uploadLicense(fileText.value)
  fileText.value = ''
  licenseFile.value = null
}, 'License file applied.')

// A chosen license file fills in the text box.
watch(licenseFile, async file => {
  if (file) fileText.value = (await file.text()).trim()
})
</script>

<template>
  <StudioPage title="License">
    <template #header>
      <div class="d-flex flex-wrap align-items-end justify-content-between gap-3">
        <div class="min-w-0">
          <h2 class="page-title">License</h2>
          <div class="text-secondary mt-1">{{ license?.instanceName }} · instance <span class="font-monospace small">{{ license?.instanceId }}</span></div>
        </div>
        <TBadge :color="state.color" :label="state.label" class="fs-5" />
      </div>
    </template>

    <TAlert v-if="error" color="error" :title="error" class="mb-0" />
    <TAlert v-if="license?.readOnly" color="error" icon="lock" class="mb-0"
      title="The license has expired, so this instance is read-only." description="Refresh it or upload a new license file." />
    <TAlert v-else-if="license?.growthBlocked && license.state !== 'Missing'" color="warning" class="mb-0"
      title="The license has expired." description="Existing work keeps running; new projects and seats wait for a renewed license." />
    <TAlert v-if="license?.mode === 'Dev'" color="info" icon="flask" class="mb-0"
      title="Dev licensing stub" description="Licenses are signed locally and only valid in development." />

    <div v-if="license" class="row row-cards">
      <div class="col-lg-5">
        <TCard :title="`${license.edition ?? 'No'} edition`" :subtitle="license.offline ? 'Offline license file' : 'Activated with a Ternary account'" class="h-100">
          <div class="datagrid">
            <div class="datagrid-item"><div class="datagrid-title">Organization</div><div class="datagrid-content">{{ license.organization ?? '—' }}</div></div>
            <div class="datagrid-item"><div class="datagrid-title">Valid until</div><div class="datagrid-content">{{ formatDate(license.expires) }}</div></div>
            <div class="datagrid-item"><div class="datagrid-title">Last check-in</div><div class="datagrid-content">{{ formatDate(license.lastCheckIn) }}</div></div>
            <div v-if="license.error" class="datagrid-item"><div class="datagrid-title">Last error</div><div class="datagrid-content text-danger">{{ license.error }}</div></div>
          </div>
        </TCard>
      </div>

      <div class="col-lg-7">
        <TCard title="Usage" subtitle="What this instance uses of the license." class="h-100">
          <div class="vstack gap-4">
            <div v-for="meter in meters" :key="meter.label">
              <div class="d-flex align-items-center justify-content-between mb-1">
                <span class="fw-medium">{{ meter.label }}</span>
                <span class="small text-secondary">{{ meter.max === -1 ? `${meter.used} · unlimited` : `${meter.percent}%` }}</span>
              </div>
              <TProgress :value="meter.max === -1 ? 0 : meter.percent" :color="meter.full ? 'warning' : 'primary'" size="sm" :label="meter.label" />
              <div class="d-flex justify-content-between small text-secondary mt-1">
                <span>{{ meter.detail ?? meter.used }}</span>
                <span v-if="meter.max !== -1">Limit: {{ meter.max }}</span>
              </div>
            </div>
          </div>
        </TCard>
      </div>

      <div v-if="session.user?.isAdmin" class="col-12">
        <TCard title="Renew">
          <div class="row g-4">
            <div v-if="!license.offline" class="col-md-6 vstack gap-3 align-items-start">
              <p class="text-secondary mb-0">Gears checks in daily. Check in now to pick up a plan change from the portal.</p>
              <TButton icon="refresh" :loading="busy" label="Check in now" @click="refresh" />
            </div>
            <form class="col-md-6 vstack gap-2" @submit.prevent="upload">
              <p class="text-secondary mb-1">Or apply an offline license file for this instance.</p>
              <TFileUpload v-model="licenseFile" accept=".ternary-license,.txt" label="Drop the license file here" />
              <TTextarea v-model="fileText" placeholder="…or paste the license here" :rows="3" aria-label="License text" class="font-monospace small" />
              <div><TButton type="submit" color="neutral" :disabled="busy || !fileText" label="Apply license file" /></div>
            </form>
          </div>
        </TCard>
      </div>
    </div>
  </StudioPage>
</template>
