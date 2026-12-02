<template>
  <form class="history-filters filter-bar" @submit.prevent="apply">
    <OperationsHistoryIdentityPicker v-model="identities" class="history-identities" :report-type="reportType"/>
    <OperationsDateRangeFields v-model:start-date="startDate" v-model:end-date="endDate" class="history-dates"
                               :start-label="t('operationsAnalytics.history.filters.startDate')"
                               :end-label="t('operationsAnalytics.history.filters.endDate')" clearable/>
    <v-select v-model="status" :items="statusOptions" :label="t('operationsAnalytics.history.filters.status')"
              class="history-status" density="compact" hide-details clearable/>
    <CardActions embedded>
      <v-btn type="button" variant="text" size="small" :disabled="!canClear" @click="clear">
        {{ t('operationsAnalytics.history.filters.clear') }}
      </v-btn>
      <v-btn type="submit" color="primary" size="small" :disabled="!valid">{{ t('operationsAnalytics.rankings.apply') }}</v-btn>
    </CardActions>
  </form>
</template>

<script setup lang="ts">
import { computed, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import CardActions from '@/components/common/CardActions.vue'
import type { OperationsAnalyticsHistoryFilterOption, OperationsAnalyticsHistoryFilters, OperationsAnalyticsHistoryStatus,
  OperationsAnalyticsReportType } from '@/models/operationsAnalytics'
import OperationsDateRangeFields from './OperationsDateRangeFields.vue'
import OperationsHistoryIdentityPicker from './OperationsHistoryIdentityPicker.vue'
import type { OperationsHistoryState } from './operationsHistoryState'

const props = defineProps<{ reportType: OperationsAnalyticsReportType; state: OperationsHistoryState }>()
const emit = defineEmits<{ apply: [filters: OperationsAnalyticsHistoryFilters, identities: OperationsAnalyticsHistoryFilterOption[]] }>()
const { t } = useI18n()
const identities = shallowRef(props.state.identities)
const startDate = ref(props.state.filters.startDate ?? '')
const endDate = ref(props.state.filters.endDate ?? '')
const status = ref<OperationsAnalyticsHistoryStatus | null>(props.state.filters.status ?? null)
const statuses: OperationsAnalyticsHistoryStatus[] = ['InProgress', 'Completed', 'Partial', 'Empty', 'Failed', 'Stale']
const statusOptions = computed(() => [
  { title: t('operationsAnalytics.history.filters.all'), value: null },
  ...statuses.map(value => ({ value, title: t(value === 'InProgress'
    ? 'operationsAnalytics.history.filters.inProgress' : 'operationsAnalytics.history.states.' + value) })),
])
const valid = computed(() => !startDate.value || !endDate.value || startDate.value <= endDate.value)
const canClear = computed(() => identities.value.length > 0 || Boolean(status.value || startDate.value || endDate.value) ||
  Object.keys(props.state.filters).length > 0)

function apply(): void
{
  if (!valid.value) { return }
  const filters: OperationsAnalyticsHistoryFilters = {}
  if (identities.value.length)
  {
    filters[props.reportType === 'user' ? 'uids' : 'roomIds'] = identities.value.map(item => item.id)
  }
  if (startDate.value) { filters.startDate = startDate.value }
  if (endDate.value) { filters.endDate = endDate.value }
  if (status.value) { filters.status = status.value }
  emit('apply', filters, identities.value)
}

function clear(): void
{
  identities.value = []
  startDate.value = ''
  endDate.value = ''
  status.value = null
  apply()
}
</script>

<style scoped>
.history-filters > * { min-width: 0; }
.history-identities { flex: 2 1 14rem; }
.history-dates { flex: 3 1 20rem; }
.history-status { flex: 1 1 8rem; }

@media (max-width: 600px) {
  .history-filters > * { flex-basis: 100%; }
}
</style>
