<template>
  <ContentCard :title="t('operationsAnalytics.filters')">
    <template v-if="catalog" #suffix>
      <span class="text-caption text-medium-emphasis">{{ t('operationsAnalytics.timeZone', { zone: catalog.timeZone }) }}</span>
    </template>
    <form class="operations-scope-form" @submit.prevent="$emit('submit')">
      <v-autocomplete v-model="roomIds" class="operations-room-picker" :items="roomOptions" item-title="name" item-value="id"
                      :label="t('operationsAnalytics.rooms')" density="compact" multiple clearable hide-details
                      :loading="catalogLoading" :disabled="!roomOptions.length">
        <template #prepend-item>
          <v-list-item :title="t(allSelected ? 'operationsAnalytics.clearRooms' : 'operationsAnalytics.selectAllRooms')"
                       :prepend-icon="allSelected ? 'mdi-checkbox-multiple-blank-outline' : 'mdi-checkbox-multiple-marked-outline'"
                       @click="toggleAll"/>
          <v-divider/>
        </template>
        <template #item="{ item, props: option }">
          <v-list-item v-bind="option" role="option">
            <template #prepend="{ isSelected }">
              <v-checkbox-btn :model-value="isSelected" :ripple="false" tabindex="-1" aria-hidden="true"
                              @click.prevent/>
            </template>
            <template #title><OperationsRoomBadge :room="item"/></template>
          </v-list-item>
        </template>
        <template #selection="{ item, index }">
          <OperationsRoomBadge v-if="index < visibleBadges" :room="selectionRoom(item)"/>
          <span v-else-if="index === visibleBadges" class="operations-room-overflow"
                :title="t('operationsAnalytics.moreRooms', { count: roomIds.length - visibleBadges })"
                :aria-label="t('operationsAnalytics.moreRooms', { count: roomIds.length - visibleBadges })">
            +{{ formatNumber(roomIds.length - visibleBadges) }}
          </span>
        </template>
      </v-autocomplete>
      <v-date-input v-model="start" :label="t('operationsAnalytics.startDate')" :max="end ?? undefined"
                    variant="outlined" density="compact" prepend-icon="" prepend-inner-icon="mdi-calendar"
                    hide-details/>
      <v-date-input v-model="end" :label="t('operationsAnalytics.endDate')" :min="start ?? undefined"
                    variant="outlined" density="compact" prepend-icon="" prepend-inner-icon="mdi-calendar"
                    hide-details/>
      <CardActions embedded>
        <v-btn type="submit" color="primary" prepend-icon="mdi-chart-box-outline" :loading="loading" :disabled="!validRange">
          {{ t(regenerate ? 'operationsAnalytics.regenerate' : 'operationsAnalytics.generate') }}
        </v-btn>
      </CardActions>
    </form>
    <p v-if="validation" class="text-error text-body-2 mt-2" role="alert">{{ validation }}</p>
    <v-alert v-if="catalogError" type="error" role="alert" class="mt-3">
      {{ catalogError }}
      <v-btn variant="text" size="small" @click="$emit('retry')">{{ t('core.errors.retry') }}</v-btn>
    </v-alert>
    <p v-else-if="catalog && !catalog.rooms.length" class="text-body-2 text-medium-emphasis mt-2" role="status">
      {{ t('operationsAnalytics.noRooms') }}
    </p>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { OperationsAnalyticsRooms } from '@/models/operationsAnalytics'
import { formatNumber } from '@/utilities/format'
import CardActions from '@/components/common/CardActions.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import OperationsRoomBadge from './OperationsRoomBadge.vue'
import type { OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{
  catalog?: OperationsAnalyticsRooms
  catalogLoading?: boolean
  catalogError?: string
  loading?: boolean
  regenerate?: boolean
  validation?: string
  roomIdentity?: (id: string) => OperationsRoomIdentity
}>()
defineEmits<{ submit: []; retry: [] }>()
const roomIds = defineModel<string[]>('roomIds', { required: true })
const startDate = defineModel<string>('startDate', { required: true })
const endDate = defineModel<string>('endDate', { required: true })
const { t } = useI18n()
const visibleBadges = 2
const roomOptions = computed(() => (props.catalog?.rooms ?? []).map(room => ({
  ...room,
  name: room.name?.trim() && room.name.trim() !== room.id ? room.name : t('operationsAnalytics.unnamedRoom'),
})))
const selected = computed(() => new Set(roomIds.value))
const allSelected = computed(() => roomOptions.value.length > 0 && roomOptions.value.every(room => selected.value.has(room.id)))
const validRange = computed(() => roomIds.value.length > 0 && !!startDate.value && !!endDate.value && startDate.value <= endDate.value)
const start = computed({ get: () => calendarDate(startDate.value), set: value => { startDate.value = dateOnly(value) } })
const end = computed({ get: () => calendarDate(endDate.value), set: value => { endDate.value = dateOnly(value) } })

function toggleAll(): void
{
  roomIds.value = allSelected.value ? [] : roomOptions.value.map(room => room.id)
}

function selectionRoom(room: OperationsRoomIdentity | string): OperationsRoomIdentity
{
  return typeof room === 'string'
    ? props.roomIdentity?.(room) ?? { name: t('operationsAnalytics.unnamedRoom') }
    : room
}

function calendarDate(value: string): Date | null
{
  const date = new Date(value + 'T00:00:00')
  return Number.isNaN(date.getTime()) ? null : date
}

function dateOnly(date: Date | null): string
{
  return date instanceof Date && !Number.isNaN(date.getTime())
    ? [String(date.getFullYear()).padStart(4, '0'), String(date.getMonth() + 1).padStart(2, '0'), String(date.getDate()).padStart(2, '0')].join('-') : ''
}
</script>

<style scoped>
.operations-scope-form {
  display: grid;
  grid-template-columns: minmax(0, 1fr) repeat(2, 9.5rem) auto;
  gap: 12px;
  align-items: center;
}

.operations-scope-form > * {
  min-width: 0;
}

.operations-room-picker :deep(.v-field__input) {
  flex-wrap: nowrap;
}

.operations-room-picker :deep(.v-autocomplete__selection) {
  flex: 0 1 auto;
  min-width: 0;
}

.operations-room-picker :deep(.v-autocomplete__selection:has(.operations-room-overflow)) {
  flex: 0 0 auto;
}

.operations-room-overflow {
  padding-inline: 4px;
  color: rgba(var(--v-theme-on-surface), .72);
  font-size: .8125rem;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

@media (max-width: 960px) {
  .operations-scope-form {
    grid-template-columns: repeat(2, minmax(0, 1fr)) auto;
  }

  .operations-room-picker {
    grid-column: 1 / -1;
  }
}

@media (max-width: 600px) {
  .operations-scope-form {
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 8px;
  }

  .operations-scope-form > .card-actions {
    grid-column: 1 / -1;
  }
}
</style>
