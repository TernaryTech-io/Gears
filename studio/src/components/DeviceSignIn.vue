<script setup lang="ts">
// Shows a device sign-in's code and link, and polls until it finishes.
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { ApiError, pollDevice, type Device, type Poll } from '../api'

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
    emit('failed', e instanceof ApiError ? e.message : 'The sign-in failed.')
  }
})
onBeforeUnmount(() => { cancelled = true })
</script>

<template>
  <div class="stack device">
    <p v-if="devMode" class="alert info">Dev licensing stub: the sign-in approves itself.</p>
    <template v-else>
      <p>Open the link, sign in with your Ternary account, and enter this code:</p>
      <div class="code-display">{{ device.userCode }}</div>
      <a class="btn primary" :href="device.verificationUriComplete ?? device.verificationUri" target="_blank" rel="noopener">
        Open {{ host }}
      </a>
    </template>
    <p v-if="waiting" class="muted">Waiting for approval…</p>
  </div>
</template>
