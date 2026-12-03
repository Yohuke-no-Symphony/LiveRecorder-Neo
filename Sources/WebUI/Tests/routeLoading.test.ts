// @vitest-environment jsdom
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, disposePinia, setActivePinia, type Pinia } from 'pinia'
import { createMemoryHistory, type RouteRecordRaw } from 'vue-router'
import { defineComponent, h, type Component } from 'vue'
import { createVuetify } from 'vuetify'
import { VBreadcrumbs } from 'vuetify/components/VBreadcrumbs'
import App from '../src/App.vue'
import ClipsView from '../src/views/ClipsView.vue'
import applicationRouter, { createAppRouter } from '../src/router'
import { routePage } from '../src/router/routePage'
import { useAuthStore } from '../src/stores/auth'
import { AuthAPI } from '../src/apis/AuthAPI'
import { ApiError } from '../src/apis/APIBase'
import { usePreferencesStore } from '../src/stores/preferences'
import { takeSharePassword } from '../src/utilities/sharePassword'
import { LiveArchiveAPI } from '../src/apis/LiveArchiveAPI'
import { ArchiveSnapshotsAPI } from '../src/apis/ArchiveSnapshotsAPI'
import { MediaAPI } from '../src/apis/MediaAPI'
import { i18n } from '../src/plugins/i18n'
import type { UserSession } from '../src/models/auth'
import type { Clip } from '../src/models/media'

function deferred<T>()
{
  let resolve!: (value: T) => void
  let reject!: (reason: Error) => void
  const promise = new Promise<T>((pass, fail) => { resolve = pass; reject = fail })
  return { promise, resolve, reject }
}

const container = { template: '<div><slot/></div>' }
const stubs = {
  VApp: container, VMain: container, VAppBar: container, VNavigationDrawer: container, VList: container,
  VListItem: { props: ['to', 'title'], template: '<router-link v-if="to" :to="to">{{ title }}</router-link>' },
  VBtn: { template: '<button><slot/></button>' }, VAlert: { template: '<div role="alert"><slot/><slot name="append"/></div>' },
  VCard: container, VProgressCircular: true, VSkeletonLoader: true, VSpacer: true, VMenu: true, VIcon: true,
  VSnackbar: true, VAppBarNavIcon: true, AppBrand: true, AppLanguageMenu: true, UserAvatar: true, StorageBar: true,
  ConfirmDialog: true, ClipPreviewDialog: true,
}
let pinia: Pinia
let wrapper: VueWrapper
let session: ReturnType<typeof deferred<UserSession>>
beforeEach(() =>
{
  vi.stubGlobal('localStorage', { getItem: () => null, setItem: vi.fn(), removeItem: vi.fn() })
  vi.stubGlobal('matchMedia', () => ({ matches: false, addEventListener() {}, removeEventListener() {} }))
  vi.stubGlobal('scrollTo', vi.fn())
  pinia = createPinia()
  setActivePinia(pinia)
  const auth = useAuthStore()
  auth.ready = true
  auth.user = { id: 'viewer', displayName: '观众', email: '', status: 'Active', role: 'User', permissions: ['recordings.view'] }
  session = deferred<UserSession>()
  vi.spyOn(AuthAPI, 'me').mockReturnValue(session.promise)
  vi.spyOn(MediaAPI, 'storage').mockResolvedValue([])
})
afterEach(() =>
{
  wrapper?.unmount()
  disposePinia(pinia)
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

async function openApp(loadClips: () => Promise<{ default: typeof ClipsView }>, trashPage?: Component)
{
  const routes = applicationRouter.options.routes.map(record =>
  {
    switch (record.path)
    {
      case '/': return { ...record, component: { template: '<h1>录播库旧正文</h1>' } }
      case '/clips': return { ...record, component: routePage(loadClips) }
      case '/jobs': return { ...record, component: { template: '<h1>任务正文</h1>' } }
      case '/login': return { ...record, component: { template: '<h1>登录</h1>' } }
      case '/trash':
      case '/admin/trash': return trashPage ? { ...record, component: trashPage } : record
      default: return record
    }
  }) as RouteRecordRaw[]
  const router = createAppRouter(createMemoryHistory(), routes)
  await router.push('/')
  wrapper = mount(App, { global: { plugins: [pinia, router, i18n, createVuetify({ components: { VBreadcrumbs } })], stubs } })
  return router
}

it('分包、会话和切片请求依次挂起时，导航先完成，真实页面接管区块占位', async () =>
{
  const chunk = deferred<{ default: typeof ClipsView }>()
  const clips = deferred<Clip[]>()
  vi.spyOn(MediaAPI, 'clips').mockReturnValue(clips.promise)
  const router = await openApp(() => chunk.promise)
  await wrapper.get('a[href="/clips"]').trigger('click')
  await flushPromises()
  expect(router.currentRoute.value.path).toBe('/clips')
  expect(wrapper.get('.v-breadcrumbs [aria-current="page"]').text()).toBe('我的切片')
  expect(wrapper.get('h1').text()).toBe('我的切片')
  expect(wrapper.text()).not.toContain('录播库旧正文')
  expect(wrapper.find('.content-spinner[aria-busy="true"]').exists()).toBe(true)

  chunk.resolve({ default: ClipsView })
  await flushPromises()
  expect(MediaAPI.clips).toHaveBeenCalledTimes(1)
  expect(wrapper.find('.media-grid .video-card-cover').exists()).toBe(true)
  expect(wrapper.text()).not.toContain('暂无切片')
  clips.resolve([])
  await flushPromises()
  expect(wrapper.text()).toContain('暂无切片')
  session.reject(new Error('临时断线'))
  await flushPromises()
  expect(router.currentRoute.value.path).toBe('/clips')
})

it('连续切页、后退与前进时隔离迟到的分包错误，失败页可原地重试', async () =>
{
  const chunk = deferred<{ default: typeof ClipsView }>()
  const load = vi.fn().mockReturnValueOnce(chunk.promise).mockRejectedValueOnce(new Error('网络中断'))
    .mockResolvedValue({ default: ClipsView })
  vi.spyOn(MediaAPI, 'clips').mockResolvedValue([])
  const router = await openApp(load)
  await router.push('/clips')
  await router.push('/jobs')
  chunk.reject(new Error('迟到的错误'))
  await flushPromises()
  expect(wrapper.get('h1').text()).toBe('任务正文')
  expect(wrapper.find('[role="alert"]').exists()).toBe(false)
  router.back()
  await vi.waitFor(() => expect(wrapper.get('[role="alert"]').text()).toContain('页面加载失败'))
  await wrapper.get('[role="alert"] button').trigger('click')
  await flushPromises()
  expect(wrapper.text()).toContain('暂无切片')
  router.forward()
  await vi.waitFor(() => expect(wrapper.get('h1').text()).toBe('任务正文'))
  expect(AuthAPI.me).toHaveBeenCalledTimes(1)
})

it('后台复核发现登录过期时使用用户当前停留的地址回跳', async () =>
{
  const chunk = deferred<{ default: typeof ClipsView }>()
  const router = await openApp(() => chunk.promise)
  await router.push('/clips')
  await router.push('/jobs?state=active')
  session.resolve({ user: null, csrfToken: 'anonymous' })
  await vi.waitFor(() => expect(router.currentRoute.value.path).toBe('/login'))
  expect(router.currentRoute.value.query.returnTo).toBe('/jobs?state=active')
  chunk.resolve({ default: ClipsView })
  await flushPromises()
  expect(wrapper.get('h1').text()).toBe('登录')
})

it('同步宿主透传回收站模式，查询更新保留实例，服务器撤权后退出管理页', async () =>
{
  let mounts = 0
  const trash = defineComponent({
    props: { management: Boolean },
    setup(props)
    {
      mounts++
      return () => h('h1', props.management ? '管理列表' : '个人列表')
    },
  })
  const auth = useAuthStore()
  auth.user!.permissions.push('clips.manage')
  vi.spyOn(AuthAPI, 'permissions').mockResolvedValue([])
  const router = await openApp(async () => ({ default: ClipsView }), routePage(async () => ({ default: trash })))
  await router.push('/trash')
  await flushPromises()
  expect(wrapper.get('h1').text()).toBe('个人列表')
  await router.push('/admin/trash')
  await router.push('/admin/trash?kind=Clip')
  await flushPromises()
  expect(wrapper.get('h1').text()).toBe('管理列表')
  expect(mounts).toBe(2)
  session.resolve({ user: { ...auth.user!, permissions: ['recordings.view'] }, csrfToken: 'current' })
  await vi.waitFor(() => expect(router.currentRoute.value.path).toBe('/'))
  expect(wrapper.get('h1').text()).toBe('录播库旧正文')
})

it('分享请求先返回 401 时保留净化过的回跳地址，并隔离迟到的旧身份', async () =>
{
  const formerUser = useAuthStore().user!
  vi.mocked(AuthAPI.me).mockReturnValueOnce(session.promise).mockResolvedValue({ user: null, csrfToken: 'guest' })
  vi.spyOn(AuthAPI, 'setupStatus').mockResolvedValue({ installed: true, requiresToken: false })
  vi.spyOn(usePreferencesStore(), 'refreshDefaults').mockResolvedValue()
  vi.spyOn(AuthAPI, 'providers').mockResolvedValue([])
  vi.spyOn(MediaAPI, 'unlockSharedClip').mockRejectedValue(new ApiError(401, '登录过期'))
  const router = await openApp(async () => ({ default: ClipsView }))
  const path = '/shares/clips/sample/sample-token'
  await router.push(path + '?pwd=demo&at=1')
  await vi.waitFor(() => expect(router.currentRoute.value.path).toBe('/login'))
  expect(router.currentRoute.value.query.returnTo).toBe(path + '?at=1')
  expect(takeSharePassword(path)).toBe('demo')
  session.resolve({ user: formerUser, csrfToken: 'obsolete' })
  await flushPromises()
  expect(useAuthStore().user).toBeNull()
  expect(wrapper.get('h1').text()).toBe('登录')
})

it('主播档案切换页签时保留原头像与标题，平台快照慢请求只影响页签正文', async () =>
{
  const viewer = useAuthStore().user!
  viewer.permissions.push('archives.live.view', 'archives.snapshots.view')
  const streamers = deferred<Awaited<ReturnType<typeof LiveArchiveAPI.streamers>>>()
  const directory = vi.spyOn(LiveArchiveAPI, 'streamers').mockReturnValue(streamers.promise)
  const rows = [
    {id: 'first', roomId: 42, name: '同一位主播', uid: 12, avatarUrl: ''},
    {id: 'other', roomId: 43, name: '另一位主播', uid: 13, avatarUrl: ''},
  ]
  vi.spyOn(LiveArchiveAPI, 'sessions').mockResolvedValue([])
  const history = deferred<Awaited<ReturnType<typeof ArchiveSnapshotsAPI.snapshots>>>()
  vi.spyOn(ArchiveSnapshotsAPI, 'snapshots').mockReturnValue(history.promise)
  const router = await openApp(async () => ({default: ClipsView}))
  await router.push('/archives/streamers/first/live')
  await vi.waitFor(() => expect(wrapper.get('.content-loading[aria-label="直播场次"]').findAll('thead th')).toHaveLength(4))
  await router.push('/archives/streamers/first/overview')
  expect(wrapper.get('.archive-overview-grid').findAll('.content-card')).toHaveLength(6)
  await router.push('/archives/streamers/first/audience')
  expect(wrapper.findAll('.content-loading tbody')).toHaveLength(2)
  await router.push('/archives/streamers/first/videos')
  expect(wrapper.get('.media-grid').findAll('.cover')).toHaveLength(4)
  await router.push('/archives/streamers/first/live')
  streamers.resolve(rows)
  await vi.waitFor(() => expect(wrapper.get('.streamer-heading h1').text()).toBe('同一位主播'))
  const header = wrapper.get('.streamer-heading').element
  const avatar = wrapper.get('.streamer-heading user-avatar-stub').element
  const guards = router.getRoutes().find(record => record.name === 'archive-streamer-guards')!
  const guardChunk = deferred<{default: Component}>()
  router.addRoute('archive-streamer', {path: 'guards', name: guards.name, meta: guards.meta,
    props: true, component: routePage(() => guardChunk.promise)})
  await router.push('/archives/streamers/first/guards')
  expect(wrapper.get('.content-loading[aria-label="大航海"]').findAll('thead th').length).toBeGreaterThan(4)
  expect(ArchiveSnapshotsAPI.snapshots).not.toHaveBeenCalled()
  guardChunk.resolve(await import('../src/components/archives/ArchiveGuardSnapshots.vue'))
  await vi.waitFor(() => expect(ArchiveSnapshotsAPI.snapshots).toHaveBeenCalled())
  const table = wrapper.get('.content-loading[aria-label="大航海"]')
  expect(table.findAll('tbody tr')).toHaveLength(3)
  expect(table.find('.skeleton-block').exists()).toBe(true)
  expect(wrapper.find('.content-spinner').exists()).toBe(false)
  expect(wrapper.get('.streamer-heading').element).toBe(header)
  expect(wrapper.get('.streamer-heading user-avatar-stub').element).toBe(avatar)
  expect(directory).toHaveBeenCalledTimes(1)
  history.resolve({items: [], page: 1, pageSize: 20, total: 0})
  await router.push('/archives/streamers/other/live')
  await vi.waitFor(() => expect(wrapper.get('.streamer-heading h1').text()).toBe('另一位主播'))
})
