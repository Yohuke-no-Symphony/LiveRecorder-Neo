<template>
  <ContentCard :title="t('audienceMedals.title')">
    <template v-if="!readOnly && canCollect" #header-actions>
      <v-btn size="small" variant="tonal" :loading="syncing" :disabled="jobActive" @click="sync">
        {{ t('audienceMedals.syncMissing') }}
      </v-btn>
    </template>
    <div class="form-stack">
      <v-alert v-if="error" type="error" role="alert">
        {{ error }} <v-btn size="small" variant="text" @click="load">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-progress-linear v-else-if="loading && !insights" indeterminate :aria-label="t('audienceMedals.title')"/>
      <template v-if="insights">
        <OperationsSummaryCards compact :cards="cards"/>
        <p class="text-body-2 text-medium-emphasis">{{ t('audienceMedals.cutoff', { time: time(insights.asOfUtc) }) }}</p>
        <p v-if="insights.firstObservedAtUtc" class="text-body-2">{{ t('audienceMedals.observedRange', { from: time(insights.firstObservedAtUtc), to: time(insights.lastObservedAtUtc) }) }}</p>
      </template>
      <MedalJobProgress v-if="job" :job="job"/>
      <v-alert v-if="syncError || jobError" type="error" role="alert">{{ syncError || jobError }}
        <v-btn v-if="jobError" size="small" variant="text" @click="loadJob">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
    </div>
  </ContentCard>
  <template v-if="insights">
    <MedalDistributionChart :streamers="insights.streamers"/>
    <div class="settings-grid">
      <MedalLevelChart :groups="insights.streamerLevels" :title="t('audienceMedals.roomLevels')" :description="t('audienceMedals.roomHint')"/>
      <MedalLevelChart :groups="insights.highestLevels" :title="t('audienceMedals.highestLevels')" :description="t('audienceMedals.highestHint')"/>
    </div>
  </template>
</template>
<script setup lang="ts">
import { computed, onMounted, onScopeDispose, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useAuthStore } from '@/stores/auth'
import { PERMISSIONS } from '@/models/auth'
import { AudienceMedalsAPI } from '@/apis/AudienceMedalsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import { useContentResource } from '@/composables/useContentResource'
import { usePolling } from '@/composables/usePolling'
import { isActiveMedalJob } from '@/models/audienceMedals'
import type { OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import { formatNumber } from '@/utilities/format'
import MedalDistributionChart from './MedalDistributionChart.vue'
import MedalLevelChart from './MedalLevelChart.vue'
import MedalJobProgress from './MedalJobProgress.vue'
import OperationsSummaryCards from './OperationsSummaryCards.vue'
import { formatShare, reportingTime } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; readOnly?: boolean }>()
const { t, locale } = useI18n()
const auth = useAuthStore()
const canCollect = computed(() => auth.hasPermission(PERMISSIONS.manageArchiveCollection))
const controller = new AbortController()
const { data: insights, loading, error, load } = useContentResource(() => AudienceMedalsAPI.report(props.report.reportId, controller.signal))
const { data: job, error: jobError, load: loadJob } = useContentResource(() => AudienceMedalsAPI.reportJob(props.report.reportId, controller.signal))
const jobActive = computed(() => isActiveMedalJob(job.value))
const syncing = ref(false)
const syncError = ref('')
const time = (value: string | null | undefined) => reportingTime(value, locale.value, props.report.timeZone)
const cards = computed(() => {
  const data = insights.value
  if (!data) { return [] }
  return [
    { label: t('audienceMedals.coverage'), value: formatShare(data.coveredUsers, data.totalUsers),
      detail: formatNumber(data.coveredUsers) + ' / ' + formatNumber(data.totalUsers) },
    { label: t('audienceMedals.stale'), value: formatNumber(data.staleUsers) },
    { label: t('audienceMedals.noObservation'), value: formatNumber(data.totalUsers - data.coveredUsers) },
  ]
})
onMounted(() => {
  void load()
  if (!props.readOnly && canCollect.value) { void loadJob() }
})
usePolling(async () => { if (!props.readOnly && canCollect.value && jobActive.value && !syncing.value) { await loadJob() } }, 5000, false)
onScopeDispose(() => controller.abort())

async function sync(): Promise<void>
{
  if (syncing.value || jobActive.value || !canCollect.value) { return }
  syncing.value = true
  syncError.value = ''
  try { job.value = await AudienceMedalsAPI.syncReport(props.report.reportId) }
  catch (error) { syncError.value = error instanceof Error ? error.message : t('components.common.operationFailed') }
  finally { syncing.value = false }
}
</script>
