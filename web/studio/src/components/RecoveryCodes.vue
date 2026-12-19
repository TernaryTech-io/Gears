<script setup lang="ts">
// Recovery codes, shown this once (AU10): each signs in once in place of the authenticator's code.
import { useToast } from '@ternarytech-io/gears-ui'

const props = defineProps<{ codes: string[] }>()
const toast = useToast()

async function copy() {
  await navigator.clipboard.writeText(props.codes.join('\n'))
  toast.add({ title: 'Copied.', color: 'success', icon: 'copy' })
}

function download() {
  const url = URL.createObjectURL(new Blob([`Gears recovery codes\n\n${props.codes.join('\n')}\n`], { type: 'text/plain' }))
  const a = Object.assign(document.createElement('a'), { href: url, download: 'gears-recovery-codes.txt' })
  a.click()
  URL.revokeObjectURL(url)
}
</script>

<template>
  <div class="vstack gap-2">
    <TAlert color="warning" title="Save these recovery codes now: they aren't shown again." class="mb-0"
      description="Each one signs you in once without your authenticator. Keep them somewhere safe, away from your phone." />
    <ul class="list-unstyled row row-cols-2 g-1 font-monospace mb-0" data-testid="recovery-codes">
      <li v-for="c in codes" :key="c" class="col">{{ c }}</li>
    </ul>
    <div class="btn-list">
      <TButton size="sm" variant="outline" color="neutral" icon="copy" label="Copy" @click="copy" />
      <TButton size="sm" variant="outline" color="neutral" icon="download" label="Download" @click="download" />
    </div>
  </div>
</template>
