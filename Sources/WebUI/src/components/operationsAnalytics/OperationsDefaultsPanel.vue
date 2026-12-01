<template>
  <ContentCard :title="t('operationsAnalytics.parameters.siteDefaults')">
    <div class="form-stack">
      <div class="form-row">
        <v-text-field :model-value="Number.isFinite(defaults.recentDays) ? defaults.recentDays : ''"
                      :label="t('operationsAnalytics.parameters.recentDays')" type="number" step="1"
                      :min="operationsAnalyticsLimits.recentDays.min" :max="operationsAnalyticsLimits.recentDays.max"
                      :disabled="disabled" density="compact" hide-details="auto" @update:model-value="updateRecentDays"/>
      </div>
      <OperationsParametersForm :model-value="defaults.parameters" :rooms="rooms" :disabled="disabled"
                                @update:model-value="updateParameters"/>
      <v-alert v-if="error" type="error" density="compact" role="alert">
        {{ error }}
        <v-btn variant="text" size="small" @click="loadRooms">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import { onMounted, onScopeDispose, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import type { OperationsAnalyticsDefaults, OperationsAnalyticsParameters, OperationsAnalyticsRoom } from '@/models/operationsAnalytics'
import { numberFromField, operationsAnalyticsLimits } from '@/models/operationsAnalyticsParameters'
import OperationsParametersForm from './OperationsParametersForm.vue'

defineProps<{ disabled?: boolean }>()
const defaults = defineModel<OperationsAnalyticsDefaults>({ required: true })
const { t } = useI18n()
const rooms = shallowRef<OperationsAnalyticsRoom[]>([])
const error = ref('')
let controller: AbortController | undefined
onMounted(() => { void loadRooms() })
onScopeDispose(() => controller?.abort())

function updateRecentDays(value: string | number | null): void
{
  defaults.value = { ...defaults.value, recentDays: numberFromField(value) ?? Number.NaN }
}

function updateParameters(parameters: OperationsAnalyticsParameters): void
{
  defaults.value = { ...defaults.value, parameters }
}

async function loadRooms(): Promise<void>
{
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  error.value = ''
  try
  {
    const catalog = await OperationsAnalyticsAPI.rooms(signal)
    if (!signal.aborted) { rooms.value = catalog.rooms }
  }
  catch (value)
  {
    if (!signal.aborted) { error.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed') }
  }
}
</script>
