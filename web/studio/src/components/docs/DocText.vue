<script setup lang="ts">
// A description from the API documentation, with `code` in backticks shown as code.
import { computed } from 'vue'
import { textParts } from '../../openApi'

const props = defineProps<{ text?: string }>()
const parts = computed(() => textParts(props.text))
</script>

<template>
  <span><template v-for="(part, i) in parts" :key="i"><code v-if="part.code">{{ part.text }}</code><template v-else>{{ part.text }}</template></template></span>
</template>
