<template>
  <section id="operations-overview" class="operations-section operations-user-section" tabindex="-1"
           :aria-label="t('operationsAnalytics.sections.overview')">
    <ContentCard :title="t('operationsAnalytics.userDetails')">
      <div class="operations-user-profile">
        <AnalyticsUserIdentity :user-id="detail.uid" :user-name="detail.userName || t('operationsAnalytics.unknownUserName')" show-uid/>
        <dl class="operations-user-observations text-body-2">
          <div>
            <dt class="text-medium-emphasis">{{ t('operationsAnalytics.userFirstInteraction') }}</dt>
            <dd>{{ reportingTime(detail.firstInteractionAtUtc, locale, report.timeZone) }}</dd>
          </div>
          <div>
            <dt class="text-medium-emphasis">{{ t('operationsAnalytics.userFirstRevenue') }}</dt>
            <dd>{{ reportingTime(detail.firstRevenueAtUtc, locale, report.timeZone) }}</dd>
          </div>
        </dl>
      </div>
    </ContentCard>
    <OperationsUserDetails :report="report" :detail="detail" :room-identity="roomIdentity">
      <OperationsDailyTrends :days="report.days" individual/>
    </OperationsUserDetails>
  </section>
  <section id="operations-value-flow" class="operations-section operations-user-section" tabindex="-1"
           :aria-label="t('operationsAnalytics.sections.valueFlow')">
    <OperationsRevenueFlow :report="report" :user="detail" :room-identity="roomIdentity"/>
  </section>
</template>

<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import AnalyticsUserIdentity from '@/components/analytics/AnalyticsUserIdentity.vue'
import ContentCard from '@/components/common/ContentCard.vue'
import type { OperationsAnalyticsReport, OperationsAnalyticsUserDetail } from '@/models/operationsAnalytics'
import OperationsDailyTrends from './OperationsDailyTrends.vue'
import OperationsRevenueFlow from './OperationsRevenueFlow.vue'
import OperationsUserDetails from './OperationsUserDetails.vue'
import { reportingTime, type OperationsRoomIdentity } from './reportDisplay'

defineProps<{ report: OperationsAnalyticsReport; detail: OperationsAnalyticsUserDetail; roomIdentity: (id: string) => OperationsRoomIdentity }>()
const { t, locale } = useI18n()
</script>

<style scoped>
.operations-user-section {
  display: grid;
  gap: var(--ui-layout-gap);
  min-width: 0;
}

.operations-user-profile, .operations-user-observations {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px var(--ui-layout-gap);
}

.operations-user-observations dd {
  margin: 0;
  font-variant-numeric: tabular-nums;
}
</style>
