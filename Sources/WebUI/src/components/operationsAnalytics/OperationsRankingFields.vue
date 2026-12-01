<template>
  <div class="ranking-fields">
    <v-select :model-value="filters.rankBy" :items="rankingOptions" :label="t('operationsAnalytics.rankings.order')"
              :disabled="disabled" density="compact" hide-details="auto"
              @update:model-value="updateRankBy"/>
    <v-text-field v-for="field in fields" :key="field.key" :model-value="fieldValue(field)" type="number"
                  :min="field.min" :max="field.max" :step="field.step" :suffix="field.suffix"
                  :label="t('operationsAnalytics.rankings.' + field.key)" :disabled="disabled" density="compact"
                  hide-details="auto" @update:model-value="updateNumber(field, $event)"/>
    <v-autocomplete v-if="roomOptions.length" :model-value="activeRoomId" :items="roomOptions"
                    item-value="id" :label="t('operationsAnalytics.room')" :disabled="disabled" density="compact"
                    hide-details="auto" clearable @update:model-value="updateRoom">
      <template #item="{ props: itemProps, item }">
        <v-list-item v-bind="itemProps" :title="undefined">
          <template #title><OperationsRoomBadge :room="item.room"/></template>
        </v-list-item>
      </template>
      <template #selection="{ item }"><OperationsRoomBadge :room="item.room"/></template>
    </v-autocomplete>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { operationsAnalyticsRankMetrics, type OperationsAnalyticsRankBy, type OperationsAnalyticsRankingQuery } from '@/models/operationsAnalytics'
import { numberFromField } from '@/models/operationsAnalyticsParameters'
import OperationsRoomBadge from './OperationsRoomBadge.vue'
import type { OperationsRoomIdentity } from './reportDisplay'

type NumberKey = 'maxRank' | 'minRevenue' | 'minRevenueShare' | 'minInteractions'
interface RankingField
{
  key: NumberKey
  min: number
  max?: number
  step: number | 'any'
  factor?: number
  suffix?: string
}

const fields: RankingField[] = [
  { key: 'maxRank', min: 1, max: 2_147_483_647, step: 1 },
  { key: 'minRevenue', min: 0, step: 'any' },
  { key: 'minRevenueShare', min: 0, max: 100, step: 'any', factor: 100, suffix: '%' },
  { key: 'minInteractions', min: 0, step: 1 },
]
const props = defineProps<{ roomOptions: { id: string; room: OperationsRoomIdentity; title: string }[]; disabled?: boolean }>()
const filters = defineModel<OperationsAnalyticsRankingQuery>({ required: true })
const { t } = useI18n()
const rankingOptions = computed(() => operationsAnalyticsRankMetrics.map(value => ({
  title: t('operationsAnalytics.rankings.metrics.' + value), value,
})))
const activeRoomId = computed(() => props.roomOptions.some(room => room.id === filters.value.roomId) ? filters.value.roomId : null)

function updateRankBy(rankBy: OperationsAnalyticsRankBy): void
{
  filters.value = { ...filters.value, rankBy }
}

function updateRoom(roomId: string | null): void
{
  filters.value = { ...filters.value, roomId: roomId ?? undefined }
}

function fieldValue(field: RankingField): number | string
{
  const value = filters.value[field.key]
  if (value == null) { return '' }
  return field.factor ? Number((value * field.factor).toPrecision(15)) : value
}

function updateNumber(field: RankingField, value: string | number | null): void
{
  const number = numberFromField(value)
  filters.value = { ...filters.value, [field.key]: number !== undefined && field.factor ? number / field.factor : number }
}
</script>

<style scoped>
.ranking-fields {
  display: flex;
  flex: 1 1 30rem;
  flex-wrap: wrap;
  gap: 8px;
  min-width: 0;
}

.ranking-fields > * {
  flex: 1 1 7.5rem;
  min-width: 0;
}
</style>
