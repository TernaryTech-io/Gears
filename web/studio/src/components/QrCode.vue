<script setup lang="ts">
// A QR code drawn as one SVG path (no HTML from a string): for an authenticator's otpauth:// address (AU10).
import { computed } from 'vue'
import { encode } from 'uqr'

const props = withDefaults(defineProps<{ value: string; size?: number; label?: string }>(), { size: 192, label: 'QR code' })

const BORDER = 2
const code = computed(() => encode(props.value, { ecc: 'M', border: BORDER }))
const path = computed(() => code.value.data
  .flatMap((row, y) => row.map((dark, x) => dark ? `M${x} ${y}h1v1h-1z` : ''))
  .join(''))
</script>

<template>
  <svg :width="size" :height="size" :viewBox="`0 0 ${code.size} ${code.size}`" role="img" :aria-label="label" shape-rendering="crispEdges"
    class="d-block rounded border">
    <rect :width="code.size" :height="code.size" fill="#fff" />
    <path :d="path" fill="#000" />
  </svg>
</template>
