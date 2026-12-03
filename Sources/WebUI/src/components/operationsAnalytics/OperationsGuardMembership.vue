<template>
  <ContentCard :title="t('operationsAnalytics.guards.title')">
    <p class="text-body-2 text-medium-emphasis mb-3">{{ t('operationsAnalytics.guards.daysHint') }}</p>
    <OperationsDataTable v-if="rows.length" :label="t('operationsAnalytics.guards.title')" :headers="headers"
                         :rows="rows" :text-columns="[1, 3, 4]"/>
    <p v-else class="text-body-2 text-medium-emphasis">{{ t('operationsAnalytics.guards.noObservation') }}</p>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import type { GuardMembership } from '@/models/guardMemberships'
import { guardLevelName } from '@/utilities/eventPresentation'
import { formatMoney, formatNumber } from '@/utilities/format'
import OperationsDataTable from './OperationsDataTable.vue'
import { reportingTime, type OperationsRoomIdentity } from './reportDisplay'

const props = defineProps<{
  memberships?: readonly GuardMembership[] | null
  timeZone: string
  roomIdentity: (id: string) => OperationsRoomIdentity
}>()
const { t, locale } = useI18n()
const headers = computed(() => [
  t('operationsAnalytics.room'), t('operationsAnalytics.guards.level'), t('operationsAnalytics.guards.accompanyDays'),
  t('operationsAnalytics.guards.observation'), t('operationsAnalytics.guards.observedAt'),
  t('operationsAnalytics.guards.guardCount'), t('operationsAnalytics.guards.guardAmount'),
])
const rows = computed(() => (props.memberships ?? []).map(item => [
  [props.roomIdentity(item.roomId)], guardLevelName(item.guardLevel) || '—',
  item.accompanyDays == null ? '—' : formatNumber(item.accompanyDays),
  t('operationsAnalytics.guards.status.' + item.status), reportingTime(item.observedAtUtc, locale.value, props.timeZone),
  formatNumber(item.guardCount), formatMoney(item.guardAmount),
]))
</script>
