<template>
  <v-dialog :model-value="!!session && auth.canViewAnalytics" max-width="1440" height="calc(100dvh - 48px)"
            scrollable :aria-labelledby="titleId" @update:model-value="!$event && (session = undefined)"
            @after-leave="restoreFocus">
    <ContentCard v-if="session && auth.canViewAnalytics" :title="session.title || t('shell.nav.analytics')" :title-id="titleId">
      <template #header-actions>
        <v-btn v-if="session.endedAtUtc && auth.canViewOperationsAnalytics" variant="text" size="small"
               prepend-icon="mdi-chart-box-outline" :to="{path: '/operations-analytics', query: {sessionId: session.id}}">
          {{ t('shell.nav.operationsReports') }}
        </v-btn>
        <v-btn icon="mdi-close" variant="text" size="small" :aria-label="t('views.common.close')" @click="session = undefined"/>
      </template>
      <ArchiveSessionAnalytics :key="session.id" :session-id="session.id" :initial-range="initialRange"/>
    </ContentCard>
  </v-dialog>
</template>

<script setup lang="ts">
import {defineAsyncComponent, useId, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import type {AnalyticsRange} from '@/models/analyticsRange'
import type {LiveArchiveSession} from '@/models/liveArchive'
import {useAuthStore} from '@/stores/auth'
import ContentCard from '@/components/common/ContentCard.vue'

const ArchiveSessionAnalytics = defineAsyncComponent(() => import('./ArchiveSessionAnalytics.vue'))
const session = defineModel<LiveArchiveSession>()
const props = defineProps<{trigger?: HTMLElement; initialRange?: AnalyticsRange}>()
const {t} = useI18n()
const auth = useAuthStore()
const titleId = useId()
watch(() => auth.canViewAnalytics, allowed => { if (!allowed) { session.value = undefined } })

function restoreFocus(): void {
  if (!session.value && props.trigger?.isConnected) { props.trigger.focus({preventScroll: true}) }
}
</script>
