<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useToast } from '@nuxt/ui/composables'
import { api, errorText, formatDate } from '../api'
import StudioPage from '../components/StudioPage.vue'
import { loadLicense, session } from '../session'

const toast = useToast()
const error = ref('')
const busy = ref(false)
const fileText = ref('')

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
    toast.add({ title: success, color: 'success', icon: 'i-lucide-check' })
  } catch (e) {
    error.value = errorText(e, 'That didn’t work.')
  } finally {
    busy.value = false
  }
}

const refresh = () => run(() => api.refreshLicense(), 'Checked in; the license is up to date.')
const upload = () => run(async () => { await api.uploadLicense(fileText.value); fileText.value = '' }, 'License file applied.')

async function readFile(files: File | File[] | null | undefined) {
  const file = Array.isArray(files) ? files[0] : files
  if (file) fileText.value = (await file.text()).trim()
}
</script>

<template>
  <StudioPage title="License">
    <template #header>
      <div class="flex w-full flex-wrap items-end justify-between gap-4">
        <div class="min-w-0">
          <h1 class="text-2xl font-bold text-highlighted">License</h1>
          <p class="mt-1 text-muted">{{ license?.instanceName }} · instance <span class="font-mono text-sm">{{ license?.instanceId }}</span></p>
        </div>
        <UBadge :color="state.color" variant="subtle" size="lg">{{ state.label }}</UBadge>
      </div>
    </template>

    <UAlert v-if="error" color="error" variant="subtle" icon="i-lucide-circle-alert" :title="error" />
    <UAlert v-if="license?.readOnly" color="error" variant="subtle" icon="i-lucide-lock"
      title="The license has expired, so this instance is read-only." description="Refresh it or upload a new license file." />
    <UAlert v-else-if="license?.growthBlocked && license.state !== 'Missing'" color="warning" variant="subtle" icon="i-lucide-triangle-alert"
      title="The license has expired." description="Existing work keeps running; new projects and seats wait for a renewed license." />
    <UAlert v-if="license?.mode === 'Dev'" color="info" variant="subtle" icon="i-lucide-flask-conical"
      title="Dev licensing stub" description="Licenses are signed locally and only valid in development." />

    <div v-if="license" class="grid gap-6 lg:grid-cols-[2fr_3fr]">
      <UCard>
        <template #header>
          <h2 class="font-semibold text-highlighted">{{ license.edition ?? 'No' }} edition</h2>
          <p class="text-sm text-muted">{{ license.offline ? 'Offline license file' : 'Activated with a Ternary account' }}</p>
        </template>
        <dl class="grid grid-cols-[8rem_1fr] gap-x-4 gap-y-2 text-sm">
          <dt class="text-muted">Organization</dt><dd>{{ license.organization ?? '—' }}</dd>
          <dt class="text-muted">Valid until</dt><dd>{{ formatDate(license.expires) }}</dd>
          <dt class="text-muted">Last check-in</dt><dd>{{ formatDate(license.lastCheckIn) }}</dd>
          <template v-if="license.error"><dt class="text-muted">Last error</dt><dd class="text-error">{{ license.error }}</dd></template>
        </dl>
      </UCard>

      <UCard>
        <template #header>
          <h2 class="font-semibold text-highlighted">Usage</h2>
          <p class="text-sm text-muted">What this instance uses of the license.</p>
        </template>
        <div class="flex flex-col gap-5">
          <div v-for="meter in meters" :key="meter.label">
            <div class="mb-1.5 flex items-center justify-between text-sm">
              <span class="font-medium text-highlighted">{{ meter.label }}</span>
              <span class="text-muted">{{ meter.max === -1 ? `${meter.used} · unlimited` : `${meter.percent}%` }}</span>
            </div>
            <UProgress :model-value="meter.max === -1 ? null : meter.percent" :color="meter.full ? 'warning' : 'primary'" size="sm"
              :aria-label="meter.label" />
            <div class="mt-1 flex justify-between text-xs text-muted">
              <span>{{ meter.detail ?? meter.used }}</span>
              <span v-if="meter.max !== -1">Limit: {{ meter.max }}</span>
            </div>
          </div>
        </div>
      </UCard>

      <UCard v-if="session.user?.isAdmin" class="lg:col-span-2">
        <template #header>
          <h2 class="font-semibold text-highlighted">Renew</h2>
        </template>
        <div class="grid gap-6 md:grid-cols-2">
          <div v-if="!license.offline" class="flex flex-col items-start gap-3">
            <p class="text-sm text-muted">Gears checks in daily. Check in now to pick up a plan change from the portal.</p>
            <UButton icon="i-lucide-refresh-cw" :loading="busy" @click="refresh">Check in now</UButton>
          </div>
          <form class="flex flex-col gap-3" @submit.prevent="upload">
            <p class="text-sm text-muted">Or apply an offline license file for this instance.</p>
            <UFileUpload accept=".ternary-license,.txt" label="Drop the license file here" layout="list" class="w-full"
              @update:model-value="readFile" />
            <UTextarea v-model="fileText" placeholder="…or paste the license here" :rows="3" aria-label="License text" class="w-full"
              :ui="{ base: 'font-mono text-xs' }" />
            <div><UButton type="submit" color="neutral" variant="outline" :disabled="busy || !fileText">Apply license file</UButton></div>
          </form>
        </div>
      </UCard>
    </div>
  </StudioPage>
</template>
