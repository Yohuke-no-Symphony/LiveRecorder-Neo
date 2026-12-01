// @vitest-environment jsdom
import { mount } from '@vue/test-utils'
import type { EChartsType } from 'echarts/core'
import type { TooltipComponentOption } from 'echarts/components'
import { describe, expect, it, vi } from 'vitest'
import { createVuetify } from 'vuetify'
import { bindSankeyFocus } from '../src/components/analytics/sankeyFocus'
import OperationsChartCard from '../src/components/operationsAnalytics/OperationsChartCard.vue'
import OperationsRevenueFlow from '../src/components/operationsAnalytics/OperationsRevenueFlow.vue'
import { buildSankeyPathIndex } from '../src/components/operationsAnalytics/sankeyPaths'
import type { OperationsAnalyticsMetrics, OperationsAnalyticsReport, OperationsAnalyticsRevenueFlow, OperationsAnalyticsUserDetail } from '../src/models/operationsAnalytics'
import { i18n } from '../src/plugins/i18n'
import { formatMoney } from '../src/utilities/format'

const flows: OperationsAnalyticsRevenueFlow[] = [
  { cohort: 'SingleRoom', roomId: '1', kind: 'SuperChat', amount: 100 },
  { cohort: 'MultiRoom', roomId: '1', kind: 'Gift', amount: 60 },
  { cohort: 'Unidentified', roomId: '1', kind: 'SuperChat', amount: 30 },
  { cohort: 'SingleRoom', roomId: '2', kind: 'Guard', amount: 40 },
]
const contributions = flows.map(flow => ({
  nodes: ['cohort/' + flow.cohort, 'room/' + flow.roomId, 'kind/' + flow.kind],
  value: flow.amount,
}))

function edgeIndex(graph: ReturnType<typeof buildSankeyPathIndex>, source: string, target: string): number
{
  return graph.links.findIndex(link => link.source === source && link.target === target)
}

describe('运营分析流水路径', () =>
{
  it('从两段连线分别追踪实际来源与分支，并保留共用连线的汇总金额', () =>
  {
    const graph = buildSankeyPathIndex(contributions)
    const incoming = edgeIndex(graph, 'cohort/SingleRoom', 'room/1')
    const superChat = edgeIndex(graph, 'room/1', 'kind/SuperChat')
    const unknown = edgeIndex(graph, 'cohort/Unidentified', 'room/1')
    const gift = edgeIndex(graph, 'room/1', 'kind/Gift')

    expect(graph.nodes.filter(key => key === 'room/1')).toHaveLength(1)
    expect(graph.links[superChat]?.value).toBe(130)
    expect(graph.inspect('edge', incoming)).toMatchObject({
      value: 100, sourceValue: 140,
      focus: { edgeIndices: [incoming, superChat] },
      branches: [{ node: 'kind/SuperChat', value: 100, direction: 'outgoing' }],
    })
    expect(graph.inspect('edge', superChat)).toMatchObject({
      value: 130, sourceValue: 190,
      focus: { edgeIndices: [incoming, superChat, unknown] },
      branches: [
        { node: 'cohort/SingleRoom', value: 100, direction: 'incoming' },
        { node: 'cohort/Unidentified', value: 30, direction: 'incoming' },
      ],
    })
    const room = graph.inspect('node', graph.nodes.indexOf('room/1'))!
    expect(room.value).toBe(190)
    expect(room.focus.edgeIndices).toContain(gift)
    expect(room.focus.nodeIndices.map(index => graph.nodes[index])).not.toContain('room/2')
    for (const direction of ['incoming', 'outgoing'])
    {
      expect(room.branches.filter(branch => branch.direction === direction).reduce((sum, branch) => sum + branch.value, 0)).toBe(190)
    }
  })

  it('两层流可追踪节点的关联线路，零金额和空路径不生成连线', () =>
  {
    const graph = buildSankeyPathIndex([
      { nodes: ['interaction/1', 'payment/0'], value: 4 },
      { nodes: ['interaction/1', 'payment/1'], value: 2 },
      { nodes: ['interaction/2', 'payment/2'], value: 1 },
      { nodes: ['interaction/2', 'payment/0'], value: 0 },
      { nodes: ['interaction/3'], value: 1 },
    ])
    expect(graph.links).toHaveLength(3)
    expect(graph.inspect('edge', 0)).toMatchObject({ value: 4, sourceValue: 6, branches: [], focus: { edgeIndices: [0] } })
    expect(graph.inspect('node', 0)?.focus.edgeIndices).toEqual([0, 1])
    expect(graph.inspect('edge', 9)).toBeUndefined()
  })

  it('浮动框和数据表分别呈现对应的金额、分母与分支占比', () =>
  {
    const report = { revenueFlows: flows, rooms: [{ roomId: '1' }, { roomId: '2' }], totals: { observedAmount: 230 } } as OperationsAnalyticsReport
    const wrapper = mount(OperationsRevenueFlow, {
      props: { report, roomIdentity: id => ({ name: `示例主播 ${id}` }) },
      global: { plugins: [i18n, createVuetify()], stubs: { OperationsChartCard: true } },
    })
    try
    {
      const card = wrapper.getComponent(OperationsChartCard)
      const chartOption = card.props('option')!
      const tooltip = chartOption.tooltip as TooltipComponentOption
      const format = tooltip.formatter as (item: { dataType: 'edge'; dataIndex: number }) => HTMLElement
      const graph = buildSankeyPathIndex(contributions)
      const edge = edgeIndex(graph, 'cohort/SingleRoom', 'room/1')
      const content = format({ dataType: 'edge', dataIndex: edge })
      expect(content.querySelector('.analytics-chart-tooltip__title')?.textContent).toContain('示例主播 1')
      expect(content.querySelector('.analytics-chart-tooltip__badge')).toBeTruthy()
      expect(content.textContent).toContain('占起点流出71.4%')
      expect(content.textContent).toContain('占报表总流水43.5%')
      expect(content.textContent).toContain('流向SC' + formatMoney(100) + '占连线 100%')
      expect(content.textContent).not.toContain('礼物')
      expect(card.props('headers').slice(-3)).toEqual(['占群体流水', '占房间流水', '占报表总流水'])
      expect(card.props('rows')[0]?.slice(3)).toEqual([formatMoney(100), '71.4%', '52.6%', '43.5%'])
    }
    finally
    {
      wrapper.unmount()
    }
  })

  it('个人价值流与数据表按个人房间拆分同一份观测金额', () =>
  {
    const report = { revenueFlows: flows, rooms: [], totals: { observedAmount: 230 } } as unknown as OperationsAnalyticsReport
    const payment = (amounts: Partial<OperationsAnalyticsMetrics>) => ({
      observedAmount: 0, superChatAmount: 0, giftAmount: 0, guardAmount: 0, ...amounts,
    } as OperationsAnalyticsMetrics)
    const user: OperationsAnalyticsUserDetail = {
      uid: '9007199254740995', userName: '星河听众', interactionsByHour: {}, metrics: payment({ observedAmount: 20 }),
      rooms: [
        { roomId: '1', interactionsByHour: {}, metrics: payment({ observedAmount: 12, superChatAmount: 12, quotedAmount: 100 }) },
        { roomId: '2', interactionsByHour: {}, metrics: payment({ observedAmount: 8, giftAmount: 5, guardAmount: 3 }) },
        { roomId: '3', interactionsByHour: {}, metrics: payment({ knownRedPocketAmount: 99 }) },
      ],
    }
    const wrapper = mount(OperationsRevenueFlow, {
      props: { report, user, roomIdentity: id => ({ name: `示例主播 ${id}` }) },
      global: { plugins: [i18n, createVuetify()], stubs: { OperationsChartCard: true } },
    })
    try
    {
      const card = wrapper.getComponent(OperationsChartCard)
      expect(card.props('rows').map(row => [row[0], ...row.slice(3)])).toEqual([
        ['星河听众', formatMoney(12), '60%'], ['星河听众', formatMoney(5), '25%'], ['星河听众', formatMoney(3), '15%'],
      ])
      expect(card.props('option')?.series).toMatchObject([{ links: [
        { source: 'cohort/User', target: 'room/1', value: 12 }, { source: 'room/1', target: 'kind/SuperChat', value: 12 },
        { source: 'cohort/User', target: 'room/2', value: 8 }, { source: 'room/2', target: 'kind/Gift', value: 5 },
        { source: 'room/2', target: 'kind/Guard', value: 3 },
      ] }])
    }
    finally
    {
      wrapper.unmount()
    }
  })

  it('桌面悬停和触屏点按应用相同的数据索引，点空白或移出图表还原', () =>
  {
    const events = new Map<string, (event?: unknown) => void>()
    const rendererEvents = new Map<string, (event: unknown) => void>()
    const dispatchAction = vi.fn()
    const chart = {
      dispatchAction,
      on: (name: string, query: string | ((event?: unknown) => void), handler?: (event?: unknown) => void) =>
        events.set(name, typeof query === 'function' ? query : handler!),
      getZr: () => ({ on: (name: string, handler: (event: unknown) => void) => rendererEvents.set(name, handler) }),
    } as unknown as EChartsType
    const resolve = vi.fn(() => ({ nodeIndices: [0, 1, 2], edgeIndices: [0, 2] }))
    bindSankeyFocus(chart, () => resolve)
    const pointer = { seriesIndex: 0, dataType: 'edge', dataIndex: 2, event: { offsetX: 40, offsetY: 30 } }

    events.get('mouseover')!(pointer)
    expect(resolve).toHaveBeenCalledWith('edge', 2)
    const batch = [
      { seriesIndex: 0, dataType: 'node', dataIndex: [0, 1, 2] },
      { seriesIndex: 0, dataType: 'edge', dataIndex: [0, 2] },
    ]
    const showTip = { type: 'showTip', x: 40, y: 30, tooltip: { formatterParams: { dataType: 'edge', dataIndex: 2 } } }
    expect(dispatchAction).toHaveBeenCalledWith(expect.objectContaining({ type: 'highlight', batch }))
    expect(dispatchAction).toHaveBeenCalledWith(showTip)
    rendererEvents.get('click')!({ target: undefined })
    expect(dispatchAction).toHaveBeenCalledWith(expect.objectContaining({ type: 'downplay', batch }))
    expect(dispatchAction).toHaveBeenLastCalledWith({ type: 'hideTip' })

    dispatchAction.mockClear()
    const touch = { ...pointer, event: { ...pointer.event, zrByTouch: true } }
    events.get('mouseover')!(touch)
    expect(dispatchAction).not.toHaveBeenCalled()
    events.get('click')!(touch)
    expect(dispatchAction).toHaveBeenCalledWith(expect.objectContaining({ type: 'highlight', batch }))
    events.get('mouseout')!(touch)
    expect(dispatchAction).toHaveBeenLastCalledWith(showTip)
    events.get('globalout')!()
    expect(dispatchAction).toHaveBeenLastCalledWith({ type: 'hideTip' })
  })
})
