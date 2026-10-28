<script setup lang="ts">
// A figure on an overview page: label, value, a line under it, and an icon in a tinted square.
defineProps<{ label: string; value: string | number; detail?: string; icon: string; color?: 'primary' | 'success' | 'warning' | 'info' | 'error' }>()
</script>

<template>
  <UCard>
    <div class="flex items-start justify-between gap-3">
      <div class="min-w-0">
        <p class="text-sm text-muted">{{ label }}</p>
        <p class="mt-2 text-2xl font-bold text-highlighted">{{ value }}</p>
        <p v-if="detail" class="mt-1 text-xs text-muted">{{ detail }}</p>
      </div>
      <div :class="['grid size-10 shrink-0 place-items-center rounded-lg', {
        primary: 'bg-primary/10 text-primary', success: 'bg-success/10 text-success', warning: 'bg-warning/10 text-warning',
        info: 'bg-info/10 text-info', error: 'bg-error/10 text-error'
      }[color ?? 'primary']]">
        <UIcon :name="icon" class="size-5" />
      </div>
    </div>
  </UCard>
</template>
