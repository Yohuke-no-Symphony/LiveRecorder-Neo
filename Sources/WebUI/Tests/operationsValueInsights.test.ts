// @vitest-environment jsdom
import { mount } from '@vue/test-utils'
import { BarChart } from 'echarts/charts'
import { GridComponent, TooltipComponent } from 'echarts/components'
import { init, setPlatformAPI, use } from 'echarts/core'
import { SVGRenderer } from 'echarts/renderers'
import { nextTick } from 'vue'
import { createVuetify } from 'vuetify'
import { describe, expect, it } from 'vitest'
import OperationsChartCard from '../src/components/operationsAnalytics/OperationsChartCard.vue'
import OperationsCohortPayments from '../src/components/operationsAnalytics/OperationsCohortPayments.vue'
import OperationsValueInsights from '../src/components/operationsAnalytics/OperationsValueInsights.vue'
import type { OperationsAnalyticsReport, OperationsAnalyticsValueInsights } from '../src/models/operationsAnalytics'
import { defaultOperationsAnalyticsParameters } from '../src/models/operationsAnalyticsParameters'
import { i18n } from '../src/plugins/i18n'

use([SVGRenderer, BarChart, GridComponent, TooltipComponent])
setPlatformAPI({ measureText: text => ({ width: String(text).length * 7 }) })

const report: OperationsAnalyticsReport = {
  schemaVersion: 1, reportId: 'historical', fingerprint: 'snapshot', timeZone: 'Asia/Shanghai',
  query: { roomIds: ['1', '2', '3', '4'], startDate: '2026-11-13', endDate: '2026-11-17' },
  coverage: { selectedSessions: 3, indexedSessions: 3, pendingSessions: 0, missingSessions: 0, failedSessions: 0,
    sourceCount: 3, missingSourceCount: 0, coverageGaps: 0 },
  totals: { interactionUsers: 10, payingUsers: 6, observedAmount: 200, danmuCount: 14, giftCount: 2, giftQuantity: 2,
    superChatCount: 3, guardCount: 1, guardQuantity: 1, redPocketCount: 0, unknownRedPocketAmountCount: 0,
    unknownAmountCount: 0, unknownGiftQuantity: 0, knownRedPocketAmount: 0, superChatAmount: 150, giftAmount: 20,
    guardAmount: 30, quotedAmount: 0 },
  rooms: [], exclusiveUsers: 3, overlaps: [], roomDistribution: [], streamerDistribution: [], days: [], revenueFlows: [],
  firstFlows: [], combinationCount: 0, interactionsByHour: { 0: 2, 15: 3, 23: 15 },
}

const insights: OperationsAnalyticsValueInsights = {
  interactionToPayingRooms: [
    { interactionRooms: 1, payingRooms: 0, users: 2 }, { interactionRooms: 1, payingRooms: 1, users: 1 },
    { interactionRooms: 2, payingRooms: 0, users: 2 }, { interactionRooms: 2, payingRooms: 1, users: 3 },
    { interactionRooms: 4, payingRooms: 4, users: 2 },
  ],
  paymentMethods: [
    { methods: ['SuperChat'], users: 1 }, { methods: ['Gift'], users: 0 }, { methods: ['Guard'], users: 1 },
    { methods: ['SuperChat', 'Gift'], users: 1 }, { methods: ['SuperChat', 'Guard'], users: 0 },
    { methods: ['Gift', 'Guard'], users: 1 }, { methods: ['SuperChat', 'Gift', 'Guard'], users: 2 },
  ],
}

function render(props: { report: OperationsAnalyticsReport; insights?: OperationsAnalyticsValueInsights | null; loading?: boolean })
{
  return mount(OperationsValueInsights, { props, global: { plugins: [i18n, createVuetify()],
    stubs: { OperationsChartCard: true, VProgressLinear: true } } })
}

function tooltipRows(option: object | undefined, params: unknown): string[][]
{
  const panel = (option as { tooltip: { formatter: (params: unknown) => HTMLElement } }).tooltip.formatter(params)
  return Array.from(panel.querySelectorAll('.analytics-chart-tooltip__row'), row =>
    Array.from(row.children, cell => cell.textContent ?? ''))
}

describe('运营价值图表', () =>
{
  it('使用报表的付费房间分组阈值，并保留旧快照的分组显示', () =>
  {
    i18n.global.locale.value = 'zh-CN'
    const parameters = { ...defaultOperationsAnalyticsParameters(), payingRoomCountLimit: 2 }
    const wrapper = render({ report: { ...report, query: { ...report.query, parameters } },
      insights: { ...insights, interactionToPayingRooms: [{ interactionRooms: 2, payingRooms: 1, users: 10 }] } })
    try { expect(wrapper.getComponent(OperationsChartCard).props('rows')[0]).toEqual(['2+', '1', '10', '100%', '100%']) }
    finally { wrapper.unmount() }
  })

  it('按全组人数计算付费率和人均流水，空组显示无值', () =>
  {
    i18n.global.locale.value = 'zh-CN'
    const none = { payingUsers: 0, observedAmount: 0 }
    const wrapper = mount(OperationsCohortPayments, {
      props: { cohorts: [
        { key: '0', users: 4, superChat: { payingUsers: 1, observedAmount: 80 }, gift: none, guard: none },
        { key: '1', users: 0, superChat: none, gift: none, guard: none },
      ] },
      global: { plugins: [i18n, createVuetify()], stubs: { OperationsChartCard: true } },
    })
    try
    {
      const chart = wrapper.getComponent(OperationsChartCard)
      expect(chart.props('rows')[0]).toEqual(['0 天', '4', 'SC', '1', '25%', '¥80.00', '¥20.00'])
      expect(chart.props('rows')[3]).toEqual(['1 天', '0', 'SC', '0', '—', '¥0.00', '—'])
    }
    finally { wrapper.unmount() }
  })

  it('人数流展示两种分母，点击目标节点只高亮贡献该分组的流', () =>
  {
    i18n.global.locale.value = 'zh-CN'
    const wrapper = render({ report, insights })
    try
    {
      const card = wrapper.getComponent(OperationsChartCard)
      expect(card.props('title')).toBe('互动房间数 → 付费房间数')
      expect(card.props('rows')).toEqual([
        ['1', '0', '2', '66.7%', '20%'], ['1', '1', '1', '33.3%', '10%'], ['2', '0', '2', '40%', '20%'],
        ['2', '1', '3', '60%', '30%'], ['4+', '4+', '2', '100%', '20%'],
      ])
      const option = card.props('option')!
      expect(tooltipRows(option, { dataType: 'edge', dataIndex: 3 })).toEqual([
        ['人数', '3'], ['占来源组互动人数', '60%'], ['占总体互动用户', '30%'],
      ])
      const [{ data, links }] = option.series as [{ data: { name: string }[]; links: { value: number }[] }]
      expect(links.reduce((sum, link) => sum + link.value, 0)).toBe(report.totals.interactionUsers)
      const targetIndex = data.findIndex(node => node.name === 'payment/0')
      const focus = card.props('sankeyFocus')?.('node', targetIndex)
      expect(focus?.edgeIndices).toEqual([0, 2])
      expect(focus?.nodeIndices.map(index => data[index]!.name)).toEqual(['interaction/1', 'payment/0', 'interaction/2'])
    }
    finally { wrapper.unmount() }
  })

  it('付费方式保留七种组合，分时数据保留 24 小时且使用各自分母', async () =>
  {
    i18n.global.locale.value = 'zh-CN'
    const wrapper = render({ report, insights })
    try
    {
      const [flow, payments, hourly] = wrapper.findAllComponents(OperationsChartCard)
      expect(payments!.props('rows')).toHaveLength(7)
      expect(payments!.props('rows')[1]).toEqual(['礼物', '0', '0%'])
      expect(payments!.props('rows')[6]).toEqual(['SC + 礼物 + 大航海', '2', '33.3%'])
      expect(tooltipRows(payments!.props('option'), [{ dataIndex: 6 }])).toEqual([['付费人数', '2'], ['占报表付费人数', '33.3%']])
      expect(hourly!.props('rows')).toHaveLength(24)
      expect(hourly!.props('rows')[0]).toEqual(['00:00', '2', '10%'])
      expect(hourly!.props('rows')[1]).toEqual(['01:00', '0', '0%'])
      expect(hourly!.props('rows')[23]).toEqual(['23:00', '15', '75%'])
      expect(tooltipRows(hourly!.props('option'), [{ dataIndex: 23 }])).toEqual([['互动次数', '15'], ['占总互动次数', '75%']])

      const zeroPayment = {
        interactionToPayingRooms: [{ interactionRooms: 1, payingRooms: 0, users: 10 }],
        paymentMethods: insights.paymentMethods.map(value => ({ ...value, users: 0 })),
      }
      await wrapper.setProps({
        report: { ...report, query: { ...report.query, roomIds: ['1'] },
          totals: { ...report.totals, payingUsers: 0, observedAmount: 0 }, interactionsByHour: {} },
        insights: zeroPayment,
      })
      expect(flow!.props('rows')).toEqual([['1', '0', '10', '100%', '100%']])
      expect(payments!.props('rows')).toHaveLength(7)
      expect(payments!.props('rows').every(row => row[2] === '—')).toBe(true)
      expect(hourly!.props('rows')).toHaveLength(24)
      expect(hourly!.props('rows').every(row => row[2] === '—')).toBe(true)
    }
    finally { wrapper.unmount() }
  })

  it('旧响应没有排行统计时仍展示报表分时数据', () =>
  {
    i18n.global.locale.value = 'zh-CN'
    const wrapper = render({ report })
    try
    {
      expect(wrapper.text()).toContain('暂无数据')
      expect(wrapper.findAllComponents(OperationsChartCard).map(card => card.props('title'))).toEqual(['互动时段分布'])
      expect(wrapper.getComponent(OperationsChartCard).props('rows')[23]).toEqual(['23:00', '15', '75%'])
    }
    finally { wrapper.unmount() }
  })

  it('窄屏中的英文付费组合分行显示，调整为桌面宽度后恢复为单行', async () =>
  {
    i18n.global.locale.value = 'en-US'
    const wrapper = render({ report, insights })
    const chart = init(null, undefined, { renderer: 'svg', ssr: true, width: 324, height: 340 })
    const labels = () => Array.from(new DOMParser().parseFromString(chart.renderToSVGString(), 'image/svg+xml')
      .querySelectorAll('text'), item => item.textContent)
    try
    {
      const card = wrapper.findAllComponents(OperationsChartCard)[1]!
      chart.setOption(card.props('option')!)
      expect(labels()).toEqual(expect.arrayContaining(['Super Chat +', 'Gifts +', 'Memberships']))
      expect(labels()).not.toContain('Super Chat + Gifts + Memberships')
      card.vm.$emit('width-change', 730)
      await nextTick()
      chart.resize({ width: 730, height: 340 })
      chart.setOption(card.props('option')!, { notMerge: true })
      expect(labels()).toContain('Super Chat + Gifts + Memberships')
    }
    finally
    {
      chart.dispose()
      wrapper.unmount()
      i18n.global.locale.value = 'zh-CN'
    }
  })
})
