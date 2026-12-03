// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createMemoryHistory, createRouter } from 'vue-router'
import AnalyticsContributions from '../src/components/analytics/AnalyticsContributions.vue'
import ArchiveEventList from '../src/components/archives/ArchiveEventList.vue'
import type { AnalyticsContribution, AnalyticsContributionPage } from '../src/models/analyticsContributions'
import type { LiveArchiveSession } from '../src/models/liveArchive'
import { playableSessionRanges } from '../src/utilities/playableSessionRanges'
import { i18n } from '../src/plugins/i18n'

const api = vi.hoisted(() => ({ contributions: vi.fn(), events: vi.fn() }))
vi.mock('../src/apis/AnalyticsContributionsAPI', () => ({ AnalyticsContributionsAPI: { get: api.contributions } }))
vi.mock('../src/apis/LiveArchiveAPI', () => ({ LiveArchiveAPI: { events: api.events } }))
const mounted: VueWrapper[] = []
const offsets = [0, 500, 1000, 1999, 2000, 2999, 3000, 3999, 4000, 10000]
const ranges = playableSessionRanges([
  { startOffsetMs: 1000, durationMs: 1000, committedBytes: 100 },
  { startOffsetMs: 3000, durationMs: 1000, committedBytes: 100 },
  { startOffsetMs: 5000, durationMs: 1000, committedBytes: 0 },
])
const session: LiveArchiveSession = { id: 's1', streamerId: 'streamer', roomId: 42, title: '', startedAtUtc: '2026-12-03T00:00:00Z',
  durationMs: 4000, analysisDurationMs: 10000, mediaState: 'Available', archiveState: 'Available', hasDanmu: true }
const container = { template: '<div><slot /></div>' }
const stubs = { VCard: container, VCardText: container, VBtn: { template: '<button><slot /></button>' },
  VSelect: true, VProgressLinear: true, VIcon: true, AnalyticsUserIdentity: true, SkeletonBlock: true,
  EventMessageRow: { props: ['event', 'readOnly'], emits: ['seek'], template: '<button :data-offset="event.offsetMs" :disabled="readOnly" @click="$emit(\'seek\', event.offsetMs)">{{event.offsetMs}}</button>' },
}
function contribution(offsetMs: number): AnalyticsContribution
{
  return { id: String(offsetMs), kind: 'SuperChat', userId: '42', userName: '观众', avatarUrl: null, offsetMs, sequence: offsetMs + 1,
    text: '', giftId: '', giftName: '', guardLevel: null, quantity: 1, count: 1, amount: 0, knownAmount: 0, unknownAmountCount: 0,
    quotedAmount: null, coinType: null, priceSource: 'ProtocolPaid', totalBattery: null, event: null, categories: [] }
}
async function router()
{
  const value = createRouter({ history: createMemoryHistory(), routes: [
    { path: '/archives/live/:id', name: 'archive-live-session', component: container },
    { path: '/sessions/:id', component: container },
  ] })
  await value.push('/archives/live/s1')
  return value
}
beforeEach(() =>
{
  vi.resetAllMocks()
  vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} })
  i18n.global.locale.value = 'zh-CN'
  api.contributions.mockResolvedValue({ snapshotId: 'snapshot', kind: 'SuperChat', view: 'events', fromMs: 0, toMs: 10000,
    items: offsets.map(contribution), nextCursor: null, totalCount: offsets.length,
    summary: {count: offsets.length, users: 1, quantity: offsets.length, amount: 0, quotedAmount: 0, unknownAmountCount: 0, totalBattery: null},
  } satisfies AnalyticsContributionPage)
  api.events.mockResolvedValue({ items: offsets.map((offsetMs, sequence) => ({sequence: sequence + 1, offsetMs, kind: 'Danmu', text: String(offsetMs)})) })
})
afterEach(() => { mounted.splice(0).forEach(wrapper => wrapper.unmount()); vi.unstubAllGlobals() })

describe('归档回放视频区间', () =>
{
  it('流水仅为实际视频半开区间内的事件提供回放，缺口与尾部数据继续显示', async () =>
  {
    const navigation = await router()
    const wrapper = mount(AnalyticsContributions, {props: {sessionId: 's1', durationMs: 10000, playable: true, playableRanges: ranges},
      global: {plugins: [i18n, navigation], stubs}})
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.findAll('article.contribution-row')).toHaveLength(offsets.length)
    expect(wrapper.findAll('a.contribution-time').map(link => new URL(link.attributes('href')!, 'https://test.local').searchParams.get('at')))
      .toEqual(['1000', '1999', '3000', '3999'])
    await wrapper.setProps({playableRanges: []})
    expect(wrapper.findAll('a.contribution-time')).toHaveLength(0)
    expect(wrapper.findAll('article.contribution-row')).toHaveLength(offsets.length)
  })

  it('直播事件列表读取完整数据时长，并拒绝对视频缺口和结束点执行回放', async () =>
  {
    const navigation = await router()
    const wrapper = mount(ArchiveEventList, {props: {session, canPlay: true, playableRanges: ranges}, global: {plugins: [i18n, navigation], stubs}})
    mounted.push(wrapper)
    expect(wrapper.get('[role="status"][aria-busy="true"]').find('.archive-event-rows-loading li').exists()).toBe(true)
    await flushPromises()
    expect(wrapper.find('.archive-event-rows-loading').exists()).toBe(false)
    expect(api.events).toHaveBeenCalledWith('s1', expect.objectContaining({fromMs: 0, toMs: 10000}), expect.any(AbortSignal))
    expect(wrapper.findAll('button[data-offset]:not([disabled])').map(button => button.attributes('data-offset'))).toEqual(['1000', '1999', '3000', '3999'])
    await wrapper.get('button[data-offset="2000"]').trigger('click')
    expect(navigation.currentRoute.value.path).toBe('/archives/live/s1')
    await wrapper.get('button[data-offset="1999"]').trigger('click')
    await flushPromises()
    expect(navigation.currentRoute.value.fullPath).toBe('/sessions/s1?at=1999')
    await wrapper.setProps({canPlay: false})
    expect(wrapper.findAll('button[data-offset]:not([disabled])')).toHaveLength(0)
  })
})
