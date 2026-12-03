<template>
  <ContentCard :title="t('operationsAnalytics.guards.title')">
    <div class="form-stack">
      <p class="text-body-2 text-medium-emphasis">{{ t('operationsAnalytics.guards.daysHint') }}</p>
      <p v-if="page" class="text-body-2 text-medium-emphasis">
        {{ t('operationsAnalytics.guards.cutoff', { time: time(page.asOfUtc) }) }}
      </p>
      <v-alert v-if="error" type="error" role="alert">
        {{ error }}
        <v-btn variant="text" size="small" :disabled="loading" @click="load(requestedPage)">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-progress-linear v-if="loading" indeterminate :aria-label="t('operationsAnalytics.guards.title')"/>
      <div v-for="room in page?.items ?? []" :key="room.roomId" class="guard-room">
        <div class="guard-room-heading">
          <OperationsRoomBadge :room="roomIdentity(room.roomId)"/>
          <span class="text-body-2">{{ t('operationsAnalytics.guards.status.' + room.status) }}</span>
          <span v-if="room.status !== 'Purged'" class="text-body-2">{{ t('operationsAnalytics.guards.coveredUsers', { count: formatNumber(room.coveredUsers) }) }}</span>
          <span class="text-caption text-medium-emphasis">
            {{ t('operationsAnalytics.guards.observedAt') }} {{ time(room.observedAtUtc) }}
          </span>
        </div>
        <OperationsDataTable v-if="room.groups.length" :label="roomIdentity(room.roomId).name + ' · ' + t('operationsAnalytics.guards.title')"
                             :headers="headers" :rows="rows(room)"/>
        <p v-else-if="room.status !== 'Purged'" class="text-body-2 text-medium-emphasis">{{ t('operationsAnalytics.guards.noObservation') }}</p>
      </div>
      <p v-if="page && !page.items.length && !loading && !error" class="text-body-2 text-medium-emphasis">
        {{ t('operationsAnalytics.guards.noObservation') }}
      </p>
    </div>
    <template v-if="page && page.total > 0" #actions>
      <span class="text-caption text-medium-emphasis me-auto" aria-live="polite">{{ pageRange }}</span>
      <v-btn icon="mdi-chevron-left" size="small" variant="text" :aria-label="t('operationsAnalytics.previousPage')"
             :disabled="loading || page.page <= 1" @click="load(page.page - 1)"/>
      <v-btn icon="mdi-chevron-right" size="small" variant="text" :aria-label="t('operationsAnalytics.nextPage')"
             :disabled="loading || page.nextPage == null" @click="load(page.nextPage ?? page.page)"/>
    </template>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '@/apis/APIBase'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import type { GuardMembershipPage, GuardMembershipRoom } from '@/models/guardMemberships'
import type { OperationsAnalyticsReport } from '@/models/operationsAnalytics'
import { guardLevelName } from '@/utilities/eventPresentation'
import { formatMoney, formatNumber } from '@/utilities/format'
import OperationsDataTable from './OperationsDataTable.vue'
import OperationsRoomBadge from './OperationsRoomBadge.vue'
import { percent, reportingTime, type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const emit = defineEmits<{ stale: [] }>()
const { t, locale } = useI18n()
const page = shallowRef<GuardMembershipPage>()
const requestedPage = ref(1)
const loading = ref(false)
const error = ref('')
let controller: AbortController | undefined
const time = (value?: string | null) => reportingTime(value, locale.value, props.report.timeZone)
const headers = computed(() => [
  t('operationsAnalytics.guards.level'), t('operationsAnalytics.guards.interactionUsers'), t('operationsAnalytics.guards.payingUsers'),
  t('operationsAnalytics.guards.payingRate'), t('operationsAnalytics.guards.guardCount'), t('operationsAnalytics.guards.guardAmount'),
])
const rows = (room: GuardMembershipRoom) => room.groups.map(group => [
  guardLevelName(group.guardLevel) || t('operationsAnalytics.guards.unknownLevel'),
  formatNumber(group.interactionUsers), formatNumber(group.payingUsers),
  group.payingRate == null ? '—' : percent(group.payingRate), formatNumber(group.guardCount), formatMoney(group.guardAmount),
])
const pageRange = computed(() =>
{
  const current = page.value
  return current ? t('operationsAnalytics.pageRange', {
    first: formatNumber((current.page - 1) * current.pageSize + 1),
    last: formatNumber(Math.min(current.page * current.pageSize, current.total)), total: formatNumber(current.total),
  }) : ''
})

async function load(number: number): Promise<void>
{
  controller?.abort()
  controller = new AbortController()
  const { signal } = controller
  requestedPage.value = number
  loading.value = true
  error.value = ''
  try
  {
    const result = await OperationsAnalyticsAPI.guards(props.report.reportId, number, signal)
    if (!signal.aborted)
    {
      page.value = result
    }
  }
  catch (value)
  {
    if (!signal.aborted)
    {
      if (value instanceof ApiError && [401, 403, 404, 409].includes(value.status))
      {
        emit('stale')
      }
      error.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed')
    }
  }
  finally
  {
    if (!signal.aborted)
    {
      loading.value = false
    }
  }
}

watch(() => props.report.reportId, () =>
{
  page.value = undefined
  void load(1)
}, { immediate: true })
onScopeDispose(() => controller?.abort())
</script>

<style scoped>
.guard-room {
  display: grid;
  gap: 8px;
  min-width: 0;
}

.guard-room-heading {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 16px;
  min-width: 0;
}
</style>
