<script setup lang="ts">
// Shows a device sign-in's code and link, and polls until it finishes.
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { errorText, pollDevice, type Device, type Poll } from '../api'

const props = defineProps<{ device: Device; poll: () => Promise<Poll>; devMode?: boolean }>()
const emit = defineEmits<{ done: [result: Poll]; failed: [message: string] }>()

const waiting = ref(true)
const host = (() => { try { return new URL(props.device.verificationUri).host } catch { return props.device.verificationUri } })()
let cancelled = false

onMounted(async () => {
  try {
    const result = await pollDevice(props.device, props.poll, () => cancelled)
    if (cancelled) return
    waiting.value = false
    if (result.status === 'Approved') emit('done', result)
    else emit('failed', result.status === 'Denied' ? 'The sign-in was declined.' : 'The code expired. Start again.')
  } catch (e) {
    waiting.value = false
    emit('failed', errorText(e, 'The sign-in failed.'))
  }
})
onBeforeUnmount(() => { cancelled = true })
</script>

<template>
  <div class="flex flex-col gap-4">
    <UAlert v-if="devMode" color="info" variant="subtle" icon="i-lucide-flask-conical"
      title="Dev licensing stub" description="The sign-in approves itself." />
    <template v-else>
      <p class="text-sm">Open the link, sign in with your Ternary account, and enter this code:</p>
      <div class="rounded-lg bg-elevated py-4 text-center font-mono text-3xl font-semibold tracking-[0.15em] text-highlighted">
        {{ device.userCode }}
      </div>
      <UButton :to="device.verificationUriComplete ?? device.verificationUri" target="_blank" block trailing-icon="i-lucide-external-link">
        Open {{ host }}
      </UButton>
    </template>
    <p v-if="waiting" class="flex items-center gap-2 text-sm text-muted">
      <UIcon name="i-lucide-loader-circle" class="size-4 animate-spin" /> Waiting for approval…
    </p>
  </div>
</template>
