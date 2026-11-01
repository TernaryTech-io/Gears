import './assets/main.css'

import { createApp } from 'vue'
import ui from '@nuxt/ui/vue-plugin'
import GearsUI, { useColorMode } from '@ternarytech-io/gears-ui'
import App from './App.vue'
import router from './router'

// Applies the saved light or dark theme before the first page renders.
useColorMode()

// Nuxt UI stays installed until every page has moved to Gears UI.
createApp(App).use(router).use(ui).use(GearsUI).mount('#app')
