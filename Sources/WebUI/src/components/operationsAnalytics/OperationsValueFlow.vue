<template>
  <div class="operations-value-flow">
    <OperationsRevenueFlow :report="report" :room-identity="roomIdentity"/>
    <OperationsMultiRoomShares v-if="multipleRooms" :report="report" :room-identity="roomIdentity" @stale="emit('stale')"/>
    <OperationsValueInsights :report="report" :insights="valueInsights" :loading="valueInsightsLoading"/>
    <template v-if="report.activityInsights">
      <OperationsCohortPayments :cohorts="report.activityInsights.stickinessPayments"/>
      <OperationsCohortPayments v-if="multipleRooms" :cohorts="report.activityInsights.crossRoomPayments"
                               :window-minutes="report.query.parameters?.crossRoomWindowMinutes ?? 5" cross-room/>
    </template>
    <OperationsChartCard v-for="flow in flows" :key="flow.key" :title="t('operationsAnalytics.' + flow.key)" :option="flow.option"
                         :headers="flow.headers" :rows="flow.rows" :height="flow.height"
                         @width-change="flow.widthChanged" @category-zoom="flow.categoryZoomed"/>
    <OperationsRoomValueBreakdowns :report="report" :room-identity="roomIdentity"/>
  </div>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { OperationsAnalyticsReport, OperationsAnalyticsValueInsights } from '@/models/operationsAnalytics'
import { formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import OperationsCohortPayments from './OperationsCohortPayments.vue'
import OperationsMultiRoomShares from './OperationsMultiRoomShares.vue'
import OperationsRevenueFlow from './OperationsRevenueFlow.vue'
import OperationsRoomValueBreakdowns from './OperationsRoomValueBreakdowns.vue'
import OperationsValueInsights from './OperationsValueInsights.vue'
import { chartRoomBadges, chartRoomTooltipTitle, formatShare, percent, reportChartGrid, reportingDate, reportingDayScale, share, useReportChartStyle,
  type DataRow, type OperationsRoomIdentity } from './reportDisplay'

interface FlowView
{
  key: string
  option: EChartsCoreOption
  headers: string[]
  rows: DataRow[]
  height: number
  widthChanged?: (width: number) => void
  categoryZoomed?: (firstIndex: number) => void
}

const props = defineProps<{
  report: OperationsAnalyticsReport
  roomIdentity: (id: string) => OperationsRoomIdentity
  valueInsights?: OperationsAnalyticsValueInsights | null
  valueInsightsLoading?: boolean
}>()
const emit = defineEmits<{ stale: [] }>()
const { t, locale } = useI18n()
const { axes, colors, legend, palette } = useReportChartStyle()
const multipleRooms = computed(() => props.report.query.roomIds.length > 1)
const interactionUsers = computed(() => t('views.analytics.interactionUsers'))
const payingUsers = computed(() => t('views.analytics.payingUsers'))
const paymentCapacity = ref(2)
let paymentStart = 0
const label = (key: string) => t('operationsAnalytics.' + key)
const paymentView = computed(payments)
const dailyPaymentView = computed(dailyPaymentRate)
const flows = computed(() => [paymentView.value, dailyPaymentView.value])

function dailyPaymentRate(): FlowView
{
  const days = props.report.days
  const { timestamps, axis } = reportingDayScale(days.map(day => day.date), locale.value)
  const rate = t('views.analytics.payingParticipation')
  return {
    key: 'insights.dailyPaymentRate', height: 252,
    headers: [label('date'), interactionUsers.value, payingUsers.value, rate],
    rows: days.map(({ date, metrics }) => [reportingDate(date, locale.value), formatNumber(metrics.interactionUsers),
      formatNumber(metrics.payingUsers), formatShare(metrics.payingUsers, metrics.interactionUsers)]),
    option: {
      useUTC: true, animation: false, color: [palette.value[0]], grid: { ...reportChartGrid(), top: 12 },
      tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
      {
        const day = days[events[0]?.dataIndex ?? -1]
        if (!day) { return }
        return {
          title: reportingDate(day.date, locale.value),
          rows: [
            { label: interactionUsers.value, value: formatNumber(day.metrics.interactionUsers) },
            { label: payingUsers.value, value: formatNumber(day.metrics.payingUsers) },
            { label: rate, value: formatShare(day.metrics.payingUsers, day.metrics.interactionUsers), color: palette.value[0] },
          ],
        }
      }, { trigger: 'axis' }),
      xAxis: { ...axes.value, ...axis, axisLabel: { ...axes.value.axisLabel, ...axis.axisLabel } },
      yAxis: { ...axes.value, type: 'value', min: 0, max: 1, interval: .25,
        axisLabel: { ...axes.value.axisLabel, formatter: percent } },
      series: [{ type: 'line', name: rate, symbolSize: 6, showSymbol: days.length <= 30,
        data: days.map(({ metrics }, index) => [timestamps[index], share(metrics.payingUsers, metrics.interactionUsers) ?? null]) }],
    },
  }
}

function payments(): FlowView
{
  const rooms = props.report.rooms.map(({ roomId, metrics }) => ({ key: roomId, room: props.roomIdentity(roomId), metrics }))
  const groups = multipleRooms.value ? [{ key: 'total', room: undefined, metrics: props.report.totals }, ...rooms] : rooms
  const badges = chartRoomBadges(rooms.map(group => [group.key, group.room]), colors.value['on-surface']!, colors.value['surface-variant']!)
  const paymentRate = t('views.analytics.payingParticipation')
  const capacity = paymentCapacity.value
  const zoom = groups.length > capacity
  const startValue = Math.min(paymentStart, Math.max(0, groups.length - capacity))
  const option: EChartsCoreOption = {
    animation: false, color: palette.value, legend: legend.value,
    grid: reportChartGrid(zoom ? 38 : 12),
    tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
    {
      const group = groups[events[0]?.dataIndex ?? -1]
      if (!group) { return }
      const { room, metrics } = group
      return {
        title: room ? [chartRoomTooltipTitle(room)] : label('allRooms'),
        rows: [
          { label: interactionUsers.value, value: formatNumber(metrics.interactionUsers), color: palette.value[0] },
          { label: payingUsers.value, value: formatNumber(metrics.payingUsers), color: palette.value[1] },
          { label: paymentRate, value: formatShare(metrics.payingUsers, metrics.interactionUsers) },
        ],
      }
    }, { trigger: 'axis' }),
    xAxis: {
      ...axes.value, type: 'category', data: groups.map(group => group.key),
      axisLabel: { ...axes.value.axisLabel, interval: 0, fontSize: 11, rich: badges.rich,
        formatter: (key: string) => badges.format(key, 6) ?? (key === 'total' ? label('allRooms') : '') },
    },
    yAxis: {
      ...axes.value, type: 'value', minInterval: 1,
      axisLabel: { ...axes.value.axisLabel, formatter: (value: number) => formatNumber(value, { notation: 'compact', maximumFractionDigits: 1 }) },
    },
    dataZoom: zoom ? [{ type: 'slider', xAxisIndex: 0, startValue, endValue: startValue + capacity - 1,
      bottom: 6, height: 16, showDetail: false, showDataShadow: false, zoomLock: true, brushSelect: false }] : undefined,
    series: [
      { name: interactionUsers.value, type: 'bar', barMaxWidth: 46, data: groups.map(group => group.metrics.interactionUsers) },
      { name: payingUsers.value, type: 'bar', barMaxWidth: 46, data: groups.map(group => group.metrics.payingUsers) },
    ],
  }
  return {
    key: 'paymentConversion', height: 300, option,
    widthChanged: setPaymentCapacity, categoryZoomed: rememberPaymentStart,
    headers: [label('room'), interactionUsers.value, payingUsers.value, paymentRate],
    rows: groups.map(({ room, metrics }) => [
      room ? [room] : label('allRooms'), formatNumber(metrics.interactionUsers), formatNumber(metrics.payingUsers),
      formatShare(metrics.payingUsers, metrics.interactionUsers),
    ]),
  }
}

function setPaymentCapacity(width: number): void
{
  const axisSpace = 68
  const roomLabelSpace = 110
  paymentCapacity.value = Math.max(2, Math.floor((width - axisSpace) / roomLabelSpace))
}

function rememberPaymentStart(firstIndex: number): void
{
  paymentStart = Math.max(0, Math.round(firstIndex))
}
</script>

<style scoped>
.operations-value-flow {
  display: grid;
  gap: var(--ui-layout-gap);
  min-width: 0;
}
</style>
