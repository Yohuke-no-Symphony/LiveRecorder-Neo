<template>
  <div class="form-stack">
    <div class="d-flex flex-wrap align-center ga-2">
      <strong>{{ t('audienceMedals.jobs.' + job.kind) }}</strong>
      <span>{{ t('audienceMedals.states.' + job.state) }}</span>
      <span v-if="account" class="text-medium-emphasis">{{ t('audienceMedals.actualAccount', { account }) }}</span>
      <span class="text-caption">{{ formatDate(job.createdAtUtc) }}</span>
    </div>
    <div class="d-flex flex-wrap ga-2 text-body-2">
      <span>{{ t('audienceMedals.preferredWorker', { worker: workerName?.(job.workerId) || job.workerId || t('audienceMedals.anyWorker') }) }}</span>
      <span v-if="job.executingWorkerId">{{ t('audienceMedals.executingWorker', { worker: workerName?.(job.executingWorkerId) || job.executingWorkerId }) }}</span>
    </div>
    <p v-if="waitingForWorker || job.waitingForWorker" class="text-body-2 text-medium-emphasis" role="status">
      {{ t(job.workerId ? 'audienceMedals.waitingFixed' : 'audienceMedals.waitingAny') }}
    </p>
    <v-progress-linear v-if="active" :indeterminate="job.state === 'Preparing'" :model-value="job.total ? 100 * job.processed / job.total : 0"
                       :aria-label="t('audienceMedals.progress')" color="primary"/>
    <span class="text-body-2">{{ t('audienceMedals.counts', { done: job.processed, total: job.total, ok: job.succeeded, hidden: job.hidden, failed: job.failed }) }}</span>
    <p v-if="job.error" class="text-body-2">{{ t(job.error === 'AccountUnavailable' ? 'audienceMedals.accountUnavailable' : 'audienceMedals.jobFailed') }}</p>
    <slot/>
  </div>
</template>
<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { AudienceMedalJob } from '@/models/audienceMedals'
import { formatDate } from '@/utilities/format'

const props = defineProps<{ job: AudienceMedalJob; account?: string; workerName?: (id?: string | null) => string; waitingForWorker?: boolean }>()
const { t } = useI18n()
const active = computed(() => ['Preparing', 'Running', 'Queued'].includes(props.job.state))
</script>
