<script setup lang="ts">
// Stroke icons, 20px, drawn in currentColor.
defineProps<{ name: string }>()

const paths: Record<string, string> = {
  projects: 'M3 7l7-4 7 4-7 4-7-4zm0 5l7 4 7-4M3 15.5l7 4 7-4',
  users: 'M7 9a3 3 0 1 0 0-6 3 3 0 0 0 0 6zm-5 8c0-3 2.2-5 5-5s5 2 5 5M13 4a3 3 0 0 1 0 5.6M15 12c1.8.6 3 2.4 3 5',
  license: 'M4 3h9l3 3v11H4zM13 3v3h3M7 10h6M7 13h4',
  key: 'M12.5 3a4.5 4.5 0 1 0 1.6 8.7L16 13.6V16h2.4v-2H16v-1.6l-.5-.5A4.5 4.5 0 0 0 12.5 3zm1 3.5a1 1 0 1 1 0 .01',
  warning: 'M10 3l8 14H2L10 3zm0 5v4m0 2.5v.01',
  sun: 'M10 13.5a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7zM10 1.5v2m0 13v2M1.5 10h2m13 0h2M4 4l1.4 1.4m9.2 9.2L16 16M4 16l1.4-1.4m9.2-9.2L16 4',
  moon: 'M16 12.5A7 7 0 0 1 7.5 4a7 7 0 1 0 8.5 8.5z',
  monitor: 'M2.5 4h15v10h-15zM7 17.5h6M10 14v3.5',
  logout: 'M8 4H4v12h4M13 6l4 4-4 4m4-4H8',
  collapse: 'M12 5l-5 5 5 5M16 4v12',
  expand: 'M8 5l5 5-5 5M4 4v12',
  plus: 'M10 4v12M4 10h12',
  back: 'M12 5l-5 5 5 5',
  user: 'M10 10a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7zm-6 7c0-3.3 2.7-5 6-5s6 1.7 6 5',
  chevron: 'M8 5l5 5-5 5',
  relation: 'M4 10h9m-3-4l4 4-4 4M16 5v10'
}
</script>

<template>
  <svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="1.6"
    stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
    <path :d="paths[name] ?? ''" />
  </svg>
</template>
