// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createVuetify } from 'vuetify'
import { VSwitch } from 'vuetify/components/VSwitch'
import ArchiveCollectionPanel from '../src/components/archives/ArchiveCollectionPanel.vue'
import type { ArchiveCollectionStatus } from '../src/models/archiveSnapshots'
import { PERMISSIONS } from '../src/models/auth'
import { useAuthStore } from '../src/stores/auth'
import { i18n } from '../src/plugins/i18n'

const api = vi.hoisted(() => ({ collection: vi.fn(), setAutomaticCollection: vi.fn(), refresh: vi.fn() }))
vi.mock('../src/apis/ArchiveSnapshotsAPI', () => ({ ArchiveSnapshotsAPI: api }))
const mounted: VueWrapper[] = []
const container = { template: '<div><slot /></div>' }
const stubs = {
  VCard: container, VCardText: container, VTable: { template: '<table><slot /></table>' },
  VAlert: { template: '<div><slot /><slot name="append" /></div>' }, VProgressLinear: true,
  VMenu: { template: '<div><slot name="activator" :props="{}" /><slot /></div>' }, VList: container,
  VListItem: { props: ['title', 'disabled'], template: '<button :disabled="disabled">{{ title }}</button>' },
  VBtn: { props: ['disabled', 'type'], template: '<button :disabled="disabled" :type="type || \'button\'"><slot /></button>' },
  VSwitch: { name: 'VSwitch', props: ['modelValue', 'disabled', 'loading'], emits: ['update:modelValue'],
    template: '<input type="checkbox" :checked="modelValue" :disabled="disabled" @change="$emit(\'update:modelValue\', $event.target.checked)" />' },
}
const kinds = ['Followers', 'Medals', 'Guards', 'VideoDirectory', 'VideoStatistics']
function status(enabled = true): ArchiveCollectionStatus
{
  return { enabled, jobs: kinds.map(kind => ({ kind, status: 'Idle', automaticEnabled: kind === 'Followers',
    observedAtUtc: null, dueAtUtc: kind === 'Followers' ? '2026-12-03T00:00:00Z' : null, error: null })) }
}
function deferred<T>()
{
  let resolve!: (value: T) => void
  const promise = new Promise<T>(accept => { resolve = accept })
  return { promise, resolve }
}
function render()
{
  const wrapper = mount(ArchiveCollectionPanel, { props: { streamerId: 'streamer', title: '采集任务', titleId: 'task-title' },
    global: { plugins: [i18n], stubs } })
  mounted.push(wrapper)
  return wrapper
}
beforeEach(() =>
{
  vi.resetAllMocks()
  setActivePinia(createPinia())
  useAuthStore().user = { id: 'operator', email: '', displayName: '', role: 'User', status: 'Active',
    permissions: [PERMISSIONS.manageArchiveCollection] }
  i18n.global.locale.value = 'zh-CN'
  api.collection.mockResolvedValue(status())
  api.refresh.mockResolvedValue(undefined)
})
afterEach(() =>
{
  mounted.splice(0).forEach(wrapper => wrapper.unmount())
  vi.useRealTimers()
  i18n.global.locale.value = 'zh-CN'
})

describe('主播分项自动采集', () =>
{
  it('五行保留各自已保存偏好，总开关关闭时仍可保存单项偏好', async () =>
  {
    const initial = status(false)
    api.collection.mockResolvedValue(initial)
    const wrapper = render()
    await flushPromises()
    expect(wrapper.findAll('tbody tr').map(row => row.attributes('data-collection-kind'))).toEqual(kinds)
    expect(wrapper.findAll<HTMLInputElement>('input[type="checkbox"]').map(input => input.element.checked)).toEqual([true, false, false, false, false])
    expect(wrapper.findAll('thead th')[1]!.text()).toBe('自动采集')
    expect(wrapper.get('tr[data-collection-kind="VideoStatistics"] input').attributes('disabled')).toBeUndefined()
    const saved = { ...initial, jobs: initial.jobs.map(job => job.kind === 'VideoStatistics' ? { ...job, automaticEnabled: true } : job) }
    api.setAutomaticCollection.mockResolvedValue(saved)
    await wrapper.get('tr[data-collection-kind="VideoStatistics"] input').setValue(true)
    await flushPromises()
    expect(api.setAutomaticCollection).toHaveBeenCalledWith('streamer', 'VideoStatistics', true, expect.any(AbortSignal))
    expect(wrapper.findAll<HTMLInputElement>('input[type="checkbox"]').map(input => input.element.checked)).toEqual([true, false, false, false, true])
    expect(wrapper.emitted('busy')).toEqual([[true], [false]])
  })

  it('关闭自动采集仍可手动刷新视频指标，master/global禁用继续禁止手动执行', async () =>
  {
    const initial = status()
    initial.jobs.find(job => job.kind === 'Guards')!.status = 'Disabled'
    api.collection.mockResolvedValue(initial)
    const wrapper = render()
    await flushPromises()
    const buttons = () => wrapper.findAll('button')
    const statistics = buttons().find(button => button.text() === i18n.global.t('views.targets.videoStatistics'))!
    expect(statistics.attributes('disabled')).toBeUndefined()
    await statistics.trigger('click')
    await flushPromises()
    expect(api.refresh).toHaveBeenCalledWith('streamer', 'VideoStatistics', expect.any(AbortSignal))
    expect(wrapper.get('[role="status"]').text()).toContain(i18n.global.t('views.targets.videoStatistics'))
    const guard = buttons().find(button => button.text() === i18n.global.t('archiveData.kinds.guards'))!
    expect(guard.attributes('disabled')).toBeDefined()
    await guard.trigger('click')
    expect(api.refresh).toHaveBeenCalledTimes(1)
  })

  it('保存失败保留已保存值并恢复操作', async () =>
  {
    api.setAutomaticCollection.mockRejectedValue(new Error('保存失败'))
    const wrapper = mount(ArchiveCollectionPanel, { props: { streamerId: 'streamer', title: '采集任务', titleId: 'task-title' },
      global: { plugins: [i18n, createVuetify({ components: { VSwitch } })], stubs: { ...stubs, VSwitch: false } } })
    mounted.push(wrapper)
    await flushPromises()
    await wrapper.get('tr[data-collection-kind="Medals"] input').setValue(true)
    await flushPromises()
    expect(wrapper.text()).toContain('保存失败')
    const switches = wrapper.findAllComponents({ name: 'VSwitch' })
    expect(switches[1]!.props('modelValue')).toBe(false)
    expect(wrapper.get<HTMLInputElement>('tr[data-collection-kind="Medals"] input').element.checked).toBe(false)
    expect(wrapper.get('tr[data-collection-kind="Medals"] input').attributes('disabled')).toBeUndefined()
    expect(wrapper.emitted('busy')).toEqual([[true], [false]])
  })

  it('写入开关前取消在途轮询，旧状态晚到不能覆盖保存结果', async () =>
  {
    vi.useFakeTimers()
    const wrapper = render()
    await flushPromises()
    const pendingPoll = deferred<ArchiveCollectionStatus>()
    api.collection.mockReturnValueOnce(pendingPoll.promise)
    await vi.advanceTimersByTimeAsync(5000)
    const pollSignal = api.collection.mock.calls[1]![1] as AbortSignal
    const saved = status()
    saved.jobs.find(job => job.kind === 'Guards')!.automaticEnabled = true
    api.setAutomaticCollection.mockResolvedValue(saved)
    await wrapper.get('tr[data-collection-kind="Guards"] input').setValue(true)
    await flushPromises()
    expect(pollSignal.aborted).toBe(true)
    pendingPoll.resolve(status())
    await flushPromises()
    expect(wrapper.get<HTMLInputElement>('tr[data-collection-kind="Guards"] input').element.checked).toBe(true)
  })

  it('切换主播取消旧写请求并丢弃晚到结果', async () =>
  {
    const wrapper = render()
    await flushPromises()
    const pendingWrite = deferred<ArchiveCollectionStatus>()
    api.setAutomaticCollection.mockReturnValueOnce(pendingWrite.promise)
    await wrapper.get('tr[data-collection-kind="Medals"] input').setValue(true)
    const signal = api.setAutomaticCollection.mock.calls[0]![3] as AbortSignal
    const next = status()
    next.jobs.find(job => job.kind === 'VideoDirectory')!.automaticEnabled = true
    api.collection.mockResolvedValue(next)
    await wrapper.setProps({ streamerId: 'next' })
    await flushPromises()
    expect(signal.aborted).toBe(true)
    pendingWrite.resolve(status())
    await flushPromises()
    expect(wrapper.get<HTMLInputElement>('tr[data-collection-kind="VideoDirectory"] input').element.checked).toBe(true)
    expect(wrapper.get('tr[data-collection-kind="Medals"] input').attributes('disabled')).toBeUndefined()
  })

  it('撤权时终止写入，表头与开关标签支持三语', async () =>
  {
    const wrapper = render()
    await flushPromises()
    for (const [language, header] of [['zh-CN', '自动采集'], ['en-US', 'Automatic collection'], ['ja-JP', '自動収集']] as const)
    {
      i18n.global.locale.value = language
      await flushPromises()
      expect(wrapper.findAll('thead th')[1]!.text()).toBe(header)
      expect(wrapper.get('tr[data-collection-kind="Followers"] input').attributes('aria-label')).toBe(
        i18n.global.t('archiveData.automaticFor', { kind: i18n.global.t('archiveData.kinds.followers') }))
    }
    api.setAutomaticCollection.mockReturnValueOnce(new Promise(() => {}))
    await wrapper.get('tr[data-collection-kind="Medals"] input').setValue(true)
    const signal = api.setAutomaticCollection.mock.calls[0]![3] as AbortSignal
    useAuthStore().user!.permissions = []
    await flushPromises()
    expect(signal.aborted).toBe(true)
    expect(wrapper.text()).toBe('')
  })

  it('关闭弹窗终止写入和轮询，并向调用方解除忙状态', async () =>
  {
    vi.useFakeTimers()
    const wrapper = render()
    await flushPromises()
    const pending = deferred<ArchiveCollectionStatus>()
    api.setAutomaticCollection.mockReturnValueOnce(pending.promise)
    await wrapper.get('tr[data-collection-kind="Medals"] input').setValue(true)
    const signal = api.setAutomaticCollection.mock.calls[0]![3] as AbortSignal
    wrapper.unmount()
    mounted.pop()
    expect(signal.aborted).toBe(true)
    expect(wrapper.emitted('busy')?.at(-1)).toEqual([false])
    pending.resolve(status())
    await flushPromises()
    await vi.advanceTimersByTimeAsync(15000)
    expect(api.collection).toHaveBeenCalledTimes(1)
  })
})
