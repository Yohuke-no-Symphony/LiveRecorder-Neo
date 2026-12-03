<template>
  <ContentLoadError v-if="loadError" :message="loadError" @retry="load"/>
  <v-progress-linear v-if="loading" indeterminate :aria-label="t('core.loading')"/>
  <form v-if="settings" :id="formId" ref="form" class="form-stack" @submit.prevent="submit('save')">
    <v-alert v-if="error" type="error" role="alert">{{ error }}</v-alert>
    <v-alert v-if="saved" type="success" role="status">{{ t('shell.settings.saved') }}</v-alert>
    <v-alert v-if="result" :type="result.queued > 0 ? 'success' : 'info'" role="status">
      {{ !result.queued && !result.skipped ? t('views.targets.collectAllEmpty') : t('views.targets.collectAllResult', {
        queued: formatNumber(result.queued), skipped: formatNumber(result.skipped),
      }) }}
      <template v-if="result.queued" #append>
        <v-btn size="small" variant="text" :to="{ path: '/jobs', query: { tab: 'collection' } }">{{ t('taskHistory.collectionTab') }}</v-btn>
      </template>
    </v-alert>
    <DataCollectionSettingsPanel v-model="settings" :disabled="busy"/>
  </form>
</template>

<script setup lang="ts">
import { computed, onMounted, onScopeDispose, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { CollectionManagementAPI } from '@/apis/CollectionManagementAPI'
import DataCollectionSettingsPanel from '@/components/archives/DataCollectionSettingsPanel.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import { useAction } from '@/composables/useAction'
import { useContentResource } from '@/composables/useContentResource'
import { validDataCollectionSettings, type CollectionRefreshResult } from '@/models/dataCollection'
import { ARCHIVE_SNAPSHOT_KINDS, type ArchiveSnapshotKind } from '@/models/archiveSnapshots'
import { formatNumber } from '@/utilities/format'

defineProps<{ formId: string }>()
const { t } = useI18n()
const controller = new AbortController()
const saved = ref(false)
const result = ref<CollectionRefreshResult>()
const savedPolicy = ref('')
const operation = ref<'save' | 'refresh'>()
const form = useTemplateRef<HTMLFormElement>('form')
const { data: settings, loading, error: loadError, load } = useContentResource(async () =>
{
  const value = await CollectionManagementAPI.settings(controller.signal)
  if (!controller.signal.aborted) { savedPolicy.value = JSON.stringify(value) }
  return value
})
const { busy, error, run } = useAction()
const canSave = computed(() => !!settings.value && !loading.value)
const dirty = computed(() => canSave.value && JSON.stringify(settings.value) !== savedPolicy.value)
const enabledKinds = computed(() => ARCHIVE_SNAPSHOT_KINDS.filter(kind => settings.value?.[`${kind}Enabled`]))
defineExpose({ busy, canSave, dirty, enabledKinds, operation, submitRefresh })

async function submitRefresh(kind?: ArchiveSnapshotKind): Promise<void>
{
  if (kind && !enabledKinds.value.includes(kind)) { return }
  if (!busy.value && form.value?.reportValidity()) { await submit('refresh', kind) }
}

async function submit(action: 'save' | 'refresh', kind?: ArchiveSnapshotKind): Promise<void>
{
  const current = settings.value
  if (!current || busy.value) { return }
  saved.value = false
  result.value = undefined
  operation.value = action
  try
  {
    await run(async () =>
    {
      if (action === 'save' || dirty.value)
      {
        if (!validDataCollectionSettings(current)) { throw new Error(t('archiveData.settings.invalid')) }
        const value = await CollectionManagementAPI.updateSettings(current)
        if (controller.signal.aborted) { return }
        settings.value = value
        savedPolicy.value = JSON.stringify(value)
        saved.value = true
      }
      if (action === 'refresh')
      {
        const refreshed = await CollectionManagementAPI.refresh(kind)
        if (!controller.signal.aborted)
        {
          result.value = refreshed
          saved.value = false
        }
      }
    })
  }
  finally { operation.value = undefined }
}

onMounted(load)
onScopeDispose(() => controller.abort())
</script>
