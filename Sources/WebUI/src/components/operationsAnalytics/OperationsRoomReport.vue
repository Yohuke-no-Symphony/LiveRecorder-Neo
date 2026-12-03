<template>
  <section id="operations-overview" class="operations-section" tabindex="-1"
           :aria-label="t('operationsAnalytics.sections.overview')">
    <OperationsReportOverview :report="report" :room-identity="roomIdentity"/>
  </section>
  <section v-if="report.query.roomIds.length > 1" id="operations-audience" class="operations-section" tabindex="-1"
           :aria-label="t('operationsAnalytics.sections.audience')">
    <OperationsAudience :report="report" :room-identity="roomIdentity" @stale="emit('stale')"/>
  </section>
  <section v-if="report.activityInsights" id="operations-activity" class="operations-section" tabindex="-1"
           :aria-label="t('operationsAnalytics.activity.title')">
    <OperationsActivityInsights :report="report" :insights="report.activityInsights" :room-identity="roomIdentity"/>
  </section>
  <section v-if="canViewSnapshots" id="operations-medals" class="operations-section" tabindex="-1" :aria-label="t('audienceMedals.title')">
    <OperationsMedalInsights :key="report.reportId" :report="report" :read-only="readOnly"/>
  </section>
  <section v-if="canViewSnapshots" id="operations-guards" class="operations-section" tabindex="-1" :aria-label="t('operationsAnalytics.guards.title')">
    <OperationsGuardInsights :report="report" :room-identity="roomIdentity" @stale="emit('stale')"/>
  </section>
  <section id="operations-value-flow" class="operations-section" tabindex="-1"
           :aria-label="t('operationsAnalytics.sections.valueFlow')">
    <OperationsValueFlow :report="report" :room-identity="roomIdentity" :value-insights="valueInsights"
                         :value-insights-loading="valueInsights === undefined" @stale="emit('stale')"/>
  </section>
  <section id="operations-users" class="operations-section" tabindex="-1"
           :aria-label="t('operationsAnalytics.sections.users')">
    <OperationsUserRankings :report="report" :room-identity="roomIdentity" @user="emit('user', $event)"
                            @value-insights="valueInsights = $event" @unavailable="emit('stale')"/>
  </section>
</template>

<script setup lang="ts">
import { computed, shallowRef } from 'vue'
import { useAuthStore } from '@/stores/auth'
import { PERMISSIONS } from '@/models/auth'
import { useI18n } from 'vue-i18n'
import type { OperationsAnalyticsReport, OperationsAnalyticsValueInsights } from '@/models/operationsAnalytics'
import OperationsActivityInsights from './OperationsActivityInsights.vue'
import OperationsAudience from './OperationsAudience.vue'
import OperationsMedalInsights from './OperationsMedalInsights.vue'
import OperationsGuardInsights from './OperationsGuardInsights.vue'
import OperationsReportOverview from './OperationsReportOverview.vue'
import OperationsUserRankings from './OperationsUserRankings.vue'
import OperationsValueFlow from './OperationsValueFlow.vue'
import type { OperationsRoomIdentity } from './reportDisplay'

defineProps<{ report: OperationsAnalyticsReport; roomIdentity: (id: string) => OperationsRoomIdentity; readOnly?: boolean }>()
const emit = defineEmits<{ user: [uid: string]; stale: [] }>()
const { t } = useI18n()
const auth = useAuthStore()
const canViewSnapshots = computed(() => auth.hasPermission(PERMISSIONS.viewArchiveSnapshots))
const valueInsights = shallowRef<OperationsAnalyticsValueInsights | null>()
</script>
