// @vitest-environment jsdom
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createVuetify } from 'vuetify'
import { VDataTable } from 'vuetify/components/VDataTable'
import { AuthAPI } from '../src/apis/AuthAPI'
import { MediaAPI } from '../src/apis/MediaAPI'
import type { BilibiliAccount } from '../src/models/auth'
import type { Streamer } from '../src/models/media'
import { i18n } from '../src/plugins/i18n'
import TargetsView from '../src/views/TargetsView.vue'

let mounted: VueWrapper | undefined

function target(id: string, overrides: Partial<Streamer> = {}): Streamer
{
  return {
    id, createdAtUtc: '2026-11-13T00:00:00Z', uid: 42, roomId: 42, name: id, avatarUrl: '',
    enabled: false, isMonitored: true, isLive: false, state: 'Idle', ...overrides,
  }
}

function account(id: string, userName: string): BilibiliAccount
{
  return { id, userName, uid: 42, avatarUrl: '', status: 'Valid' }
}

beforeEach(() =>
{
  i18n.global.locale.value = 'zh-CN'
  vi.stubGlobal('matchMedia', () => ({ matches: false, addEventListener() {}, removeEventListener() {} }))
  vi.stubGlobal('ResizeObserver', class { observe() {} unobserve() {} disconnect() {} })
})

afterEach(() =>
{
  mounted?.unmount()
  mounted = undefined
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

function openTargets(): VueWrapper
{
  mounted = mount(TargetsView, {
    global: {
      plugins: [i18n, createVuetify({ components: { VDataTable } })],
      stubs: {
        RouterLink: { template: '<a><slot /></a>' },
        VCard: { template: '<div><slot /></div>' }, VAvatar: true, VImg: true, VProgressCircular: true, VSkeletonLoader: true,
        VBtn: { props: ['disabled'], template: '<button :disabled="disabled"><slot /></button>' },
        VAlert: { template: '<div role="alert"><slot /><slot name="append" /></div>' },
        VDialog: true, ConfirmDialog: true, StatusChip: true,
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
  const original = target('Zulu', { accountId: '1', quality: 10000, enabled: true })
  const smooth = target('Alpha', { accountId: '9', quality: 80 })
  const unmonitored = target('Excluded', { isMonitored: false })
  vi.spyOn(MediaAPI, 'streamers').mockResolvedValueOnce([original, smooth, unmonitored])
    .mockResolvedValue([original, { ...smooth, enabled: true }, unmonitored])
  vi.spyOn(AuthAPI, 'bilibiliAccounts').mockResolvedValue([account('1', 'Zulu 账号'), account('9', 'Alpha 账号')])
  const update = vi.spyOn(MediaAPI, 'updateStreamer').mockResolvedValue({ ...smooth, enabled: true })
  const wrapper = openTargets()
  await flushPromises()
  expect(wrapper.get('tbody').text()).not.toContain(unmonitored.name)
  expect(wrapper.get('tbody tr').text()).toContain('Zulu 账号')
  await wrapper.findAll('th').find(header => header.text() === '录制账号')!.trigger('click')
  expect(wrapper.get('tbody tr').text()).toContain('Alpha 账号')
  await wrapper.get('tbody tr input[type="checkbox"]').setValue(true)
  await flushPromises()
  expect(update).toHaveBeenCalledExactlyOnceWith(smooth.id, expect.objectContaining({ enabled: true, accountId: '9' }))
  const quality = wrapper.findAll('th').find(header => header.text() === '清晰度')!
  await quality.trigger('click')
  expect(wrapper.get('tbody tr').text()).toContain('Alpha 账号')
  await quality.trigger('click')
  expect(wrapper.get('tbody tr').text()).toContain('Zulu 账号')
})

it('目标先返回便显示列表与数量，账号读取失败只重试账号', async () =>
{
  let finishTargets!: (targets: Streamer[]) => void
  let rejectAccounts!: (error: Error) => void
  const targets = vi.spyOn(MediaAPI, 'streamers').mockReturnValueOnce(new Promise(resolve => { finishTargets = resolve }))
  const accounts = vi.spyOn(AuthAPI, 'bilibiliAccounts')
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
  const targets = vi.spyOn(MediaAPI, 'streamers').mockRejectedValueOnce(new Error('读取目标失败'))
    .mockResolvedValueOnce([]).mockReturnValueOnce(new Promise(() => {}))
  const accounts = vi.spyOn(AuthAPI, 'bilibiliAccounts').mockResolvedValue([])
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
