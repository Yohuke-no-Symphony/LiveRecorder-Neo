<template>
  <ContentCard :title="t('operationsAnalytics.moneyBreakdown')">
    <OperationsDataTable :label="t('operationsAnalytics.moneyBreakdown')" :headers="headers" :rows="rows"/>
    <div class="d-flex flex-wrap ga-4 text-body-2 mt-3">
      <span>{{ t('operationsAnalytics.unknownAmountCount') }} {{ formatNumber(metrics.unknownAmountCount) }}</span>
      <span v-if="metrics.unknownGiftQuantity">{{ t('operationsAnalytics.unknownGiftQuantity') }} {{ formatNumber(metrics.unknownGiftQuantity) }}</span>
      <span v-if="metrics.unknownRedPocketAmountCount">{{ t('operationsAnalytics.unknownRedPocketAmountCount') }} {{ formatNumber(metrics.unknownRedPocketAmountCount) }}</span>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { OperationsAnalyticsMetrics } from '@/models/operationsAnalytics'
import { formatMoney, formatNumber } from '@/utilities/format'
import ContentCard from '@/components/common/ContentCard.vue'
import OperationsDataTable from './OperationsDataTable.vue'

const props = defineProps<{ metrics: OperationsAnalyticsMetrics }>()
const { t } = useI18n()
const headers = computed(() => ['category', 'eventCount', 'quantity', 'amount'].map(key => t('operationsAnalytics.' + key)))
const rows = computed(() =>
{
  const data = props.metrics
  return [
    [t('views.common.danmu'), formatNumber(data.danmuCount), '—', '—'],
    [t('views.common.superChat'), formatNumber(data.superChatCount), '—', formatMoney(data.superChatAmount)],
    [t('views.common.gifts'), formatNumber(data.giftCount), formatNumber(data.giftQuantity), formatMoney(data.giftAmount)],
    [t('views.common.guard'), formatNumber(data.guardCount), formatNumber(data.guardQuantity), formatMoney(data.guardAmount)],
    [t('operationsAnalytics.knownRedPocketAmount'), formatNumber(data.redPocketCount), '—', formatMoney(data.knownRedPocketAmount)],
    [t('operationsAnalytics.quotedAmount'), '—', '—', formatMoney(data.quotedAmount)],
  ]
})
</script>
