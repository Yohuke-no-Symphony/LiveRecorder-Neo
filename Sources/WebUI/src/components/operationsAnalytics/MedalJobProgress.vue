<template>
  <div class="form-stack">
    <div class="d-flex flex-wrap align-center ga-2">
      <strong>{{ t('audienceMedals.jobs.' + job.kind) }}</strong>
      <span>{{ t('audienceMedals.states.' + job.state) }}</span>
      <span v-if="account" class="text-medium-emphasis">{{ t('audienceMedals.actualAccount', { account }) }}</span>
      <span class="text-caption">{{ formatDate(job.createdAtUtc) }}</span>
    </div>
    <MedalSessionLink v-if="job.kind === 'Session' && job.sessionId" :session-id="job.sessionId" :session-title="job.sessionTitle"/>
    <div class="d-flex flex-wrap ga-2 text-body-2">
      <span>{{ t('audienceMedals.preferredWorker', { worker: workerName?.(job.workerId) || job.workerId || t('audienceMedals.anyWorker') }) }}</span>
      <span v-if="job.executingWorkerId">{{ t('audienceMedals.executingWorker', { worker: workerName?.(job.executingWorkerId) || job.executingWorkerId }) }}</span>
    </div>
    <p v-if="job.waitingForWorker && stage?.substate !== 'WaitingForWorker'" class="text-body-2 text-medium-emphasis" role="status">
      {{ t(job.workerId ? 'audienceMedals.waitingFixed' : 'audienceMedals.waitingAny') }}
    </p>
    <div v-if="stages.length">
      <TaskStages :stages="stages" task-type="CollectAudienceMedals" :selected-id="stage?.id" expanded
                  @select="selectedStageId = $event"/>
      <TaskStageDetails v-if="stage" :stage="stage" task-type="CollectAudienceMedals" :error="stageError"/>
    </div>
    <div v-else class="text-body-2">
      <p>{{ t('audienceMedals.counts', { done: job.processed, total: job.total, ok: job.succeeded, hidden: job.hidden, failed: job.failed }) }}</p>
    </div>
    <ul v-if="failures.length && (!stage || stage.id === 'CollectingMedals')" class="ps-5 text-body-2">
      <li v-for="[reason, count] in failures" :key="reason">{{ t('audienceMedals.failuresByReason', { reason: medalFailureLabel(reason), count }) }}</li>
    </ul>
    <p v-if="job.error && !stageError" class="text-body-2">{{ t(job.error === 'AccountUnavailable' ? 'audienceMedals.accountUnavailable' : 'audienceMedals.jobFailed') }}</p>
  </div>
</template>
<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import TaskStageDetails from '@/components/tasks/TaskStageDetails.vue'
import TaskStages from '@/components/tasks/TaskStages.vue'
import type { AudienceMedalJob } from '@/models/audienceMedals'
import { formatDate } from '@/utilities/format'
import { taskStageError } from '@/utilities/taskHistory'
import { medalFailureLabel } from './reportDisplay'
import MedalSessionLink from './MedalSessionLink.vue'

const props = defineProps<{ job: AudienceMedalJob; account?: string; workerName?: (id?: string | null) => string; stageId?: string }>()
const { t } = useI18n()
const stages = computed(() => props.job.stages ?? [])
const selectedStageId = ref<string>()
watch([() => props.job.id, () => props.stageId], () => { selectedStageId.value = props.stageId }, { immediate: true })
const stage = computed(() => stages.value.find(item => item.id === selectedStageId.value)
  ?? stages.value.find(item => item.state === 'Running' || item.state === 'Waiting')
  ?? [...stages.value].reverse().find(item => !['Pending', 'Queued', 'Skipped'].includes(item.state))
  ?? stages.value[0])
const stageError = computed(() => stage.value ? taskStageError(stage.value, props.job.error) : '')
const failures = computed(() => {
  if (!props.job.failureReasons) { return [] }
  const entries = Object.entries(props.job.failureReasons).filter(([, count]) => count > 0)
  const unrecorded = props.job.failed - entries.reduce((sum, [, count]) => sum + count, 0)
  if (unrecorded > 0) { entries.push(['Unspecified', unrecorded]) }
  return entries
})
</script>
