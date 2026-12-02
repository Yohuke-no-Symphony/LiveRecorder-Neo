// @vitest-environment jsdom
import {afterEach, describe, expect, it} from 'vitest'
import {mount, type VueWrapper} from '@vue/test-utils'
import {createMemoryHistory, createRouter} from 'vue-router'
import RelationshipCharts from '../src/components/analytics/RelationshipCharts.vue'
import EChartSurface from '../src/components/analytics/EChartSurface.vue'
import AnalyticsRangeToolbar from '../src/components/analytics/AnalyticsRangeToolbar.vue'
import type {Analytics} from '../src/models/media'
import {i18n} from '../src/plugins/i18n'

const stubs = {AnalyticsRangeOverview:true, EChartSurface:true, VBtn:true, VSelect:true, VIcon:true, VTooltip:true}
const mounted: VueWrapper[] = []
afterEach(() => mounted.splice(0).forEach(wrapper => wrapper.unmount()))

function report(): Analytics
{
  return {
    fromMs: 0, toMs: 60000, online: { peak: null, average: null, observedMs: 0, rangeMs: 60000, coverageRate: 0, intervals: [] },
    observedAmount: 0, goldGiftValue: 0, protocolPaidAmount: 0, quotedAmount: 0, paidRevenue: 0, unknownAmountCount: 0, unknownGiftQuantity: 0, unidentifiedFinancialEvents: 0, giftQuantity: 0,
    activeUsers: 0, payingUsers: 0, danmuUsers: 0, danmuCount: 0, giftCount: 0, superChatCount: 0, guardCount: 0, redPocketCount: 0, coverageGaps: 0, categories: [], topUsers: [], buckets: [],
    userRankings: { danmuCount: [], superChatAmount: [], superChatCount: [], giftAmount: [], giftQuantity: [], guardAmount: [], guardQuantity: [], redPocketAmount: [], redPocketCount: [] },
    translations: { count: 0, users: 0, topUsers: [], buckets: [] },
  }
}
describe('直播统计选区', () =>
{
  it('全局时间选区校验输入，关系图总时长不跟随选区缩短', async () =>
  {
    const router = createRouter({history: createMemoryHistory(), routes: [{path:'/analytics', component: {template:'<div/>'}}]})
    await router.push('/analytics')
    const wrapper = mount(RelationshipCharts, { props: { sessionId: 's1', report: report(), durationMs: 60000 }, global: { plugins: [i18n, router], stubs } })
    mounted.push(wrapper)
    const range = { fromMs: 10000.125, toMs: 60000.123 }
    const toolbar = mount(AnalyticsRangeToolbar, { props: { durationMs: 60000.123, range }, global: { plugins: [i18n], stubs } })
    mounted.push(toolbar)
    const inputs = toolbar.findAll('input')
    await wrapper.setProps({ durationMs: 60000.123, range })
    expect((inputs[0]!.element as HTMLInputElement).checkValidity()).toBe(true)
    expect((inputs[1]!.element as HTMLInputElement).checkValidity()).toBe(true)
    await inputs[0]!.setValue('00:00:20')
    await inputs[1]!.setValue('00:00:40')
    await toolbar.get('form').trigger('submit')
    expect(toolbar.emitted('range')?.[0]).toEqual([{ fromMs: 20000, toMs: 40000 }])
    await inputs[1]!.setValue('00:00:10')
    await toolbar.get('form').trigger('submit')
    expect(toolbar.find('[role="alert"]').exists()).toBe(true)
    expect(toolbar.emitted('range')).toHaveLength(1)
    expect(wrapper.find('a').exists()).toBe(false)
    const timelineOption = wrapper.findAllComponents(EChartSurface)[0]!.props('option') as { xAxis: { max: number }[] }
    expect(timelineOption.xAxis[0]!.max).toBe(60000.123)
  })
})
