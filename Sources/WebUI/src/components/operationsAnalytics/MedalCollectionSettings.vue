<template>
  <ContentCard :title="t('audienceMedals.collection')">
    <div class="form-stack">
      <v-switch v-model="settings.enabled" :label="t('audienceMedals.schedule')" :disabled="disabled"/>
      <div class="form-row">
        <v-select v-model="settings.accountId" :items="scheduledAccounts" :label="t('audienceMedals.collectionAccount')"
                  :disabled="disabled || accountsLoading" :loading="accountsLoading"/>
        <v-select v-model="settings.workerId" :items="scheduledWorkers" :label="t('audienceMedals.collectionWorker')" :disabled="disabled || !workers"/>
      </div>
      <div class="form-row">
        <v-text-field v-model.number="settings.scanIntervalMinutes" type="number" step="1" min="1" max="10080"
                      :label="t('audienceMedals.scanInterval')" :disabled="disabled"/>
        <v-text-field v-model.number="settings.refreshAfterDays" type="number" step="1" min="1" max="365"
                      :label="t('audienceMedals.refreshAfter')" :disabled="disabled"/>
        <v-text-field v-model.number="settings.requestIntervalSeconds" type="number" step="1" min="1" max="86400"
                      :label="t('audienceMedals.requestInterval')" :disabled="disabled"/>
      </div>
      <v-divider/>
      <div class="form-row">
        <v-select v-model="overrideId" :items="runAccounts" :label="t('audienceMedals.runAccount')" :disabled="busy || accountsLoading"/>
        <v-select v-model="overrideWorker" :items="runWorkers" :label="t('audienceMedals.runWorker')" :disabled="busy || !workers"/>
      </div>
      <div class="d-flex flex-wrap ga-2">
        <v-btn color="primary" prepend-icon="mdi-download" :loading="busy" :disabled="disabled || !!activeFull" @click="fetchAll">
          {{ t('audienceMedals.fetchAll') }}
        </v-btn>
        <v-btn variant="tonal" prepend-icon="mdi-history" @click="openJobs">
          {{ t('audienceMedals.collectionJobs') }}
        </v-btn>
      </div>
      <v-alert v-if="accountsError" type="error" role="alert">
        {{ accountsError }} <v-btn variant="text" size="small" @click="loadAccounts">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-alert v-if="actionError && !jobsOpen" type="error" role="alert">{{ actionError }}</v-alert>
      <v-alert v-if="workersError" type="error" role="alert">
        {{ workersError }} <v-btn variant="text" size="small" @click="loadWorkers">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
    </div>
  </ContentCard>
  <v-dialog v-model="jobsOpen" max-width="680" scrollable :aria-labelledby="jobsTitleId">
    <ContentCard :title="t('audienceMedals.collectionJobs')" :title-id="jobsTitleId">
      <div class="form-stack">
        <v-alert v-if="jobsError" type="error" role="alert">
          {{ jobsError }} <v-btn variant="text" size="small" @click="loadJobs">{{ t('core.errors.retry') }}</v-btn>
        </v-alert>
        <v-alert v-if="actionError" type="error" role="alert">{{ actionError }}</v-alert>
        <p v-if="cooldown" class="text-body-2" role="status">{{ t('audienceMedals.cooldown', { time: formatDate(cooldown) }) }}</p>
        <v-select v-if="jobOptions.length > 1" :model-value="selectedJob?.id" :items="jobOptions" :disabled="busy"
                  :label="t('taskHistory.task')" @update:model-value="selectedJobId = $event"/>
        <MedalJobProgress v-if="selectedJob" :job="selectedJob" :account="accountName(selectedJob.accountId)"
                          :worker-name="workerName" :waiting-for-worker="waitingForWorker(selectedJob)">
          <template v-if="selectedJob.state === 'Paused'">
            <v-select :model-value="resumeAccounts[selectedJob.id] ?? null" :items="resumeOptions"
                      :label="t('audienceMedals.resumeAccount')" :disabled="busy" @update:model-value="resumeAccounts[selectedJob!.id] = $event"/>
            <div class="d-flex flex-wrap ga-2">
              <v-btn variant="tonal" :disabled="busy" @click="resumeJob(selectedJob)">{{ t('audienceMedals.resume') }}</v-btn>
              <v-btn variant="text" to="/admin/accounts">{{ t('audienceMedals.manageAccounts') }}</v-btn>
            </div>
          </template>
        </MedalJobProgress>
        <p v-else-if="jobsLoading" role="status">{{ t('taskHistory.loading') }}</p>
        <p v-else-if="!jobsError" class="text-body-2 text-medium-emphasis">{{ t('audienceMedals.noJobs') }}</p>
      </div>
      <template #actions>
        <v-btn v-if="selectedJob && isActive(selectedJob)" :disabled="busy" variant="text" color="error"
               @click="cancelJob(selectedJob)">{{ t('audienceMedals.cancelJob') }}</v-btn>
        <v-btn variant="text" @click="jobsOpen = false">{{ t('views.common.close') }}</v-btn>
      </template>
    </ContentCard>
  </v-dialog>
</template>
<script setup lang="ts">
import { computed, onMounted, onScopeDispose, reactive, ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { AudienceMedalsAPI } from '@/apis/AudienceMedalsAPI'
import { AuthAPI } from '@/apis/AuthAPI'
import { TranscodingAPI } from '@/apis/TranscodingAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import { useContentResource } from '@/composables/useContentResource'
import { usePolling } from '@/composables/usePolling'
import type { AudienceMedalJob, AudienceMedalSettings } from '@/models/audienceMedals'
import { formatDate } from '@/utilities/format'
import MedalJobProgress from './MedalJobProgress.vue'

defineProps<{ disabled: boolean }>()
const settings = defineModel<AudienceMedalSettings>({ required: true })
const { t } = useI18n()
const { data: accounts, loading: accountsLoading, error: accountsError, load: loadAccounts } = useContentResource(AuthAPI.bilibiliAccounts)
const controller = new AbortController()
const { data: queue, loading: jobsLoading, error: jobsError, load: loadJobs } = useContentResource(() => AudienceMedalsAPI.jobs(controller.signal))
const { data: workers, error: workersError, load: loadWorkers } = useContentResource(() => TranscodingAPI.workers(controller.signal))
const overrideId = ref<string | null>(null)
const overrideWorker = ref<string | null>(null)
const resumeAccounts = reactive<Record<string, string | null>>({})
const jobsOpen = ref(false)
const jobsTitleId = useId()
const selectedJobId = ref<string>()
const busy = ref(false)
const actionError = ref('')
const options = computed(() => (accounts.value ?? []).filter(account => account.status === 'Valid')
  .map(account => ({ title: account.userName || account.id, value: account.id })))
const scheduledAccounts = computed(() => {
  const name = accounts.value?.find(account => account.isEffectiveDefault)?.userName
  const title = [t('views.targets.defaultAccount'), name].filter(Boolean).join(' · ')
  const id = settings.value.accountId
  const unavailable = id && !options.value.some(item => item.value === id)
    ? [{ title: accountName(id), value: id, props: { disabled: true } }] : []
  return [{ title, value: null }, ...options.value, ...unavailable]
})
const runAccounts = computed(() => [{ title: t('audienceMedals.savedAccount'), value: null }, ...options.value])
const resumeOptions = computed(() => [{ title: t('audienceMedals.originalAccount'), value: null }, ...options.value])
const capableWorkers = computed(() => (workers.value ?? []).filter(worker =>
  worker.kind === 'Analytics' && worker.enabled && (worker.capabilities?.audienceMedalExecutionVersion ?? 0) >= 1))
const workerOptions = computed(() => capableWorkers.value.map(worker => ({ title: worker.isOnline ? worker.name
  : t('audienceMedals.offlineWorker', { worker: worker.name }), value: worker.id })))
const scheduledWorkers = computed(() => {
  const id = settings.value.workerId
  const unavailable = id && !capableWorkers.value.some(worker => worker.id === id)
    ? [{ title: workerName(id) + ' · ' + t('components.status.unavailable'), value: id, props: { disabled: true } }] : []
  return [{ title: t('audienceMedals.anyWorker'), value: null }, ...workerOptions.value, ...unavailable]
})
const runWorkers = computed(() => [{ title: t('audienceMedals.savedWorker'), value: null }, ...workerOptions.value])
const cooldown = computed(() => queue.value?.cooldownUntilUtc && Date.parse(queue.value.cooldownUntilUtc) > Date.now() ? queue.value.cooldownUntilUtc : null)
const activeFull = computed(() => queue.value?.jobs.find(job => job.kind === 'All' && isActive(job)))
const selectedJob = computed(() => queue.value?.jobs.find(job => job.id === selectedJobId.value)
  ?? activeFull.value ?? queue.value?.jobs[0])
const jobOptions = computed(() => (queue.value?.jobs ?? []).map(job => ({
  title: [t('audienceMedals.jobs.' + job.kind), t('audienceMedals.states.' + job.state), formatDate(job.createdAtUtc)].join(' · '),
  value: job.id,
})))

function isActive(job: AudienceMedalJob): boolean
{
  return ['Preparing', 'Queued', 'Running', 'Paused'].includes(job.state)
}

function accountName(id: string | null): string
{
  if (!id) { return t('audienceMedals.noAccount') }
  const account = accounts.value?.find(item => item.id === id)
  const name = account?.userName || id
  if (!accounts.value || account?.status === 'Valid') { return name }
  return name + ' · ' + t(account?.status === 'Expired' ? 'components.status.expired' : 'components.status.unavailable')
}

function workerName(id?: string | null): string
{
  return workers.value?.find(worker => worker.id === id)?.name || id || ''
}

function waitingForWorker(job: AudienceMedalJob): boolean
{
  return Boolean(workers.value && ['Queued','Running'].includes(job.state) && !capableWorkers.value.some(worker =>
    worker.isOnline && (!job.workerId || worker.id === job.workerId)))
}

function openJobs(): void
{
  actionError.value = ''
  jobsOpen.value = true
  void loadJobs()
}

async function fetchAll(): Promise<void>
{
  const created = await run(() => AudienceMedalsAPI.fetchAll(overrideId.value, overrideWorker.value))
  if (created)
  {
    selectedJobId.value = created.id
    jobsOpen.value = true
  }
}

function resumeJob(job: AudienceMedalJob): void
{
  void run(() => AudienceMedalsAPI.resume(job.id, resumeAccounts[job.id] ?? null))
}

function cancelJob(job: AudienceMedalJob): void
{
  void run(() => AudienceMedalsAPI.cancel(job.id))
}

async function run(action: () => Promise<AudienceMedalJob>): Promise<AudienceMedalJob | undefined>
{
  if (busy.value) { return }
  busy.value = true
  actionError.value = ''
  try
  {
    const updated = await action()
    queue.value = { cooldownUntilUtc: queue.value?.cooldownUntilUtc ?? null,
      jobs: [updated, ...(queue.value?.jobs ?? []).filter(job => job.id !== updated.id)] }
    return updated
  }
  catch (error) { actionError.value = error instanceof Error ? error.message : t('components.common.operationFailed') }
  finally { busy.value = false }
}

onMounted(() => { void loadAccounts() })
usePolling(async () => { if (!busy.value) { await Promise.all([loadJobs(), loadWorkers()]) } }, 5000)
onScopeDispose(() => controller.abort())
</script>
