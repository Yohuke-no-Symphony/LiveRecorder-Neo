// @vitest-environment jsdom
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createVuetify } from 'vuetify'
import { VAutocomplete } from 'vuetify/components/VAutocomplete'
import { VBtn } from 'vuetify/components/VBtn'
import { VCard, VCardText } from 'vuetify/components/VCard'
import { VTextField } from 'vuetify/components/VTextField'
import OperationsChartCard from '../src/components/operationsAnalytics/OperationsChartCard.vue'
import OperationsMultiRoomShares from '../src/components/operationsAnalytics/OperationsMultiRoomShares.vue'
import { percent } from '../src/components/operationsAnalytics/reportDisplay'
import type { OperationsAnalyticsMultiRoomShares, OperationsAnalyticsReport } from '../src/models/operationsAnalytics'
import { i18n } from '../src/plugins/i18n'
import { formatMoney, formatNumber } from '../src/utilities/format'

const readShares = vi.hoisted(() => vi.fn())
vi.mock('../src/apis/OperationsAnalyticsAPI', () => ({ OperationsAnalyticsAPI: { multiRoomShares: readShares } }))

const scope = { roomIds: ['7', '11', '22'], startDate: '2026-11-24', endDate: '2026-11-30' }
const rooms = [{ name: '春山' }, { name: '明灯' }, { name: '秋风' }]
const roomIdentity = (id: string) => rooms[scope.roomIds.indexOf(id)]!
const shares: OperationsAnalyticsMultiRoomShares = {
  matchingUsers: 6, observedAmount: 50,
  rooms: [
    { roomId: '7', users: 6, userShare: 1, observedAmount: 5, revenueShare: .1 },
    { roomId: '11', users: 6, userShare: 1, observedAmount: 25, revenueShare: .5 },
    { roomId: '22', users: 3, userShare: .5, observedAmount: 20, revenueShare: .4 },
  ],
}

function report(id: string): OperationsAnalyticsReport
{
  return { reportId: id, query: scope } as OperationsAnalyticsReport
}

function mountShares(id = 'first')
{
  return mount(OperationsMultiRoomShares, {
    props: { report: report(id), roomIdentity },
    global: {
      plugins: [i18n, createVuetify({ components: { VAutocomplete, VBtn, VCard, VCardText, VTextField } })],
      stubs: { EChartSurface: true, VAlert: true, VAutocomplete: true, VCheckboxBtn: true,
        VChip: true, VListItem: true, VProgressLinear: true },
    },
  })
}

afterEach(() => readShares.mockReset())

describe('多房互动用户分布', () =>
{
  it('提交全部阈值并用同一次查询切换人数和流水统计', async () =>
  {
    readShares.mockResolvedValue(shares)
    const wrapper = mountShares()
    try
    {
      await flushPromises()
      expect(readShares).toHaveBeenCalledWith('first', { requiredRoomIds: [], minRooms: 2 }, expect.any(AbortSignal))
      const card = wrapper.getComponent(OperationsChartCard)
      expect(card.props('rows')).toEqual([
        [[rooms[0]], formatNumber(6), percent(1)], [[rooms[1]], formatNumber(6), percent(1)], [[rooms[2]], formatNumber(3), percent(.5)],
      ])
      expect(card.props('option')).toMatchObject({ series: [{ data: [1, 1, .5] }] })

      wrapper.getComponent(VAutocomplete).vm.$emit('update:modelValue', ['7', '11'])
      const fields = wrapper.findAll('input[type="number"]')
      await fields[0]!.setValue('3')
      await fields[1]!.setValue('2')
      expect(wrapper.get('button[type="submit"]').attributes('disabled')).toBeDefined()
      await fields[1]!.setValue('4')
      await fields[2]!.setValue('12.5')
      await fields[3]!.setValue('30')
      await wrapper.get('form').trigger('submit')
      await flushPromises()
      expect(readShares).toHaveBeenLastCalledWith('first',
        { requiredRoomIds: ['7', '11'], minRooms: 3, maxRooms: 4, minRevenue: 12.5, minInteractions: 30 }, expect.any(AbortSignal))

      const modes = wrapper.get('[role="group"]').findAll('button')
      await modes[1]!.trigger('click')
      expect(modes[1]!.attributes('aria-pressed')).toBe('true')
      expect(card.props('rows')).toEqual([
        [[rooms[1]], formatMoney(25), percent(.5)], [[rooms[2]], formatMoney(20), percent(.4)], [[rooms[0]], formatMoney(5), percent(.1)],
      ])
      expect(card.props('option')).toMatchObject({ series: [{ data: [.5, .4, .1] }] })
      expect(readShares).toHaveBeenCalledTimes(2)
    }
    finally
    {
      wrapper.unmount()
    }
  })

  it('取消上一报表的请求并以 — 表示没有流水分母', async () =>
  {
    let resolveOld!: (result: OperationsAnalyticsMultiRoomShares) => void
    readShares.mockImplementationOnce(() => new Promise<OperationsAnalyticsMultiRoomShares>(resolve => { resolveOld = resolve }))
    readShares.mockResolvedValueOnce({ ...shares, observedAmount: 0,
      rooms: shares.rooms.map(room => ({ ...room, observedAmount: 0, revenueShare: null })) })
    const wrapper = mountShares()
    try
    {
      const signal = readShares.mock.calls[0]?.[2] as AbortSignal
      await wrapper.setProps({ report: report('second') })
      expect(signal.aborted).toBe(true)
      resolveOld(shares)
      await flushPromises()
      await wrapper.get('[role="group"]').findAll('button')[1]!.trigger('click')
      const card = wrapper.getComponent(OperationsChartCard)
      expect(card.props('option')).toBeUndefined()
      expect(card.props('rows')).toEqual(rooms.map(room => [[room], formatMoney(0), '—']))
      expect(wrapper.text()).toContain(i18n.global.t('operationsAnalytics.multiRoomShares.noRevenue'))
    }
    finally
    {
      wrapper.unmount()
    }
  })
})
