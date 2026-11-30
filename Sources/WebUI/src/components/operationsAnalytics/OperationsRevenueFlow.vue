<template>
  <OperationsChartCard :title="label('revenueFlow')" :option="option" :headers="headers" :rows="rows"
                       :height="height" :text-columns="[1, 2]" :sankey-focus="resolveFocus"
                       @width-change="chartWidth = $event"/>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useDisplay } from 'vuetify'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { SankeyDataType, SankeyFocusResolver } from '@/components/analytics/sankeyFocus'
import type { OperationsAnalyticsReport, OperationsAnalyticsRevenueKind } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import { chartRoomBadges, chartRoomTooltipTitle, formatShare, useReportChartStyle, type DataRow, type OperationsRoomIdentity } from './reportDisplay'
import { buildSankeyPathIndex, type SankeyInspection } from './sankeyPaths'

interface RevenueFlowNode
{
  name: string
  depth: number
  color: string | undefined
  room?: OperationsRoomIdentity
}

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const { t } = useI18n()
const { width } = useDisplay()
const chartWidth = ref<number>()
const narrow = computed(() => (chartWidth.value ?? width.value) <= 600)
const { colors } = useReportChartStyle()
const height = computed(() => Math.max(340, Math.min(640, 100 + props.report.rooms.length * 18)))
const kindKeys: Record<OperationsAnalyticsRevenueKind, string> = { SuperChat: 'superChat', Gift: 'gifts', Guard: 'guard' }
const label = (key: string) => t('operationsAnalytics.' + key)
const headers = computed(() =>
  ['revenueCohort', 'room', 'category', 'observedRevenue', 'valueFlow.cohortShare', 'valueFlow.roomShare', 'valueFlow.reportShare'].map(label))

const paths = computed(() => props.report.revenueFlows.map(flow => ({
  nodes: ['cohort/' + flow.cohort, 'room/' + flow.roomId, 'kind/' + flow.kind] as const,
  value: flow.amount,
  flow,
})))
const graph = computed(() => buildSankeyPathIndex(paths.value))
const labels = computed(() =>
{
  const style = colors.value
  const cohortColors = { SingleRoom: style.primary, MultiRoom: style.info, Unidentified: style.warning }
  const kindColors = { SuperChat: style.info, Gift: style.success, Guard: style.warning }
  const nodes = new Map<string, RevenueFlowNode>()
  for (const { nodes: [source, roomKey, target], flow } of paths.value)
  {
    nodes.set(source, { name: label('cohorts.' + flow.cohort), depth: 0, color: cohortColors[flow.cohort] })
    const room = props.roomIdentity(flow.roomId)
    nodes.set(roomKey, { name: room.name, depth: 1, color: style.secondary, room })
    nodes.set(target, { name: t('views.common.' + kindKeys[flow.kind]), depth: 2, color: kindColors[flow.kind] })
  }
  return nodes
})
const rows = computed<DataRow[]>(() => paths.value.map(({ nodes: [source, room, target], value }) => [
  labels.value.get(source)!.name, [labels.value.get(room)!.room!], labels.value.get(target)!.name, formatMoney(value),
  formatShare(value, graph.value.nodeValue(source)), formatShare(value, graph.value.nodeValue(room)),
  formatShare(value, props.report.totals.observedAmount),
]))
const resolveFocus: SankeyFocusResolver = (dataType, dataIndex) => graph.value.inspect(dataType, dataIndex)?.focus

function tooltipContent(inspection: SankeyInspection)
{
  const title = inspection.titleNodes.flatMap((key, index) =>
  {
    const node = labels.value.get(key)!
    const part = node.room ? chartRoomTooltipTitle(node.room) : { text: node.name }
    return index ? [{ text: '→' }, part] : [part]
  })
  const shareLabel = inspection.sourceValue === undefined ? 'valueFlow.nodeBranchShare' : 'valueFlow.edgeBranchShare'
  const formatBranch = (value: number) => t('operationsAnalytics.' + shareLabel, { share: formatShare(value, inspection.value) })
  const branches = (['incoming', 'outgoing'] as const).flatMap(direction =>
  {
    const sorted = inspection.branches.filter(branch => branch.direction === direction).sort((a, b) => b.value - a.value)
    const shown = sorted.slice(0, 3).map(branch =>
    {
      const node = labels.value.get(branch.node)!
      return {
        label: t('operationsAnalytics.valueFlow.' + direction, { name: node.name }),
        color: node.color, value: formatMoney(branch.value), share: formatBranch(branch.value),
      }
    })
    const rest = sorted.slice(3)
    if (rest.length)
    {
      const amount = rest.reduce((sum, branch) => sum + branch.value, 0)
      shown.push({
        label: t('operationsAnalytics.valueFlow.' + direction, {
          name: t('operationsAnalytics.valueFlow.otherBranches', { count: formatNumber(rest.length) }),
        }),
        color: undefined, value: formatMoney(amount), share: formatBranch(amount),
      })
    }
    return shown
  })
  return {
    title,
    rows: [
      { label: label('observedRevenue'), value: formatMoney(inspection.value), emphasized: true },
      ...(inspection.sourceValue === undefined ? [] : [
        { label: label('valueFlow.sourceShare'), value: formatShare(inspection.value, inspection.sourceValue) },
      ]),
      { label: label('valueFlow.reportShare'), value: formatShare(inspection.value, props.report.totals.observedAmount) },
      ...branches,
    ],
  }
}

const option = computed<EChartsCoreOption | undefined>(() =>
{
  const { nodes, links, inspect } = graph.value
  if (!links.length) { return undefined }
  const style = colors.value
  const compact = narrow.value
  const rooms = [...labels.value].flatMap(([key, node]) => node.room ? [[key, node.room] as const] : [])
  const badges = chartRoomBadges(rooms, style['on-surface']!, style['surface-variant']!)
  const nodeLabel = {
    color: style['on-surface'], width: compact ? 70 : 120, overflow: 'truncate', fontSize: compact ? 10 : 12, rich: badges.rich,
    formatter: ({ name }: { name: string }) => badges.format(name, compact ? 4 : 8) ?? labels.value.get(name)?.name ?? '',
  }
  return {
    animation: false,
    tooltip: analyticsChartTooltip(({ dataType, dataIndex }: { dataType: SankeyDataType; dataIndex: number }) =>
    {
      const selected = inspect(dataType, dataIndex)
      return selected && tooltipContent(selected)
    }, { trigger: 'item', triggerOn: 'none' }),
    series: [{
      type: 'sankey', orient: compact ? 'vertical' : 'horizontal', nodeAlign: 'justify', draggable: false,
      nodeGap: Math.min(12, 144 / Math.max(1, props.report.rooms.length - 1)),
      left: compact ? 12 : 126, right: compact ? 12 : 126, top: compact ? 28 : 12, bottom: compact ? 30 : 12,
      nodeWidth: 14, emphasis: { focus: 'none', lineStyle: { opacity: .9 }, itemStyle: { opacity: 1 } },
      label: { ...nodeLabel, position: compact ? 'bottom' : 'right' },
      levels: [
        { depth: 0, label: { position: compact ? 'top' : 'left' } },
        { depth: 2, label: { position: compact ? 'bottom' : 'right' } },
      ],
      lineStyle: { color: 'source', opacity: .29, curveness: .53 },
      itemStyle: { opacity: .8 },
      data: nodes.map(name =>
      {
        const node = labels.value.get(name)!
        return { name, depth: node.depth, itemStyle: { color: node.color } }
      }),
      links,
    }],
  }
})
</script>
