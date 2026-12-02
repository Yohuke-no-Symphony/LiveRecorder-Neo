<template>
  <OperationsChartCard :title="t('audienceMedals.distribution')" :headers="headers" :rows="rows" :option="option"
                       :description="t('audienceMedals.distributionHint')" :text-columns="[1,2,5]">
    <template #controls>
      <v-select v-model="scope" :items="options" :label="t('audienceMedals.scope')" density="compact" hide-details/>
    </template>
  </OperationsChartCard>
</template>
<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { AudienceMedalReport } from '@/models/audienceMedals'
import { formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import { percent, reportChartGrid, useReportChartStyle } from './reportDisplay'

const props = defineProps<{ streamers: AudienceMedalReport['streamers'] }>()
const { t } = useI18n()
const { axes, palette } = useReportChartStyle()
const scope = ref('All')
const options = computed(() => ['All','Report','Archived','Unmatched'].map(value => ({ value, title: t('audienceMedals.scopes.' + value) })))
const headers = computed(() => ['streamer', 'medalName', 'scope', 'holders', 'holderShare', 'levelCounts'].map(key => t('audienceMedals.' + key)))
const selected = computed(() => props.streamers.filter(row => scope.value === 'All' || row.scope === scope.value)
  .sort((left,right) => right.users - left.users || left.streamerUid.localeCompare(right.streamerUid)))
const rows = computed(() => selected.value.map(row => [
  row.streamerName ? row.streamerName + ' · ' + row.streamerUid : row.streamerUid, row.medalName || '—',
  t('audienceMedals.scopes.' + row.scope), formatNumber(row.users), row.share == null ? '—' : percent(row.share),
  row.levels.map(level => t('audienceMedals.levelCount', { first: level.fromLevel, last: level.fromLevel + 9, count: formatNumber(level.users) })).join(' / '),
]))
const option = computed<EChartsCoreOption>(() => {
  const shown = selected.value.slice(0, 15)
  return {
    animation: false, color: palette.value, grid: reportChartGrid(),
    tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events => {
      const row = rows.value[events[0]?.dataIndex ?? -1]
      return row && { title: row[0]!, rows: row.slice(1).map((value,index) => ({ label: headers.value[index + 1]!, value })) }
    }, { trigger: 'axis' }),
    xAxis: { ...axes.value, type: 'category', data: shown.map(row => row.streamerName || row.streamerUid),
      axisLabel: { ...axes.value.axisLabel, hideOverlap: true, width: 100, overflow: 'truncate' } },
    yAxis: { ...axes.value, type: 'value', minInterval: 1 },
    series: [{ type: 'bar', name: t('audienceMedals.holders'), barMaxWidth: 48, data: shown.map(row => row.users) }],
  }
})
</script>
