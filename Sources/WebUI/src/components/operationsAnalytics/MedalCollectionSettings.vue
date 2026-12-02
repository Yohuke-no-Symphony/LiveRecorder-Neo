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
        <v-text-field v-model.number="settings.requestIntervalSeconds" type="number" step="any" min="0.1" max="86400"
                      :label="t('audienceMedals.requestInterval')" :disabled="disabled"/>
      </div>
      <v-divider/>
      <div class="form-row">
        <v-select v-model="overrideId" :items="runAccounts" :label="t('audienceMedals.runAccount')" :disabled="busy || accountsLoading"/>
        <v-select v-model="overrideWorker" :items="runWorkers" :label="t('audienceMedals.runWorker')" :disabled="busy || !workers"/>
      </div>
      <div class="d-flex flex-wrap ga-2">
        <v-btn color="primary" prepend-icon="mdi-download" :loading="busy" :disabled="disabled || isActiveMedalJob(currentJob)" @click="fetchAll">
          {{ t('audienceMedals.fetchAll') }}
        </v-btn>
        <v-btn v-if="currentJob" variant="tonal" prepend-icon="mdi-information-outline" @click="openJob(currentJob.id)">
          {{ t('audienceMedals.taskDetails') }}
        </v-btn>
        <v-btn variant="text" prepend-icon="mdi-format-list-bulleted" to="/admin/worker-tasks?type=CollectAudienceMedals">
          {{ t('audienceMedals.collectionJobs') }}
        </v-btn>
      </div>
      <v-alert v-if="accountsError" type="error" role="alert">
        {{ accountsError }} <v-btn variant="text" size="small" @click="loadAccounts">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-alert v-if="actionError" type="error" role="alert">{{ actionError }}</v-alert>
      <v-alert v-if="currentError" type="error" role="alert">
        {{ currentError }} <v-btn variant="text" size="small" @click="loadCurrent">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-alert v-if="workersError" type="error" role="alert">
        {{ workersError }} <v-btn variant="text" size="small" @click="loadWorkers">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
    </div>
  </ContentCard>
  <MedalCollectionTaskDialog v-if="openedJobId" v-model="detailsOpen" :job-id="openedJobId" @changed="loadCurrent"/>
</template>
<script setup lang="ts">
import { computed, onMounted, onScopeDispose, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AudienceMedalsAPI } from '@/apis/AudienceMedalsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import { useContentResource } from '@/composables/useContentResource'
import { useMedalCollectionOptions } from '@/composables/useMedalCollectionOptions'
import { usePolling } from '@/composables/usePolling'
import { isActiveMedalJob, type AudienceMedalSettings } from '@/models/audienceMedals'
import MedalCollectionTaskDialog from './MedalCollectionTaskDialog.vue'

defineProps<{ disabled: boolean }>()
const settings = defineModel<AudienceMedalSettings>({ required: true })
const { t } = useI18n()
const { accounts, accountsLoading, accountsError, loadAccounts, validAccounts, accountName,
  workers, workersError, loadWorkers, capableWorkers, workerName } = useMedalCollectionOptions()
const controller = new AbortController()
const { data: current, error: currentError, load: loadCurrent } = useContentResource(() => AudienceMedalsAPI.currentJob(controller.signal))
const currentJob = computed(() => current.value?.job)
const overrideId = ref<string | null>(null)
const overrideWorker = ref<string | null>(null)
const openedJobId = ref('')
const detailsOpen = ref(false)
const busy = ref(false)
const actionError = ref('')
const scheduledAccounts = computed(() => {
  const name = accounts.value?.find(account => account.isEffectiveDefault)?.userName
  const title = [t('views.targets.defaultAccount'), name].filter(Boolean).join(' · ')
  const id = settings.value.accountId
  const unavailable = id && !validAccounts.value.some(item => item.value === id)
    ? [{ title: accountName(id), value: id, props: { disabled: true } }] : []
  return [{ title, value: null }, ...validAccounts.value, ...unavailable]
})
const runAccounts = computed(() => [{ title: t('audienceMedals.savedAccount'), value: null }, ...validAccounts.value])
const workerOptions = computed(() => capableWorkers.value.map(worker => ({ title: worker.isOnline ? worker.name
  : t('audienceMedals.offlineWorker', { worker: worker.name }), value: worker.id })))
const scheduledWorkers = computed(() => {
  const id = settings.value.workerId
  const unavailable = id && !capableWorkers.value.some(worker => worker.id === id)
    ? [{ title: workerName(id) + ' · ' + t('components.status.unavailable'), value: id, props: { disabled: true } }] : []
  return [{ title: t('audienceMedals.anyWorker'), value: null }, ...workerOptions.value, ...unavailable]
})
const runWorkers = computed(() => [{ title: t('audienceMedals.savedWorker'), value: null }, ...workerOptions.value])

function openJob(id: string): void
{
  openedJobId.value = id
  detailsOpen.value = true
}

async function fetchAll(): Promise<void>
{
  if (busy.value || isActiveMedalJob(currentJob.value)) { return }
  busy.value = true
  actionError.value = ''
  try
  {
    const job = await AudienceMedalsAPI.fetchAll(overrideId.value, overrideWorker.value)
    if (!controller.signal.aborted)
    {
      current.value = { job, cooldownUntilUtc: current.value?.cooldownUntilUtc ?? null }
      openJob(job.id)
    }
  }
  catch (error) { actionError.value = error instanceof Error ? error.message : t('components.common.operationFailed') }
  finally { busy.value = false }
}

watch(detailsOpen, open => { if (!open) { void loadCurrent() } })
onMounted(() => { void loadAccounts() })
usePolling(async () => { if (!busy.value && !detailsOpen.value) { await Promise.all([loadCurrent(), loadWorkers()]) } }, 5000)
onScopeDispose(() => controller.abort())
</script>
