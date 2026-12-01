// @vitest-environment jsdom
import { mount } from '@vue/test-utils'
import { init, setPlatformAPI, use, type EChartsCoreOption } from 'echarts/core'
import { BarChart, LineChart } from 'echarts/charts'
import { DataZoomComponent, GridComponent, LegendComponent, TooltipComponent } from 'echarts/components'
import { SVGRenderer } from 'echarts/renderers'
import { describe, expect, it } from 'vitest'
import { nextTick } from 'vue'
import { createVuetify } from 'vuetify'
import OperationsChartCard from '../src/components/operationsAnalytics/OperationsChartCard.vue'
import OperationsReportOverview from '../src/components/operationsAnalytics/OperationsReportOverview.vue'
import OperationsValueFlow from '../src/components/operationsAnalytics/OperationsValueFlow.vue'
import { reportingDate } from '../src/components/operationsAnalytics/reportDisplay'
import type { OperationsAnalyticsMetrics, OperationsAnalyticsReport } from '../src/models/operationsAnalytics'
import { i18n } from '../src/plugins/i18n'

use([SVGRenderer, BarChart, LineChart, DataZoomComponent, GridComponent, LegendComponent, TooltipComponent])
setPlatformAPI({ measureText: text => ({ width: String(text).length * 7 }) })

const metrics: OperationsAnalyticsMetrics = {
  interactionUsers: 25, payingUsers: 3, danmuCount: 30, giftCount: 2, giftQuantity: 3,
  superChatCount: 1, guardCount: 1, guardQuantity: 1, redPocketCount: 0, unknownRedPocketAmountCount: 0,
  unknownAmountCount: 0, unknownGiftQuantity: 0, knownRedPocketAmount: 0, observedAmount: 45,
  superChatAmount: 30, giftAmount: 10, guardAmount: 5, quotedAmount: 0,
}
const roomNames = ['白鹭直播间主持人', '春山直播间主持人', '夏雨直播间主持人', '秋风直播间主持人', '冬月直播间主持人', '明灯直播间主持人']
const roomIdentity = (id: string) => ({ name: roomNames[Number(id)]! })
const global = { plugins: [i18n, createVuetify()], stubs: {
  OperationsChartCard: true, ContentCard: true, OperationsDataTable: true,
  OperationsMetricsBreakdown: true, OperationsSummaryCards: true, OperationsMultiRoomShares: true,
} }

function report(dates: string[], roomCount = 1): OperationsAnalyticsReport
{
  const roomIds = Array.from({ length: roomCount }, (_, index) => String(index))
  return {
    schemaVersion: 1, reportId: 'chart-report', fingerprint: 'test', timeZone: 'Asia/Shanghai',
    query: { roomIds, startDate: dates[0]!, endDate: dates[dates.length - 1]! },
    coverage: { selectedSessions: roomCount, indexedSessions: roomCount, pendingSessions: 0, missingSessions: 0,
      failedSessions: 0, sourceCount: roomCount, missingSourceCount: 0, coverageGaps: 0 },
    rooms: roomIds.map(roomId => ({ roomId, metrics, exclusiveUsers: 20 })), totals: metrics, exclusiveUsers: 20,
    overlaps: [], roomDistribution: [], streamerDistribution: [], days: dates.map(date => ({ date, metrics })),
    revenueFlows: [], firstFlows: [], combinationCount: 0, interactionsByHour: {},
  }
}

function renderedText(svg: string): string[]
{
  const doc = new DOMParser().parseFromString(svg, 'image/svg+xml')
  return Array.from(doc.querySelectorAll('text'), node => node.textContent)
}

describe('运营报表图表布局', () =>
{
  it.each([['2026-11-24'], ['2026-11-24', '2026-11-25', '2026-11-26']])('每天只显示一个日期刻度 %j', (...dates) =>
  {
    const wrapper = mount(OperationsReportOverview, { props: { report: report(dates), roomIdentity }, global })
    const chart = init(null, undefined, { renderer: 'svg', ssr: true, width: 310, height: 280 })
    try
    {
      for (const card of wrapper.findAllComponents(OperationsChartCard))
      {
        chart.setOption(card.props('option')!, { notMerge: true })
        const labels = renderedText(chart.renderToSVGString()).filter(text => /^\d{2}\/\d{2}$/.test(text))
        expect(labels).toEqual(dates.map(date => reportingDate(date, i18n.global.locale.value, true)))
      }
    }
    finally
    {
      chart.dispose()
      wrapper.unmount()
    }
  })

  it('日期间距按真实天数绘制，跨年标签包含年份', () =>
  {
    const dates = ['2025-12-05', '2025-12-08', '2026-01-07']
    const wrapper = mount(OperationsReportOverview, { props: { report: report(dates), roomIdentity }, global })
    const chart = init(null, undefined, { renderer: 'svg', ssr: true, width: 600, height: 280 })
    try
    {
      chart.setOption(wrapper.getComponent(OperationsChartCard).props('option')!)
      const [first, second, last] = dates.map(date => Number(chart.convertToPixel({ xAxisIndex: 0 }, Date.parse(date))))
      expect((last! - second!) / (second! - first!)).toBeCloseTo(10)
      expect(renderedText(chart.renderToSVGString())).toContain(reportingDate(dates[0]!, i18n.global.locale.value))
    }
    finally
    {
      chart.dispose()
      wrapper.unmount()
    }
  })

  it('付费转化按绘图容器宽度显示成组的房间标签，调整宽度保留起点', async () =>
  {
    const wrapper = mount(OperationsValueFlow, { props: { report: report(['2026-11-24'], roomNames.length), roomIdentity }, global })
    const card = wrapper.findAllComponents(OperationsChartCard).find(item => item.props('title') === i18n.global.t('operationsAnalytics.paymentConversion'))!
    const chart = init(null, undefined, { renderer: 'svg', ssr: true, width: 320, height: 300 })
    try
    {
      card.vm.$emit('width-change', 320)
      await nextTick()
      const narrow = card.props('option') as EChartsCoreOption
      expect(narrow.dataZoom).toMatchObject([{ startValue: 0, endValue: 1, zoomLock: true }])
      chart.setOption(narrow)
      chart.dispatchAction({ type: 'dataZoom', startValue: 3, endValue: 4 })
      expect(renderedText(chart.renderToSVGString())).toEqual(expect.arrayContaining(['夏雨直播间主…', '秋风直播间主…']))
      card.vm.$emit('category-zoom', 3)
      card.vm.$emit('width-change', 330)
      await nextTick()
      expect(card.props('option')).toBe(narrow)
      card.vm.$emit('width-change', 510)
      await nextTick()
      expect(card.props('option')?.dataZoom).toMatchObject([{ startValue: 3, endValue: 6 }])
      card.vm.$emit('width-change', 880)
      await nextTick()
      expect(card.props('option')?.dataZoom).toBeUndefined()
      expect(card.props('rows')).toHaveLength(roomNames.length + 1)
    }
    finally
    {
      chart.dispose()
      wrapper.unmount()
    }
  })
})
