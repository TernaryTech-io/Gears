<script setup lang="ts">
// An Iframe, in the builder (`preview`: its page shows, but can't be used) and the app: its address
// (https, or a path on the app; anything else shows nothing), sandboxed (scripts always; forms,
// popups, downloads and same origin as its switches say), what it may use (full screen, camera,
// microphone, clipboard), and no referrer unless chosen. In the builder, an address that hasn't
// loaded after a while says so: many sites refuse to be framed.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import type { PropReader } from './look'

const props = defineProps<{ prop: PropReader; url: string; preview?: boolean }>()
const emit = defineEmits<{ load: [] }>()

const safe = computed(() => (/^https:\/\//i.test(props.url) || (props.url.startsWith('/') && !props.url.startsWith('//')) ? props.url : null))
const on = (key: string) => props.prop(key) === true
const sandbox = computed(() => ['allow-scripts', on('allowForms') && 'allow-forms', on('allowPopups') && 'allow-popups allow-popups-to-escape-sandbox',
  on('allowDownloads') && 'allow-downloads', on('allowSameOrigin') && 'allow-same-origin'].filter(Boolean).join(' '))
const allow = computed(() => [on('fullscreen') && 'fullscreen', on('camera') && 'camera', on('microphone') && 'microphone', on('clipboard') && 'clipboard-write']
  .filter(Boolean).join('; '))
const referrer = computed(() => String(props.prop('referrer') ?? 'no-referrer') as ReferrerPolicy)
const title = computed(() => String(props.prop('title') ?? '') || 'Embedded page')

// The builder notes an address that hasn't loaded in 10 seconds.
const loaded = ref(false)
const slow = ref(false)
let timer: ReturnType<typeof setTimeout> | undefined
watch(safe, () => {
  loaded.value = false
  slow.value = false
  clearTimeout(timer)
  if (props.preview && safe.value) timer = setTimeout(() => { slow.value = !loaded.value }, 10_000)
}, { immediate: true })
onBeforeUnmount(() => clearTimeout(timer))
function load() {
  loaded.value = true
  slow.value = false
  emit('load')
}
</script>

<template>
  <div :class="['page-iframe', { bordered: prop('border') !== false }]">
    <iframe v-if="safe" :key="sandbox + allow" :src="safe" :title="title" :sandbox="sandbox" :allow="allow || undefined" :referrerpolicy="referrer"
      loading="lazy" :tabindex="preview ? -1 : undefined" @load="load" />
    <div v-else class="page-iframe-empty">
      <TIcon name="world-off" />
      <span>{{ url ? `${url} isn't an https address or a path on the app.` : 'No address.' }}</span>
    </div>
    <div v-if="preview && slow" class="page-iframe-note">It hasn't loaded yet. Many sites refuse to be framed; then it shows nothing, or the browser's error.</div>
  </div>
</template>

<style scoped>
.page-iframe { position: relative; height: 100%; min-height: 0; overflow: hidden; border-radius: var(--tblr-border-radius); }
.page-iframe.bordered { border: 1px solid var(--tblr-border-color); }
.page-iframe iframe { display: block; width: 100%; height: 100%; border: 0; background: var(--tblr-bg-surface); }
.page-iframe-empty { display: flex; height: 100%; align-items: center; justify-content: center; gap: var(--t-space-2); padding: var(--t-space-4); color: var(--tblr-secondary); text-align: center; }
.page-iframe-note {
  position: absolute; left: var(--t-space-2); right: var(--t-space-2); bottom: var(--t-space-2); padding: var(--t-space-1) var(--t-space-2); font-size: 0.75rem;
  background: var(--tblr-bg-surface); border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); color: var(--tblr-secondary);
}
</style>
