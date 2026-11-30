<template>
  <ContentCard :title="t('operationsPreferences.title')">
    <div class="preferences-controls">
      <v-btn-toggle v-model="mode" color="primary" density="compact" variant="outlined" mandatory
                    :aria-label="t('operationsPreferences.title')">
        <v-btn value="group">{{ t('operationsPreferences.group') }}</v-btn>
        <v-btn value="person" :disabled="!uid">{{ t('operationsPreferences.person') }}</v-btn>
        <v-btn v-if="jobId" value="task">{{ t('operationsPreferences.task') }}</v-btn>
      </v-btn-toggle>
      <v-btn icon="mdi-refresh" size="small" variant="text" :aria-label="t('operationsPreferences.refresh')"
             :loading="loading" :disabled="!!action" @click="refresh"/>
    </div>
    <div v-if="mode === 'person' && uid" class="mt-3">
      <AnalyticsUserIdentity :user-id="uid" :user-name="userName || t('operationsAnalytics.unknownUserName')" show-uid/>
    </div>
    <p v-else-if="!uid && mode === 'group'" class="text-body-2 text-medium-emphasis mt-3">
      {{ t('operationsPreferences.chooseUser') }}
      <v-btn variant="text" size="small" @click="$emit('lookup')">{{ t('operationsAnalytics.lookup') }}</v-btn>
    </p>
    <v-alert v-if="error" type="error" class="mt-3" role="alert">{{ error }}</v-alert>
    <p v-if="!readOnlySnapshot && status && !status.enabled" class="text-body-2 text-medium-emphasis mt-3">{{ t('replay.aiDisabled') }}</p>
    <p v-else-if="!readOnlySnapshot && status && !status.workerAvailable" class="text-body-2 text-warning mt-3">{{ t('operationsPreferences.workUnavailable') }}</p>
    <CardActions v-if="auth.canGenerateOperationsAnalytics && (canGenerate || canCancel || action)" embedded class="mt-3">
      <v-btn v-if="canCancel || action === 'cancel'" variant="text" :loading="action === 'cancel'" @click="cancel">
        {{ t('replay.cancel') }}
      </v-btn>
      <v-btn v-if="canGenerate || action === 'generate'" color="primary" prepend-icon="mdi-creation" :loading="action === 'generate'"
             @click="generate">{{ t(job || status?.result ? 'replay.regenerate' : 'replay.generate') }}</v-btn>
    </CardActions>
    <div v-if="job" class="preferences-job mt-4" role="status">
      <span class="text-body-2">{{ t('replay.states.' + job.state) }}</span>
      <span v-if="job.cancelRequested && running" class="text-body-2 text-medium-emphasis">
        {{ t('taskHistory.cancelling') }}
      </span>
      <v-progress-linear v-if="running" :model-value="job.progress" :indeterminate="job.progress <= 0"
                         color="primary" :aria-label="t('replay.progress', { value: Math.round(job.progress) })"/>
      <p v-if="job.state === 'Failed' || job.state === 'Interrupted'" class="text-body-2 text-warning">
        {{ t('replay.aiFailed') }}
      </p>
    </div>
    <template v-if="status?.result">
      <p class="preferences-text text-body-2 mt-4">{{ status.result.overview }}</p>
      <p v-if="!hasDanmu" class="text-body-2 text-medium-emphasis mt-3">{{ t('operationsPreferences.samplesMissing') }}</p>
      <details v-if="roomRows.length" class="preferences-evidence mt-3">
        <summary>{{ t('operationsPreferences.roomAliases') }}</summary>
        <OperationsDataTable :label="t('operationsPreferences.roomAliases')"
                             :headers="[t('operationsPreferences.alias'), t('operationsAnalytics.room')]"
                             :rows="roomRows" :text-columns="[1]"/>
      </details>
      <div v-if="findings.length" class="mt-4">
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
      <div v-if="status.result.limitations.length" class="mt-4">
        <h3 class="section-heading">{{ t('operationsPreferences.limitations') }}</h3>
        <ul class="preferences-limits text-body-2">
          <li v-for="(limit, index) in status.result.limitations" :key="index" class="preferences-text">{{ limit }}</li>
        </ul>
      </div>
    </template>
    <p v-else-if="(status?.enabled || readOnlySnapshot) && !job && !loading && !error" class="text-body-2 text-medium-emphasis mt-4">
      {{ t(readOnlySnapshot ? 'operationsAnalytics.noValues' : 'replay.aiEmpty') }}
    </p>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useOperationsAi } from '@/composables/useOperationsAi'
import type { OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import type { OperationsAiEvidence } from '@/models/operationsAi'
import { useAuthStore } from '@/stores/auth'
import { formatNumber } from '@/utilities/format'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import CardActions from '@/components/common/CardActions.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import OperationsDataTable from './OperationsDataTable.vue'
import type { OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity;
  uid?: string; userName?: string | null; jobId?: string; readOnlySnapshot?: boolean }>()
const emit = defineEmits<{ lookup: []; stale: [] }>()
const { t } = useI18n()
const auth = useAuthStore()
const mode = ref<'group' | 'person' | 'task'>(props.jobId ? 'task' : 'group')
const subject = computed(() => mode.value === 'person' ? props.uid : undefined)
const requestedJob = computed(() => mode.value === 'task' ? props.jobId : undefined)
const reportId = computed(() => props.report.reportId)
const readOnlySnapshot = computed(() => Boolean(props.readOnlySnapshot))
watch(() => props.uid, uid => { if (!uid && mode.value === 'person') { mode.value = 'group' } }, { flush: 'sync' })
watch(() => props.jobId, id => { mode.value = id ? 'task' : 'group' }, { flush: 'sync' })
const { status, job, running, loading, action, error, canGenerate, canCancel, refresh, generate, cancel } =
  useOperationsAi(reportId, subject, requestedJob, () => emit('stale'), readOnlySnapshot)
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
.preferences-controls {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.preferences-controls > .v-btn-toggle {
  min-width: 0;
  max-width: 100%;
  overflow-x: auto;
}

.preferences-job {
  display: grid;
  gap: 6px;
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
