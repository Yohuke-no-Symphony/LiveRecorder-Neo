<template>
  <v-dialog v-model="opened" max-width="680" scrollable :persistent="busy" :aria-labelledby="titleId">
    <ContentCard :title="t('audienceMedals.taskDetails')" :title-id="titleId">
      <div class="form-stack">
        <v-alert v-if="loadError" type="error" role="alert">
          {{ loadError }} <v-btn variant="text" size="small" @click="loadJob">{{ t('core.errors.retry') }}</v-btn>
        </v-alert>
        <v-progress-linear v-if="loading && !job" indeterminate color="primary" :aria-label="t('taskHistory.loading')"/>
        <template v-if="job">
          <MedalJobProgress :job="job" :account="accountName(job.accountId)" :worker-name="workerName" :stage-id="stageId"/>
          <p v-if="cooldown" class="text-body-2" role="status">{{ t('audienceMedals.cooldown', { time: formatDate(cooldown) }) }}</p>
          <template v-if="job.state === 'Paused'">
            <v-select v-model="resumeAccountId" :items="resumeOptions" :loading="accountsLoading"
                      :label="t('audienceMedals.resumeAccount')" :disabled="busy || accountsLoading"/>
            <div class="d-flex flex-wrap ga-2">
              <v-btn variant="tonal" :disabled="busy || accountsLoading" @click="act('resume')">{{ t('audienceMedals.resume') }}</v-btn>
              <v-btn v-if="auth.isAdmin" variant="text" to="/admin/accounts">{{ t('audienceMedals.manageAccounts') }}</v-btn>
            </div>
          </template>
          <v-alert v-if="accountsError" type="error" role="alert">
            {{ accountsError }} <v-btn variant="text" size="small" @click="loadAccounts">{{ t('core.errors.retry') }}</v-btn>
          </v-alert>
          <v-alert v-if="workersError" type="error" role="alert">
            {{ workersError }} <v-btn variant="text" size="small" @click="loadWorkers">{{ t('core.errors.retry') }}</v-btn>
          </v-alert>
        </template>
        <p v-else-if="!loading && !loadError" class="text-body-2 text-medium-emphasis">{{ t('audienceMedals.noJobs') }}</p>
        <v-alert v-if="actionError" type="error" role="alert">{{ actionError }}</v-alert>
      </div>
      <template #actions>
        <v-btn v-if="isActiveMedalJob(job)" :disabled="busy" variant="text" color="error" @click="act('cancel')">
          {{ t('audienceMedals.cancelJob') }}
        </v-btn>
        <v-btn variant="text" :disabled="busy" @click="opened = false">{{ t('views.common.close') }}</v-btn>
      </template>
    </ContentCard>
  </v-dialog>
</template>

<script setup lang="ts">
import { computed, ref, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AudienceMedalsAPI } from '@/apis/AudienceMedalsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import { useMedalCollectionOptions } from '@/composables/useMedalCollectionOptions'
import { usePolling } from '@/composables/usePolling'
import { isActiveMedalJob, type AudienceMedalJobStatus } from '@/models/audienceMedals'
import { formatDate } from '@/utilities/format'
import { useAuthStore } from '@/stores/auth'
import MedalJobProgress from './MedalJobProgress.vue'

const opened = defineModel<boolean>({ required: true })
const props = defineProps<{ jobId: string; stageId?: string }>()
const emit = defineEmits<{ changed: [] }>()
const { t } = useI18n()
const auth = useAuthStore()
const titleId = useId()
const { accountsLoading, accountsError, loadAccounts, validAccounts, accountName,
  workersError, loadWorkers, workerName } = useMedalCollectionOptions()
const resumeOptions = computed(() => [{ title: t('audienceMedals.originalAccount'), value: null }, ...validAccounts.value])
const resumeAccountId = ref<string | null>(null)
const status = ref<AudienceMedalJobStatus>()
const job = computed(() => status.value?.job)
const cooldown = computed(() => {
  const until = status.value?.cooldownUntilUtc
  return (job.value?.state === 'Queued' || job.value?.state === 'Running') && until && Date.parse(until) > Date.now() ? until : null
})
const loading = ref(false)
const busy = ref(false)
const loadError = ref('')
const actionError = ref('')
let signal: AbortSignal | undefined

watch(() => opened.value && props.jobId, (id, _, onCleanup) => {
  status.value = undefined
  resumeAccountId.value = null
  loading.value = busy.value = false
  loadError.value = actionError.value = ''
  if (!id) { return }
  const controller = new AbortController()
  signal = controller.signal
  onCleanup(() => controller.abort())
  void Promise.all([loadJob(), loadAccounts(), loadWorkers()])
}, { immediate: true, flush: 'sync' })

async function loadJob(): Promise<void>
{
  const current = signal
  if (!current || current.aborted || loading.value || busy.value) { return }
  const previous = status.value
  loading.value = true
  try
  {
    const result = await AudienceMedalsAPI.job(props.jobId, current)
    if (!current.aborted && !busy.value && status.value === previous)
    {
      status.value = result
      loadError.value = ''
    }
  }
  catch (error)
  {
    if (!current.aborted && !busy.value && status.value === previous)
    {
      loadError.value = error instanceof Error ? error.message : t('components.common.operationFailed')
    }
  }
  finally { if (!current.aborted) { loading.value = false } }
}

async function act(action: 'cancel' | 'resume'): Promise<void>
{
  const current = signal
  const target = job.value
  if (!current || current.aborted || busy.value || !target || !isActiveMedalJob(target)) { return }
  if (action === 'resume' && target.state !== 'Paused') { return }
  busy.value = true
  actionError.value = ''
  try
  {
    const updated = action === 'resume' ? await AudienceMedalsAPI.resume(target.id, resumeAccountId.value)
      : await AudienceMedalsAPI.cancel(target.id)
    if (!current.aborted)
    {
      status.value = { job: updated, cooldownUntilUtc: status.value?.cooldownUntilUtc ?? null }
      loadError.value = ''
      emit('changed')
    }
  }
  catch (error)
  {
    if (!current.aborted) { actionError.value = error instanceof Error ? error.message : t('components.common.operationFailed') }
  }
  finally { if (!current.aborted) { busy.value = false } }
}

usePolling(async () => { if (isActiveMedalJob(job.value)) { await loadJob() } }, 5000, false)
</script>
