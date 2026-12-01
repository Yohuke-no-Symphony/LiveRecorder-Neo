<template>
  <ContentCard class="preferences-card" :title="t('operationsPreferences.title')">
    <template v-if="hasTarget" #header-actions>
      <div class="preferences-header-actions">
        <div v-if="job" class="preferences-job">
          <div role="status" :class="{ 'd-sr-only': running }">
            <span v-if="running">{{ t(job.cancelRequested ? 'taskHistory.cancelling' : 'replay.states.' + job.state) }}</span>
            <StatusChip v-else :status="job.state"/>
          </div>
          <AiAnalysisDetailsDialog v-model="detailsOpen" purpose="AudiencePreferences" :job="displayJob" :loading="loading"
                                   :busy="Boolean(action)" :error="error" :can-generate="auth.canGenerateOperationsAnalytics"
                                   :can-cancel="canCancel && !action" @refresh="refresh" @cancel="cancel">
            <template #activator="{ props: activatorProps }">
              <v-btn v-bind="activatorProps" type="button" icon size="small" variant="text"
                     :aria-label="t('replay.details')" :title="t('replay.details')">
                <v-progress-circular v-if="running" color="primary" indeterminate size="20" width="2" aria-hidden="true"/>
                <v-icon v-else icon="mdi-information-outline" aria-hidden="true"/>
              </v-btn>
            </template>
          </AiAnalysisDetailsDialog>
        </div>
        <v-btn v-if="canGenerate || action === 'generate'" type="button" color="primary" size="small" prepend-icon="mdi-creation"
               :loading="action === 'generate'" @click="generate">{{ t(job || status?.result ? 'replay.regenerate' : 'replay.generate') }}</v-btn>
        <v-btn icon="mdi-refresh" size="small" variant="text" type="button" :aria-label="t('operationsPreferences.refresh')"
               :title="t('operationsPreferences.refresh')" :loading="loading" :disabled="!!action" @click="refresh"/>
      </div>
    </template>
    <div class="preferences-panel">
      <p v-if="showEmpty" class="text-body-2 text-medium-emphasis">
        {{ t(readOnlySnapshot ? 'operationsAnalytics.noValues' : 'replay.aiEmpty') }}
      </p>
      <v-alert v-if="error" type="error" density="compact" role="alert">{{ error }}</v-alert>
      <p v-if="!readOnlySnapshot && status && !status.enabled" class="text-body-2 text-medium-emphasis">
        {{ t('replay.aiDisabled') }}
      </p>
      <p v-else-if="!readOnlySnapshot && status && !status.workerAvailable" class="text-body-2 text-warning">
        {{ t('operationsPreferences.workUnavailable') }}
      </p>
      <p v-if="job?.state === 'Failed' || job?.state === 'Interrupted'" class="text-body-2 text-warning preferences-text">
        {{ displayJob?.error || t('replay.aiFailed') }}
      </p>
      <div v-if="status?.result" class="preferences-result">
        <p class="preferences-text text-body-2">{{ formatText(status.result.overview) }}</p>
        <p v-if="!hasArchiveEvidence" class="text-body-2 text-medium-emphasis">{{ t('operationsPreferences.samplesMissing') }}</p>
        <div v-if="findings.length">
          <h3 class="section-heading">{{ t('operationsPreferences.findings') }}</h3>
          <article v-for="(finding, index) in findings" :key="index" class="preferences-finding">
            <h4 class="text-subtitle-2">{{ t('operationsPreferences.categories.' + finding.category) }}</h4>
            <p class="preferences-text text-body-2 mt-1">{{ formatText(finding.summary) }}</p>
            <OperationsAiEvidenceList :evidence="finding.evidence" :format-text="formatText"/>
          </article>
        </div>
        <div v-if="status.result.limitations.length">
          <h3 class="section-heading">{{ t('operationsPreferences.limitations') }}</h3>
          <ul class="preferences-limits text-body-2">
            <li v-for="(limit, index) in status.result.limitations" :key="index" class="preferences-text">{{ formatText(limit) }}</li>
          </ul>
        </div>
      </div>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useOperationsAi } from '@/composables/useOperationsAi'
import type { OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import type { OperationsAiEvidence } from '@/models/operationsAi'
import { useAuthStore } from '@/stores/auth'
import AiAnalysisDetailsDialog from '@/components/analytics/AiAnalysisDetailsDialog.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import StatusChip from '@/components/common/StatusChip.vue'
import OperationsAiEvidenceList from './OperationsAiEvidenceList.vue'
import { operationsRoomText } from './operationsRoomText'
import type { OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity;
  jobId?: string; readOnlySnapshot?: boolean }>()
const emit = defineEmits<{ stale: [] }>()
const { t } = useI18n()
const auth = useAuthStore()
const detailsOpen = ref(false)
const subject = computed(() => props.report.query.uid ?? undefined)
const requestedJob = computed(() => props.jobId)
const reportId = computed(() => props.report.reportId)
const readOnlySnapshot = computed(() => Boolean(props.readOnlySnapshot))
const { status, job, running, loading, action, error, hasTarget, canGenerate, canCancel, refresh, generate, cancel } =
  useOperationsAi(reportId, subject, requestedJob, () => emit('stale'), readOnlySnapshot)
const formatText = computed(() => operationsRoomText(status.value?.roomAliases?.map(item => item.roomId) ?? props.report.query.roomIds,
  id => props.roomIdentity(id).name))
const displayJob = computed(() => job.value && {
  ...job.value,
  title: formatText.value(job.value.title ?? ''),
  error: job.value.error && formatText.value(job.value.error),
  stages: job.value.stages?.map(stage => ({ ...stage, error: stage.error && formatText.value(stage.error) })),
})
watch(() => job.value?.id, () => { detailsOpen.value = false }, { flush: 'sync' })
const showEmpty = computed(() => hasTarget.value && (status.value?.enabled || readOnlySnapshot.value)
  && !status.value?.result && !job.value && !loading.value && !error.value)
const sources = computed(() => new Map((status.value?.evidence ?? []).map(source => [source.id, source])))
const hasArchiveEvidence = computed(() => (status.value?.evidence ?? []).some(source => source.kind !== 'Metrics'))
const findings = computed(() => (status.value?.result?.findings ?? []).map(finding => ({
  ...finding,
  evidence: finding.evidenceIds.map(id => sources.value.get(id)).filter((source): source is OperationsAiEvidence => !!source),
})))
</script>

<style scoped>
.preferences-card :deep(.card-header-actions) {
  min-width: 0;
  margin-inline-start: auto;
}

.preferences-panel, .preferences-result {
  display: grid;
  min-width: 0;
  gap: 12px;
}

.preferences-header-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: flex-end;
  min-width: 0;
  gap: 4px 6px;
}

.preferences-job {
  display: flex;
  align-items: center;
  gap: 4px;
}

.preferences-result:not(:first-child) {
  border-block-start: 1px solid rgba(var(--v-theme-on-surface), .12);
  padding-block-start: 12px;
}

.preferences-finding {
  border-block-start: 1px solid rgba(var(--v-theme-on-surface), .12);
  padding-block: 12px;
}

.preferences-text {
  overflow-wrap: anywhere;
  white-space: pre-wrap;
}

.preferences-limits {
  padding-inline-start: 1.25rem;
}
</style>
