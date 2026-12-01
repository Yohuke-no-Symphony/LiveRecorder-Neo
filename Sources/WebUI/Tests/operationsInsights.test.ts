// @vitest-environment jsdom
import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createVuetify } from 'vuetify'
import OperationsChartCard from '../src/components/operationsAnalytics/OperationsChartCard.vue'
import OperationsReportOverview from '../src/components/operationsAnalytics/OperationsReportOverview.vue'
import OperationsRoomValueBreakdowns from '../src/components/operationsAnalytics/OperationsRoomValueBreakdowns.vue'
import OperationsSummaryCards from '../src/components/operationsAnalytics/OperationsSummaryCards.vue'
import OperationsValueFlow from '../src/components/operationsAnalytics/OperationsValueFlow.vue'
import { buildOperationsInsights } from '../src/components/operationsAnalytics/operationsInsights'
import type { OperationsAnalyticsMetrics, OperationsAnalyticsReport } from '../src/models/operationsAnalytics'
import { i18n } from '../src/plugins/i18n'

function metrics(interactionUsers = 0, payingUsers = 0, observedAmount = 0): OperationsAnalyticsMetrics
{
  return { interactionUsers, payingUsers, observedAmount, danmuCount: 0, giftCount: 0, giftQuantity: 0, superChatCount: 0,
    guardCount: 0, guardQuantity: 0, redPocketCount: 0, unknownRedPocketAmountCount: 0, unknownAmountCount: 0,
    unknownGiftQuantity: 0, knownRedPocketAmount: 0, superChatAmount: 0, giftAmount: 0, guardAmount: 0, quotedAmount: 0 }
}

function report(): OperationsAnalyticsReport
{
  return {
    schemaVersion: 1, reportId: 'report', fingerprint: 'fingerprint', timeZone: 'Asia/Shanghai',
    query: { roomIds: ['1', '2'], startDate: '2026-11-13', endDate: '2026-11-17' },
    coverage: { selectedSessions: 2, indexedSessions: 2, pendingSessions: 0, missingSessions: 0, failedSessions: 0,
      sourceCount: 2, missingSourceCount: 0, coverageGaps: 0 },
    rooms: [{ roomId: '1', metrics: { ...metrics(14, 5, 130), superChatAmount: 80, giftAmount: 40, guardAmount: 10 }, exclusiveUsers: 9 },
      { roomId: '2', metrics: { ...metrics(8, 5, 40), giftAmount: 10, guardAmount: 30 }, exclusiveUsers: 3 }],
    totals: metrics(17, 10, 170), exclusiveUsers: 12, overlaps: [], roomDistribution: [], streamerDistribution: [],
    days: [{ date: '2026-11-13', metrics: metrics(5, 1) }, { date: '2026-11-15', metrics: metrics(12, 6) },
      { date: '2026-11-17', metrics: metrics(12, 4) }],
    revenueFlows: [
      { cohort: 'SingleRoom', roomId: '1', kind: 'SuperChat', amount: 80 },
      { cohort: 'MultiRoom', roomId: '1', kind: 'Gift', amount: 40 },
      { cohort: 'Unidentified', roomId: '1', kind: 'Guard', amount: 10 },
      { cohort: 'SingleRoom', roomId: '2', kind: 'Guard', amount: 30 },
      { cohort: 'MultiRoom', roomId: '2', kind: 'Gift', amount: 10 },
    ],
    firstFlows: [],
    combinationCount: 0, interactionsByHour: {},
  }
}

describe('运营洞察', () =>
{
  it('按实际流水房间汇总金额并计算每日人数峰值，保留无法归因的流水', () =>
  {
    const source = report()
    const insights = buildOperationsInsights(source)
    expect(insights.identifiedRevenue).toBe(160)
    expect(insights.multiRoomRevenue).toBe(50)
    expect(insights.peakInteractionDay?.date).toBe('2026-11-15')
    expect(insights.peakPayingDay?.metrics.payingUsers).toBe(6)
    expect(insights.rooms).toEqual([
      { roomId: '1', observedRevenue: 130, revenueByCohort: { SingleRoom: 80, MultiRoom: 40, Unidentified: 10 } },
      { roomId: '2', observedRevenue: 40, revenueByCohort: { SingleRoom: 30, MultiRoom: 10, Unidentified: 0 } },
    ])
    for (const room of insights.rooms)
    {
      expect(Object.values(room.revenueByCohort).reduce((total, value) => total + value, 0)).toBe(room.observedRevenue)
    }
  })

  it('在独立卡片显示付费参与率，空报表的比率与峰值显示为无值', async () =>
  {
    i18n.global.locale.value = 'zh-CN'
    const wrapper = mount(OperationsReportOverview, { props: { report: report(), roomIdentity: id => ({ name: id }) },
      global: { plugins: [i18n, createVuetify()], stubs: { ContentCard: true, OperationsChartCard: true,
        OperationsMetricsBreakdown: true, OperationsSummaryCards: true } } })
    const cards = () => wrapper.getComponent(OperationsSummaryCards).props('cards')
    expect(cards()).toContainEqual({ label: '付费人数', value: '10' })
    expect(cards()).toContainEqual({ label: '付费参与率', value: '58.8%', description: '付费人数 ÷ 去重互动人数' })
    expect(cards()).toContainEqual({ label: '单日付费人数峰值', value: '6', detail: '2026/11/15' })
    await wrapper.setProps({ report: { ...report(), totals: metrics(), days: [], revenueFlows: [], firstFlows: [] } })
    for (const label of ['付费参与率', '付费用户人均流水', '单日互动峰值', '单日付费人数峰值'])
    {
      expect(cards().find(card => card.label === label)?.value).toBe('—')
    }
    wrapper.unmount()
  })

  it('单房及多房都列出该房流水金额分母、分类来源和受众构成', async () =>
  {
    i18n.global.locale.value = 'zh-CN'
    const source = report()
    const wrapper = mount(OperationsRoomValueBreakdowns, { props: { report: source, roomIdentity: id => ({ name: `主播 ${id}` }) },
      global: { plugins: [i18n, createVuetify()], stubs: { OperationsChartCard: true } } })
    const charts = wrapper.findAllComponents(OperationsChartCard)
    expect(charts[0]?.props('rows')[1]).toEqual([[{ name: '主播 2' }], '¥40.00', '¥0.00 · 0%', '¥10.00 · 25%', '¥30.00 · 75%'])
    expect(charts[1]?.props('rows')[0]).toEqual([[{ name: '主播 1' }], '¥130.00', '¥80.00 · 61.5%', '¥40.00 · 30.8%', '¥10.00 · 7.7%'])
    await wrapper.setProps({ report: { ...source, query: { ...source.query, roomIds: ['1'] }, rooms: source.rooms.slice(0, 1) } })
    expect(wrapper.findAllComponents(OperationsChartCard).map(chart => chart.props('title')))
      .toEqual(['各房间分类流水构成', '各房间流水受众构成'])
    wrapper.unmount()
  })

  it('每日付费参与率以当日互动人数为分母，互动为空时留空', () =>
  {
    i18n.global.locale.value = 'zh-CN'
    const source = report()
    source.days[2]!.metrics = metrics()
    const wrapper = mount(OperationsValueFlow, { props: { report: source, roomIdentity: id => ({ name: id }) },
      global: { plugins: [i18n, createVuetify()], stubs: { OperationsChartCard: true, OperationsMultiRoomShares: true } } })
    const chart = wrapper.findAllComponents(OperationsChartCard).find(card => card.props('title') === '每日付费参与率')
    expect(chart?.props('rows')).toEqual([['2026/11/13', '5', '1', '20%'], ['2026/11/15', '12', '6', '50%'],
      ['2026/11/17', '0', '0', '—']])
    wrapper.unmount()
  })

  it('堆叠图按当前悬停分段突出金额与该房占比', () =>
  {
    i18n.global.locale.value = 'zh-CN'
    const wrapper = mount(OperationsRoomValueBreakdowns, {
      props: { report: report(), roomIdentity: id => ({ name: `主播 ${id}` }) },
      global: { plugins: [i18n, createVuetify()], stubs: { OperationsChartCard: true } },
    })
    const chart = wrapper.getComponent(OperationsChartCard)
    const tooltip = chart.props('option')?.tooltip as { trigger: string;
      formatter: (event: { dataIndex: number; seriesIndex: number }) => HTMLElement }
    expect(tooltip.trigger).toBe('item')
    const content = tooltip.formatter({ dataIndex: 0, seriesIndex: 1 })
    expect(content.querySelector('.analytics-chart-tooltip__title')?.textContent).toContain('主播 1')
    const segment = content.querySelector('.analytics-chart-tooltip__row.is-emphasized')
    expect(segment?.querySelector('dt')?.textContent).toBe('礼物')
    expect(segment?.querySelector('.analytics-chart-tooltip__value')?.textContent).toBe('¥40.00')
    expect(segment?.querySelector('.analytics-chart-tooltip__share')?.textContent).toBe('30.8%')
    wrapper.unmount()
  })
})
