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
  <div class="vstack gap-3">
    <TAlert v-if="devMode" color="info" icon="flask" title="Dev licensing stub" description="The sign-in approves itself." class="mb-0" />
    <template v-else>
      <p class="mb-0">Open the link, sign in with your Ternary account, and enter this code:</p>
      <div class="py-3 text-center font-monospace fs-1 fw-semibold bg-surface-secondary rounded" style="letter-spacing: 0.15em">
        {{ device.userCode }}
      </div>
      <TButton :href="device.verificationUriComplete ?? device.verificationUri" target="_blank" block trailing-icon="external-link"
        :label="`Open ${host}`" />
    </template>
    <TSpinner v-if="waiting" size="sm" show-label label="Waiting for approval…" />
  </div>
</template>
