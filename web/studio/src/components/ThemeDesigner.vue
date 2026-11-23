<script setup lang="ts">
// The App Builder's Theme Designer: the Application's look (accent color, logo, font, corner
// radius, theme base, the menu's colors) and layout (navigation on the left or top and how it
// behaves, density, default, fluid or boxed, and the footer with its colors), beside a live preview of an application in that theme, light or dark, at a
// laptop's width scaled to fit (or larger, in a window). Only the Application takes the theme; the
// Studio keeps its own. Changes are a draft until saved: the theme and logo are committed to
// Development with the project's files (.gears/theme.json, .gears/assets/logo.*), and promoted.
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { createReusableTemplate } from '@vueuse/core'
import { useToast, type TabItem } from '@ternarytech-io/gears-ui'
import { api, errorText, type AppBuilderSettings, type Project } from '../api'
import { defaultTheme, withDefaults, type FullTheme } from '../appTheme'
import { initials } from '../format'
import SaveBuildGroup from './SaveBuildGroup.vue'
import DraftNotice from './DraftNotice.vue'
import ThemeColorField from './ThemeColorField.vue'
import { draftKey, useEditorDraft } from '../editorDraft'
import { projectSaved } from '../projectBuild'

const props = defineProps<{ project: Project }>()
const toast = useToast()

const theme = ref<FullTheme>({ ...defaultTheme })
const saved = ref('')
// The logo: the chosen file (checked by TImageUpload), the saved one's address, or none.
const logo = ref<File | string | null>(null)
const savedLogo = ref<string | null>(null)
const loaded = ref(false)
const busy = ref(false)
const error = ref('')
const canEdit = computed(() => ['Builder', 'Developer', 'Owner'].includes(props.project.role))
const dirty = computed(() => loaded.value && (JSON.stringify(theme.value) !== saved.value || logo.value !== savedLogo.value))
// The theme's unsaved changes kept in this browser while you move around (editorDraft.ts); a
// logo chosen but not saved is a file, which the browser's storage doesn't keep.
const draft = useEditorDraft<FullTheme>(() => canEdit.value && loaded.value ? draftKey(props.project.id, 'theme') : null,
  () => theme.value, () => loaded.value ? saved.value : null, () => loaded.value && JSON.stringify(theme.value) !== saved.value,
  value => { theme.value = withDefaults(value) })

function apply(settings: AppBuilderSettings) {
  theme.value = withDefaults(settings.theme)
  saved.value = JSON.stringify(theme.value)
  savedLogo.value = settings.logo ? api.logoUrl(props.project.id, settings.commit) : null
  logo.value = savedLogo.value
}

onMounted(async () => {
  try {
    apply(await api.appBuilder(props.project.id))
  } catch (e) {
    error.value = errorText(e, 'The theme could not be loaded.')
  } finally {
    loaded.value = true
  }
  draft.check()
})

async function save() {
  busy.value = true
  error.value = ''
  try {
    let settings: AppBuilderSettings | null = null
    if (logo.value !== savedLogo.value)
      settings = logo.value instanceof File ? await api.saveLogo(props.project.id, logo.value) : await api.removeLogo(props.project.id)
    if (JSON.stringify(theme.value) !== saved.value)
      settings = await api.saveTheme(props.project.id, theme.value)
    if (settings) apply(settings)
    draft.clear()
    toast.add({ title: 'Theme saved.', description: 'Committed to Development.', color: 'success', icon: 'check' })
    void projectSaved(props.project.id)
  } catch (e) {
    error.value = errorText(e, 'The theme could not be saved.')
  } finally {
    busy.value = false
  }
}
function discard() {
  draft.clear()
  theme.value = JSON.parse(saved.value)
  logo.value = savedLogo.value
}
function reset() {
  if (!confirm('Put the theme and layout back to the defaults, and remove the logo? Nothing changes until you save.')) return
  theme.value = { ...defaultTheme }
  logo.value = null
}

// The logo the preview shows: the chosen file, or the saved one.
const logoUrl = ref<string | null>(null)
watch(logo, value => {
  if (logoUrl.value?.startsWith('blob:')) URL.revokeObjectURL(logoUrl.value)
  logoUrl.value = value instanceof File ? URL.createObjectURL(value) : value as string | null
}, { immediate: true })
onBeforeUnmount(() => { if (logoUrl.value?.startsWith('blob:')) URL.revokeObjectURL(logoUrl.value) })

const settingsTab = ref('look')
const settingsTabs: TabItem[] = [{ label: 'Look', value: 'look', icon: 'palette' }, { label: 'Layout', value: 'layout', icon: 'layout' }]

const previewMode = ref<'light' | 'dark'>('light')
const modes: TabItem[] = [{ label: 'Light', value: 'light', icon: 'sun' }, { label: 'Dark', value: 'dark', icon: 'moon' }]
const previewTheme = computed(() => ({ ...theme.value, mode: previewMode.value }))
const folded = ref(false)
const expanded = ref(false)
// The sample application, drawn in the preview and in the larger window.
const [DefineSample, Sample] = createReusableTemplate()

// The sample application's menu and rows.
const pages = [
  { label: 'Dashboard', icon: 'home' },
  { label: 'Orders', icon: 'receipt', active: true },
  { label: 'Customers', icon: 'users' },
  { label: 'Products', icon: 'package' },
  { label: 'Settings', icon: 'settings' }
]
const rows = [
  { number: 'SO-1042', customer: 'Northwind', total: '$1,280.00', status: 'Shipped', color: 'success' },
  { number: 'SO-1043', customer: 'Contoso', total: '$342.50', status: 'Open', color: 'primary' },
  { number: 'SO-1044', customer: 'Fabrikam', total: '$96.00', status: 'On hold', color: 'warning' },
  { number: 'SO-1045', customer: 'Litware', total: '$2,410.00', status: 'Shipped', color: 'success' },
  { number: 'SO-1046', customer: 'Adventure Works', total: '$58.20', status: 'Open', color: 'primary' },
  { number: 'SO-1047', customer: 'Tailspin', total: '$730.00', status: 'Shipped', color: 'success' }
]
</script>

<template>
  <DefineSample>
    <TScaledFrame :width="1440">
      <TThemeScope :theme="previewTheme" class="h-100">
        <TAppLayout v-model:folded="folded" :theme="theme">
          <template #brand="{ folded: isFolded }">
            <img v-if="logoUrl" :src="logoUrl" alt="" class="t-app-logo">
            <span v-else class="avatar avatar-sm bg-primary text-white">{{ initials(project.name) }}</span>
            <span v-if="!isFolded" class="text-truncate">{{ project.name }}</span>
          </template>
          <template #nav="{ folded: isFolded }">
            <ul class="navbar-nav">
              <li v-for="p in pages" :key="p.label" :class="['nav-item', { active: p.active }]">
                <a href="#" :class="['nav-link', { active: p.active }]" :title="isFolded ? p.label : undefined" @click.prevent>
                  <span class="nav-link-icon"><TIcon :name="p.icon" /></span>
                  <span class="nav-link-title">{{ p.label }}</span>
                </a>
              </li>
            </ul>
          </template>
          <template #actions>
            <span class="avatar avatar-sm">JD</span>
          </template>

          <div class="d-flex align-items-center justify-content-between gap-2 sample-gap">
            <div>
              <div class="page-pretitle">Sales</div>
              <h2 class="page-title">Orders</h2>
            </div>
            <div class="btn-list">
              <button type="button" class="btn">Export</button>
              <button type="button" class="btn btn-primary"><TIcon name="plus" class="me-1" />New order</button>
            </div>
          </div>
          <div class="row sample-row sample-gap">
            <div v-for="stat in [['Open orders', '24', 62], ['Shipped this week', '118', 80], ['Returns', '3', 12], ['Revenue', '$48.2k', 71]]" :key="String(stat[0])" class="col-3">
              <div class="card">
                <div class="card-body">
                  <div class="subheader">{{ stat[0] }}</div>
                  <div class="h1 mb-2">{{ stat[1] }}</div>
                  <div class="progress progress-sm"><div class="progress-bar" :style="{ width: `${stat[2]}%` }" /></div>
                </div>
              </div>
            </div>
          </div>
          <div class="row sample-row">
            <div class="col-8">
              <div class="card">
                <div class="card-header">
                  <h3 class="card-title">Recent orders</h3>
                  <div class="card-actions"><a href="#" @click.prevent>View all</a></div>
                </div>
                <table class="table card-table table-vcenter mb-0">
                  <thead><tr><th>Order</th><th>Customer</th><th class="text-end">Total</th><th>Status</th></tr></thead>
                  <tbody>
                    <tr v-for="r in rows" :key="r.number">
                      <td class="fw-medium">{{ r.number }}</td>
                      <td class="text-secondary">{{ r.customer }}</td>
                      <td class="text-end">{{ r.total }}</td>
                      <td><span :class="['badge', `bg-${r.color}-lt`]">{{ r.status }}</span></td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </div>
            <div class="col-4">
              <div class="card">
                <div class="card-header"><h3 class="card-title">New customer</h3></div>
                <div class="card-body vstack sample-fields">
                  <div>
                    <label class="form-label">Name</label>
                    <input type="text" class="form-control" value="Northwind">
                  </div>
                  <div>
                    <label class="form-label">Region</label>
                    <select class="form-select"><option>West</option></select>
                  </div>
                  <label class="form-check form-switch mb-0">
                    <input class="form-check-input" type="checkbox" checked>
                    <span class="form-check-label">Send a welcome email</span>
                  </label>
                </div>
                <div class="card-footer text-end">
                  <button type="button" class="btn btn-primary">Save</button>
                </div>
              </div>
            </div>
          </div>
          <template v-if="theme.footer" #footer>
            <div class="d-flex justify-content-between align-items-center">
              <span>© {{ project.name }}</span>
              <span class="d-flex gap-3"><a href="#" @click.prevent>Privacy</a><a href="#" @click.prevent>Contact us</a></span>
            </div>
          </template>
        </TAppLayout>
      </TThemeScope>
    </TScaledFrame>
  </DefineSample>

  <Teleport defer to="#project-actions">
    <template v-if="canEdit && loaded">
      <span class="small text-secondary text-nowrap">{{ dirty ? 'Unsaved changes' : 'Saved' }}</span>
      <SaveBuildGroup :project-id="project.id" :dirty="dirty" :busy="busy" @save="save" @discard="discard" />
    </template>
  </Teleport>

  <div class="theme-designer">
    <section class="card mb-0 settings">
      <div class="card-header">
        <div>
          <h3 class="card-title">Theme Designer</h3>
          <div class="small text-secondary">How the Application looks. The Studio keeps its own theme.</div>
        </div>
        <div class="card-actions">
          <TButton size="sm" color="neutral" variant="ghost" icon="restore" label="Reset" :disabled="!canEdit" @click="reset" />
        </div>
      </div>
      <TTabs v-model="settingsTab" :items="settingsTabs" class="px-3 pt-2" />
      <div class="card-body settings-body vstack gap-4">
        <TAlert v-if="error" color="error" :title="error" class="mb-0" />
        <DraftNotice :draft="draft" what="the theme" @discard="discard" />

        <template v-if="settingsTab === 'look'">
          <TFormField label="Accent color" description="Buttons, links, the selected page and other highlights.">
            <TAccentPicker v-model="theme.accent" custom :disabled="!canEdit" />
          </TFormField>
          <TFormField label="Logo" description="Shown at the top of the Application's navigation.">
            <TImageUpload v-model="logo" square :min-size="128" :max-size="768" :disabled="!canEdit" label="Drop a logo here or click to choose" />
          </TFormField>
          <TFormField label="Font family" description="The typeface used across the Application.">
            <TFontPicker v-model="theme.font" :disabled="!canEdit" />
          </TFormField>
          <TFormField label="Corner radius" description="How round corners are drawn.">
            <TRadiusPicker v-model="theme.radius" :disabled="!canEdit" />
          </TFormField>
          <TFormField label="Theme base" description="The gray palette behind every surface.">
            <TThemeBasePicker v-model="theme.base" :disabled="!canEdit" />
          </TFormField>
          <TFormField label="Menu colors" description="The navigation's background and text, in light and dark mode alike. Empty for the theme's own.">
            <div class="vstack gap-2">
              <ThemeColorField v-model="theme.navColor" label="Background" :disabled="!canEdit" class="mb-0" />
              <ThemeColorField v-model="theme.navText" label="Text" :disabled="!canEdit" class="mb-0" />
            </div>
          </TFormField>
        </template>

        <template v-else>
          <TFormField label="Navigation" description="Where the Application's pages are listed.">
            <TNavPositionPicker v-model="theme.nav" :disabled="!canEdit" />
          </TFormField>
          <div class="vstack gap-2">
            <TSwitch v-if="theme.nav !== 'top'" v-model="theme.navFoldable" :disabled="!canEdit" class="mb-0" label="Foldable"
              description="People can fold the menu down to its icons." />
            <template v-else>
              <TSwitch v-model="theme.navSticky" :disabled="!canEdit" class="mb-0" label="Sticky" description="The menu stays at the top while the page scrolls." />
              <TSwitch v-model="theme.navFloating" :disabled="!canEdit" class="mb-0" label="Floating" description="The menu floats apart from the page's edges." />
            </template>
          </div>
          <TFormField label="Density" description="The padding inside cards, tables, buttons and fields, and the gaps between them.">
            <TDensityPicker v-model="theme.density" :disabled="!canEdit" />
          </TFormField>
          <TFormField label="Container" description="How wide the page content runs. Default caps it and centers it, with the navigation at the edge; fluid uses the full width; boxed puts the whole page, navigation too, in a centered box.">
            <TContainerPicker v-model="theme.container" :disabled="!canEdit" />
          </TFormField>
          <div class="vstack gap-2">
            <TSwitch v-model="theme.footer" :disabled="!canEdit" class="mb-0" label="Footer"
              description="One footer under every page, built in the Page Builder. A page can turn it off." />
            <div v-if="theme.footer" class="row g-2">
              <ThemeColorField v-model="theme.footerColor" label="Background" :disabled="!canEdit" class="mb-0" />
              <ThemeColorField v-model="theme.footerText" label="Text" :disabled="!canEdit" class="mb-0" />
            </div>
          </div>
        </template>

        <p class="small text-secondary mb-0">Saving commits the theme and logo to Development; other environments get them when promoted.</p>
      </div>
    </section>

    <section class="card mb-0 preview">
      <div class="card-header">
        <div>
          <h3 class="card-title">Preview</h3>
          <div class="small text-secondary">At a laptop's width, scaled to fit.</div>
        </div>
        <div class="card-actions d-flex align-items-center gap-2">
          <TTabs v-model="previewMode" :items="modes" variant="pills" size="sm" />
          <TTooltip text="View larger">
            <TButton size="sm" color="neutral" variant="ghost" icon="arrows-maximize" aria-label="View the preview larger" @click="expanded = true" />
          </TTooltip>
        </div>
      </div>
      <div class="preview-body">
        <Sample />
      </div>
    </section>

    <TModal v-model:open="expanded" size="full" title="Preview">
      <div class="preview-large">
        <Sample />
      </div>
    </TModal>
  </div>
</template>


<style scoped>
.theme-designer {
  display: grid;
  grid-template-columns: minmax(21rem, 27rem) minmax(0, 1fr);
  gap: 1rem;
  height: 100%;
  min-height: 0;
  padding: 1rem;
}
.settings, .preview { min-height: 0; display: flex; flex-direction: column; }
.settings-body { flex: 1; min-height: 0; overflow: auto; }
.preview-body { flex: 1; min-height: 0; margin: 1rem; overflow: hidden; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
.preview-large { height: calc(100vh - 9rem); overflow: hidden; border: 1px solid var(--tblr-border-color); border-radius: var(--tblr-border-radius); }
/* The sample's gaps follow the theme's density. */
.sample-gap { margin-bottom: var(--t-gap, 1rem); }
.sample-row { --tblr-gutter-x: var(--t-gap, 1rem); --tblr-gutter-y: var(--t-gap, 1rem); }
.sample-fields { gap: calc(var(--t-gap, 1rem) * 0.75); }
@media (max-width: 1100px) {
  .theme-designer { grid-template-columns: 1fr; height: auto; }
  .preview-body { height: 32rem; flex: none; }
}
</style>
