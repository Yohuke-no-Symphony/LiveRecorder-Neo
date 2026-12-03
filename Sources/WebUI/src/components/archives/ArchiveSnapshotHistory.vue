<template>
  <div v-if="canReadArchives" class="form-stack">
    <ContentCard :title="embedded ? undefined : title" :class="{ 'embedded-history': embedded }">
      <template v-if="bvid && !embedded" #suffix>{{ bvid }}</template>
      <template v-if="audienceKind && auth.canPurgeLiveArchives" #header-actions>
        <ArchiveCleanupDialog :kind="audienceKind" :streamer-id="streamerId" :streamer-name="streamerName" @cleaned="afterCleanup"/>
      </template>
      <ArchiveDateFilter :key="streamerId + kind + (bvid ?? '')" @apply="applyRange">
        <template #[metricSlot]>
          <v-select v-if="page?.items.length" v-model="metric" :items="metricOptions" :label="t('archiveData.metric')" density="compact" hide-details/>
          <SkeletonBlock v-else-if="loading && !page" class="metric-placeholder" height="40px"/>
        </template>
      </ArchiveDateFilter>
      <ContentLoadError v-if="error" class="mt-3" :message="error" @retry="load(requestedPage)"/>
      <ArchiveTableLoading v-if="loading && !page" :kind="kind"/>
      <v-progress-linear v-else-if="loading" class="mt-3" indeterminate :aria-label="title"/>
      <template v-if="page?.items.length">
        <EChartSurface v-if="metric && chartData.length" :option="chart" :label="title + ' · ' + archiveMetricLabel(metric)" :height="240"/>
        <AnalyticsTable :label="title" density="compact" :max-height="embedded ? undefined : '25rem'">
          <thead><tr><th scope="col">{{ t('archiveData.observed') }}</th><th scope="col">{{ t('archiveData.status') }}</th>
            <th v-for="key in metricKeys" :key="key" scope="col" class="text-end">{{ archiveMetricLabel(key) }}</th>
            <th scope="col" class="text-end">{{ t('archiveData.coverage') }}</th>
            <th v-if="audienceKind && canReadArchives" scope="col">{{ t('archiveData.audience') }}</th>
          </tr></thead>
          <tbody><tr v-for="item in page.items" :key="item.id">
            <th scope="row">{{ time(item.observedAtUtc) }}</th><td>{{ archiveStatusLabel(item.status) }}</td>
            <td v-for="key in metricKeys" :key="key" class="text-end">{{ archiveMetricValue(item.metrics[key]) }}</td>
            <td class="text-end">{{ item.coverage == null ? '—' : percent(item.coverage) }}</td>
            <td v-if="audienceKind && canReadArchives"><v-btn variant="text" size="small" @click="audienceId = item.id">{{ t('archiveData.audience') }}</v-btn></td>
          </tr></tbody>
        </AnalyticsTable>
      </template>
      <p v-else-if="page && !loading && !error" class="text-body-2 text-medium-emphasis mt-4">{{ t('archiveData.empty') }}</p>
      <template v-if="page && page.total > 0" #actions>
        <span class="me-auto text-caption" aria-live="polite">{{ pageRange }}</span>
        <v-btn icon="mdi-chevron-left" variant="text" size="small" :aria-label="t('operationsAnalytics.previousPage')"
               :disabled="loading || page.page <= 1" @click="load(page.page - 1)"/>
        <v-btn icon="mdi-chevron-right" variant="text" size="small" :aria-label="t('operationsAnalytics.nextPage')"
               :disabled="loading || page.nextPage == null" @click="load(page.nextPage ?? page.page)"/>
      </template>
    </ContentCard>
    <ContentCard v-if="choices.length > 1" :title="t('archiveData.comparison')">
      <form class="form-stack" @submit.prevent="compare">
        <div class="form-row">
          <v-select v-model="beforeId" :items="choices" :label="t('archiveData.before')" hide-details/>
          <v-select v-model="afterId" :items="choices" :label="t('archiveData.after')" hide-details/>
        </div>
        <p v-if="beforeId && afterId && !validComparison" class="text-body-2 text-error">{{ t('archiveData.compareInvalid') }}</p>
        <div><v-btn type="submit" variant="tonal" :disabled="!validComparison || comparing" :loading="comparing">{{ t('archiveData.compare') }}</v-btn></div>
        <ContentLoadError v-if="comparisonError" :message="comparisonError" @retry="compare"/>
        <OperationsDataTable v-if="comparison" :label="t('archiveData.comparison')" :headers="comparisonHeaders" :rows="comparisonRows"/>
      </form>
    </ContentCard>
    <ArchiveSnapshotAudience v-if="audienceId && audienceKind && canReadArchives" :key="audienceId" :streamer-id="streamerId"
                             :snapshot-id="audienceId" :kind="audienceKind"/>
  </div>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { EChartsCoreOption } from 'echarts/core'
import { ArchiveSnapshotsAPI } from '@/apis/ArchiveSnapshotsAPI'
import AnalyticsTable from '@/components/analytics/AnalyticsTable.vue'
import EChartSurface from '@/components/analytics/EChartSurface.vue'
import { analyticsChartTooltip } from '@/components/analytics/analyticsChartTooltip'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import ArchiveTableLoading from './ArchiveTableLoading.vue'
import OperationsDataTable from '@/components/operationsAnalytics/OperationsDataTable.vue'
import { percent } from '@/components/operationsAnalytics/reportDisplay'
import type { ArchivePage, ArchiveSnapshot, ArchiveSnapshotComparison, ArchiveSnapshotKind } from '@/models/archiveSnapshots'
import { PERMISSIONS } from '@/models/auth'
import { useAuthStore } from '@/stores/auth'
import { formatDate as time, formatNumber } from '@/utilities/format'
import ArchiveCleanupDialog from './ArchiveCleanupDialog.vue'
import ArchiveDateFilter from './ArchiveDateFilter.vue'
import ArchiveSnapshotAudience from './ArchiveSnapshotAudience.vue'
import { archiveMetricLabel, archiveMetricValue, archiveStatusLabel } from './archiveSnapshotPresentation'

const props = defineProps<{ streamerId: string; streamerName?: string; kind: ArchiveSnapshotKind; bvid?: string; embedded?: boolean }>()
const { t, locale } = useI18n()
const auth = useAuthStore()
const page = shallowRef<ArchivePage<ArchiveSnapshot>>()
const requestedPage = ref(1)
const loading = ref(false)
const error = ref('')
const applied = shallowRef<{ fromUtc?: string; toUtc?: string }>({})
const metric = ref('')
const beforeId = ref('')
const afterId = ref('')
const observations = shallowRef(new Map<string, ArchiveSnapshot>())
const comparison = shallowRef<ArchiveSnapshotComparison>()
const comparing = ref(false)
const comparisonError = ref('')
const audienceId = ref('')
let controller: AbortController | undefined
let comparisonController: AbortController | undefined
const metricSlot = computed(() => props.kind === 'videos' ? 'before-apply' : 'end')
const title = computed(() => t('archiveData.kinds.' + props.kind))
const canReadArchives = computed(() => auth.hasPermission(PERMISSIONS.viewLiveArchives))
const audienceKind = computed(() => props.kind === 'guards' || props.kind === 'medals' ? props.kind : undefined)
const metricKeys = computed(() => [...new Set((page.value?.items ?? []).flatMap(item => Object.keys(item.metrics)))])
const metricOptions = computed(() => metricKeys.value.map(key => ({ title: archiveMetricLabel(key), value: key })))
const choices = computed(() => [...observations.value.values()].sort((a, b) => a.observedAtUtc.localeCompare(b.observedAtUtc))
  .map(item => ({ value: item.id, title: time(item.observedAtUtc) + ' · ' + archiveStatusLabel(item.status) })))
const validComparison = computed(() => beforeId.value !== afterId.value &&
  Date.parse(observations.value.get(beforeId.value)?.observedAtUtc ?? '') < Date.parse(observations.value.get(afterId.value)?.observedAtUtc ?? ''))
const chartData = computed(() => (page.value?.items ?? []).map(item => [Date.parse(item.observedAtUtc), item.metrics[metric.value] ?? null] as const)
  .sort((a, b) => a[0] - b[0]))
const chart = computed<EChartsCoreOption>(() => ({
  animation: false, grid: { left: 12, right: 12, top: 20, bottom: 8, outerBoundsMode: 'same', outerBoundsContain: 'axisLabel' },
  tooltip: analyticsChartTooltip<{ value: [number, number | null] }[]>(events =>
  {
    const item = events[0]?.value
    return item ? { title: time(new Date(item[0]).toISOString()), rows: [{ label: archiveMetricLabel(metric.value), value: archiveMetricValue(item[1]) }] } : undefined
  }, { trigger: 'axis' }),
  xAxis: { type: 'time', axisLabel: { hideOverlap: true, formatter: (value: number) => new Intl.DateTimeFormat(locale.value,
    { month: '2-digit', day: '2-digit' }).format(value) } },
  yAxis: { type: 'value', minInterval: 1 },
  series: [{ type: 'line', data: chartData.value, connectNulls: false, showSymbol: true }],
}))
const comparisonHeaders = computed(() => [t('archiveData.metric'), t('archiveData.before'), t('archiveData.after'), t('archiveData.delta')])
const comparisonRows = computed(() => comparison.value ? [...new Set([...Object.keys(comparison.value.before.metrics), ...Object.keys(comparison.value.after.metrics)])]
  .map(key => [archiveMetricLabel(key), archiveMetricValue(comparison.value!.before.metrics[key]), archiveMetricValue(comparison.value!.after.metrics[key]),
    archiveMetricValue(comparison.value!.delta[key])]) : [])
const pageRange = computed(() => page.value ? t('operationsAnalytics.pageRange', {
  first: formatNumber((page.value.page - 1) * page.value.pageSize + 1), last: formatNumber(Math.min(page.value.page * page.value.pageSize, page.value.total)),
  total: formatNumber(page.value.total),
}) : '')

async function load(number: number): Promise<void>
{
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  requestedPage.value = number
  loading.value = true
  error.value = ''
  try
  {
    const result = await ArchiveSnapshotsAPI.snapshots(props.streamerId, { kind: props.kind, bvid: props.bvid, ...applied.value, page: number }, signal)
    if (!signal.aborted)
    {
      page.value = result
      observations.value = new Map([...observations.value, ...result.items.map(item => [item.id, item] as const)])
      if (metricKeys.value.length && !metricKeys.value.includes(metric.value)) { metric.value = metricKeys.value[0]! }
    }
  }
  catch (cause) { if (!signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') } }
  finally { if (!signal.aborted) { loading.value = false } }
}

function afterCleanup(): void {
  page.value = undefined
  applyRange(applied.value)
}

function applyRange(range: {fromUtc?: string; toUtc?: string}): void
{
  comparisonController?.abort()
  beforeId.value = afterId.value = audienceId.value = ''
  observations.value = new Map()
  comparison.value = undefined
  applied.value = range
  void load(1)
}

async function compare(): Promise<void>
{
  if (!validComparison.value || comparing.value) { return }
  comparisonController?.abort()
  comparisonController = new AbortController()
  const { signal } = comparisonController
  comparing.value = true
  comparisonError.value = ''
  try
  {
    const result = await ArchiveSnapshotsAPI.compare(props.streamerId, props.kind, beforeId.value, afterId.value, props.bvid, signal)
    if (!signal.aborted) { comparison.value = result }
  }
  catch (cause) { if (!signal.aborted) { comparisonError.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') } }
  finally { if (!signal.aborted) { comparing.value = false } }
}

watch([beforeId, afterId], () => { comparisonController?.abort(); comparing.value = false; comparison.value = undefined; comparisonError.value = '' })
watch([() => props.streamerId, () => props.kind, () => props.bvid, canReadArchives], () =>
{
  controller?.abort()
  comparisonController?.abort()
  comparing.value = false
  page.value = comparison.value = undefined
  if (props.kind === 'guards') { metric.value = 'memberCount' }
  observations.value = new Map()
  beforeId.value = afterId.value = audienceId.value = ''
  applied.value = {}
  if (canReadArchives.value) { void load(1) }
}, { immediate: true })
onScopeDispose(() => { controller?.abort(); comparisonController?.abort() })
</script>

<style scoped>
.metric-placeholder { flex: 1 1 10rem; max-width: min(17rem, 100%); }
.embedded-history {
  border: 0;
  border-radius: 0;
}
</style>
