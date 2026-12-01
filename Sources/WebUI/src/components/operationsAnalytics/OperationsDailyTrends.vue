<template>
  <div class="settings-grid">
    <OperationsChartCard :title="t('operationsAnalytics.interactionTrend')"
                         :headers="[dateTitle, ...interactionSeries.map(series => series.name)]"
                         :option="interactionChart" :rows="interactionRows"/>
    <OperationsChartCard :title="t('operationsAnalytics.revenueTrend')"
                         :headers="[dateTitle, ...revenueSeries.map(series => series.name)]"
                         :option="revenueChart" :rows="revenueRows"/>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import type { OperationsAnalyticsMetrics, OperationsAnalyticsReportDay } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import OperationsChartCard from './OperationsChartCard.vue'
import { interactionCount, reportChartGrid, reportingDate, reportingDayScale, useReportChartStyle } from './reportDisplay'

interface Series
{
  name: string
  value: (metrics: OperationsAnalyticsMetrics) => number
}

const props = defineProps<{ days: readonly OperationsAnalyticsReportDay[]; individual?: boolean }>()
const { t, locale } = useI18n()
const { palette, axes, legend } = useReportChartStyle()
const dateTitle = computed(() => t('operationsAnalytics.date'))
const interactionSeries = computed<Series[]>(() => props.individual
  ? [{ name: t('operationsAnalytics.interactionCount'), value: interactionCount }]
  : [
    { name: t('views.analytics.interactionUsers'), value: metrics => metrics.interactionUsers },
    { name: t('views.analytics.payingUsers'), value: metrics => metrics.payingUsers },
  ])
const revenueSeries = computed<Series[]>(() => [
  { name: t('views.common.superChat'), value: metrics => metrics.superChatAmount },
  { name: t('views.common.gifts'), value: metrics => metrics.giftAmount },
  { name: t('views.common.guard'), value: metrics => metrics.guardAmount },
])
const interactionRows = computed(() => trendRows(interactionSeries.value, formatNumber))
const revenueRows = computed(() => trendRows(revenueSeries.value, formatMoney))
const interactionChart = computed(() => trendChart(interactionSeries.value, false))
const revenueChart = computed(() => trendChart(revenueSeries.value, true))

function trendRows(series: Series[], format: (value: number) => string): string[][]
{
  return props.days.map(day => [reportingDate(day.date, locale.value), ...series.map(item => format(item.value(day.metrics)))])
}

function trendChart(series: Series[], money: boolean): EChartsCoreOption
{
  const axisLabels = axes.value
  const { timestamps, axis: dayAxis } = reportingDayScale(props.days.map(day => day.date), locale.value)
  const format = money ? formatMoney : formatNumber
  return {
    useUTC: true, animation: false, color: palette.value,
    legend: legend.value,
    grid: reportChartGrid(),
    tooltip: analyticsChartTooltip<{ dataIndex: number; seriesIndex: number }[]>(events =>
    {
      const day = props.days[events[0]?.dataIndex ?? -1]
      if (!day) { return }
      return {
        title: reportingDate(day.date, locale.value),
        rows: events.flatMap(({ seriesIndex }) =>
        {
          const metric = series[seriesIndex]
          return metric ? [{ label: metric.name, value: format(metric.value(day.metrics)), color: palette.value[seriesIndex] }] : []
        }),
      }
    }, { trigger: 'axis' }),
    xAxis: { ...axisLabels, ...dayAxis, axisLabel: { ...axisLabels.axisLabel, ...dayAxis.axisLabel } },
    yAxis: {
      ...axisLabels, type: 'value', minInterval: money ? undefined : 1,
      axisLabel: { ...axisLabels.axisLabel, formatter: (value: number) => formatNumber(value, { notation: 'compact', maximumFractionDigits: 1 }) },
    },
    series: series.map(({ name, value }) => ({
      name,
      ...(props.individual ? { type: 'bar', barMaxWidth: 24, stack: money ? 'observedRevenue' : undefined }
        : { type: 'line', symbolSize: 6, showSymbol: timestamps.length <= 30 }),
      data: props.days.map((day, index) => [timestamps[index], value(day.metrics)]),
    })),
  }
}
</script>
