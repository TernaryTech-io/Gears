<script setup lang="ts">
// The apps someone can open (Authentication plan AU11): every environment's of the projects
// they're on, and the ones given them or their server groups. People given apps and on no
// project land here; with just one app to open, it opens.
import { onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { api, errorText, type AppListItem } from '../api'
import StudioPage from '../components/StudioPage.vue'
import { session } from '../session'

const router = useRouter()
const apps = ref<AppListItem[] | null>(null)
const error = ref('')

onMounted(async () => {
  try {
    const answer = await api.apps()
    session.studio = answer.studio
    apps.value = answer.apps
    const only = answer.apps.length === 1 && answer.apps[0]!.environments.length === 1 ? answer.apps[0]! : null
    if (!answer.studio && only) await router.replace(open(only, only.environments[0]!.slug))
  } catch (e) {
    error.value = errorText(e, 'Your apps couldn\'t be read.')
  }
})

const open = (app: AppListItem, environment: string) => ({ name: 'app', params: { id: app.projectId, environment } })
</script>

<template>
  <StudioPage title="Apps" description="The apps you can open.">
    <TAlert v-if="error" color="error" :title="error" />
    <TEmpty v-else-if="apps && !apps.length" icon="apps" title="No apps yet"
      description="When someone gives you an app, it's here. Ask the person who shared it, or an admin." data-testid="no-apps" />
    <div v-else-if="apps" class="row row-cards">
      <div v-for="app in apps" :key="app.projectId" class="col-sm-6 col-lg-4">
        <TCard class="h-100" :data-testid="`app-${app.name}`">
          <template #header>
            <div class="d-flex align-items-center gap-2 min-w-0">
              <TAvatar icon="apps" />
              <div class="min-w-0">
                <h3 class="card-title text-truncate">{{ app.name }}</h3>
                <div v-if="app.description" class="text-secondary small text-truncate">{{ app.description }}</div>
              </div>
            </div>
          </template>
          <div class="btn-list">
            <TButton v-for="e in app.environments" :key="e.slug" :to="open(app, e.slug)" :variant="e.slug === app.environments[0]!.slug ? undefined : 'outline'"
              color="primary" icon="external-link" :label="app.environments.length === 1 ? 'Open' : e.name" />
          </div>
          <div v-if="app.member" class="mt-3"><RouterLink :to="`/projects/${app.projectId}`" class="small">Open the project</RouterLink></div>
        </TCard>
      </div>
    </div>
  </StudioPage>
</template>
