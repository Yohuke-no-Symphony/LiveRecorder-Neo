<template>
  <div class="form-stack">
    <div class="form-row">
      <v-text-field :model-value="clockTime(parameters.operatingDayStartMinute)"
                    :label="t('operationsAnalytics.parameters.operatingDayStartMinute')" type="time" step="60" required
                    :disabled="disabled" density="compact" hide-details="auto"
                    @update:model-value="setDayStart"/>
      <v-text-field v-for="key in basicKeys" :key="key" :model-value="displayNumber(key)" type="number" step="1" required
                    :label="t('operationsAnalytics.parameters.' + key)" :min="operationsAnalyticsLimits[key].min"
                    :max="operationsAnalyticsLimits[key].max" :disabled="disabled" density="compact" hide-details="auto"
                    @update:model-value="updateNumber(key, $event)"/>
    </div>
    <details class="operations-advanced">
      <summary>{{ t('operationsAnalytics.parameters.advanced') }}</summary>
      <div class="form-stack">
        <div class="form-row">
          <v-text-field v-for="key in advancedKeys" :key="key" :model-value="displayNumber(key)"
                        :label="t('operationsAnalytics.parameters.' + key)" :min="operationsAnalyticsLimits[key].min"
                        :max="operationsAnalyticsLimits[key].max" :disabled="disabled" density="compact"
                        hide-details="auto" type="number" step="1" required @update:model-value="updateNumber(key, $event)"/>
        </div>
        <div>
          <h3 class="section-heading">{{ t('operationsAnalytics.parameters.initialRanking') }}</h3>
          <OperationsRankingFields :model-value="parameters.initialRanking" :room-options="roomOptions" :disabled="disabled"
                                   @update:model-value="setInitialRanking"/>
        </div>
      </div>
    </details>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { OperationsAnalyticsParameters, OperationsAnalyticsRankingQuery, OperationsAnalyticsRoom } from '@/models/operationsAnalytics'
import { clockTime, minuteOfDay, numberFromField, operationsAnalyticsLimits } from '@/models/operationsAnalyticsParameters'
import OperationsRankingFields from './OperationsRankingFields.vue'

const props = defineProps<{ rooms: OperationsAnalyticsRoom[]; disabled?: boolean }>()
const parameters = defineModel<OperationsAnalyticsParameters>({ required: true })
const basicKeys = ['crossRoomWindowMinutes', 'continuousGapMinutes', 'revisitDays'] as const
const advancedKeys = ['payingRoomCountLimit', 'groupDanmuSampleLimit', 'userDanmuSampleLimit'] as const
type NumberKey = (typeof basicKeys | typeof advancedKeys)[number]
const { t } = useI18n()
const roomOptions = computed(() => props.rooms.map(room => ({ id: room.id, room, title: room.name })))

function setDayStart(value: string): void
{
  parameters.value = { ...parameters.value, operatingDayStartMinute: minuteOfDay(value) }
}

function updateNumber(key: NumberKey, value: string | number | null): void
{
  parameters.value = { ...parameters.value, [key]: numberFromField(value) ?? Number.NaN }
}

function displayNumber(key: NumberKey): number | string
{
  return Number.isFinite(parameters.value[key]) ? parameters.value[key] : ''
}

function setInitialRanking(initialRanking: OperationsAnalyticsRankingQuery): void
{
  parameters.value = { ...parameters.value, initialRanking }
}
</script>

<style scoped>
.operations-advanced > summary {
  width: fit-content;
  color: rgb(var(--v-theme-primary));
  cursor: pointer;
  font-size: .875rem;
}

.operations-advanced > .form-stack {
  margin-block-start: 12px;
}
</style>
