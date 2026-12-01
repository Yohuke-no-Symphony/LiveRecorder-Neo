<template>
  <OperationsChartCard :title="t('operationsAnalytics.valueFlow.roomPaymentFlow')" :option="option"
                       :headers="headers" :rows="rows" :height="300" :sankey-focus="resolveFocus"/>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { SankeyDataType, SankeyFocusResolver } from '@/components/analytics/sankeyFocus'
import type { OperationsAnalyticsValueInsights } from '@/models/operationsAnalytics'
import { formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import { formatShare, useReportChartStyle } from './reportDisplay'
import { buildSankeyPathIndex } from './sankeyPaths'

const props = defineProps<{
  flows: OperationsAnalyticsValueInsights['interactionToPayingRooms']
  interactionUsers: number
  payingRoomCountLimit?: number
}>()
const { t } = useI18n()
const { colors } = useReportChartStyle()
const label = (key: string) => t('operationsAnalytics.valueFlow.' + key)
const headers = computed(() => [t('operationsAnalytics.rankings.metrics.Rooms'), t('operationsAnalytics.insights.payingRooms'),
  t('operationsAnalytics.users'), label('sourceUserShare'), t('operationsAnalytics.totalShare')])
const graph = computed(() => buildSankeyPathIndex(props.flows.map(flow => ({
  nodes: [interactionNode(flow.interactionRooms), payingNode(flow.payingRooms)], value: flow.users,
}))))
const rows = computed(() => props.flows.map(flow => [
  roomBand(flow.interactionRooms), roomBand(flow.payingRooms), formatNumber(flow.users),
  formatShare(flow.users, graph.value.nodeValue(interactionNode(flow.interactionRooms))),
  formatShare(flow.users, props.interactionUsers),
]))
const resolveFocus: SankeyFocusResolver = (dataType, dataIndex) => graph.value.inspect(dataType, dataIndex)?.focus

const option = computed<EChartsCoreOption | undefined>(() =>
{
  const { nodes, links, inspect } = graph.value
  if (!links.length) { return }
  return {
    animation: false,
    tooltip: analyticsChartTooltip(({ dataType, dataIndex }: { dataType: SankeyDataType; dataIndex: number }) =>
    {
      const selected = inspect(dataType, dataIndex)
      if (!selected) { return }
      return {
        title: selected.titleNodes.map(nodeLabel).join(' → '),
        rows: [
          { label: t('operationsAnalytics.users'), value: formatNumber(selected.value), emphasized: true },
          ...(selected.sourceValue === undefined ? [] : [
            { label: label('sourceUserShare'), value: formatShare(selected.value, selected.sourceValue) },
          ]),
          { label: t('operationsAnalytics.totalShare'), value: formatShare(selected.value, props.interactionUsers) },
          ...selected.branches.map(branch => ({
            label: nodeLabel(branch.node), value: formatNumber(branch.value), color: nodeColor(branch.node),
            share: t('operationsAnalytics.valueFlow.nodeBranchShare', { share: formatShare(branch.value, selected.value) }),
          })),
        ],
      }
    }, { trigger: 'item', triggerOn: 'none' }),
    series: [{
      type: 'sankey', nodeAlign: 'justify', draggable: false, top: 12, bottom: 12, left: 36, right: 36,
      nodeGap: 16, nodeWidth: 14, emphasis: { focus: 'none', lineStyle: { opacity: .9 }, itemStyle: { opacity: 1 } },
      levels: [{ depth: 0, label: { position: 'left' } }, { depth: 1, label: { position: 'right' } }],
      lineStyle: { color: 'source', opacity: .29, curveness: .53 }, itemStyle: { opacity: .8 },
      label: { color: colors.value['on-surface'], formatter: ({ name }: { name: string }) => nodeBand(name) },
      data: nodes.map(name => ({ name, depth: isInteraction(name) ? 0 : 1, itemStyle: { color: nodeColor(name) } })),
      links,
    }],
  }
})

function interactionNode(count: number): string { return 'interaction/' + count }

function payingNode(count: number): string { return 'payment/' + count }

function isInteraction(node: string): boolean { return node.startsWith('interaction/') }

function roomBand(count: number): string
{
  return count === (props.payingRoomCountLimit ?? 4) ? formatNumber(count) + '+' : formatNumber(count)
}

function nodeBand(node: string): string { return roomBand(Number(node.split('/')[1])) }

function nodeLabel(node: string): string
{
  return t('operationsAnalytics.valueFlow.' + (isInteraction(node) ? 'interactionRoomBand' : 'payingRoomBand'), { count: nodeBand(node) })
}

function nodeColor(node: string): string | undefined
{
  return colors.value[isInteraction(node) ? 'primary' : node === payingNode(0) ? 'secondary' : 'info']
}
</script>
