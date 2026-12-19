import { createRouter, createWebHistory } from 'vue-router'
import { api, hooks } from './api'
import { loadLicense, loadSession, session } from './session'

const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/setup', name: 'setup', component: () => import('./views/SetupView.vue'), meta: { public: true, bare: true } },
    { path: '/login', name: 'login', component: () => import('./views/LoginView.vue'), meta: { public: true, bare: true } },
    { path: '/recover', name: 'recover', component: () => import('./views/RecoverView.vue'), meta: { public: true, bare: true } },
    { path: '/change-password', name: 'change-password', component: () => import('./views/ChangePasswordView.vue'), meta: { bare: true } },
    { path: '/second-factor', name: 'second-factor', component: () => import('./views/SecondFactorSetupView.vue'), meta: { bare: true } },
    { path: '/', redirect: '/projects' },
    { path: '/projects', name: 'projects', component: () => import('./views/ProjectsView.vue') },
    { path: '/projects/new', name: 'new-project', component: () => import('./views/NewProjectView.vue') },
    { path: '/projects/ai', name: 'ai-scaffold', component: () => import('./views/AiScaffoldView.vue') },
    // The app runtime: a project's pages in an environment, in their own frame.
    { path: '/projects/:id/app/:environment?/:page?', name: 'app', component: () => import('./views/AppView.vue'), props: true, meta: { bare: true } },
    // A project's sections: /projects/{id}/model, /data, … Older ?tab= links go to the section.
    {
      path: '/projects/:id/:section?', name: 'project', component: () => import('./views/ProjectView.vue'), props: true,
      beforeEnter: to => typeof to.query.tab === 'string' && !to.params.section
        ? { name: 'project', params: { id: to.params.id, section: to.query.tab }, query: {} }
        : true
    },
    { path: '/users', name: 'users', component: () => import('./views/UsersView.vue'), meta: { admin: true } },
    { path: '/export-import', name: 'export-import', component: () => import('./views/ExportImportView.vue'), meta: { admin: true } },
    { path: '/ai', name: 'ai', component: () => import('./views/AiSettingsView.vue'), meta: { admin: true } },
    { path: '/sign-in-settings', name: 'sign-in-settings', component: () => import('./views/SignInSettingsView.vue'), meta: { admin: true } },
    { path: '/package-feeds', name: 'package-feeds', component: () => import('./views/PackageFeedsView.vue'), meta: { admin: true } },
    { path: '/connectors', name: 'connectors', component: () => import('./views/InstalledConnectorsView.vue'), meta: { admin: true } },
    { path: '/license', name: 'license', component: () => import('./views/LicenseView.vue') },
    { path: '/account', name: 'account', component: () => import('./views/AccountView.vue') },
    // The apps someone can open (AU11): where people given apps, and on no project, land.
    { path: '/apps', name: 'apps', component: () => import('./views/AppsView.vue') },
    { path: '/tokens', redirect: '/account' },
    // gears login (AU8): approve the CLI after signing in, by any method.
    { path: '/cli/authorize', name: 'cli-authorize', component: () => import('./views/CliAuthorizeView.vue'), meta: { bare: true } },
    { path: '/cli/device', name: 'cli-device', component: () => import('./views/CliDeviceView.vue'), meta: { bare: true } },
    // An environment's API documentation: open to anyone (it shows only what's published, or a
    // member's view when signed in), so it neither asks for a sign-in nor sends anyone elsewhere.
    { path: '/docs/:environment/:stub', name: 'docs', component: () => import('./views/DocsView.vue'), props: true, meta: { open: true, bare: true } },
    // A share link's page (File-Viewer-Plan step 5): open to anyone; the link itself decides who sees the file.
    { path: '/share/:token', name: 'share', component: () => import('./views/ShareView.vue'), props: true, meta: { open: true, bare: true } },
    // Only in `npm run dev`: every component on one page, with fixed data (the density tests' page).
    ...(import.meta.env.DEV
      ? [{ path: '/kitchen-sink', name: 'kitchen-sink', component: () => import('./kitchen-sink/KitchenSinkView.vue'), meta: { bare: true, harness: true } }]
      : []),
    { path: '/:pathMatch(.*)*', redirect: '/projects' }
  ]
})

router.beforeEach(async to => {
  // The kitchen sink needs no server, setup or sign-in; the API documentation is open to anyone.
  if (to.meta.harness || to.meta.open) return true
  if (session.setupComplete !== true) {
    session.setupComplete = (await api.setupState().catch(() => ({ complete: true }))).complete
  }
  if (!session.setupComplete) return to.name === 'setup' ? true : { name: 'setup', query: to.query }
  if (to.name === 'setup') return { name: 'projects' }

  if (!session.user) await loadSession()
  if (to.meta.public) return session.user ? { name: 'projects' } : true
  if (!session.user) return { name: 'login', query: { next: to.fullPath } }
  // A temporary password allows nothing else, the license included: loading it here would be
  // refused, and the refusal's redirect would restart this navigation, endlessly.
  if (session.user.mustChangePassword) return to.name === 'change-password' ? true : { name: 'change-password' }
  // Then a break-glass admin who must have a second factor (AU10) sets one up.
  if (session.user.mustSetUpSecondFactor) return to.name === 'second-factor' ? true : { name: 'second-factor' }
  if (to.name === 'second-factor') return { name: 'account' }
  // Someone given apps but on no project (AU11): their apps, and their account; nothing of the Studio.
  if (session.studio === null) session.studio = (await api.apps().catch(() => ({ studio: true }))).studio
  if (!session.studio && !['apps', 'app', 'account', 'cli-authorize', 'cli-device'].includes(String(to.name))) return { name: 'apps' }
  if (to.meta.admin && !session.user.isAdmin) return { name: 'projects' }
  if (!session.license) await loadLicense()
  return true
})

hooks.onAuthError = error => {
  if (error.code === 'setup_required') {
    session.setupComplete = false
    router.push({ name: 'setup' })
  } else if (error.code === 'password_change_required') {
    router.push({ name: 'change-password' })
  } else if (error.code === 'second_factor_setup_required') {
    if (session.user) session.user.mustSetUpSecondFactor = true
    router.push({ name: 'second-factor' })
  } else if (error.code === 'unauthorized' && session.user && router.currentRoute.value.meta.public !== true && router.currentRoute.value.meta.open !== true) {
    // Only an expired session redirects here; when nobody is signed in, the guard sends them to
    // sign in (redirecting from here too would restart the guard's own navigation, endlessly).
    session.user = null
    router.push({ name: 'login', query: { next: router.currentRoute.value.fullPath } })
  }
}

export default router
