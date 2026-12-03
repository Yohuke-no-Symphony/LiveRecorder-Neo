// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import OperationsGuardMembership from '../src/components/operationsAnalytics/OperationsGuardMembership.vue'
import OperationsGuardInsights from '../src/components/operationsAnalytics/OperationsGuardInsights.vue'
import type { GuardMembership, GuardMembershipPage } from '../src/models/guardMemberships'
import type { OperationsAnalyticsReport } from '../src/models/operationsAnalytics'
import { i18n } from '../src/plugins/i18n'

const api = vi.hoisted(() => ({ guards: vi.fn() }))
vi.mock('../src/apis/OperationsAnalyticsAPI', () => ({ OperationsAnalyticsAPI: api }))
const mounted: VueWrapper[] = []
const container = { template: '<div><slot /></div>' }
const stubs = {
  VCard: container, VCardText: container, VTable: container, VAlert: container, VProgressLinear: true,
  VIcon: true, UserAvatar: true,
  VBtn: { props: ['disabled'], template: '<button :disabled="disabled"><slot /></button>' },
}
const roomIdentity = (id: string) => ({ name: '主播 ' + id })
const report = { reportId: 'report-1', timeZone: 'Asia/Shanghai' } as OperationsAnalyticsReport
const membership: GuardMembership = {
  roomId: '1', status: 'Observed', snapshotId: 'snapshot-1', observedAtUtc: '2026-12-01T01:00:00Z',
  guardLevel: 3, accompanyDays: 0, guardCount: 0, guardAmount: 0,
}
const page: GuardMembershipPage = {
  asOfUtc: '2026-12-01T02:00:00Z', page: 1, pageSize: 1, total: 2, nextPage: 2,
  items: [{ roomId: '1', status: 'Observed', snapshotId: 'snapshot-1', observedAtUtc: membership.observedAtUtc,
    coveredUsers: 0, groups: [
      { guardLevel: 3, interactionUsers: 2, payingUsers: 0, payingRate: 0, guardCount: 0, guardAmount: 0 },
      { guardLevel: null, interactionUsers: 0, payingUsers: 0, payingRate: null, guardCount: 0, guardAmount: 0 },
    ] }],
}

beforeEach(() =>
{
  vi.resetAllMocks()
  i18n.global.locale.value = 'zh-CN'
  api.guards.mockResolvedValue(page)
})

afterEach(() =>
{
  mounted.splice(0).forEach(wrapper => wrapper.unmount())
  i18n.global.locale.value = 'zh-CN'
})

describe('大航海观测', () =>
{
  it('个人明细保留零天、零购买和观测时区，未知与未上榜分别显示', () =>
  {
    const wrapper = mount(OperationsGuardMembership, {
      props: { memberships: [membership, { ...membership, roomId: '2', guardLevel: null, accompanyDays: null, status: 'NotListed' },
        { ...membership, roomId: '3', guardLevel: null, accompanyDays: null, observedAtUtc: null, status: 'Unavailable' }],
        timeZone: 'Asia/Shanghai', roomIdentity },
      global: { plugins: [i18n], stubs },
    })
    mounted.push(wrapper)
    const rows = wrapper.findAll('tbody tr')
    expect(rows[0]!.findAll('th,td').map(cell => cell.text())).toEqual([
      '主播 1', '舰长', '0', '已观测', '2026/12/01 09:00', '0', '¥0.00',
    ])
    expect(rows[1]!.findAll('td').slice(0, 4).map(cell => cell.text())).toEqual(['—', '—', '本次榜单未列出', '2026/12/01 09:00'])
    expect(rows[2]!.text()).toContain('缺少观测')
    expect(wrapper.text()).not.toContain('非舰员')
  })

  it('旧报告缺少大航海字段时保留明确的未知状态', () =>
  {
    const wrapper = mount(OperationsGuardMembership, { props: { timeZone: 'UTC', roomIdentity },
      global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    expect(wrapper.text()).toContain('暂无可用的大航海观测')
    expect(wrapper.find('table').exists()).toBe(false)
  })

  it('个人明细的状态和档位随三语切换，同时保留过期观测值', async () =>
  {
    const wrapper = mount(OperationsGuardMembership, { props: {
      memberships: [{ ...membership, accompanyDays: 100, status: 'Stale' }], timeZone: 'UTC', roomIdentity,
    }, global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    for (const [language, level, state] of [
      ['zh-CN', '舰长', '观测已过期'], ['en-US', 'Captain', 'Stale observation'], ['ja-JP', '艦長', '古い観測'],
    ] as const)
    {
      i18n.global.locale.value = language
      await flushPromises()
      expect(wrapper.text()).toContain(level)
      expect(wrapper.text()).toContain(state)
      expect(wrapper.findAll('tbody td')[1]!.text()).toBe('100')
    }
  })

  it('房间分组保留零付费率与覆盖人数，未定义比率显示横线并按服务端游标翻页', async () =>
  {
    const wrapper = mount(OperationsGuardInsights, { props: { report, roomIdentity }, global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    await flushPromises()
    expect(api.guards).toHaveBeenCalledWith('report-1', 1, expect.any(AbortSignal))
    expect(wrapper.text()).toContain('观测截止 2026/12/01 10:00')
    expect(wrapper.text()).toContain('已覆盖 0 名观众')
    const rows = wrapper.findAll('tbody tr')
    expect(rows[0]!.findAll('th,td').map(cell => cell.text())).toEqual(['舰长', '2', '0', '0%', '0', '¥0.00'])
    expect(rows[1]!.findAll('th,td').map(cell => cell.text())).toEqual(['类型未知', '0', '0', '—', '0', '¥0.00'])
    api.guards.mockResolvedValueOnce({ ...page, page: 2, nextPage: null, items: [{ ...page.items[0], roomId: '2', status: 'Stale' }] })
    await wrapper.get('button[aria-label="下一页"]').trigger('click')
    await flushPromises()
    expect(api.guards).toHaveBeenLastCalledWith('report-1', 2, expect.any(AbortSignal))
    expect(wrapper.text()).toContain('主播 2')
    expect(wrapper.text()).toContain('观测已过期')
    expect(wrapper.get('button[aria-label="下一页"]').attributes('disabled')).toBeDefined()
  })

  it('切换报告中止旧请求，晚到结果不能覆盖新报告，卸载时取消请求', async () =>
  {
    let complete!: (value: GuardMembershipPage) => void
    api.guards.mockReturnValueOnce(new Promise<GuardMembershipPage>(resolve => { complete = resolve }))
    const wrapper = mount(OperationsGuardInsights, { props: { report, roomIdentity }, global: { plugins: [i18n], stubs } })
    mounted.push(wrapper)
    const previousSignal = api.guards.mock.calls[0]![2] as AbortSignal
    api.guards.mockResolvedValueOnce({ ...page, items: [{ ...page.items[0], roomId: '2' }] })
    await wrapper.setProps({ report: { ...report, reportId: 'report-2' } })
    await flushPromises()
    expect(previousSignal.aborted).toBe(true)
    expect(wrapper.text()).toContain('主播 2')
    complete(page)
    await flushPromises()
    expect(wrapper.text()).not.toContain('主播 1')
    const currentSignal = api.guards.mock.calls[1]![2] as AbortSignal
    wrapper.unmount()
    mounted.pop()
    expect(currentSignal.aborted).toBe(true)
  })
})
