<template>
  <div class="operations-value-flow">
    <OperationsChartCard v-for="flow in flows" :key="flow.key" :title="t('operationsAnalytics.' + flow.key)" :option="flow.option"
                         :headers="flow.headers" :rows="flow.rows" :text-columns="flow.textColumns" :height="flow.height"
                         @width-change="flow.widthChanged" @category-zoom="flow.categoryZoomed"/>
    <OperationsRoomValueBreakdowns :report="report" :room-identity="roomIdentity"/>
  </div>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useDisplay } from 'vuetify'
import type { EChartsCoreOption } from 'echarts/core'
import type { OperationsAnalyticsReport, OperationsAnalyticsRevenueKind } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import OperationsRoomValueBreakdowns from './OperationsRoomValueBreakdowns.vue'
import { chartRoomBadges, formatShare, percent, reportChartGrid, reportingDate, reportingDayScale, share, useReportChartStyle,
  type DataRow, type OperationsRoomIdentity } from './reportDisplay'

interface SankeyNode
{
  name: string
  label: string
  depth: number
  color: string | undefined
  room?: OperationsRoomIdentity
}

interface SankeyLink
{
  source: string
  target: string
  value: number
}

interface FlowView
{
  key: string
  option: EChartsCoreOption
  headers: string[]
  rows: DataRow[]
  height: number
  textColumns?: number[]
  widthChanged?: (width: number) => void
  categoryZoomed?: (firstIndex: number) => void
}

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const { t, locale } = useI18n()
const { width } = useDisplay()
const narrowSankey = computed(() => width.value <= 600)
const { axes, colors, legend, palette } = useReportChartStyle()
const multipleRooms = computed(() => props.report.query.roomIds.length > 1)
const interactionUsers = computed(() => t('views.analytics.interactionUsers'))
const payingUsers = computed(() => t('views.analytics.payingUsers'))
const paymentCapacity = ref(2)
let paymentStart = 0
const kindKeys: Record<OperationsAnalyticsRevenueKind, string> = { SuperChat: 'superChat', Gift: 'gifts', Guard: 'guard' }
const label = (key: string) => t('operationsAnalytics.' + key)
const revenueView = computed(revenueFlow)
const paymentView = computed(payments)
const dailyPaymentView = computed(dailyPaymentRate)
const flows = computed(() => [revenueView.value, paymentView.value, dailyPaymentView.value])
const flowHeight = computed(() => Math.max(340, Math.min(640, 100 + props.report.rooms.length * 18)))

function revenueFlow(): FlowView
{
  const nodes = new Map<string, SankeyNode>()
  const links = new Map<string, SankeyLink>()
  const rows = props.report.revenueFlows.map(flow =>
  {
    const cohort = label('cohorts.' + flow.cohort)
    const room = props.roomIdentity(flow.roomId)
    const kind = t('views.common.' + kindKeys[flow.kind])
    const source = 'cohort/' + flow.cohort
    const transit = 'room/' + flow.roomId
    const target = 'kind/' + flow.kind
    const cohortColors = { SingleRoom: colors.value.primary, MultiRoom: colors.value.info, Unidentified: colors.value.warning }
    const kindColors = { SuperChat: colors.value.info, Gift: colors.value.success, Guard: colors.value.warning }
    nodes.set(source, { name: source, label: cohort, depth: 0, color: cohortColors[flow.cohort] })
    nodes.set(transit, { name: transit, label: room.name, depth: 1, color: colors.value.secondary, room })
    nodes.set(target, { name: target, label: kind, depth: 2, color: kindColors[flow.kind] })
    addLink(links, source, transit, flow.amount)
    addLink(links, transit, target, flow.amount)
    return [cohort, [room], kind, formatMoney(flow.amount)]
  })
  return {
    key: 'revenueFlow', height: flowHeight.value,
    option: sankey(nodes, [...links.values()]),
    headers: ['revenueCohort', 'room', 'category', 'observedRevenue'].map(label), rows, textColumns: [1, 2],
  }
}

function dailyPaymentRate(): FlowView
{
  const days = props.report.days
  const { timestamps, axis } = reportingDayScale(days.map(day => day.date), locale.value)
  const rate = t('views.analytics.payingParticipation')
  const style = colors.value
  return {
    key: 'insights.dailyPaymentRate', height: 252,
    headers: [label('date'), interactionUsers.value, payingUsers.value, rate],
    rows: days.map(({ date, metrics }) => [reportingDate(date, locale.value), formatNumber(metrics.interactionUsers),
      formatNumber(metrics.payingUsers), formatShare(metrics.payingUsers, metrics.interactionUsers)]),
    option: {
      useUTC: true, animation: false, color: [palette.value[0]], grid: { ...reportChartGrid(), top: 12 },
      tooltip: {
        trigger: 'axis', renderMode: 'richText', confine: true,
        backgroundColor: style.surface, borderColor: style['surface-variant'], textStyle: { color: style['on-surface'] },
        valueFormatter: (value: number | null) => value == null ? '—' : percent(value),
      },
      xAxis: { ...axes.value, ...axis, axisLabel: { ...axes.value.axisLabel, ...axis.axisLabel } },
      yAxis: { ...axes.value, type: 'value', min: 0, max: 1, interval: .25,
        axisLabel: { ...axes.value.axisLabel, formatter: percent } },
      series: [{ type: 'line', name: rate, symbolSize: 6, showSymbol: days.length <= 30,
        data: days.map(({ metrics }, index) => [timestamps[index], share(metrics.payingUsers, metrics.interactionUsers) ?? null]) }],
    },
  }
}

function addLink(links: Map<string, SankeyLink>, source: string, target: string, value: number): void
{
  const key = source + '>' + target
  const link = links.get(key)
  links.set(key, { source, target, value: (link?.value ?? 0) + value })
}

function sankey(nodes: Map<string, SankeyNode>, links: SankeyLink[]): EChartsCoreOption
{
  const narrow = narrowSankey.value
  const style = colors.value
  const roomNodes = [...nodes.values()].flatMap(node => node.room ? [[node.name, node.room] as const] : [])
  const badges = chartRoomBadges(roomNodes, style['on-surface']!, style['surface-variant']!)
  const text = (name: string, limit: number) => badges.format(name, limit) ?? nodes.get(name)?.label ?? ''
  const nodeLabel = {
    color: style['on-surface'], width: narrow ? 70 : 120, overflow: 'truncate', fontSize: narrow ? 10 : 12, rich: badges.rich,
    formatter: (event: { name: string }) => text(event.name, narrow ? 4 : 8),
  }
  return {
    animation: false,
    tooltip: {
      trigger: 'item', renderMode: 'richText', confine: true, textStyle: { rich: badges.rich },
      formatter: (event: { name: string; dataType: string; value: number; data: SankeyLink }) =>
      {
        const name = event.dataType === 'edge' ? text(event.data.source, 20) + ' → ' + text(event.data.target, 20) : text(event.name, 20)
        return name + '\n' + formatMoney(event.value)
      },
    },
    series: [{
      type: 'sankey', orient: narrow ? 'vertical' : 'horizontal', nodeAlign: 'justify', draggable: false,
      nodeGap: Math.min(12, 144 / Math.max(1, props.report.rooms.length - 1)),
      left: narrow ? 12 : 126, right: narrow ? 12 : 126, top: narrow ? 28 : 12, bottom: narrow ? 30 : 12,
      nodeWidth: 14, emphasis: { focus: 'adjacency' },
      label: { ...nodeLabel, position: narrow ? 'bottom' : 'right' },
      levels: [
        { depth: 0, label: { position: narrow ? 'top' : 'left' } },
        { depth: 2, label: { position: narrow ? 'bottom' : 'right' } },
      ],
      lineStyle: { color: 'source', opacity: .34, curveness: .53 },
      data: [...nodes.values()].map(node => ({ name: node.name, depth: node.depth, itemStyle: { color: node.color } })),
      links,
    }],
  }
}

function payments(): FlowView
{
  const rooms = props.report.rooms.map(({ roomId, metrics }) => ({ key: roomId, room: props.roomIdentity(roomId), metrics }))
  const groups = multipleRooms.value ? [{ key: 'total', room: undefined, metrics: props.report.totals }, ...rooms] : rooms
  const names = new Map(groups.map(group => [group.key, group.room?.name ?? label('allRooms')]))
  const badges = chartRoomBadges(rooms.map(group => [group.key, group.room]), colors.value['on-surface']!, colors.value['surface-variant']!)
  const groupLabel = (key: string, limit: number) => badges.format(key, limit) ?? names.get(key) ?? ''
  const paymentRate = t('views.analytics.payingParticipation')
  const capacity = paymentCapacity.value
  const zoom = groups.length > capacity
  const startValue = Math.min(paymentStart, Math.max(0, groups.length - capacity))
  const option: EChartsCoreOption = {
    animation: false, color: palette.value, legend: legend.value,
    grid: reportChartGrid(zoom ? 38 : 12),
    tooltip: {
      trigger: 'axis', renderMode: 'richText', confine: true,
      backgroundColor: colors.value.surface, borderColor: colors.value['surface-variant'],
      textStyle: { color: colors.value['on-surface'], rich: badges.rich },
      formatter: (events: { axisValue: string; seriesName: string; value: number }[]) => [
        groupLabel(events[0]?.axisValue ?? '', Number.POSITIVE_INFINITY),
        ...events.map(event => event.seriesName + ' ' + formatNumber(event.value)),
      ].join('\n'),
    },
    xAxis: {
      ...axes.value, type: 'category', data: groups.map(group => group.key),
      axisLabel: { ...axes.value.axisLabel, interval: 0, fontSize: 11, rich: badges.rich,
        formatter: (key: string) => groupLabel(key, 6) },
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
