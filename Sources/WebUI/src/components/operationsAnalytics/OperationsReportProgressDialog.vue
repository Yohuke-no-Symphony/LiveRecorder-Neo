<template>
  <v-dialog v-model="opened" max-width="640" scrollable :aria-labelledby="titleId" @after-leave="emit('closed')">
    <ContentCard :title="t('operationsAnalytics.progress.title')" :title-id="titleId">
      <div class="form-stack operations-report-progress">
        <div role="status">
          <p data-report-state class="text-body-2">{{ stateLabel }}</p>
          <p v-if="indexCoverage" class="text-caption text-medium-emphasis">
            {{ t('operationsAnalytics.coverage.sessions', {
              indexed: formatNumber(indexCoverage.indexedSessions), selected: formatNumber(indexCoverage.selectedSessions),
            }) }}
            <template v-if="indexCoverage.pendingSessions > 0">
              · {{ t('operationsAnalytics.coverage.pending', { count: formatNumber(indexCoverage.pendingSessions) }) }}
            </template>
          </p>
        </div>
        <OperationsTaskStages v-if="stages.length" :key="status.id" :stages="stages" task-type="BuildReport"/>
        <v-progress-linear v-else color="primary" :model-value="progress ?? 0"
                           :indeterminate="progress === undefined" :aria-label="stateLabel"/>
        <v-alert v-if="error" type="error" density="compact" role="alert">
          {{ error }}
          <v-btn type="button" variant="text" size="small" :disabled="loading" @click="emit('retry')">
            {{ t('core.errors.retry') }}
          </v-btn>
        </v-alert>
      </div>
      <template #actions>
        <v-btn variant="text" :to="{ path: '/jobs', query: { type: 'BuildReport', search: status.id } }"
               prepend-icon="mdi-progress-clock">{{ t('operationsAnalytics.progress.viewTask') }}</v-btn>
        <v-btn type="button" variant="tonal" @click="opened = false">{{ t('views.common.close') }}</v-btn>
      </template>
    </ContentCard>
  </v-dialog>
</template>

<script setup lang="ts">
import { computed, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import type { OperationsAnalyticsReportStatus } from '@/models/operationsAnalytics'
import { formatNumber } from '@/utilities/format'
import OperationsTaskStages from './OperationsTaskStages.vue'

const opened = defineModel<boolean>({ required: true })
const props = defineProps<{ status: OperationsAnalyticsReportStatus; error?: string; loading?: boolean }>()
const emit = defineEmits<{ closed: []; retry: [] }>()
const { t } = useI18n()
const titleId = useId()
const stateLabel = computed(() => t('operationsAnalytics.states.' + props.status.status))
const indexCoverage = computed(() =>
{
  const { status, coverage } = props.status
  return status === 'WaitingForIndex' || (status === 'WaitingForWorker' && coverage.pendingSessions > 0) ? coverage : undefined
})
const progress = computed(() =>
{
  const coverage = indexCoverage.value
  if (coverage)
  {
    return coverage.selectedSessions > 0 ? 100 * coverage.indexedSessions / coverage.selectedSessions : undefined
  }
  return props.status.progress > 0 ? Math.min(1, props.status.progress) * 100 : undefined
})
const stages = computed(() => (props.status.stages ?? []).map(({ errorCode, ...stage }) => ({
  ...stage, error: errorCode, metrics: [],
})))
</script>
