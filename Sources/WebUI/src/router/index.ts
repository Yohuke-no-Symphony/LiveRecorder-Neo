import { START_LOCATION, createRouter, createWebHistory, type RouteRecordRaw, type Router, type RouterHistory } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { PERMISSIONS } from '@/models/auth'
import { keepSharePassword } from '@/utilities/sharePassword'
import { refreshRouteSession, sessionRedirect } from './access'
import { routePage } from './routePage'
import { archiveSnapshotRoutes } from './archiveSnapshotRoutes'
import StreamerGridLoading from '@/components/library/StreamerGridLoading.vue'
import ArchiveStreamerView from '@/views/ArchiveStreamerView.vue'
import ArchiveSessionLoading from '@/components/archives/ArchiveSessionLoading.vue'

const archiveViewing = [PERMISSIONS.viewLiveArchives]
const archivesBreadcrumb = {titleKey: 'archives.title', to: '/archives'} as const

const applicationRoutes: RouteRecordRaw[] = [
  { path: '/setup', component: routePage(() => import('@/views/SetupView.vue')), meta: { public: true, titleKey: 'views.setup.title' } },
  { path: '/login', component: routePage(() => import('@/views/LoginView.vue')), meta: { public: true, titleKey: 'views.login.title' } },
  { path: '/forgot-password', component: routePage(() => import('@/views/ForgotPasswordView.vue')), meta: { public: true, titleKey: 'passwordReset.forgot' } },
  { path: '/reset-password', component: routePage(() => import('@/views/ResetPasswordView.vue')), meta: { public: true, titleKey: 'passwordReset.title' } },
  { path: '/register', component: routePage(() => import('@/views/RegisterView.vue')), meta: { public: true, titleKey: 'views.register.title' } },
  { path: '/oauth/callback/:providerId', component: routePage(() => import('@/views/OAuthCallbackView.vue')), meta: { public: true, titleKey: 'views.oauth.signingIn' } },
  { path: '/access', component: routePage(() => import('@/views/AccessView.vue')), meta: { public: true } },
  { path: '/', component: routePage(() => import('@/views/LibraryView.vue')), meta: { permissions: [PERMISSIONS.viewRecordings], breadcrumbs: [{ titleKey: 'shell.nav.library' }] } },
  { path: '/archives', name: 'archives', component: routePage(() => import('@/views/ArchiveLibraryView.vue'), StreamerGridLoading), meta: { permissions: archiveViewing, breadcrumbs: [archivesBreadcrumb] } },
  {
    path: '/archives/streamers/:streamerId', name: 'archive-streamer', component: ArchiveStreamerView,
    meta: {permissions: archiveViewing, breadcrumbs: [archivesBreadcrumb]},
    redirect: to => ({name: 'archive-streamer-overview', params: to.params, query: to.query, hash: to.hash}),
    children: [
      {path: 'overview', name: 'archive-streamer-overview', component: routePage(() => import('@/components/archives/ArchiveOverview.vue')),
        props: true, meta: {permissions: archiveViewing, breadcrumbs: [archivesBreadcrumb, {titleKey: 'archives.overviewTitle'}]}},
      {path: 'live', name: 'archive-streamer-live', component: routePage(() => import('@/components/archives/ArchiveLiveSessions.vue')),
        props: true, meta: {permissions: [PERMISSIONS.viewLiveArchives], breadcrumbs: [archivesBreadcrumb, {titleKey: 'archives.live'}]}},
      ...archiveSnapshotRoutes,
    ],
  },
  { path: '/archives/live/:id', name: 'archive-live-session', component: routePage(() => import('@/views/ArchiveSessionView.vue'), ArchiveSessionLoading), meta: { permissions: [PERMISSIONS.viewLiveArchives], breadcrumbs: [archivesBreadcrumb, {titleKey: 'archives.session'}] } },
  { path: '/streamers/:id', component: routePage(() => import('@/views/StreamerView.vue')), meta: { permissions: [PERMISSIONS.viewRecordings], breadcrumbs: [{ titleKey: 'shell.nav.library', to: '/' }, { titleKey: 'shell.nav.streamerRecordings' }] } },
  { path: '/sessions/:id', component: routePage(() => import('@/views/SessionView.vue')), meta: { permissions: [PERMISSIONS.viewRecordings], breadcrumbs: [{ titleKey: 'shell.nav.library', to: '/' }, { titleKey: 'shell.nav.playRecording' }] } },
  { path: '/clips', component: routePage(() => import('@/views/ClipsView.vue')), meta: { breadcrumbs: [{ titleKey: 'shell.nav.clips' }] } },
  { path: '/shares/clips/:id/:token', name: 'shared-clip', component: routePage(() => import('@/views/ClipShareView.vue')), meta: { permissions: [PERMISSIONS.viewRecordings], breadcrumbs: [{ titleKey: 'shell.nav.sharedClip' }] } },
  { path: '/shares/agent/:token', name: 'shared-agent', component: routePage(() => import('@/views/AgentShareView.vue')), meta: { breadcrumbs: [{ titleKey: 'shell.nav.sharedAgent' }] } },
  { path: '/users/:userId', name: 'user-profile', component: routePage(() => import('@/views/UserProfileView.vue')), meta: { breadcrumbs: [{ titleKey: 'shell.nav.userProfile' }] } },
  { path: '/jobs', component: routePage(() => import('@/views/JobsView.vue')), meta: { breadcrumbs: [{ titleKey: 'shell.nav.jobs' }] } },
  { path: '/trash', component: routePage(() => import('@/views/TrashView.vue')), meta: { breadcrumbs: [{ titleKey: 'shell.nav.trash' }] } },
  { path: '/analytics', redirect: ({query}) => {
    const {sessionId, fromMs, toMs, sourceReport} = query
    return typeof sessionId === 'string' && sessionId
      ? {name: 'archive-live-session', params: {id: sessionId}, query: {fromMs, toMs, sourceReport}}
      : {path: '/operations-analytics', query: {}}
  } },
  { path: '/operations-analytics', component: routePage(() => import('@/views/OperationsAnalyticsView.vue')), meta: { permissions: [PERMISSIONS.viewOperationsAnalytics], anyPermission: [PERMISSIONS.viewLiveArchives, PERMISSIONS.viewRecordings], breadcrumbs: [{ titleKey: 'shell.nav.operationsReports' }] } },
  { path: '/agent/:conversationId?', name: 'agent-chat', component: routePage(() => import('@/views/AgentView.vue')), meta: { permissions: [PERMISSIONS.useAgent], fillViewport: true, breadcrumbs: [{ titleKey: 'shell.nav.agent' }] } },
  { path: '/account', component: routePage(() => import('@/views/AccountView.vue')), meta: { breadcrumbs: [{ titleKey: 'shell.nav.account' }] } },
  { path: '/admin/targets', component: routePage(() => import('@/views/TargetsView.vue')), meta: { permissions: [PERMISSIONS.manageArchiveCollection], breadcrumbs: [{ titleKey: 'shell.nav.management' }, { titleKey: 'shell.nav.targets' }] } },
  { path: '/admin/accounts', component: routePage(() => import('@/views/AccountsView.vue')), meta: { admin: true, breadcrumbs: [{ titleKey: 'shell.nav.management' }, { titleKey: 'shell.nav.accounts' }] } },
  { path: '/admin/users', component: routePage(() => import('@/views/UsersView.vue')), meta: { admin: true, breadcrumbs: [{ titleKey: 'shell.nav.management' }, { titleKey: 'shell.nav.users' }] } },
  { path: '/admin/clips', component: routePage(() => import('@/views/ClipManagementView.vue')), meta: { permissions: [PERMISSIONS.manageClips], breadcrumbs: [{ titleKey: 'shell.nav.management' }, { titleKey: 'shell.nav.clipManagement' }] } },
  { path: '/admin/trash', component: routePage(() => import('@/views/TrashView.vue')), props: { management: true }, meta: { anyPermissionGroup: [[PERMISSIONS.manageClips], [PERMISSIONS.manageRecordings], [PERMISSIONS.purgeRecordings], [PERMISSIONS.viewLiveArchives, PERMISSIONS.purgeLiveArchives]], breadcrumbs: [{ titleKey: 'shell.nav.management' }, { titleKey: 'shell.nav.trashManagement' }] } },
  { path: '/admin/storage', component: routePage(() => import('@/views/StorageView.vue')), meta: { admin: true, breadcrumbs: [{ titleKey: 'shell.nav.management' }, { titleKey: 'shell.nav.storage' }] } },
  { path: '/admin/workers', component: routePage(() => import('@/views/WorkersView.vue')), meta: { admin: true, breadcrumbs: [{ titleKey: 'shell.nav.management' }, { titleKey: 'shell.nav.workers' }] } },
  { path: '/admin/worker-tasks', component: routePage(() => import('@/views/WorkerTasksView.vue')), meta: { admin: true, breadcrumbs: [{ titleKey: 'shell.nav.management' }, { titleKey: 'shell.nav.workerTasks' }] } },
  { path: '/admin/server-logs', component: routePage(() => import('@/views/ServerLogsView.vue')), meta: { admin: true, fillViewport: true, breadcrumbs: [{ titleKey: 'shell.nav.management' }, { titleKey: 'shell.nav.serverLogs' }] } },
  { path: '/admin/settings', component: routePage(() => import('@/views/SettingsView.vue')), meta: { admin: true, breadcrumbs: [{ titleKey: 'shell.nav.management' }, { titleKey: 'shell.nav.settings' }] } },
  { path: '/:pathMatch(.*)*', redirect: '/' },
]

export function createAppRouter(history: RouterHistory = createWebHistory(), routes = applicationRoutes): Router
{
  const router = createRouter({ history, routes, scrollBehavior: () => ({ top: 0 }) })

  router.beforeEach(async to =>
  {
    if (to.path === '/operations-analytics' && typeof to.query.aiTurn === 'string' && to.query.aiTurn)
    {
      return { name: 'agent-chat', query: { legacy: to.query.aiTurn }, replace: true }
    }
    if (to.name === 'shared-clip' && 'pwd' in to.query)
    {
      const { pwd, ...query } = to.query
      keepSharePassword(to.path, pwd)
      const target = { path: to.path, query, hash: to.hash, replace: true }
      if (window.location.pathname === to.path && new URLSearchParams(window.location.search).has('pwd'))
      {
        window.history.replaceState(window.history.state, '', router.resolve(target).href)
      }
      return target
    }
    const auth = useAuthStore()
    if (!auth.ready) { await auth.bootstrap() }
    return sessionRedirect(to, auth)
  })

  router.afterEach((to, from, failure) =>
  {
    if (failure || from === START_LOCATION || to.path === from.path || to.meta.public) { return }
    const auth = useAuthStore()
    if (auth.user) { void refreshRouteSession(router, auth) }
  })
  return router
}

export default createAppRouter()
