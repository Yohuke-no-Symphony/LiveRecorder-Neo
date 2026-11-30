<template>
  <ContentCard :title="t('operationsPreferences.title')">
    <template v-if="hasTarget" #header-actions>
      <v-btn icon="mdi-refresh" size="small" variant="text" type="button" :aria-label="t('operationsPreferences.refresh')"
             :title="t('operationsPreferences.refresh')" :loading="loading" :disabled="!!action" @click="refresh"/>
    </template>
    <v-tabs v-model="mode" color="primary" density="compact" show-arrows class="preferences-tabs"
            :aria-label="t('operationsPreferences.title')">
      <v-tab v-for="scope in modes" :id="panelId + '-' + scope" :key="scope" :value="scope" :aria-controls="panelId">
        {{ t('operationsPreferences.' + scope) }}
      </v-tab>
    </v-tabs>
    <div :id="panelId" role="tabpanel" :aria-labelledby="panelId + '-' + mode" tabindex="0" class="preferences-panel">
      <div v-if="mode === 'person' || job || showEmpty || canGenerate || canCancel || action" class="preferences-toolbar">
        <div v-if="mode === 'person'" class="preferences-user">
          <AnalyticsUserIdentity v-if="uid" :user-id="uid" :user-name="userName || t('operationsAnalytics.unknownUserName')" show-uid/>
          <v-btn type="button" color="primary" size="small" :variant="uid ? 'text' : 'tonal'" prepend-icon="mdi-account-search-outline"
                 @click="emit('lookup', $event.currentTarget)">
            {{ t(uid ? 'operationsPreferences.changeUser' : 'operationsPreferences.chooseUser') }}
          </v-btn>
        </div>
        <div v-if="job" role="status">
          <v-chip v-if="job.cancelRequested && running" color="warning">{{ t('taskHistory.cancelling') }}</v-chip>
          <StatusChip v-else :status="job.state"/>
        </div>
        <p v-else-if="showEmpty" class="text-body-2 text-medium-emphasis">
          {{ t(readOnlySnapshot ? 'operationsAnalytics.noValues' : 'replay.aiEmpty') }}
        </p>
        <CardActions v-if="canGenerate || canCancel || action" embedded class="preferences-actions">
          <v-btn v-if="canCancel || action === 'cancel'" type="button" variant="text" size="small"
                 :loading="action === 'cancel'" @click="cancel">{{ t('replay.cancel') }}</v-btn>
          <v-btn v-if="canGenerate || action === 'generate'" type="button" color="primary" size="small" prepend-icon="mdi-creation"
                 :loading="action === 'generate'" @click="generate">{{ t(job || status?.result ? 'replay.regenerate' : 'replay.generate') }}</v-btn>
        </CardActions>
      </div>
      <v-alert v-if="error" type="error" density="compact" role="alert">{{ error }}</v-alert>
      <p v-if="!readOnlySnapshot && status && !status.enabled" class="text-body-2 text-medium-emphasis">
        {{ t('replay.aiDisabled') }}
      </p>
      <p v-else-if="!readOnlySnapshot && status && !status.workerAvailable" class="text-body-2 text-warning">
        {{ t('operationsPreferences.workUnavailable') }}
      </p>
      <template v-if="job">
        <OperationsTaskStages v-if="job.stages?.length" :key="job.id + ':' + (job.attempt ?? 0)"
                              :stages="job.stages" :job-error="job.error" task-type="AudiencePreferences" compact/>
        <v-progress-linear v-else-if="running" :model-value="job.progress" :indeterminate="job.progress <= 0"
                           color="primary" :aria-label="t('replay.progress', { value: Math.round(job.progress) })"/>
        <p v-if="job.state === 'Failed' || job.state === 'Interrupted'" class="text-body-2 text-warning preferences-text">
          {{ job.error || t('replay.aiFailed') }}
        </p>
      </template>
      <div v-if="status?.result" class="preferences-result">
        <p class="preferences-text text-body-2">{{ status.result.overview }}</p>
        <p v-if="!hasDanmu" class="text-body-2 text-medium-emphasis">{{ t('operationsPreferences.samplesMissing') }}</p>
        <div v-if="findings.length">
          <h3 class="section-heading">{{ t('operationsPreferences.findings') }}</h3>
          <article v-for="(finding, index) in findings" :key="index" class="preferences-finding">
            <h4 class="text-subtitle-2">{{ t('operationsPreferences.categories.' + finding.category) }}</h4>
            <p class="preferences-text text-body-2 mt-1">{{ finding.summary }}</p>
            <details v-if="finding.evidence.length" class="preferences-evidence mt-2">
              <summary>{{ t('operationsPreferences.evidence', { count: formatNumber(finding.evidence.length) }) }}</summary>
              <ul>
                <li v-for="source in finding.evidence" :key="source.id" class="mt-2">
                  <strong class="text-body-2">{{ source.label }}</strong>
                  <p class="preferences-text text-body-2">{{ source.text }}</p>
                </li>
              </ul>
            </details>
          </article>
        </div>
        <details v-if="roomRows.length" class="preferences-evidence">
          <summary>{{ t('operationsPreferences.roomAliases') }}</summary>
          <OperationsDataTable :label="t('operationsPreferences.roomAliases')"
                               :headers="[t('operationsPreferences.alias'), t('operationsAnalytics.room')]"
                               :rows="roomRows" :text-columns="[1]"/>
        </details>
        <div v-if="status.result.limitations.length">
          <h3 class="section-heading">{{ t('operationsPreferences.limitations') }}</h3>
          <ul class="preferences-limits text-body-2">
            <li v-for="(limit, index) in status.result.limitations" :key="index" class="preferences-text">{{ limit }}</li>
          </ul>
        </div>
      </div>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, ref, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useOperationsAi } from '@/composables/useOperationsAi'
import type { OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import type { OperationsAiEvidence } from '@/models/operationsAi'
import { formatNumber } from '@/utilities/format'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import CardActions from '@/components/common/CardActions.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import StatusChip from '@/components/common/StatusChip.vue'
import OperationsDataTable from './OperationsDataTable.vue'
import OperationsTaskStages from './OperationsTaskStages.vue'
import type { OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity;
  uid?: string; userName?: string | null; jobId?: string; readOnlySnapshot?: boolean }>()
const emit = defineEmits<{ lookup: [trigger: EventTarget | null]; stale: [] }>()
const { t } = useI18n()
const panelId = useId()
const mode = ref<'group' | 'person' | 'task'>(props.jobId ? 'task' : 'group')
const modes = computed(() => props.jobId ? ['group', 'person', 'task'] : ['group', 'person'])
const subject = computed(() => mode.value === 'person' ? props.uid || null : undefined)
const requestedJob = computed(() => mode.value === 'task' ? props.jobId : undefined)
const reportId = computed(() => props.report.reportId)
const readOnlySnapshot = computed(() => Boolean(props.readOnlySnapshot))
watch(() => props.jobId, id => { mode.value = id ? 'task' : 'group' }, { flush: 'sync' })
const { status, job, running, loading, action, error, hasTarget, canGenerate, canCancel, refresh, generate, cancel } =
  useOperationsAi(reportId, subject, requestedJob, () => emit('stale'), readOnlySnapshot)
const showEmpty = computed(() => hasTarget.value && (status.value?.enabled || readOnlySnapshot.value)
  && !status.value?.result && !job.value && !loading.value && !error.value)
const sources = computed(() => new Map((status.value?.evidence ?? []).map(source => [source.id, source])))
const hasDanmu = computed(() => (status.value?.evidence ?? []).some(source => source.kind === 'Danmu'))
const findings = computed(() => (status.value?.result?.findings ?? []).map(finding => ({
  ...finding,
  evidence: finding.evidenceIds.map(id => sources.value.get(id)).filter((source): source is OperationsAiEvidence => !!source),
})))
const roomRows = computed(() => props.report.query.roomIds.map((id, index) => [
  t('operationsPreferences.roomAlias', { number: index + 1 }), [props.roomIdentity(id)],
]))
</script>

<style scoped>
.preferences-tabs {
  border-block-end: 1px solid rgba(var(--v-theme-on-surface), .1);
}

.preferences-panel, .preferences-result {
  display: grid;
  min-width: 0;
  gap: 12px;
}

.preferences-panel {
  padding-block-start: 12px;
}

.preferences-toolbar, .preferences-user {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  min-width: 0;
  gap: 8px 12px;
}

.preferences-actions {
  margin-inline-start: auto;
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

.preferences-evidence > summary {
  cursor: pointer;
  color: rgb(var(--v-theme-primary));
}

.preferences-evidence ul {
  list-style: none;
  padding-inline-start: 12px;
  border-inline-start: 2px solid rgba(var(--v-theme-primary), .35);
}

.preferences-limits {
  padding-inline-start: 1.25rem;
}
</style>
