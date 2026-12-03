<template>
  <div class="page-actions mb-6">
    <AnalyticsExportButton v-if="auth.canViewLiveArchives" :session-id="sessionId" :range="appliedRange"
                           :duration-ms="durationMs" :disabled="busy || rangeBusy || !analytics || !session"/>
    <v-btn variant="text" icon="mdi-refresh" :aria-label="t('replay.refresh')" :loading="busy || detailLoading"
           @click="refreshSession"/>
  </div>
  <ContentLoadError v-if="reportError" :message="reportError" @retry="loadReport"/>
  <ContentLoadError v-if="detailError" :message="detailError" @retry="loadDetails"/>
  <ContentLoadError v-if="rangeError" :message="rangeError" @retry="selectRange(failedRange)"/>
  <v-snackbar :model-value="Boolean(pinSaveError)" color="error"
              @update:model-value="pinSaveError = $event ? pinSaveError : ''">{{ pinSaveError }}
  </v-snackbar>
  <div :class="{ 'analytics-loading': waitingForReport }">
    <div class="analytics-controls" :class="{ 'is-pinned': rangePinned }">
      <AnalyticsRangeToolbar v-if="session || detailLoading || waitingForReport" v-model:pinned="rangePinned"
                             :loading="!session || !fullAnalytics"
                             :pin-saving="auth.analyticsPreferenceSaving"
                             :range="selectedRange" :duration-ms="durationMs" :busy="rangeBusy" :report="fullAnalytics"
                             :timeline="timeline" :timeline-loading="timelineLoading" :timeline-error="timelineError"
                             @range="selectRange" @retry-timeline="refreshTimeline"/>
    </div>
    <section id="analytics-overview" class="analytics-section" :aria-busy="waitingForReport"
             :aria-label="t('views.analytics.overview')">
      <span v-if="waitingForReport" class="d-sr-only" role="status">{{ t('core.loading') }}</span>
      <AnalyticsOverview v-if="analytics || waitingForReport" :report="analytics"/>
    </section>
    <section id="analytics-relationships" class="analytics-section mb-6" :aria-label="t('replay.title')">
      <ContentCard v-if="waitingForReport || (fullAnalytics && (session || detailLoading))"
                   :aria-busy="!fullAnalytics || !session">
        <span v-if="!fullAnalytics || !session" class="d-sr-only" role="status">{{ t('core.loading') }}</span>
        <RelationshipCharts :key="sessionId" :report="session ? fullAnalytics : undefined"
                            :duration-ms="durationMs" :session-id="sessionId"
                            :range="selectedRange" @range="selectRange"/>
      </ContentCard>
    </section>
    <section id="analytics-sources" class="analytics-section"
             :aria-label="t('views.analytics.amountSources')">
      <h2 v-if="analytics" class="section-heading mb-4">{{ t('views.analytics.amountSources') }}</h2>
      <div v-if="analytics" class="category-grid mb-6">
        <CategoryRevenueCard v-for="category in analytics.categories" :key="category.kind" :category="category"/>
      </div>
    </section>
    <section id="analytics-activity" class="analytics-section mb-6"
             :aria-label="t('views.analytics.activityTitle')">
      <ContentCard v-if="analytics">
        <ActivityChart :key="sessionId" :buckets="analytics.buckets" :duration-ms="durationMs"/>
      </ContentCard>
    </section>
    <section id="analytics-distribution" class="analytics-section settings-grid mb-6"
             :aria-label="t('views.analytics.distributions')">
      <ContentCard v-if="analytics" :title="t('views.analytics.revenueShare')">
        <RevenueComposition :categories="analytics.categories"/>
      </ContentCard>
      <ContentCard v-if="analytics" :title="t('views.analytics.messageDistribution')">
        <div v-for="item in distribution" :key="item.label" class="distribution-row"><span class="text-body-2">{{ item.label }}</span>
          <div class="distribution-track">
            <div :style="{ width: `${item.count / maxCount * 100}%` }" :class="`bg-${item.color}`"/>
          </div>
          <span class="mono text-caption">{{ formatNumber(item.count) }}</span></div>
        <v-divider class="my-5"/>
        <div class="text-caption muted">{{ t('views.analytics.coverageGaps', { count:
          formatNumber(analytics.coverageGaps) }) }}
        </div>
      </ContentCard>
    </section>
    <section id="analytics-translations" class="analytics-section mt-6"
             :aria-label="t('views.analytics.translationsTitle')">
      <TranslationAnalytics v-if="analytics" :key="`${sessionId}:translations`" :report="analytics.translations"
                            :duration-ms="durationMs"/>
    </section>
    <section id="analytics-users" class="analytics-section mt-6"
             :aria-label="t('views.analytics.activeUsers')">
      <UserRanking v-if="analytics" :key="`${sessionId}:ranking`" :rankings="analytics.userRankings"/>
    </section>
    <section id="analytics-contributions" class="analytics-section mt-6"
             :aria-label="t('contributions.title')">
      <AnalyticsContributions :key="sessionId" :session-id="sessionId" :duration-ms="durationMs" :playable="canPlay"
                              :playable-ranges="playbackRanges"
                              :range="appliedRange"/>
    </section>
  </div>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import {computed, onScopeDispose, ref, toRef, watch} from 'vue'
import {MediaAPI} from '@/apis/MediaAPI'
import {LiveArchiveAPI} from '@/apis/LiveArchiveAPI'
import {useAuthStore} from '@/stores/auth'
import {useSessionTimeline} from '@/composables/useSessionTimeline'
import type {Analytics} from '@/models/media'
import type {LiveArchiveSession} from '@/models/liveArchive'
import {formatNumber} from '@/utilities/format'
import type {AnalyticsRange} from '@/models/analyticsRange'
import {clampAnalyticsRange} from '@/components/analytics/relationshipData'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import AnalyticsOverview from '@/components/analytics/AnalyticsOverview.vue'
import ActivityChart from '@/components/analytics/ActivityChart.vue'
import CategoryRevenueCard from '@/components/analytics/CategoryRevenueCard.vue'
import RevenueComposition from '@/components/analytics/RevenueComposition.vue'
import UserRanking from '@/components/analytics/UserRanking.vue'
import TranslationAnalytics from '@/components/analytics/TranslationAnalytics.vue'
import RelationshipCharts from '@/components/analytics/RelationshipCharts.vue'
import AnalyticsRangeToolbar from '@/components/analytics/AnalyticsRangeToolbar.vue'
import AnalyticsContributions from '@/components/analytics/AnalyticsContributions.vue'
import AnalyticsExportButton from '@/components/analytics/AnalyticsExportButton.vue'
import {useSessionPlayableRanges} from '@/composables/useSessionPlayableRanges'

const props = defineProps<{sessionId: string; initialRange?: AnalyticsRange}>()
const {t} = useI18n()
const auth = useAuthStore()
const sessionId = toRef(props, 'sessionId')
const session = ref<LiveArchiveSession>()
const canPlay = computed(() => auth.canViewRecordings && session.value?.id === sessionId.value && session.value?.mediaState === 'Available')
const playbackRanges = useSessionPlayableRanges(sessionId, canPlay, session)
const analytics = ref<Analytics>()
const fullAnalytics = ref<Analytics>()
const selectedRange = ref<AnalyticsRange>()
const appliedRange = ref<AnalyticsRange>()
const rangeBusy = ref(false)
const sessionEnded = computed(() => session.value?.id === sessionId.value && Boolean(session.value?.endedAtUtc))
const {
  timeline,
  loading: timelineLoading,
  error: timelineError,
  refresh: refreshTimeline
} = useSessionTimeline(sessionId, () => Boolean(fullAnalytics.value), () => !sessionEnded.value, LiveArchiveAPI.timeline)
const durationMs = computed(() => session.value?.analysisDurationMs ?? session.value?.durationMs ?? 0)
const busy = ref(false)
const waitingForReport = computed(() => !analytics.value && busy.value)
const reportError = ref('')
const detailLoading = ref(false)
const detailError = ref('')
const rangeError = ref('')
const failedRange = ref<AnalyticsRange>()
let sessionController: AbortController
let rangeGeneration = 0
let rangeController: AbortController | undefined
let rangeTimer: ReturnType<typeof setTimeout> | undefined
const pinSaveError = ref('')
const rangePinned = computed({
  get: () => auth.user?.analyticsRangePinned ?? true,
  set: value => {
    void saveRangePin(value)
  },
})

async function saveRangePin(value: boolean): Promise<void> {
  pinSaveError.value = ''
  try {
    await auth.setAnalyticsRangePinned(value)
  } catch {
    pinSaveError.value = t('replay.pinSaveFailed')
  }
}

const distribution = computed(() => analytics.value ? [
  {label: t('views.common.danmu'), count: analytics.value.danmuCount, color: 'secondary'},
  {label: t('views.common.superChat'), count: analytics.value.superChatCount, color: 'info'},
  {label: t('views.common.gifts'), count: analytics.value.giftCount, color: 'primary'},
  {label: t('views.common.guard'), count: analytics.value.guardCount, color: 'warning'},
  {label: t('views.common.redPocket'), count: analytics.value.redPocketCount, color: 'error'},
] : [])
const maxCount = computed(() => Math.max(1, ...distribution.value.map(item => item.count)))

function selectRange(value: AnalyticsRange | undefined): void {
  const next = value ? clampAnalyticsRange(value.fromMs, value.toMs, durationMs.value) : undefined
  if (value && !next) {
    return
  }
  selectedRange.value = next
  const operation = ++rangeGeneration
  rangeController?.abort()
  clearTimeout(rangeTimer)
  rangeBusy.value = Boolean(next)
  rangeError.value = ''
  failedRange.value = undefined
  if (!next) {
    analytics.value = fullAnalytics.value
    appliedRange.value = undefined
    return
  }
  const id = sessionId.value
  rangeTimer = setTimeout(async () => {
    rangeController = new AbortController()
    try {
      const report = await MediaAPI.analytics(id, next, rangeController.signal)
      if (operation === rangeGeneration && sessionId.value === id) {
        analytics.value = report
        appliedRange.value = next
      }
    } catch (value) {
      if (operation === rangeGeneration && !(value instanceof DOMException && value.name === 'AbortError')) {
        rangeError.value = value instanceof Error ? value.message : t('views.analytics.loadFailed')
        failedRange.value = next
        selectedRange.value = appliedRange.value
      }
    } finally {
      if (operation === rangeGeneration) {
        rangeBusy.value = false
      }
    }
  }, 250)
}

async function loadReport(): Promise<void> {
  if (busy.value) {
    return
  }
  const {signal} = sessionController
  const rangeAtStart = rangeGeneration
  busy.value = true
  reportError.value = ''
  try {
    const result = await MediaAPI.analytics(sessionId.value, undefined, signal)
    if (!signal.aborted) {
      fullAnalytics.value = result
      if (!appliedRange.value) {
        analytics.value = result
      } else if (rangeGeneration === rangeAtStart && !rangeBusy.value) {
        selectRange(appliedRange.value)
      }
    }
  } catch (value) {
    if (!signal.aborted) {
      reportError.value = value instanceof Error ? value.message : t('views.analytics.loadFailed')
    }
  } finally {
    if (!signal.aborted) {
      busy.value = false
    }
  }
}

async function loadDetails(): Promise<void> {
  if (detailLoading.value) {
    return
  }
  const {signal} = sessionController
  detailLoading.value = true
  detailError.value = ''
  try {
    const detail = await LiveArchiveAPI.session(sessionId.value, signal)
    if (!signal.aborted) {
      session.value = detail
    }
  } catch (value) {
    if (!signal.aborted) {
      detailError.value = value instanceof Error ? value.message : t('views.analytics.loadFailed')
    }
  } finally {
    if (!signal.aborted) {
      detailLoading.value = false
    }
  }
}

function refreshSession(): void {
  void loadReport()
  void loadDetails()
}

watch(sessionId, () => {
  sessionController?.abort()
  sessionController = new AbortController()
  rangeGeneration++
  rangeController?.abort()
  clearTimeout(rangeTimer)
  busy.value = detailLoading.value = rangeBusy.value = false
  reportError.value = detailError.value = rangeError.value = ''
  selectedRange.value = appliedRange.value = failedRange.value = undefined
  fullAnalytics.value = analytics.value = undefined
  session.value = undefined
  refreshSession()
}, {immediate: true})
watch(() => Boolean(session.value && fullAnalytics.value), ready => {
  if (ready && props.initialRange) {
    selectRange(props.initialRange)
  }
})
onScopeDispose(() => {
  rangeGeneration++
  sessionController.abort()
  clearTimeout(rangeTimer)
  rangeController?.abort()
})
</script>

<style scoped>
.analytics-controls {
  position: relative;
  z-index: 10;
  margin-bottom: 24px;
}

.analytics-controls.is-pinned {
  position: sticky;
  top: 0;
}

.analytics-section {
  min-width: 0;
}

.category-grid {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(min(260px, 100%), 1fr));
  gap: 20px;
}

.distribution-row {
  display: grid;
  grid-template-columns: minmax(0, 110px) minmax(30px, 1fr) auto;
  align-items: center;
  gap: 15px;
  margin: 22px 0;
}

.distribution-row > span:last-child {
  text-align: right;
}

.distribution-track {
  height: 5px;
  border-radius: 5px;
  background: rgba(var(--v-theme-on-surface), .04);
  overflow: hidden;
}

.distribution-track > div {
  height: 100%;
  border-radius: 5px;
}

@media (max-width: 960px) {
  .category-grid {
    gap: 12px;
  }
}

@media (max-width: 600px) {
  .category-grid {
    grid-template-columns: 1fr;
  }
}
</style>
