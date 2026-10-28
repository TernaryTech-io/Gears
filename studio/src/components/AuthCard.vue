<script setup lang="ts">
defineProps<{ title: string; subtitle?: string; wide?: boolean }>()
</script>

<template>
  <div class="grid min-h-svh place-items-center bg-(--gears-page) px-4 py-10">
    <div :class="['w-full', wide ? 'max-w-2xl' : 'max-w-md']">
      <div class="mb-6 flex items-center justify-center gap-2.5">
        <img src="/gears-logo.png" alt="" class="size-9">
        <span class="text-xl font-bold text-highlighted">Gears Studio</span>
      </div>
      <slot name="above" />
      <UCard>
        <h1 class="text-xl font-bold text-highlighted">{{ title }}</h1>
        <p v-if="subtitle" class="mt-1 text-sm text-muted">{{ subtitle }}</p>
        <div class="mt-6">
          <slot />
        </div>
      </UCard>
    </div>
  </div>
</template>
