<script setup lang="ts">
// A section the back end can't serve yet: what it will do, so the menu can already show it.
import type { ProjectSection } from '../projectSections'

defineProps<{ section: ProjectSection }>()
</script>

<template>
  <TCard class="mb-0">
    <div class="d-flex align-items-start gap-3">
      <span class="avatar avatar-md bg-primary-lt flex-shrink-0"><TIcon :name="section.icon" class="fs-2" /></span>
      <div class="vstack gap-2 min-w-0">
        <div class="d-flex align-items-center gap-2">
          <TBadge color="neutral" label="Coming soon" />
          <span class="text-secondary">This section isn’t available yet. What it’s planned to do:</span>
        </div>
        <ul class="list-unstyled vstack gap-1 mb-0">
          <li v-for="item in section.planned" :key="item" class="d-flex align-items-start gap-2">
            <TIcon name="circle-dashed-check" class="text-secondary mt-1 flex-shrink-0" />
            <span>{{ item }}</span>
          </li>
        </ul>
      </div>
    </div>
  </TCard>
</template>
