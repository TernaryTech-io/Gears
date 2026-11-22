<script setup lang="ts">
// An image grid, on the builder's canvas and in the app: its own list of pictures, or a model's
// rows (each row's image field read as a URL, a File Storage name or a page file's name; its
// caption and alt fields), a page at a time with the data's filter and order. Columns (fewer on a
// phone), the pictures' shape, gap, corners and captions. Clicking one shows the grid's pictures
// larger (TLightbox, with next and previous), or fires imageClick. One that's missing shows a
// placeholder.
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import TLightbox from '@ternarytech-io/gears-ui/components/TLightbox.vue'
import type { EnvironmentSlug, GalleryFields, JsonValue, MediaSource, PageComponent, PageDataResult } from '../../../api'
import { errorText } from '../../../api'
import { bindingKey, bindingOf, filterKey, filterOf, isBound, loadPage, sortOf, useDataScope } from '../pageData'
import { sourceOf, urlOf } from './media'

const props = defineProps<{
  component: PageComponent
  prop: (key: string) => JsonValue | undefined
  projectId: string
  environment: EnvironmentSlug
  valueOf: (name: string) => JsonValue | undefined
  preview?: boolean
}>()
/** What others can read of it: the picture clicked, the page and how many there are. */
export interface GridState { selectedImage: Record<string, unknown> | null; page: number; total: number }
const emit = defineEmits<{ imageClick: []; load: []; error: []; state: [state: GridState] }>()

const text = (key: string) => String(props.prop(key) ?? '')
const fromData = computed(() => text('itemsFrom') === 'data')
const scope = useDataScope(() => props.component)
const binding = computed(() => bindingOf(props.prop('data'), scope, props.valueOf))
const gallery = computed<GalleryFields>(() => {
  const v = props.prop('gallery')
  const o = v && typeof v === 'object' && !Array.isArray(v) ? v as Record<string, JsonValue> : {}
  const name = (k: string) => (typeof o[k] === 'string' && o[k] ? o[k] as string : null)
  return { image: name('image'), from: o.from === 'storage' || o.from === 'page' ? o.from : 'url', caption: name('caption'), alt: name('alt') }
})
const filter = computed(() => filterOf(binding.value, props.valueOf))

interface Picture { src: string | null; alt: string; caption: string; row?: Record<string, unknown> }

// ---- Its own list ----
const listed = computed<Picture[]>(() => (Array.isArray(props.prop('images')) ? props.prop('images') as JsonValue[] : []).map(v => {
  const o = (v && typeof v === 'object' && !Array.isArray(v) ? v : {}) as Record<string, JsonValue>
  return { src: urlOf(sourceOf(o.src), props.projectId, props.environment), alt: String(o.alt ?? ''), caption: String(o.caption ?? '') }
}))

// ---- A model's rows, a page at a time ----
const page = ref(1)
const result = ref<PageDataResult | null>(null)
const loading = ref(false)
const error = ref('')
const pageSize = computed(() => binding.value.pageSize || 1000)
let asked = 0
async function load() {
  if (!fromData.value || !isBound(binding.value) || !gallery.value.image) {
    result.value = null
    error.value = ''
    return
  }
  const at = ++asked
  loading.value = true
  // Its data items are being read (their state and load or error events in the app).
  const done = scope.reading([binding.value], props.component.id)
  let failed: string | undefined
  try {
    const next = await loadPage(props.projectId, props.environment, binding.value, filter.value, sortOf(binding.value, null), (page.value - 1) * pageSize.value, pageSize.value)
    if (at !== asked) return
    result.value = next
    error.value = ''
    emit('load')
  } catch (e) {
    failed = errorText(e, 'The pictures could not be loaded.')
    if (at !== asked) return
    error.value = errorText(e, 'The pictures could not be loaded.')
    emit('error')
  } finally {
    if (at === asked) loading.value = false
    done(failed)
  }
}
let timer: ReturnType<typeof setTimeout> | undefined
watch(() => JSON.stringify([fromData.value, bindingKey(binding.value), gallery.value]), () => { page.value = 1; void load() }, { immediate: true })
watch(() => filterKey(filter.value, binding.value), () => {
  clearTimeout(timer)
  timer = setTimeout(() => { page.value = 1; void load() }, 300)
})
watch(page, () => void load())
watch(() => binding.value.version, (now, before) => { if (before !== undefined && now !== before) void load() })
onBeforeUnmount(() => clearTimeout(timer))
const rowed = computed<Picture[]>(() => {
  const r = result.value
  if (!r) return []
  const at = (name: string | null | undefined) => (name ? r.columns.findIndex(c => c.name === name) : -1)
  const image = at(gallery.value.image), caption = at(gallery.value.caption), alt = at(gallery.value.alt)
  return r.rows.map(row => {
    const value = image >= 0 ? row[image] : null
    const raw = value === null || value === undefined ? '' : String(value)
    const source: MediaSource = gallery.value.from === 'url' ? { from: 'url', url: raw || null } : { from: gallery.value.from, name: raw || null }
    const record = Object.fromEntries(r.columns.map((c, i) => [c.name, row[i]]))
    return {
      src: raw ? urlOf(source, props.projectId, props.environment) : null,
      caption: caption >= 0 && row[caption] != null ? String(row[caption]) : '',
      alt: alt >= 0 && row[alt] != null ? String(row[alt]) : '',
      row: record
    }
  })
})

// Placeholders on the canvas while it has no pictures yet.
const samples: Picture[] = Array.from({ length: 6 }, () => ({ src: null, alt: '', caption: '' }))
const pictures = computed(() => {
  const shown = fromData.value ? rowed.value : listed.value
  return props.preview && !shown.length ? samples : shown
})
const total = computed(() => (fromData.value ? result.value?.total ?? 0 : listed.value.length))
const paged = computed(() => fromData.value && binding.value.pageSize > 0 && total.value > binding.value.pageSize)

// ---- Look ----
const columns = computed(() => Math.min(6, Math.max(1, Number(props.prop('columns') ?? 3))))
const gap = computed(() => ({ none: '0', small: 'var(--t-space-1)', large: 'var(--t-space-4)' } as Record<string, string>)[text('gap')] ?? 'var(--t-space-2)')
const ratio = computed(() => ({ square: '1 / 1', '4:3': '4 / 3', '16:9': '16 / 9' } as Record<string, string>)[text('shape') || 'square'] ?? 'auto')
const radius = computed(() => ({ none: '0', large: 'calc(var(--tblr-border-radius) * 3)' } as Record<string, string>)[text('radius')] ?? 'var(--tblr-border-radius)')
const captions = computed(() => text('captions') || 'below')

// ---- Clicking ----
const failed = ref<Record<number, boolean>>({})
watch(pictures, () => { failed.value = {} })
const lightbox = ref<number | null>(null)
const shown = computed(() => pictures.value.map((p, i) => ({ p, i })).filter(({ p, i }) => p.src && !failed.value[i]))
const lightboxImages = computed(() => shown.value.map(({ p }) => ({ src: p.src!, alt: p.alt || undefined, caption: p.caption || undefined })))
const selected = ref<Record<string, unknown> | null>(null)
function clicked(i: number) {
  if (props.preview) return
  const p = pictures.value[i]
  if (!p) return
  const action = text('clickAction') || 'lightbox'
  if (action === 'lightbox' && p.src && !failed.value[i]) lightbox.value = shown.value.findIndex(s => s.i === i)
  else if (action === 'event') {
    selected.value = { index: i, src: p.src, caption: p.caption, alt: p.alt, row: p.row ?? null }
    emit('imageClick')
  }
}
const clickable = computed(() => !props.preview && (text('clickAction') || 'lightbox') !== 'none')

watch(() => [selected.value, page.value, total.value], () => emit('state', { selectedImage: selected.value, page: page.value, total: total.value }), { immediate: true })

defineExpose({
  refresh: load,
  setPage: (n: number) => { page.value = Math.max(1, Math.round(n) || 1) }
})
</script>

<template>
  <div class="page-grid-view">
    <TAlert v-if="error" color="error" :title="error" class="t-m-2" />
    <div v-else-if="!pictures.length && !loading" class="page-grid-empty">
      {{ fromData && !gallery.image ? (preview ? 'Choose its image field in Content › Fields.' : '') : String(prop('emptyText') ?? 'No pictures') }}
    </div>
    <div v-else class="page-grid-scroll">
      <ul class="page-grid-list" :style="{ '--grid-columns': columns, '--grid-gap': gap }" :class="{ 'opacity-50': preview && pictures === samples }">
        <li v-for="(p, i) in pictures" :key="i" :class="['page-grid-item', captions === 'overlay' ? 'overlay' : '']">
          <component :is="clickable && p.src ? 'button' : 'div'" :type="clickable && p.src ? 'button' : undefined" class="page-grid-frame"
            :style="{ aspectRatio: ratio, borderRadius: radius }" :aria-label="clickable && p.src ? `Open ${p.alt || p.caption || `picture ${i + 1}`}` : undefined"
            @click="clicked(i)">
            <img v-if="p.src && !failed[i]" :src="p.src" :alt="p.alt" loading="lazy" @error="failed = { ...failed, [i]: true }">
            <span v-else class="page-grid-missing"><TIcon :name="p.src ? 'photo-off' : 'photo'" /></span>
            <span v-if="captions === 'overlay' && p.caption" class="page-grid-caption over">{{ p.caption }}</span>
          </component>
          <span v-if="captions === 'below' && p.caption" class="page-grid-caption">{{ p.caption }}</span>
        </li>
      </ul>
      <div v-if="paged" class="d-flex justify-content-center t-pt-2">
        <TPagination v-model:page="page" :total="total" :items-per-page="binding.pageSize" size="sm" />
      </div>
    </div>
    <TLightbox v-model="lightbox" :images="lightboxImages" />
  </div>
</template>

<style scoped>
.page-grid-view { height: 100%; position: relative; }
.page-grid-scroll { height: 100%; overflow-y: auto; }
.page-grid-list { list-style: none; margin: 0; padding: 0; display: grid; grid-template-columns: repeat(var(--grid-columns), minmax(0, 1fr)); gap: var(--grid-gap); }
@media (max-width: 576px) { .page-grid-list { grid-template-columns: repeat(min(var(--grid-columns), 2), minmax(0, 1fr)); } }
.page-grid-item { display: flex; flex-direction: column; gap: var(--t-space-1); min-width: 0; }
.page-grid-frame { position: relative; display: block; width: 100%; padding: 0; border: 0; overflow: hidden; background: var(--tblr-bg-surface-secondary); }
button.page-grid-frame { cursor: pointer; }
button.page-grid-frame:focus-visible { outline: 2px solid var(--tblr-primary); outline-offset: 2px; }
.page-grid-frame img { width: 100%; height: 100%; object-fit: cover; display: block; transition: transform 0.2s; }
button.page-grid-frame:hover img { transform: scale(1.03); }
.page-grid-missing { position: absolute; inset: 0; display: grid; place-items: center; color: var(--tblr-secondary); font-size: 1.5rem; min-height: 4rem; }
.page-grid-caption { font-size: 0.8125rem; color: var(--tblr-secondary); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.page-grid-caption.over { position: absolute; left: 0; right: 0; bottom: 0; padding: var(--t-space-4) var(--t-space-2) var(--t-space-2); color: #fff; background: linear-gradient(transparent, rgba(0, 0, 0, 0.65)); text-align: left; }
.page-grid-empty { height: 100%; display: grid; place-items: center; color: var(--tblr-secondary); font-size: 0.875rem; }
</style>
