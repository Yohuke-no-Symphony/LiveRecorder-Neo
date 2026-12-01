<template>
  <v-dialog v-model="opened" max-width="760" scrollable :persistent="busy" :aria-labelledby="titleId" @after-leave="emit('closed')">
    <ContentCard :title="title" :title-id="titleId">
      <template v-if="catalog" #suffix>
        <span class="text-caption text-medium-emphasis">{{ t('operationsAnalytics.timeZone', { zone: catalog.timeZone }) }}</span>
      </template>
      <form :id="formId" class="form-stack" @submit.prevent="submit">
        <v-text-field v-if="personal" v-model="uid" :label="t('operationsAnalytics.uid')" type="text" inputmode="numeric"
                      required pattern="[0-9]+" maxlength="19" autocomplete="off" density="compact" hide-details="auto"
                      :disabled="busy" :error-messages="uid && !canonicalUid ? t('operationsAnalytics.invalidUid') : undefined"/>
        <div v-else class="operations-preset-controls">
          <v-select :model-value="selectedPresetId" :items="presets" item-title="name" item-value="id"
                    :label="label('presets')" :loading="loadingPresets" :disabled="busy || loadingPresets || !presets.length"
                    density="compact" hide-details clearable @update:model-value="applyPreset"/>
          <div class="d-flex flex-wrap ga-2">
            <v-btn type="button" variant="tonal" size="small" :disabled="busy || !lastUsed"
                   @click="applyLastUsed">{{ label('useLast') }}</v-btn>
            <v-btn type="button" variant="text" size="small" :disabled="busy || !catalog"
                   @click="restoreDefaults">{{ label('useDefaults') }}</v-btn>
            <v-btn type="button" variant="text" size="small" :disabled="busy || loadingPresets || !canSavePreset"
                   @click="editPreset()">{{ label('savePreset') }}</v-btn>
            <v-btn v-if="selectedPreset" type="button" variant="text" size="small" :disabled="busy || !canSavePreset"
                   @click="editPreset(selectedPreset)">{{ label('updatePreset') }}</v-btn>
            <v-btn v-if="selectedPreset" type="button" variant="text" size="small" color="error" :disabled="busy"
                   @click="confirmDelete = true">{{ label('deletePreset') }}</v-btn>
          </div>
          <v-alert v-if="presetError" type="error" density="compact" role="alert">
            {{ presetError }}
            <v-btn type="button" variant="text" size="small" :disabled="busy" @click="loadPresets">{{ t('core.errors.retry') }}</v-btn>
          </v-alert>
        </div>
        <OperationsScopeForm v-model:room-ids="roomIds" v-model:start-date="startDate" v-model:end-date="endDate"
                             :catalog="catalog" :catalog-loading="catalogLoading" :catalog-error="catalogError"
                             :disabled="busy" :room-identity="roomIdentity" @retry="emit('retry')"/>
        <OperationsParametersForm v-model="parameters" :rooms="selectedRooms" :disabled="busy || !catalog" :user-report="personal"/>
        <p v-if="dayStart" class="text-caption text-medium-emphasis">
          {{ label('operatingDayHint', { time: dayStart }) }}
        </p>
        <v-alert v-if="error" type="error" density="compact" role="alert">{{ error }}</v-alert>
      </form>
      <template #actions>
        <v-btn type="button" variant="text" :disabled="busy" @click="opened = false">{{ t('components.common.cancel') }}</v-btn>
        <v-btn type="submit" :form="formId" color="primary" prepend-icon="mdi-chart-box-outline" :loading="submitting"
               :disabled="!canSubmit || writingPreset">{{ title }}</v-btn>
      </template>
    </ContentCard>
  </v-dialog>
  <v-dialog v-model="presetEditor" max-width="440" :persistent="writingPreset" :aria-labelledby="presetTitleId">
    <ContentCard :title="label(editingPresetId ? 'updatePreset' : 'savePreset')" :title-id="presetTitleId">
      <form :id="presetFormId" class="form-stack" @submit.prevent="savePreset">
        <v-text-field v-model="presetName" :label="label('presetName')" maxlength="80" autofocus required
                      :disabled="writingPreset" density="compact" hide-details="auto"/>
        <v-alert v-if="editError" type="error" density="compact" role="alert">{{ editError }}</v-alert>
      </form>
      <template #actions>
        <v-btn type="button" variant="text" :disabled="writingPreset" @click="presetEditor = false">
          {{ t('components.common.cancel') }}
        </v-btn>
        <v-btn type="submit" :form="presetFormId" color="primary" :loading="writingPreset" :disabled="!presetName.trim()">
          {{ t('shell.settings.save') }}
        </v-btn>
      </template>
    </ContentCard>
  </v-dialog>
  <ConfirmDialog v-model="confirmDelete" :title="label('deletePreset')"
                 :message="label('deletePresetDescription', { name: selectedPreset?.name ?? '' })"
                 :action-label="label('deletePreset')" :busy="writingPreset" :error="deleteError" danger
                 @confirm="removePreset"/>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import type { OperationsAnalyticsPreset, OperationsAnalyticsQuery, OperationsAnalyticsReportType,
  OperationsAnalyticsRooms } from '@/models/operationsAnalytics'
import { clockTime, copyOperationsAnalyticsParameters, isValidOperationsAnalyticsParameters } from '@/models/operationsAnalyticsParameters'
import { audienceUserId } from '@/utilities/eventAssets'
import OperationsParametersForm from './OperationsParametersForm.vue'
import OperationsScopeForm from './OperationsScopeForm.vue'
import type { OperationsRoomIdentity } from './reportDisplay'

const opened = defineModel<boolean>({ required: true })
const props = defineProps<{
  catalog?: OperationsAnalyticsRooms
  catalogLoading?: boolean
  catalogError?: string
  initialQuery?: OperationsAnalyticsQuery
  reportType: OperationsAnalyticsReportType
  regenerating?: boolean
  submitting?: boolean
  error?: string
  roomIdentity: (id: string) => OperationsRoomIdentity
}>()
const emit = defineEmits<{ submit: [query: OperationsAnalyticsQuery]; retry: []; closed: [] }>()
const { t } = useI18n()
const titleId = useId()
const formId = useId()
const presetTitleId = useId()
const presetFormId = useId()
const roomIds = ref<string[]>([])
const startDate = ref('')
const endDate = ref('')
const uid = ref('')
const parameters = ref(copyOperationsAnalyticsParameters())
const presets = shallowRef<OperationsAnalyticsPreset[]>([])
const lastUsed = shallowRef<OperationsAnalyticsQuery>()
const selectedPresetId = ref<string | null>(null)
const presetEditor = ref(false)
const presetName = ref('')
const editingPresetId = ref<string>()
const confirmDelete = ref(false)
const loadingPresets = ref(false)
const writingPreset = ref(false)
const presetError = ref('')
const editError = ref('')
const deleteError = ref('')
let presetRequests: AbortController | undefined
let presetMutation: AbortController | undefined
const label = (key: string, values = {}) => t('operationsAnalytics.parameters.' + key, values)
const personal = computed(() => props.reportType === 'user')
const title = computed(() => t(props.regenerating ? 'operationsAnalytics.regenerate' :
  personal.value ? 'operationsAnalytics.generateUserReport' : 'operationsAnalytics.generate'))
const canonicalUid = computed(() => audienceUserId(uid.value.trim().replace(/^0+/u, '')))
const selectedPreset = computed(() => presets.value.find(preset => preset.id === selectedPresetId.value))
const selectedRooms = computed(() => (props.catalog?.rooms ?? []).filter(room => roomIds.value.includes(room.id)))
const dayStart = computed(() => clockTime(parameters.value.operatingDayStartMinute))
const canSavePreset = computed(() => roomIds.value.length > 0 && isValidOperationsAnalyticsParameters(parameters.value))
const canSubmit = computed(() => Boolean(props.catalog) && canSavePreset.value && !!startDate.value && !!endDate.value &&
  startDate.value <= endDate.value && (!personal.value || Boolean(canonicalUid.value)))
const busy = computed(() => props.submitting || writingPreset.value)

watch(opened, value =>
{
  if (value)
  {
    applyQuery(props.initialQuery)
    uid.value = props.initialQuery?.uid ?? ''
    selectedPresetId.value = null
    if (!personal.value) { void loadPresets() }
  }
  else
  {
    presetRequests?.abort()
  }
}, { immediate: true })
watch(() => props.catalog, catalog =>
{
  if (opened.value && catalog && !props.initialQuery && !startDate.value && !endDate.value) { applyQuery() }
})
watch(confirmDelete, value => { if (value) { deleteError.value = '' } })
onScopeDispose(() =>
{
  presetRequests?.abort()
  presetMutation?.abort()
})

function applyQuery(query?: OperationsAnalyticsQuery): void
{
  roomIds.value = [...(query?.roomIds ?? (personal.value ? props.catalog?.archivedRoomIds : undefined) ?? [])]
  startDate.value = query?.startDate ?? props.catalog?.defaultStartDate ?? ''
  endDate.value = query?.endDate ?? props.catalog?.defaultEndDate ?? ''
  parameters.value = query ? copyOperationsAnalyticsParameters(query.parameters, 0) :
    copyOperationsAnalyticsParameters(props.catalog?.defaults?.parameters)
}

function restoreDefaults(): void
{
  selectedPresetId.value = null
  parameters.value = copyOperationsAnalyticsParameters(props.catalog?.defaults?.parameters)
}

function applyLastUsed(): void
{
  if (!lastUsed.value) { return }
  selectedPresetId.value = null
  applyQuery(lastUsed.value)
}

function applyPreset(id: string | null): void
{
  selectedPresetId.value = id
  const preset = selectedPreset.value
  if (preset)
  {
    roomIds.value = [...preset.roomIds]
    parameters.value = copyOperationsAnalyticsParameters(preset.parameters)
  }
}

function selectedParameters()
{
  const result = copyOperationsAnalyticsParameters(parameters.value)
  if (result.initialRanking.roomId && !roomIds.value.includes(result.initialRanking.roomId))
  {
    result.initialRanking.roomId = undefined
  }
  return result
}

function submit(): void
{
  if (!canSubmit.value || busy.value) { return }
  emit('submit', {
    roomIds: [...roomIds.value], startDate: startDate.value, endDate: endDate.value, parameters: selectedParameters(),
    ...(personal.value ? { uid: canonicalUid.value } : {}),
  })
}

async function loadPresets(): Promise<void>
{
  presetRequests?.abort()
  presetRequests = new AbortController()
  const { signal } = presetRequests
  loadingPresets.value = true
  presetError.value = ''
  presets.value = []
  lastUsed.value = undefined
  try
  {
    const result = await OperationsAnalyticsAPI.presets(signal)
    if (!signal.aborted)
    {
      presets.value = result.items
      lastUsed.value = result.lastUsed ?? undefined
    }
  }
  catch (error)
  {
    if (!signal.aborted) { presetError.value = error instanceof Error ? error.message : label('loadPresetsFailed') }
  }
  finally
  {
    if (!signal.aborted) { loadingPresets.value = false }
  }
}

function editPreset(preset?: OperationsAnalyticsPreset): void
{
  if (!canSavePreset.value || loadingPresets.value) { return }
  presetName.value = preset?.name ?? ''
  editingPresetId.value = preset?.id
  editError.value = ''
  presetEditor.value = true
}

async function savePreset(): Promise<void>
{
  const name = presetName.value.trim()
  if (!name || !canSavePreset.value || writingPreset.value) { return }
  const id = editingPresetId.value
  await writePreset(async signal =>
  {
    const result = await OperationsAnalyticsAPI.savePreset({
      name, roomIds: [...roomIds.value], parameters: selectedParameters(),
    }, id, signal)
    if (signal.aborted) { return }
    presets.value = [...presets.value.filter(item => item.id !== result.id), result]
    selectedPresetId.value = result.id
    presetEditor.value = false
  }, editError)
}

async function removePreset(): Promise<void>
{
  const id = selectedPreset.value?.id
  if (!id || writingPreset.value) { return }
  await writePreset(async signal =>
  {
    await OperationsAnalyticsAPI.removePreset(id, signal)
    if (signal.aborted) { return }
    presets.value = presets.value.filter(preset => preset.id !== id)
    selectedPresetId.value = null
    confirmDelete.value = false
  }, deleteError)
}

async function writePreset(task: (signal: AbortSignal) => Promise<void>, errorField: { value: string }): Promise<void>
{
  presetMutation = new AbortController()
  const { signal } = presetMutation
  writingPreset.value = true
  errorField.value = ''
  try
  {
    await task(signal)
  }
  catch (error)
  {
    if (!signal.aborted) { errorField.value = error instanceof Error ? error.message : label('savePresetFailed') }
  }
  finally
  {
    if (!signal.aborted) { writingPreset.value = false }
  }
}
</script>

<style scoped>
.operations-preset-controls {
  display: grid;
  gap: 8px;
}
</style>
