<script setup lang="ts">
// The kitchen sink (only in `npm run dev`, at /kitchen-sink): every component type on one page, in
// an app's frame and theme, reading fixed data instead of the server's. ?density=compact,
// comfortable or spacious; ?mode=light or dark; ?builder=1 draws it on the Page Builder's canvas
// instead of in the app (&device=tablet or phone: at that device's width). The density tests
// (e2e/density.spec.ts) open it at each density, width and mode, and in both.
import { onBeforeUnmount } from 'vue'
import { useRoute } from 'vue-router'
import { api, type ComponentCatalog, type PageDataRequest } from '../api'
import { defaultTheme } from '../appTheme'
import BuiltPage from '../components/runtime/page/BuiltPage.vue'
import KitchenSinkCanvas from './KitchenSinkCanvas.vue'
// As text: a 700 kB JSON module would give TypeScript a type of every value in it.
import catalogText from './catalog.json?raw'
import { choices, pageData, schema } from './fixtures'
import { kitchenSink } from './kitchenSink'

const route = useRoute()
const densities = ['compact', 'comfortable', 'spacious'] as const
const density = densities.find(d => d === route.query.density) ?? 'comfortable'
const mode = route.query.mode === 'dark' ? 'dark' : 'light'
const theme = { ...defaultTheme, density, mode } as const

// Its reads answered here; put back when it closes.
const real = { pageData: api.pageData, pageDataChoices: api.pageDataChoices, pageDataSchema: api.pageDataSchema }
api.pageData = async (_id: string, _kind: string, body: PageDataRequest) => pageData(body)
api.pageDataChoices = async (_id: string, _kind: string, _model: string, field: string) => choices(field)
api.pageDataSchema = async () => schema
onBeforeUnmount(() => Object.assign(api, real))

const catalog = JSON.parse(catalogText) as ComponentCatalog
const page = kitchenSink(catalog)
const builder = route.query.builder === '1'
const device = (['desktop', 'tablet', 'phone'] as const).find(d => d === route.query.device) ?? 'desktop'
const nav = [{ label: 'Kitchen sink', icon: 'layout-dashboard', to: '/kitchen-sink' }, { label: 'People', icon: 'users', to: '/kitchen-sink' }]
</script>

<template>
  <KitchenSinkCanvas v-if="builder" :page="page" :catalog="catalog" :theme="theme" :device="device" />
  <TThemeScope v-else :theme="theme" class="kitchen-sink" :data-density="density">
    <TAppLayout :theme="theme" :items="nav" brand="Kitchen sink">
      <div class="d-flex flex-column kitchen-sink-gap">
        <div class="page-header m-0">
          <div class="page-pretitle">{{ density }} · {{ mode }}</div>
          <h2 class="page-title">Every component</h2>
        </div>
        <BuiltPage :page="page" :catalog="catalog" project-id="kitchen-sink" environment="Development" :result-limit="2000" :models="[]" :read-only="null" />
      </div>
    </TAppLayout>
  </TThemeScope>
</template>

<style scoped>
.kitchen-sink { min-height: 100vh; display: flex; flex-direction: column; }
.kitchen-sink > :deep(.t-app) { flex: 1; }
.kitchen-sink-gap { gap: var(--t-gap); }
</style>
