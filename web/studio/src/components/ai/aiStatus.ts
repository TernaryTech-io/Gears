// Whether the signed-in person can use AI (AI-Studio-Plan step 3): asked once a page load, and again
// when Administration › AI saves. The builders show their chat only when it's available.
import { ref } from 'vue'
import { api, type AiStatus } from '../../api'

const status = ref<AiStatus | null>(null)
let asked: Promise<void> | null = null

/** The status, read once (a failure reads as unavailable). */
export function useAiStatus() {
  asked ??= api.aiStatus().then(s => { status.value = s }).catch(() => { status.value = { available: false, reason: null, model: null } })
  return status
}

/** Reads it again (after the settings change). */
export function refreshAiStatus() {
  asked = null
  return useAiStatus()
}
