<template>
  <OperationsChartCard :title="label('groupComparison')" :headers="headers" :rows="rows" :option="option" :height="220">
    <template #controls>
      <v-autocomplete v-model="selectedRoomId" :items="roomOptions" item-value="id" :label="t('operationsAnalytics.room')"
                      density="compact" hide-details>
        <template #item="{ props: itemProps, item }">
          <v-list-item v-bind="itemProps" :title="undefined">
            <template #title><OperationsRoomBadge :room="item.room"/></template>
          </v-list-item>
        </template>
        <template #selection="{ item }"><OperationsRoomBadge :room="item.room"/></template>
      </v-autocomplete>
      <v-select v-model="selectedMetric" :items="metricOptions" :label="t('operationsAnalytics.rankings.metric')"
                density="compact" hide-details/>
    </template>
  </OperationsChartCard>
</template>

<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { OperationsAnalyticsRoomActivity } from '@/models/operationsAnalytics'
import { formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import OperationsRoomBadge from './OperationsRoomBadge.vue'
import { formatShare, percent, reportChartGrid, share, useReportChartStyle, type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{
  rooms: OperationsAnalyticsRoomActivity[]
  revisitDays: number
  roomIdentity: (id: string) => OperationsRoomIdentity
}>()
const { t } = useI18n()
const { axes, palette } = useReportChartStyle()
const label = (key: string, args = {}) => t('operationsAnalytics.activity.' + key, args)
const users = computed(() => t('operationsAnalytics.users'))
const revisitLabel = computed(() => label('revisitRate', { days: formatNumber(props.revisitDays) }))
const selectedRoomId = ref(props.rooms[0]?.roomId ?? '')
const selectedRoom = computed(() => props.rooms.find(room => room.roomId === selectedRoomId.value) ?? props.rooms[0])
const roomOptions = computed(() => props.rooms.map(({ roomId: id }) =>
{
  const room = props.roomIdentity(id)
  return { id, room, title: room.name }
}))
const views = ['avgActiveDays', 'avgActiveSessions', 'revisitRate'] as const
const selectedMetric = ref<(typeof views)[number]>('avgActiveDays')
const metricOptions = computed(() => views.map(value => ({
  title: value === 'revisitRate' ? revisitLabel.value : label(value), value,
})))
const headers = computed(() => [label('cohort'), users.value, label('avgActiveDays'), label('avgActiveSessions'),
  label('returningUsers'), label('eligibleUsers'), revisitLabel.value])
const cohorts = computed(() => selectedRoom.value ? [
  { label: t('operationsAnalytics.cohorts.SingleRoom'), values: selectedRoom.value.singleRoom },
  { label: t('operationsAnalytics.cohorts.MultiRoom'), values: selectedRoom.value.multiRoom },
] : [])
const rows = computed(() => cohorts.value.map(({ label: name, values }) => [
  name, formatNumber(values.users), average(values.activeDays, values.users), average(values.activeSessions, values.users),
  formatNumber(values.revisit.returningUsers), formatNumber(values.revisit.eligibleUsers),
  formatShare(values.revisit.returningUsers, values.revisit.eligibleUsers),
]))
const option = computed<EChartsCoreOption>(() => ({
  animation: false, color: [palette.value[0]], grid: { ...reportChartGrid(), top: 10 },
  tooltip: analyticsChartTooltip<{ dataIndex: number }[]>(events =>
  {
    const index = events[0]?.dataIndex ?? -1
    const row = rows.value[index]
    return row && { title: row[0]!, rows: headers.value.slice(1).map((header, column) => ({
      label: header, value: row[column + 1]!,
    })) }
  }, { trigger: 'axis' }),
  xAxis: { ...axes.value, type: 'category', data: cohorts.value.map(group => group.label) },
  yAxis: { ...axes.value, type: 'value', min: 0,
    max: selectedMetric.value === 'revisitRate' ? 1 : undefined,
    axisLabel: { ...axes.value.axisLabel, formatter: selectedMetric.value === 'revisitRate' ? percent : formatAverage },
  },
  series: [{
    name: metricOptions.value.find(metric => metric.value === selectedMetric.value)?.title, type: 'bar', barMaxWidth: 45,
    data: cohorts.value.map(({ values }) =>
    {
      if (selectedMetric.value === 'revisitRate') { return share(values.revisit.returningUsers, values.revisit.eligibleUsers) ?? null }
      const sum = selectedMetric.value === 'avgActiveDays' ? values.activeDays : values.activeSessions
      return share(sum, values.users) ?? null
    }),
  }],
}))

function formatAverage(value: number): string
{
  return formatNumber(value, { maximumFractionDigits: 2 })
}

function average(sum: number, users: number): string
{
  const value = share(sum, users)
  return value === undefined ? '—' : formatAverage(value)
}
</script>
