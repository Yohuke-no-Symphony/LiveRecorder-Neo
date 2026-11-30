// @vitest-environment jsdom
import { describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'
import { defineComponent, h } from 'vue'
import { getInstanceByDom, init, setPlatformAPI, use, type EChartsCoreOption } from 'echarts/core'
import { SVGRenderer } from 'echarts/renderers'
import { LineChart, BarChart } from 'echarts/charts'
import { GridComponent, TooltipComponent, AxisPointerComponent, DataZoomComponent, MarkAreaComponent, MarkLineComponent } from 'echarts/components'
import RelationshipCharts from '../src/components/analytics/RelationshipCharts.vue'
import EChartSurface from '../src/components/analytics/EChartSurface.vue'
import { analyticsChartTooltip } from '../src/components/analytics/analyticsChartTooltip'
import { i18n } from '../src/plugins/i18n'
import type { Analytics } from '../src/models/media'

vi.mock('echarts/core', async importOriginal =>
{
  const core = await importOriginal<typeof import('echarts/core')>()
  return {
    ...core,
    init: (element: Parameters<typeof core.init>[0], theme: Parameters<typeof core.init>[1],
           options: Parameters<typeof core.init>[2]) => core.init(element, theme, element
      ? { ...options, renderer: 'svg', width: 400, height: Number.parseInt(element.style.height, 10) }
      : options),
  }
})

use([SVGRenderer, LineChart, BarChart, GridComponent, TooltipComponent, AxisPointerComponent, DataZoomComponent, MarkAreaComponent, MarkLineComponent])
setPlatformAPI({ measureText: text => ({ width: String(text).length * 7 }) })
const passthrough = defineComponent({ setup: (_, { slots }) => () => h('div', slots.default?.()) })

describe('shared timeline pixel alignment', () =>
{
  it.each([400, 1280])('keeps all three time axes aligned at width %s, before and after zoom', async width =>
  {
    const durationMs = 2603123.45
    const report = {
      online: { intervals: [{ fromMs: 0, toMs: durationMs, count: 12345 }] },
      buckets: Array.from({ length: 44 }, (_, index) => ({ offsetMs: index * 60000, danmuCount: index * 13, superChatCount: 0, superChatAmount: 0 })),
    } as unknown as Analytics
    const wrapper = mount(RelationshipCharts, { props: { sessionId: 'session', report, durationMs }, global: {
      plugins: [i18n], stubs: { EChartSurface: true, VCombobox: true, CardHeader: true, VBtn: passthrough, VTooltip: true },
    } })
    const chart = init(null, undefined, { renderer: 'svg', ssr: true, width, height: 540 })
    try
    {
      for (const range of [undefined, { fromMs: 12234.5, toMs: 2198765.4 }])
      {
        await wrapper.setProps({ range })
        chart.setOption(wrapper.findAllComponents(EChartSurface)[0]!.props('option') as EChartsCoreOption, { notMerge: true })
        const from = range?.fromMs ?? 0
        const to = range?.toMs ?? durationMs
        for (const time of [from, (from + to) / 2, to])
        {
          const expected = Number(chart.convertToPixel({ xAxisIndex: 0 }, time))
          expect(Number(chart.convertToPixel({ xAxisIndex: 1 }, time))).toBeCloseTo(expected, 8)
          expect(Number(chart.convertToPixel({ xAxisIndex: 2 }, time))).toBeCloseTo(expected, 8)
        }
      }
    }
    finally
    {
      chart.dispose()
      wrapper.unmount()
    }
  })

  it('shows the actual pointer time and the same sample across all three lanes', () =>
  {
    const durationMs = 180000
    const report = {
      online: { intervals: [{ fromMs: 0, toMs: 60000, count: 162 }, { fromMs: 60000, toMs: 90000, count: 160 },
        { fromMs: 120000, toMs: durationMs, count: 0 }] },
      buckets: [{ offsetMs: 60000, durationMs: 60000, danmuCount: 7, superChatCount: 0, superChatAmount: 0 },
        { offsetMs: 120000, durationMs: 60000, danmuCount: 2, superChatCount: 1, superChatAmount: 20 }],
    } as Analytics
    vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} })
    const wrapper = mount(RelationshipCharts, { attachTo: document.body, props: { sessionId: 'session', report, durationMs }, global: {
      plugins: [i18n], stubs: { VCombobox: true, CardHeader: true, VBtn: passthrough, VTooltip: true },
    } })
    try
    {
      const surface = wrapper.findComponent(EChartSurface).element as HTMLDivElement
      const chart = getInstanceByDom(surface)!
      const at = (offset: number, y: number) => {
        chart.getZr().trigger('mousemove', {offsetX: Number(chart.convertToPixel({xAxisIndex: 0}, offset)), offsetY: y})
        return surface.querySelector('.analytics-chart-tooltip')!
      }
      const values = (panel: Element) => [...panel.querySelectorAll('dd')].map(node => node.textContent)
      for (const y of [60, 240, 380])
      {
        expect(values(at(59999, y))).toEqual(['162', '—', '—'])
        const boundary = at(60000, y)
        expect(boundary.querySelectorAll('.analytics-chart-tooltip__title')).toHaveLength(1)
        expect(boundary.querySelector('.analytics-chart-tooltip__title')?.textContent).toBe('01:00')
        expect(values(boundary)).toEqual(['160', '7', '0'])
        expect(values(at(89999, y))).toEqual(['160', '7', '0'])
        expect(values(at(90000, y))).toEqual(['—', '7', '0'])
        expect(values(at(120000, y))).toEqual(['0', '2', '1'])
      }
    }
    finally
    {
      wrapper.unmount()
      vi.unstubAllGlobals()
    }
  })
})

describe('shared chart tooltip', () =>
{
  it('uses a confined HTML panel and renders names, values and shares as literal aligned cells', () =>
  {
    const options = analyticsChartTooltip(() => ({
      title: [{ text: '<主播 & 同行>', badge: true }],
      rows: [{ label: '单房互动', value: '¥46.30', share: '21.2%', emphasized: true },
        { label: '总流水', value: '¥218.30' }],
    }), { trigger: 'item' })
    expect(options).toMatchObject({ renderMode: 'html', confine: true, padding: 0, trigger: 'item' })
    const panel = (options.formatter as (value: object) => HTMLElement)({})
    expect(panel.querySelector('.analytics-chart-tooltip__title-part')?.textContent).toBe('<主播 & 同行>')
    expect(panel.querySelector('.analytics-chart-tooltip__avatar')?.textContent).toBe('<')
    expect(panel.querySelector('.analytics-chart-tooltip__rows')?.classList.contains('has-shares')).toBe(true)
    expect(panel.querySelector('.is-emphasized .analytics-chart-tooltip__share')?.textContent).toBe('21.2%')
    expect([...panel.querySelectorAll('.analytics-chart-tooltip__share')].map(node => node.textContent)).toEqual(['21.2%', ''])
  })
})
