// @vitest-environment jsdom
import {afterEach, beforeEach, expect, it, vi} from 'vitest'
import {flushPromises, mount} from '@vue/test-utils'
import {createPinia, setActivePinia} from 'pinia'
import ArchiveOverview from '../src/components/archives/ArchiveOverview.vue'
import {PERMISSIONS} from '../src/models/auth'
import {i18n} from '../src/plugins/i18n'
import {useAuthStore} from '../src/stores/auth'
import type {ArchiveOverview as Overview} from '../src/models/archiveOverview'
import {archiveDateRange} from '../src/utilities/archiveDates'

const {overview} = vi.hoisted(() => ({overview: vi.fn()}))
vi.mock('../src/apis/LiveArchiveAPI', () => ({LiveArchiveAPI: {overview}}))

const date = '2026-12-03'
const snapshot: Overview = {
  days: 7, timeZone: 'Asia/Shanghai', startDate: '2026-11-27', endDate: date,
  fromUtc: '2026-11-26T16:00:00Z', toUtc: '2026-12-03T03:00:00Z',
  live: {sessionCount: 1, durationMs: 20000, daily: [{date, sessionCount: 0, durationMs: 20000}]},
  platform: {followers: null, guards: null, medals: null, videos: {publishedCount: 0, directoryObservedAtUtc: null,
    coverageFromUtc: null, directoryComplete: true, isRangeCovered: true},
    daily: [{date, followers: null, medalAudience: null, medalCovered: null, medalHolders: null, guardMembers: null, publishedVideos: 0}]},
}
const stubs = {
  VBtnToggle: {props: ['modelValue'], emits: ['update:modelValue'], template: '<div><slot/></div>'},
  VBtn: {template: '<button><slot/></button>'},
  ArchiveOverviewMetric: {props: ['value', 'title', 'points'], template: '<article>{{ title }} {{ value ?? "—" }}</article>'},
  ContentLoading: true,
}
beforeEach(() => {
  setActivePinia(createPinia())
  i18n.global.locale.value = 'zh-CN'
  useAuthStore().user = {id: 'viewer', displayName: '', email: '', role: 'User', status: 'Active', permissions: [PERMISSIONS.viewLiveArchives]}
})
afterEach(() => vi.resetAllMocks())

it('按浏览器时区请求近期数据，权限或周期变化时抛弃旧结果', async () => {
  overview.mockResolvedValue(snapshot)
  const wrapper = mount(ArchiveOverview, {props: {streamerId: 's1'}, global: {plugins: [i18n], stubs}})
  try {
    await flushPromises()
    expect(overview).toHaveBeenCalledWith('s1', 7, Intl.DateTimeFormat().resolvedOptions().timeZone, expect.any(AbortSignal))
    expect(wrapper.findAll('article').map(item => item.text())).toEqual(['开播场次 1', '直播时长 20000'])
    let resolveOld!: (data: Overview) => void
    overview.mockImplementationOnce(() => new Promise<Overview>(resolve => { resolveOld = resolve }))
    wrapper.getComponent(stubs.VBtnToggle).vm.$emit('update:modelValue', 30)
    await flushPromises()
    const [, interval, , oldSignal] = overview.mock.lastCall!
    expect(interval).toBe(30)
    useAuthStore().user!.permissions = [PERMISSIONS.viewArchiveSnapshots]
    await flushPromises()
    expect(oldSignal.aborted).toBe(true)
    resolveOld(snapshot)
    await flushPromises()
    expect(wrapper.text()).not.toContain('直播时长')
    expect(wrapper.text()).toContain('粉丝数 —')
    expect(wrapper.text()).toContain('期间投稿 0')
    useAuthStore().user!.permissions = []
    await flushPromises()
    expect(wrapper.findAll('article')).toHaveLength(0)
  } finally { wrapper.unmount() }
})

it.each(['2026-03-08', '2026-11-01', '2026-12-03'])('筛选包含 %s 整个本地日，跨夏令时按日历进位', day => {
  const [year, month, date] = day.split('-').map(Number) as [number, number, number]
  const {fromUtc, toUtc} = archiveDateRange(day, day)
  expect(fromUtc).toEqual(new Date(year, month - 1, date).toISOString())
  expect(toUtc).toEqual(new Date(year, month - 1, date + 1).toISOString())
})
