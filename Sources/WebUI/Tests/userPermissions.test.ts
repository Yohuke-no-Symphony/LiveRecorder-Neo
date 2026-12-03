// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, disposePinia, setActivePinia, type Pinia } from 'pinia'
import { defineComponent, h } from 'vue'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { createVuetify } from 'vuetify'
import { VDataTable } from 'vuetify/components/VDataTable'
import { AuthAPI } from '../src/apis/AuthAPI'
import { MediaAPI } from '../src/apis/MediaAPI'
import type { TrashEntry } from '../src/models/media'
import { useAuthStore } from '../src/stores/auth'
import type { PermissionDefinition, UserPermissions, UserProfile } from '../src/models/auth'
import type { ServerSettings } from '../src/models/settings'
import { i18n } from '../src/plugins/i18n'
import PermissionFields from '../src/components/common/PermissionFields.vue'
import RegistrationSettings from '../src/components/common/RegistrationSettings.vue'
import UsersView from '../src/views/UsersView.vue'
import TrashView from '../src/views/TrashView.vue'

const denied: UserPermissions = []
const definitions: PermissionDefinition[] = [
  ['recordings.view', 'recordings', 'viewRecordings'],
  ['recordings.download', 'recordings', 'downloadRecordings'],
  ['clips.create', 'recordings', 'createClips'],
  ['recordings.manage', 'recordings', 'manageRecordings'],
  ['recordings.configure', 'recordings', 'configureRecordings'],
  ['recordings.purge', 'recordings', 'purgeRecordings'],
  ['live-markers.upload', 'liveMarkers', 'uploadLiveMarkers'],
  ['live-markers.generate', 'liveMarkers', 'generateLiveMarkers'],
  ['live-markers.manage', 'liveMarkers', 'manageLiveMarkers'],
  ['analytics.view', 'analytics', 'viewAnalytics'],
].map(([id, group, label]) => ({ id: id!, group: group!, labelKey: `shell.permissions.${label}`, descriptionKey: null, icon: 'mdi-check', isDangerous: id === 'recordings.purge' || id === 'live-markers.manage', defaultGranted: false }))
const mounted: VueWrapper[] = []
const vuetify = createVuetify({ components: { VDataTable } })
let pinia: Pinia
let router: Router
const container = { template: '<div><slot /></div>' }
const switchField = defineComponent({
  props: ['modelValue', 'label', 'disabled'],
  emits: ['update:modelValue'],
  setup(props, { emit })
  {
    return () => h('label', [props.label, h('input', {
      type: 'checkbox', 'aria-label': props.label, checked: props.modelValue, disabled: props.disabled,
      onChange: (event: Event) => emit('update:modelValue', (event.target as HTMLInputElement).checked),
    })])
  },
})
const stubs = {
  VSwitch: switchField, VCard: container, VTab: container,
  VTabs: { name: 'VTabs', props: ['modelValue'], emits: ['update:modelValue'], template: '<div><slot /></div>' },
  VChip: container, VChipGroup: container, VAvatar: container, VIcon: true, VDivider: true,
  VTextField: true, VSnackbar: true, VMenu: true,
  VAlert: { template: '<div role="alert"><slot /></div>' },
  VBtn: { props: ['disabled', 'loading'], template: '<button :disabled="disabled || loading"><slot /></button>' },
  VDialog: { props: ['modelValue'], template: '<div v-if="modelValue" role="dialog"><slot /></div>' },
}

function user(permissions: UserPermissions = denied): UserProfile
{
  return { id: 'viewer', email: 'viewer@example.test', displayName: '观众', role: 'User', status: 'Active', permissions: [...permissions] }
}

function button(wrapper: VueWrapper, label: string)
{
  const result = wrapper.findAll('button').find(item => item.text() === label)
  if (!result) { throw new Error(`Missing button: ${label}`) }
  return result
}

beforeEach(async () =>
{
  vi.stubGlobal('localStorage', { getItem: () => null, setItem: vi.fn(), removeItem: vi.fn() })
  vi.stubGlobal('matchMedia', () => ({ matches: false, addEventListener() {}, removeEventListener() {} }))
  vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} })
  pinia = createPinia()
  setActivePinia(pinia)
  router = createRouter({ history: createMemoryHistory(), routes: [
    { path: '/', component: container },
    { path: '/users/:userId', name: 'user-profile', component: container },
  ] })
  await router.push('/')
  i18n.global.locale.value = 'zh-CN'
  useAuthStore().permissionDefinitions = definitions
})
afterEach(() =>
{
  mounted.splice(0).forEach(wrapper => wrapper.unmount())
  disposePinia(pinia)
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('独立权限与管理入口', () =>
{
  it('封禁需要确认，失败保留操作，成功更新状态并支持解封', async () =>
  {
    const profile = user()
    useAuthStore().user = { ...profile, id: 'admin', role: 'Admin' }
    vi.spyOn(AuthAPI, 'users').mockResolvedValue([profile])
    vi.spyOn(AuthAPI, 'invitations').mockResolvedValue([])
    const ban = vi.spyOn(AuthAPI, 'banUser').mockRejectedValueOnce(new Error('封禁失败')).mockResolvedValue({ ...profile, status: 'Disabled' })
    const unban = vi.spyOn(AuthAPI, 'unbanUser').mockResolvedValue(profile)
    const wrapper = mount(UsersView, { global: { plugins: [pinia, router, i18n, vuetify], stubs: {
      ...stubs, VList: container, VCardText: container,
      VMenu: { template: '<div><slot name="activator" :props="{}" /><slot /></div>' },
      VListItem: { props: ['title', 'disabled'], template: '<button :disabled="disabled">{{ title }}</button>' },
    } } })
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.get('a[href="/users/viewer"]').text()).toContain(profile.displayName)
    await button(wrapper, '封禁用户').trigger('click')
    expect(ban).not.toHaveBeenCalled()
    const confirmBan = wrapper.get('[role="dialog"]').findAll('button').find(item => item.text() === '封禁用户')!
    await confirmBan.trigger('click')
    await flushPromises()
    expect(wrapper.get('[role="dialog"]').text()).toContain('封禁失败')
    await confirmBan.trigger('click')
    await flushPromises()
    expect(ban).toHaveBeenLastCalledWith('viewer')
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
    expect(wrapper.find('tbody').text()).toContain('已封禁')
    await button(wrapper, '解封用户').trigger('click')
    const confirmUnban = wrapper.get('[role="dialog"]').findAll('button').find(item => item.text() === '解封用户')!
    await confirmUnban.trigger('click')
    await flushPromises()
    expect(unban).toHaveBeenCalledExactlyOnceWith('viewer')
    expect(wrapper.find('tbody').text()).not.toContain('已封禁')
  })

  it('当前管理员与待审核用户不提供封禁入口', async () =>
  {
    const admin = { ...user(), id: 'admin', role: 'Admin' as const }
    useAuthStore().user = admin
    vi.spyOn(AuthAPI, 'users').mockResolvedValue([admin, { ...user(), status: 'Pending' }])
    vi.spyOn(AuthAPI, 'invitations').mockResolvedValue([])
    const wrapper = mount(UsersView, { global: { plugins: [pinia, router, i18n, vuetify], stubs: {
      ...stubs, VList: container,
      VMenu: { template: '<div><slot name="activator" :props="{}" /><slot /></div>' },
      VListItem: { props: ['title'], template: '<button>{{ title }}</button>' },
    } } })
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.findAll('button').some(item => item.text() === '封禁用户')).toBe(false)
    expect(wrapper.text()).toContain('通过')
  })

  it('直播记录生成权限独立于上传和管理，只依赖录像观看权限', () =>
  {
    const auth = useAuthStore()
    auth.user = user(['recordings.view', 'live-markers.upload', 'live-markers.manage', 'analytics.view', 'analytics.generate'])
    expect(auth.canGenerateLiveMarkers).toBe(false)
    auth.user = user(['live-markers.generate'])
    expect(auth.canGenerateLiveMarkers).toBe(false)
    auth.user = user(['recordings.view', 'live-markers.generate'])
    expect(auth.canGenerateLiveMarkers).toBe(true)
    expect(auth.canUploadLiveMarkers).toBe(false)
    auth.user = { ...user(), role: 'Admin' }
    expect(auth.canGenerateLiveMarkers).toBe(true)
  })

  it('录像配置依赖录像观看权，统计读取依赖档案查看权', () =>
  {
    const auth = useAuthStore()
    auth.user = user(['recordings.view', 'recordings.manage', 'analytics.view'])
    expect([auth.canConfigureRecordings, auth.canViewAnalytics]).toEqual([false, false])
    auth.user = user(['recordings.configure', 'analytics.view'])
    expect([auth.canConfigureRecordings, auth.canViewAnalytics]).toEqual([false, false])
    auth.user = user(['recordings.view', 'recordings.configure'])
    expect([auth.canConfigureRecordings, auth.canViewAnalytics]).toEqual([true, false])
    auth.user = user(['archives.live.view', 'analytics.view'])
    expect([auth.canConfigureRecordings, auth.canViewAnalytics]).toEqual([false, true])
    auth.user = { ...user(), role: 'Admin' }
    expect([auth.canConfigureRecordings, auth.canViewAnalytics]).toEqual([true, true])
  })

  it.each(Array.from({ length: 8 }, (_, value) => [value] as const))('普通用户权限组合 %i 互不提升', value =>
  {
    const auth = useAuthStore()
    const permissions = ['recordings.view', 'archives.live.view', ...['recordings.manage', 'analytics.view', 'recordings.purge'].filter((_, index) => value & (1 << index))]
    auth.user = user([...permissions])
    expect(auth.canManageRecordings).toBe(permissions.includes('recordings.manage'))
    expect(auth.canViewAnalytics).toBe(permissions.includes('analytics.view'))
    expect(auth.canPurgeRecordings).toBe(permissions.includes('recordings.purge'))
    expect(auth.isAdmin).toBe(false)
  })

  it('直播场次、主播快照和录像分别用对应权限打开，清理和下载还需直播档案查看权', () =>
  {
    const auth = useAuthStore()
    auth.user = user(['recordings.view', 'recordings.download', 'recordings.purge'])
    expect(auth.canViewArchives).toBe(false)
    auth.user = user(['archives.snapshots.view', 'archives.live.download', 'archives.live.purge'])
    expect(auth.homePath).toBe('/archives')
    expect([auth.canViewArchiveSnapshots, auth.canViewLiveArchives, auth.canDownloadLiveArchives, auth.canPurgeLiveArchives]).toEqual([true, false, false, false])
    auth.user = user(['archives.live.view', 'archives.live.download', 'archives.live.purge'])
    expect([auth.canViewArchiveSnapshots, auth.canViewRecordings, auth.canDownloadLiveArchives, auth.canPurgeLiveArchives]).toEqual([false, false, true, true])
  })

  it('管理员始终全权，账号失效或登出后权限全部失效', () =>
  {
    const auth = useAuthStore()
    auth.user = { ...user(), role: 'Admin' }
    expect([auth.canManageRecordings, auth.canViewAnalytics, auth.canPurgeRecordings]).toEqual([true, true, true])
    auth.user = { ...auth.user, status: 'Disabled' }
    expect([auth.canManageRecordings, auth.canViewAnalytics, auth.canPurgeRecordings]).toEqual([false, false, false])
    auth.user = null
    expect([auth.canManageRecordings, auth.canViewAnalytics, auth.canPurgeRecordings]).toEqual([false, false, false])
  })

  it('新注册默认权限与单用户编辑复用同一控件，并以快照发出修改', async () =>
  {
    const defaults = [...denied]
    const settings = {
      registrationEnabled: true, registrationApprovalRequired: true, registrationInvitationRequired: true,
      registrationEmailVerificationRequired: true, defaultUserPermissions: defaults,
    } as ServerSettings
    const wrapper = mount(RegistrationSettings, { props: { modelValue: settings }, global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    expect(wrapper.findComponent(PermissionFields).exists()).toBe(true)
    await wrapper.get('input[aria-label="查看分析数据"]').setValue(true)
    expect(settings.defaultUserPermissions).toEqual(['analytics.view'])
    expect(defaults).toEqual(denied)
    expect(wrapper.text()).toContain('新注册用户默认权限')
  })

  it.each([
    [['recordings.manage'], true, false],
    [['recordings.purge'], false, true],
    [['recordings.manage', 'recordings.purge'], true, true],
  ] as const)('回收站恢复与彻删按钮独立授权 %j', async (permissions, restore, purge) =>
  {
    const auth = useAuthStore()
    auth.user = user([...permissions])
    const entry: TrashEntry = {
      id: 'entry', createdAtUtc: '2026-11-13T00:00:00Z', ownerId: 'other-user', kind: 'Session',
      entityId: 'recording', title: '回收录像', bytes: 42, purgeAtUtc: null, state: 'Active',
    }
    vi.spyOn(MediaAPI, 'trash').mockResolvedValue([entry])
    vi.spyOn(MediaAPI, 'storage').mockResolvedValue([])
    const wrapper = mount(TrashView, { props: { management: true }, global: { plugins: [pinia, i18n, vuetify], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.findAll('button').some(item => item.text() === '恢复')).toBe(restore)
    expect(wrapper.find('button[aria-label="彻底删除"]').exists()).toBe(purge)
    expect(wrapper.text()).toContain('不自动删除')
  })

  it('没有观看权时下载、切片和上传均不可用，仍可清理录像', () =>
  {
    const auth = useAuthStore()
    auth.user = user(['recordings.download', 'clips.create', 'live-markers.upload', 'recordings.manage'])
    expect([auth.canViewRecordings, auth.canDownloadRecordings, auth.canCreateClips, auth.canUploadLiveMarkers]).toEqual([false, false, false, false])
    expect(auth.canManageRecordings).toBe(true)
    expect(auth.homePath).toBe('/account')
    auth.user = user(['recordings.view', 'recordings.download', 'clips.create', 'live-markers.upload'])
    expect([auth.canViewRecordings, auth.canDownloadRecordings, auth.canCreateClips, auth.canUploadLiveMarkers]).toEqual([true, true, true, true])
    expect(auth.homePath).toBe('/')
  })

  it('通用权限面板渲染传入目录并保留未显示的授权', async () =>
  {
    const wrapper = mount(PermissionFields, { props: { modelValue: ['preserved.permission'], definitions: [{ ...definitions[0]!, id: 'future.permission' }] }, global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    await wrapper.get('input[aria-label="观看录像"]').setValue(true)
    expect(wrapper.emitted('update:modelValue')?.[0]).toEqual([['preserved.permission', 'future.permission']])
  })

  it('编辑用户不提前修改其权限，保存失败保留草稿并允许重试', async () =>
  {
    const profile = user()
    const auth = useAuthStore()
    auth.user = { ...user(), id: 'admin', role: 'Admin' }
    vi.spyOn(AuthAPI, 'users').mockResolvedValue([profile])
    vi.spyOn(AuthAPI, 'invitations').mockResolvedValue([])
    const save = vi.spyOn(AuthAPI, 'userPermissions').mockRejectedValueOnce(new Error('保存失败')).mockResolvedValue({ ...profile, permissions: ['recordings.purge'] })
    const wrapper = mount(UsersView, { global: { plugins: [pinia, router, i18n, vuetify], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    await button(wrapper, '权限').trigger('click')
    await wrapper.get('input[aria-label="彻底删除录像"]').setValue(true)
    expect(profile.permissions).toEqual(denied)
    expect(save).not.toHaveBeenCalled()
    await button(wrapper, '保存').trigger('click')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toBe('保存失败')
    expect(wrapper.get<HTMLInputElement>('input[aria-label="彻底删除录像"]').element.checked).toBe(true)
    await button(wrapper, '保存').trigger('click')
    await flushPromises()
    expect(save).toHaveBeenLastCalledWith('viewer', ['recordings.purge'])
    expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
  })

  it('用户和邀请可分别按表头排序，使用次数按数值比较', async () =>
  {
    const viewer = { ...user(), id: 'a', displayName: 'Alpha' }
    const admin = { ...user(), id: 'z', displayName: 'Zulu', role: 'Admin' as const }
    useAuthStore().user = admin
    vi.spyOn(AuthAPI, 'users').mockResolvedValue([admin, viewer])
    const invitation = { createdAtUtc: '2026-11-13T00:00:00Z', maxUses: 20, revoked: false }
    vi.spyOn(AuthAPI, 'invitations').mockResolvedValue([
      { ...invitation, id: 'many', usedCount: 12 },
      { ...invitation, id: 'few', usedCount: 2 },
    ])
    const wrapper = mount(UsersView, { global: { plugins: [pinia, router, i18n, vuetify], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    const userHeader = wrapper.findAll('th').find(header => header.text() === '用户')!
    await userHeader.trigger('click')
    expect(wrapper.get('tbody tr').text()).toContain('Alpha')
    await userHeader.trigger('click')
    expect(wrapper.get('tbody tr').text()).toContain('Zulu')

    wrapper.getComponent({ name: 'VTabs' }).vm.$emit('update:modelValue', 'invitations')
    await flushPromises()
    const usedHeader = wrapper.findAll('th').find(header => header.text() === '已使用')!
    await usedHeader.trigger('click')
    expect(wrapper.get('tbody tr').text()).toContain('2 / 20')
    expect(wrapper.get('tbody tr').text()).not.toContain('12 / 20')
  })
})
