// @vitest-environment jsdom
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createVuetify } from 'vuetify'
import { VDataTable } from 'vuetify/components/VDataTable'
import { createPinia, disposePinia, type Pinia } from 'pinia'
import { createMemoryHistory, createRouter, type Router } from 'vue-router'
import { CollectionManagementAPI } from '../src/apis/CollectionManagementAPI'
import { ArchiveSnapshotsAPI } from '../src/apis/ArchiveSnapshotsAPI'
import { MediaAPI } from '../src/apis/MediaAPI'
import { PERMISSIONS } from '../src/models/auth'
import { defaultDataCollectionSettings, type CollectionAccount, type CollectionTarget, type DataCollectionSettings } from '../src/models/dataCollection'
import { i18n } from '../src/plugins/i18n'
import { useAuthStore } from '../src/stores/auth'
import TargetsView from '../src/views/TargetsView.vue'
import TargetCollectionFields from '../src/components/targets/TargetCollectionFields.vue'

let mounted: VueWrapper | undefined
let pinia: Pinia
let router: Router

function target(id: string, overrides: Partial<CollectionTarget> = {}): CollectionTarget
{
  return {
    id, roomId: 42, name: id, enabled: false, isMonitored: true, state: 'Idle', ...overrides,
    videoEnabled: overrides.videoEnabled ?? false, liveDataEnabled: overrides.liveDataEnabled ?? false,
  }
}

function account(id: string, userName: string): CollectionAccount
{
  return { id, userName, status: 'Valid' }
}

beforeEach(async () =>
{
  i18n.global.locale.value = 'zh-CN'
  vi.stubGlobal('matchMedia', () => ({ matches: false, addEventListener() {}, removeEventListener() {} }))
  vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} })
  pinia = createPinia()
  useAuthStore(pinia).user = { id: 'collector', displayName: '采集操作员', email: '', role: 'User', status: 'Active',
    permissions: [PERMISSIONS.manageArchiveCollection] }
  router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/admin/targets', component: TargetsView }] })
  await router.push('/admin/targets')
})

afterEach(() =>
{
  mounted?.unmount()
  mounted = undefined
  disposePinia(pinia)
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

function openTargets(): VueWrapper
{
  mounted = mount(TargetsView, {
    attachTo: document.body,
    global: {
      plugins: [i18n, pinia, router, createVuetify({ components: { VDataTable } })],
      stubs: {
        RouterLink: { template: '<a><slot /></a>' },
        VCard: { template: '<div><slot /></div>' }, VAvatar: true, VImg: true, VProgressCircular: true, VSkeletonLoader: true,
        VBtn: { props: ['disabled'], template: '<button :disabled="disabled"><slot /></button>' },
        VMenu: { data: () => ({ open: false }), template: '<div><slot name="activator" :props="{ onClick: () => open = !open }"/><div v-if="open" role="menu" @click="open = false"><slot/></div></div>' },
        VList: { template: '<div><slot/></div>' }, VListSubheader: { template: '<div><slot/></div>' },
        VListItem: { props: ['title', 'disabled'], template: '<button type="button" role="menuitem" :disabled="disabled">{{ title }}</button>' },
        VAlert: { template: '<div role="alert"><slot /><slot name="append" /></div>' },
        VDialog: { props: ['modelValue'], template: '<div v-if="modelValue" role="dialog"><slot/></div>' },
        VSelect: { name: 'VSelect', props: ['modelValue', 'label', 'items', 'disabled'], emits: ['update:modelValue'], template: '<label>{{label}}</label>' },
        VTextField: { props: ['modelValue', 'label', 'disabled'], emits: ['update:modelValue'], template: '<label>{{label}}<input :aria-label="label" :value="modelValue" :disabled="disabled" /></label>' },
        ConfirmDialog: true, StatusChip: true, VTabs: { template: '<nav><slot/></nav>' },
        VTab: { template: '<div><slot/></div>' },
        DataCollectionSettingsPanel: true, VProgressLinear: true,
        VSwitch: {
          props: ['modelValue', 'disabled'], emits: ['update:modelValue'],
          template: '<input type="checkbox" :checked="modelValue" :disabled="disabled" @change="$emit(\'update:modelValue\', $event.target.checked)" />',
        },
      },
    },
  })
  return mounted
}

it('录制账号按显示名排序，排序后仍对对应主播操作', async () =>
{
  const original = target('Zulu', { accountId: '1', quality: 10000, enabled: true, videoEnabled: true, liveDataEnabled: true })
  const smooth = target('Alpha', { accountId: '9', quality: 80 })
  const unmonitored = target('Excluded', { isMonitored: false })
  vi.spyOn(CollectionManagementAPI, 'targets').mockResolvedValueOnce([original, smooth, unmonitored])
    .mockResolvedValue([original, { ...smooth, enabled: true }, unmonitored])
  vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([account('1', 'Zulu 账号'), account('9', 'Alpha 账号')])
  const update = vi.spyOn(CollectionManagementAPI, 'updateCapture').mockResolvedValue({ ...smooth, enabled: true, videoEnabled: true })
  const wrapper = openTargets()
  await flushPromises()
  expect(wrapper.get('tbody').text()).not.toContain(unmonitored.name)
  expect(wrapper.get('tbody tr').text()).toContain('Zulu 账号')
  await wrapper.findAll('th').find(header => header.text() === '录制账号')!.trigger('click')
  expect(wrapper.get('tbody tr').text()).toContain('Alpha 账号')
  await wrapper.get('tbody tr input[type="checkbox"]').setValue(true)
  await flushPromises()
  expect(update).toHaveBeenCalledExactlyOnceWith(smooth.id, { videoEnabled: true })
  const quality = wrapper.findAll('th').find(header => header.text() === '清晰度')!
  await quality.trigger('click')
  expect(wrapper.get('tbody tr').text()).toContain('Alpha 账号')
  await quality.trigger('click')
  expect(wrapper.get('tbody tr').text()).toContain('Zulu 账号')
})

it('目标先返回便显示列表与数量，账号读取失败只重试账号', async () =>
{
  let finishTargets!: (targets: CollectionTarget[]) => void
  let rejectAccounts!: (error: Error) => void
  const targets = vi.spyOn(CollectionManagementAPI, 'targets').mockReturnValueOnce(new Promise(resolve => { finishTargets = resolve }))
  const accounts = vi.spyOn(CollectionManagementAPI, 'accounts')
    .mockReturnValueOnce(new Promise((_, reject) => { rejectAccounts = reject }))
    .mockResolvedValueOnce([account('42', '主账号')])
  const wrapper = openTargets()
  expect(wrapper.find('[role="status"][aria-busy="true"]').exists()).toBe(true)
  expect(wrapper.findAll('.stat-value').map(item => item.text())).toEqual(['', '', ''])
  expect(wrapper.text()).not.toContain(i18n.global.t('views.targets.empty'))

  finishTargets([target('目标A', { accountId: '42' })])
  await flushPromises()
  expect(wrapper.get('tbody').text()).toContain('目标A')
  expect(wrapper.get('tbody').text()).not.toContain(i18n.global.t('views.targets.default'))
  expect(wrapper.findAll('.stat-value').at(-1)?.text()).toBe('1')
  expect(wrapper.get('button[aria-label="编辑录制"]').element).toHaveProperty('disabled', true)
  rejectAccounts(new Error('读取账号失败'))
  await flushPromises()
  expect(wrapper.get('[role="alert"]').text()).toContain('读取账号失败')
  await wrapper.get('[role="alert"] button').trigger('click')
  await flushPromises()
  expect(targets).toHaveBeenCalledTimes(1)
  expect(accounts).toHaveBeenCalledTimes(2)
  expect(wrapper.get('tbody').text()).toContain('主账号')
  expect(wrapper.get('button[aria-label="编辑录制"]').element).toHaveProperty('disabled', false)
})

it('目标失败时隐藏统计和空态，重试确认空结果后在轮询中保持', async () =>
{
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  const targets = vi.spyOn(CollectionManagementAPI, 'targets').mockRejectedValueOnce(new Error('读取目标失败'))
    .mockResolvedValueOnce([]).mockReturnValueOnce(new Promise(() => {}))
  const accounts = vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([])
  const wrapper = openTargets()
  await flushPromises()
  expect(wrapper.get('[role="alert"]').text()).toContain('读取目标失败')
  expect(wrapper.find('.stat-value').exists()).toBe(false)
  expect(wrapper.text()).not.toContain(i18n.global.t('views.targets.empty'))
  await wrapper.get('[role="alert"] button').trigger('click')
  await flushPromises()
  expect(accounts).toHaveBeenCalledTimes(1)
  expect(wrapper.text()).toContain(i18n.global.t('views.targets.empty'))

  await vi.advanceTimersByTimeAsync(10000)
  expect(targets).toHaveBeenCalledTimes(3)
  expect(wrapper.text()).toContain(i18n.global.t('views.targets.empty'))
  expect(wrapper.find('[aria-busy="true"]').exists()).toBe(false)
})

it('平台采集开关使用独立接口，平台独立目标不链接到录播库', async () =>
{
  const onlyPlatform = target('平台主播', { isMonitored: false, dataCollectionEnabled: true })
  vi.spyOn(CollectionManagementAPI, 'targets').mockResolvedValueOnce([onlyPlatform]).mockResolvedValue([])
  vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([])
  const platform = vi.spyOn(ArchiveSnapshotsAPI, 'setCollection').mockResolvedValue({ enabled: false, jobs: [] })
  const recording = vi.spyOn(MediaAPI, 'updateStreamer')
  const wrapper = openTargets()
  await flushPromises()
  expect(wrapper.get('tbody').text()).toContain('平台主播')
  expect(wrapper.find('tbody a').exists()).toBe(false)
  await wrapper.get('tbody input[aria-label="为平台主播启用平台采集"]').setValue(false)
  await flushPromises()
  expect(platform).toHaveBeenCalledExactlyOnceWith(onlyPlatform.id, false)
  expect(recording).not.toHaveBeenCalled()
  expect(wrapper.text()).toContain('暂无采集目标')
})

it('平台独立目标可分别开启录像和直播数据，列表仅提交变化字段', async () =>
{
  let current = target('平台主播', {isMonitored: false, dataCollectionEnabled: true})
  vi.spyOn(CollectionManagementAPI, 'targets').mockResolvedValue([current])
  vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([])
  const update = vi.spyOn(CollectionManagementAPI, 'updateCapture').mockImplementation(async (_id, patch) =>
  { current = {...current, ...patch}; return current })
  const legacy = vi.spyOn(MediaAPI, 'updateStreamer')
  const wrapper = openTargets()
  await flushPromises()
  expect(wrapper.find('button[aria-label="编辑录制"]').exists()).toBe(true)
  await wrapper.get('input[aria-label="为平台主播启用录像采集"]').setValue(true)
  await flushPromises()
  await wrapper.get('input[aria-label="为平台主播启用直播数据采集"]').setValue(true)
  await flushPromises()
  expect(update.mock.calls).toEqual([[current.id, {videoEnabled: true}], [current.id, {liveDataEnabled: true}]])
  expect(legacy).not.toHaveBeenCalled()
  expect(wrapper.get<HTMLInputElement>('input[aria-label="为平台主播启用录像采集"]').element.checked).toBe(true)
  expect(wrapper.get<HTMLInputElement>('input[aria-label="为平台主播启用直播数据采集"]').element.checked).toBe(true)
  expect(wrapper.get<HTMLInputElement>('input[aria-label="为平台主播启用平台采集"]').element.checked).toBe(true)
})

it('编辑账号不会覆盖继承值和弹窗打开后的并发开关变更', async () =>
{
  vi.useFakeTimers({toFake: ['setTimeout', 'clearTimeout']})
  const initial = target('主播', {videoEnabled: true, liveDataEnabled: true, dataCollectionEnabled: true, recordDanmu: null, quality: null, segmentBytes: null})
  const concurrent = {...initial, videoEnabled: false, liveDataEnabled: false, quality: 64}
  vi.spyOn(CollectionManagementAPI, 'targets').mockResolvedValueOnce([initial]).mockResolvedValue([concurrent])
  vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([account('account-2', '新账号')])
  const update = vi.spyOn(CollectionManagementAPI, 'updateCapture').mockResolvedValue({...concurrent, accountId: 'account-2'})
  const platform = vi.spyOn(ArchiveSnapshotsAPI, 'setCollection')
  const wrapper = openTargets()
  await flushPromises()
  await wrapper.get('button[aria-label="编辑录制"]').trigger('click')
  wrapper.findAllComponents({name: 'VSelect'}).find(select => select.props('label') === 'B站账号')!.vm.$emit('update:modelValue', 'account-2')
  await vi.advanceTimersByTimeAsync(10000)
  await flushPromises()
  await wrapper.get('[role="dialog"] form').trigger('submit')
  await flushPromises()
  expect(update).toHaveBeenCalledExactlyOnceWith(initial.id, {accountId: 'account-2'})
  expect(platform).not.toHaveBeenCalled()
  expect(wrapper.get<HTMLInputElement>('input[aria-label="为主播启用录像采集"]').element.checked).toBe(false)
  expect(wrapper.get<HTMLInputElement>('input[aria-label="为主播启用直播数据采集"]').element.checked).toBe(false)
})

it('编辑中部分保存成功后重试只补失败项，不重复写入已保存的录像开关', async () =>
{
  vi.useFakeTimers({toFake: ['setTimeout', 'clearTimeout']})
  const initial = target('主播', {videoEnabled: false, liveDataEnabled: true, dataCollectionEnabled: true, recordDanmu: null})
  const concurrent = {...initial, liveDataEnabled: false}
  vi.spyOn(CollectionManagementAPI, 'targets').mockResolvedValueOnce([initial]).mockResolvedValue([concurrent])
  vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([])
  const update = vi.spyOn(CollectionManagementAPI, 'updateCapture').mockResolvedValue({...initial, videoEnabled: true})
  const platform = vi.spyOn(ArchiveSnapshotsAPI, 'setCollection').mockRejectedValueOnce(new Error('平台保存失败'))
    .mockResolvedValue({enabled: false, jobs: []})
  const wrapper = openTargets()
  await flushPromises()
  await wrapper.get('button[aria-label="编辑录制"]').trigger('click')
  const fields = wrapper.getComponent(TargetCollectionFields)
  fields.vm.$emit('update:videoEnabled', true)
  fields.vm.$emit('update:dataCollectionEnabled', false)
  await wrapper.get('[role="dialog"] form').trigger('submit')
  await flushPromises()
  expect(wrapper.text()).toContain('平台保存失败')
  await vi.advanceTimersByTimeAsync(10000)
  await flushPromises()
  await wrapper.get('[role="dialog"] form').trigger('submit')
  await flushPromises()
  expect(update).toHaveBeenCalledExactlyOnceWith(initial.id, {videoEnabled: true})
  expect(platform).toHaveBeenCalledTimes(2)
  expect(wrapper.get<HTMLInputElement>('input[aria-label="为主播启用录像采集"]').element.checked).toBe(false)
  expect(wrapper.get<HTMLInputElement>('input[aria-label="为主播启用直播数据采集"]').element.checked).toBe(false)
})

it('编辑未作修改时不发送任何写请求', async () =>
{
  vi.spyOn(CollectionManagementAPI, 'targets').mockResolvedValue([target('主播', {videoEnabled: true, liveDataEnabled: true, recordDanmu: null})])
  vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([])
  const capture = vi.spyOn(CollectionManagementAPI, 'updateCapture')
  const platform = vi.spyOn(ArchiveSnapshotsAPI, 'setCollection')
  const wrapper = openTargets()
  await flushPromises()
  await wrapper.get('button[aria-label="编辑录制"]').trigger('click')
  await wrapper.get('[role="dialog"] form').trigger('submit')
  await flushPromises()
  expect(capture).not.toHaveBeenCalled()
  expect(platform).not.toHaveBeenCalled()
  expect(wrapper.find('[role="dialog"]').exists()).toBe(false)
})

it('仅采集设置页签显示同行保存按钮，并提交关联表单', async () =>
{
  vi.spyOn(CollectionManagementAPI, 'targets').mockResolvedValue([])
  vi.spyOn(CollectionManagementAPI, 'accounts').mockResolvedValue([])
  let resolveSettings!: (value: DataCollectionSettings) => void
  vi.spyOn(CollectionManagementAPI, 'settings').mockReturnValue(new Promise(resolve => { resolveSettings = resolve }))
  let finishSave!: (value: DataCollectionSettings) => void
  const update = vi.spyOn(CollectionManagementAPI, 'updateSettings').mockReturnValue(new Promise(resolve => { finishSave = resolve }))
  const refresh = vi.spyOn(CollectionManagementAPI, 'refresh')
  const wrapper = openTargets()
  await flushPromises()
  expect(wrapper.find('.collection-tabs button[type="submit"]').exists()).toBe(false)

  await router.replace({ query: { tab: 'settings' } })
  await flushPromises()
  const button = wrapper.get<HTMLButtonElement>('.collection-tabs button[type="submit"]')
  expect(button.text()).toBe('保存')
  expect(button.element.disabled).toBe(true)
  const settings = defaultDataCollectionSettings()
  resolveSettings(settings)
  await flushPromises()
  const form = wrapper.get<HTMLFormElement>('form').element
  expect(button.element.form).toBe(form)
  expect([...form.elements].filter(element => element instanceof HTMLButtonElement && element.type === 'submit')).toEqual([button.element])
  expect(button.element.disabled).toBe(false)

  form.requestSubmit()
  await flushPromises()
  expect(update).toHaveBeenCalledExactlyOnceWith(settings)
  expect(refresh).not.toHaveBeenCalled()
  expect(button.element.disabled).toBe(true)
  finishSave(settings)
  await flushPromises()
  expect(button.element.disabled).toBe(false)
  expect(wrapper.text()).toContain('设置已保存')
})

it('打开批量菜单后才可选择采集，使用已保存设置并阻止重复提交', async () =>
{
  await router.replace({ query: { tab: 'settings' } })
  vi.spyOn(CollectionManagementAPI, 'settings').mockResolvedValue(defaultDataCollectionSettings())
  const update = vi.spyOn(CollectionManagementAPI, 'updateSettings')
  let finish!: (value: { queued: number; skipped: number }) => void
  const refresh = vi.spyOn(CollectionManagementAPI, 'refresh').mockReturnValue(new Promise(resolve => { finish = resolve }))
  const wrapper = openTargets()
  await flushPromises()
  const buttons = wrapper.findAll<HTMLButtonElement>('.collection-tab-actions button')
  expect(buttons.map(button => button.text())).toEqual(['批量采集', '保存'])
  await buttons[0]!.trigger('click')
  expect(refresh).not.toHaveBeenCalled()
  const items = wrapper.findAll<HTMLButtonElement>('[role="menuitem"]')
  expect(items.map(item => item.text())).toEqual(['全部采集', '粉丝数', '粉丝牌', '大航海', '投稿视频'])
  expect(items.filter(item => item.element.disabled).map(item => item.text())).toEqual(['粉丝数', '投稿视频'])
  items[0]!.element.click()
  items[0]!.element.click()
  await flushPromises()
  expect(update).not.toHaveBeenCalled()
  expect(refresh).toHaveBeenCalledExactlyOnceWith(undefined)
  expect(buttons.every(button => button.element.disabled)).toBe(true)
  finish({ queued: 4, skipped: 2 })
  await flushPromises()
  expect(wrapper.text()).toContain('已排队 4 项，跳过 2 项。')
  expect(buttons.every(button => !button.element.disabled)).toBe(true)
})

it('先保存草稿，再按新启用的类型采集，表单无效或保存失败时不采集', async () =>
{
  await router.replace({ query: { tab: 'settings' } })
  const initial = defaultDataCollectionSettings()
  vi.spyOn(CollectionManagementAPI, 'settings').mockResolvedValue(initial)
  const edited = { ...initial, followersEnabled: true }
  const update = vi.spyOn(CollectionManagementAPI, 'updateSettings')
    .mockRejectedValueOnce(new Error('保存失败')).mockResolvedValueOnce(edited)
  const refresh = vi.spyOn(CollectionManagementAPI, 'refresh').mockResolvedValue({ queued: 0, skipped: 0 })
  const wrapper = openTargets()
  await flushPromises()
  const fields = wrapper.getComponent({ name: 'DataCollectionSettingsPanel' })
  fields.vm.$emit('update:modelValue', edited)
  await flushPromises()
  const button = wrapper.get<HTMLButtonElement>('.collection-tab-actions button[type="button"]')
  expect(button.text()).toBe('保存并采集')
  async function chooseFollowers()
  {
    await button.trigger('click')
    const item = wrapper.findAll<HTMLButtonElement>('[role="menuitem"]').find(item => item.text() === '粉丝数')!
    expect(item.element.disabled).toBe(false)
    await item.trigger('click')
    await flushPromises()
  }
  const browserValidation = vi.spyOn(wrapper.get<HTMLFormElement>('form').element, 'reportValidity').mockReturnValue(false)
  await chooseFollowers()
  expect(update).not.toHaveBeenCalled()
  expect(refresh).not.toHaveBeenCalled()
  browserValidation.mockRestore()

  await chooseFollowers()
  expect(update).toHaveBeenCalledExactlyOnceWith(edited)
  expect(refresh).not.toHaveBeenCalled()
  expect(wrapper.text()).toContain('保存失败')

  await chooseFollowers()
  expect(update).toHaveBeenCalledTimes(2)
  expect(refresh).toHaveBeenCalledExactlyOnceWith('followers')
  expect(refresh.mock.invocationCallOrder[0]).toBeGreaterThan(update.mock.invocationCallOrder[1]!)
  expect(button.text()).toBe('批量采集')
  expect(wrapper.text()).toContain('暂无可采集的目标或类型。')
})
