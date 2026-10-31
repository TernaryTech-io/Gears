<script setup lang="ts">
// The sign-in, setup and password pages' frame: the Gears Studio brand above one centered card.
defineProps<{ title: string; subtitle?: string; wide?: boolean }>()
</script>

<template>
  <TAuthLayout brand="Gears Studio" logo="/gears-logo.png" :title="title" :subtitle="subtitle" :wide="wide">
    <template v-if="$slots.above" #above>
      <slot name="above" />
    </template>
    <slot />
  </TAuthLayout>
</template>
