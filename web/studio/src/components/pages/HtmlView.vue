<script setup lang="ts">
// An HTML component, in the builder (`preview`: nothing in it can be clicked) and the app: its HTML
// (its expressions' values already in, escaped) cleaned, and its CSS, in a shadow root so its styles
// stay inside it. The theme reaches it through its CSS variables (they're inherited), and so do the
// font and color. A click reports the clicked element's data-action (or none); a link to a path on
// the app is reported to go there in the app, other links are the browser's.
import { onMounted, ref, watch } from 'vue'
import { cleanCss, cleanHtml, pageSheets } from './html'

const props = defineProps<{ html: string; css: string; scroll?: boolean; preview?: boolean }>()
const emit = defineEmits<{ action: [name: string | undefined]; navigate: [path: string] }>()

const host = ref<HTMLDivElement>()
let root: ShadowRoot | null = null

// Its own base: filling its place, the theme's text and link colors.
const base = `
:host { display: block; height: 100%; color: var(--tblr-body-color); font: inherit; }
.html-root { height: 100%; overflow: var(--html-overflow, auto); }
a { color: var(--tblr-link-color, var(--tblr-primary)); }
img { max-width: 100%; }
`

const own = new CSSStyleSheet()
function draw() {
  if (!root) return
  own.replaceSync(`${base}
${cleanCss(props.css)}`)
  root.adoptedStyleSheets = [...pageSheets(), own]
  root.innerHTML = `<div class="html-root">${cleanHtml(props.html)}</div>`
}

onMounted(() => {
  root = host.value!.attachShadow({ mode: 'open' })
  root.addEventListener('click', event => {
    const target = event.target instanceof Element ? event.target : null
    if (props.preview) {
      event.preventDefault()
      return
    }
    const link = target?.closest('a[href]')
    const href = link?.getAttribute('href') ?? ''
    const plain = event instanceof MouseEvent && !event.ctrlKey && !event.metaKey && !event.shiftKey && event.button === 0
    if (link && href.startsWith('/') && !href.startsWith('//') && plain && link.getAttribute('target') !== '_blank') {
      event.preventDefault()
      emit('navigate', href)
    }
    emit('action', target?.closest('[data-action]')?.getAttribute('data-action') || undefined)
  })
  draw()
})
watch(() => [props.html, props.css], draw)
</script>

<template>
  <div ref="host" class="page-html" :style="{ '--html-overflow': scroll === false ? 'hidden' : 'auto' }" />
</template>

<style scoped>
.page-html { height: 100%; min-height: 0; }
</style>
