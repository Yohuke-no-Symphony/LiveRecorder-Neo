<template>
  <ContentCard :title="t('archiveData.settings.title')">
    <div class="form-stack">
      <div class="form-row">
        <v-select v-model="settings.accountId" :items="accountOptions" :label="t('archiveData.settings.account')" :loading="accountsLoading" :disabled="disabled || accountsLoading"/>
        <v-select v-model="settings.workerId" :items="workerOptions" :label="t('archiveData.settings.worker')" :disabled="disabled || !workers"/>
      </div>
      <v-text-field v-model.number="settings.requestIntervalSeconds" type="number" min="0.1" max="86400" step="any"
                    :label="t('archiveData.settings.interval')" :disabled="disabled"/>
      <p v-if="scheduleContext" class="text-body-2 text-medium-emphasis">{{ t('archiveData.schedule.zone', { zone: scheduleContext.timeZone }) }}</p>
      <v-alert v-if="accountsError || workersError || scheduleError" type="error" role="alert">{{ accountsError || workersError || scheduleError }}
        <v-btn variant="text" size="small" @click="loadOptions">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-divider/>
      <v-switch v-model="settings.medalsEnabled" :label="t('archiveData.settings.medals')" :disabled="disabled"/>
      <div class="form-row">
        <v-switch v-model="settings.collectMedalsAfterUpload" :label="t('archiveData.settings.afterUpload')" :disabled="disabled || !settings.medalsEnabled"/>
        <v-text-field v-model.number="settings.medalRefreshAfterDays" type="number" min="1" max="365" step="1"
                      :label="t('archiveData.settings.medalDays')" :disabled="disabled || !settings.medalsEnabled"/>
      </div>
      <v-divider/>
      <div class="form-row schedule-row">
        <v-switch v-model="settings.guardsEnabled" :label="t('archiveData.settings.guards')" :disabled="disabled"/>
        <CollectionScheduleField v-model:interval="settings.guardIntervalHours" v-model:cron="settings.guardCron" unit="hours"
                                 :label="t('archiveData.kinds.guards')" :interval-label="t('archiveData.settings.guardHours')"
                                 :minimum="1" :maximum="720" :disabled="disabled || !settings.guardsEnabled"/>
      </div>
      <div class="form-row schedule-row">
        <v-switch v-model="settings.guardCollectDuringRecording" :label="t('archiveData.settings.duringRecording')" :disabled="disabled || !settings.guardsEnabled"/>
        <CollectionScheduleField v-model:interval="settings.guardRecordingIntervalMinutes" v-model:cron="settings.guardRecordingCron" unit="minutes"
                                 :label="t('archiveData.settings.duringRecording')" :interval-label="t('archiveData.settings.guardMinutes')"
                                 :minimum="15" :maximum="1440"
                                 :disabled="disabled || !settings.guardsEnabled || !settings.guardCollectDuringRecording"/>
      </div>
      <v-divider/>
      <div class="form-row schedule-row">
        <v-switch v-model="settings.followersEnabled" :label="t('archiveData.settings.followers')" :disabled="disabled"/>
        <CollectionScheduleField v-model:interval="settings.followerIntervalHours" v-model:cron="settings.followerCron" unit="hours"
                                 :label="t('archiveData.kinds.followers')" :interval-label="t('archiveData.settings.followerHours')"
                                 :minimum="1" :maximum="720" :disabled="disabled || !settings.followersEnabled"/>
      </div>
      <v-divider/>
      <div class="form-row schedule-row">
        <v-switch v-model="settings.videosEnabled" :label="t('archiveData.settings.videos')" :disabled="disabled"/>
        <CollectionScheduleField v-model:interval="settings.videoIntervalHours" v-model:cron="settings.videoCron" unit="hours"
                                 :label="t('archiveData.kinds.videos')" :interval-label="t('archiveData.settings.videoHours')"
                                 :minimum="1" :maximum="720" :disabled="disabled || !settings.videosEnabled"/>
      </div>
      <v-switch v-model="settings.videoCommentsEnabled" :label="t('archiveData.comments.collect')" :disabled="disabled || !settings.videosEnabled"/>
      <div class="form-row">
        <v-switch v-model="fullVideos" :label="t('archiveData.settings.fullVideos')" :disabled="disabled || !settings.videosEnabled"/>
        <v-text-field v-if="!fullVideos" v-model.number="settings.videoLookbackDays" type="number" min="1" max="36500" step="1"
                      :label="t('archiveData.settings.videoDays')" :disabled="disabled || !settings.videosEnabled"/>
      </div>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, onMounted, onScopeDispose } from 'vue'
import { useI18n } from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import { CollectionManagementAPI } from '@/apis/CollectionManagementAPI'
import { useContentResource } from '@/composables/useContentResource'
import { useMedalCollectionOptions } from '@/composables/useMedalCollectionOptions'
import type { DataCollectionSettings } from '@/models/dataCollection'
import CollectionScheduleField from './CollectionScheduleField.vue'

defineProps<{ disabled: boolean }>()
const settings = defineModel<DataCollectionSettings>({ required: true })
const { t } = useI18n()
const controller = new AbortController()
const { data: scheduleContext, error: scheduleError, load: loadScheduleContext } = useContentResource(() => CollectionManagementAPI.scheduleContext(controller.signal))
const { accounts, accountsLoading, accountsError, loadAccounts, validAccounts, accountName,
  workers, workersError, loadWorkers, workerName } = useMedalCollectionOptions()
const fullVideos = computed({
  get: () => settings.value.videoLookbackDays === null,
  set: (full: boolean) => { settings.value.videoLookbackDays = full ? null : 90 },
})
const accountOptions = computed(() =>
{
  const id = settings.value.accountId
  const missing = id && !validAccounts.value.some(item => item.value === id)
    ? [{ title: accountName(id), value: id, props: { disabled: true } }] : []
  const name = accounts.value?.find(account => account.isEffectiveDefault)?.userName
  return [{ title: [t('views.targets.defaultAccount'), name].filter(Boolean).join(' · '), value: null }, ...validAccounts.value, ...missing]
})
const workerOptions = computed(() =>
{
  const policy = settings.value
  const candidates = (workers.value ?? []).filter(({ capabilities }) =>
    (!policy.medalsEnabled || capabilities.audienceMedalExecutionVersion >= 1)
    && (!policy.guardsEnabled || capabilities.guardRosterExecutionVersion >= 1)
    && (!(policy.followersEnabled || policy.videosEnabled) || capabilities.platformCollectionExecutionVersion >= 1)
    && (!policy.videosEnabled || !policy.videoCommentsEnabled || (capabilities.platformCommentExecutionVersion ?? 0) >= 1))
  const id = settings.value.workerId
  const missing = id && !candidates.some(worker => worker.id === id)
    ? [{ title: workerName(id) + ' · ' + t('components.status.unavailable'), value: id, props: { disabled: true } }] : []
  return [{ title: t('audienceMedals.anyWorker'), value: null }, ...candidates.map(worker => ({ title: worker.isOnline ? worker.name
    : t('audienceMedals.offlineWorker', { worker: worker.name }), value: worker.id })), ...missing]
})
async function loadOptions(): Promise<void> { await Promise.all([loadAccounts(), loadWorkers(), loadScheduleContext()]) }
onMounted(loadOptions)
onScopeDispose(() => controller.abort())
</script>

<style scoped>
.schedule-row {
  align-items: center;
}
</style>
