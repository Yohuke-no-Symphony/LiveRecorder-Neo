<template>
  <PageHeader>
    <template #heading><DataAnalysisNavigation v-if="!previewSessionId"/></template>
    <AnalyticsExportButton v-if="selectedId && auth.canViewLiveArchives" :session-id="selectedId" :range="appliedRange"
                           :duration-ms="durationMs" :disabled="busy || rangeBusy || !analytics || !selectedSession"/>
    <v-btn v-if="!previewSessionId && sessionEnded && auth.canViewOperationsAnalytics" variant="tonal" prepend-icon="mdi-chart-box-outline"
           :to="{path: '/operations-analytics', query: {sessionId: selectedId}}">
      {{ t('archiveData.analysis.toOperations') }}
    </v-btn>
    <v-btn v-if="selectedId" variant="text" icon="mdi-refresh" :aria-label="t('replay.refresh')" :loading="busy || detailLoading"
           @click="refreshSession"/>
    <v-btn v-if="!previewSessionId" variant="outlined" prepend-icon="mdi-folder-play-outline" append-icon="mdi-chevron-down"
           class="session-selector" :loading="sessionLoading" :title="selectedSessionLabel"
           :aria-label="t('archives.live')" aria-haspopup="dialog" @click="sessionPickerOpen = true">
      <span class="session-selector-label">{{ selectedSessionLabel || t('archives.live') }}</span>
    </v-btn>
    <v-btn v-if="sourceReportId && auth.canViewOperationsAnalytics" variant="text" :to="{path: '/operations-analytics', query: {report: sourceReportId}}">
      {{ t('archiveData.analysis.returnReport') }}
    </v-btn>
  </PageHeader>
  <SessionPickerDialog v-if="!previewSessionId" v-model="sessionPickerOpen" :selected-id="selectedId" @select="selectSession"/>
  <ContentLoadError v-if="sessionError" :message="sessionError" @retry="loadLatestSession"/>
  <ContentLoadError v-if="reportError" :message="reportError" @retry="loadReport"/>
  <ContentLoadError v-if="detailError" :message="detailError" @retry="loadDetails"/>
  <ContentLoadError v-if="streamerError" :message="streamerError" @retry="loadStreamers"/>
  <ContentLoadError v-if="rangeError" :message="rangeError" @retry="selectRange(failedRange)"/>
  <v-snackbar :model-value="Boolean(pinSaveError)" color="error"
              @update:model-value="pinSaveError = $event ? pinSaveError : ''">{{ pinSaveError }}
  </v-snackbar>
  <div v-if="selectedId || sessionLoading" class="analytics-layout" :class="{ 'analytics-loading': waitingForReport, 'analytics-preview': previewSessionId }"
       :style="{ '--analytics-controls-height': `${rangePinned ? controlsHeight : 0}px`, '--analytics-navigation-height': `${navigationHeight}px` }">
    <div v-if="!previewSessionId" ref="navigationElement" class="analytics-navigation">
      <AnalyticsContents :key="`${selectedId}:contents`" :sections="sections" :inert="!selectedId || undefined"
                         :scroll-offset="(rangePinned ? controlsHeight : 0) + navigationHeight"/>
    </div>
    <div ref="controlsElement" class="analytics-controls" :class="{ 'is-pinned': rangePinned }">
      <AnalyticsRangeToolbar v-if="selectedSession || detailLoading || waitingForReport" v-model:pinned="rangePinned"
                             :loading="!selectedSession || !fullAnalytics"
                             :pin-saving="auth.analyticsPreferenceSaving"
                             :range="selectedRange" :duration-ms="durationMs" :busy="rangeBusy" :report="fullAnalytics"
                             :timeline="timeline" :timeline-loading="timelineLoading" :timeline-error="timelineError"
                             @range="selectRange" @retry-timeline="refreshTimeline"/>
    </div>
    <section id="analytics-overview" class="analytics-section" tabindex="-1" :aria-busy="waitingForReport"
             :aria-label="t('views.analytics.overview')">
      <span v-if="waitingForReport" class="d-sr-only" role="status">{{ t('core.loading') }}</span>
      <AnalyticsOverview v-if="analytics || waitingForReport" :report="analytics"/>
    </section>
    <section id="analytics-relationships" class="analytics-section mb-6" tabindex="-1" :aria-label="t('replay.title')">
      <ContentCard v-if="waitingForReport || (fullAnalytics && (selectedSession || detailLoading))"
                   :aria-busy="!fullAnalytics || !selectedSession">
        <span v-if="!fullAnalytics || !selectedSession" class="d-sr-only" role="status">{{ t('core.loading') }}</span>
        <RelationshipCharts :key="selectedId" :report="selectedSession ? fullAnalytics : undefined"
                            :duration-ms="durationMs" :session-id="selectedId"
                            :range="selectedRange" @range="selectRange"/>
      </ContentCard>
    </section>
    <section id="analytics-sources" class="analytics-section" tabindex="-1"
             :aria-label="t('views.analytics.amountSources')">
      <h2 v-if="analytics" class="section-heading mb-4">{{ t('views.analytics.amountSources') }}</h2>
      <div v-if="analytics" class="category-grid mb-6">
        <CategoryRevenueCard v-for="category in analytics.categories" :key="category.kind" :category="category"/>
      </div>
    </section>
    <section id="analytics-activity" class="analytics-section mb-6" tabindex="-1"
             :aria-label="t('views.analytics.activityTitle')">
      <ContentCard v-if="analytics">
        <ActivityChart :key="selectedId" :buckets="analytics.buckets" :duration-ms="durationMs"/>
      </ContentCard>
    </section>
    <section id="analytics-distribution" class="analytics-section settings-grid mb-6" tabindex="-1"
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
    <section id="analytics-translations" class="analytics-section mt-6" tabindex="-1"
             :aria-label="t('views.analytics.translationsTitle')">
      <TranslationAnalytics v-if="analytics" :key="`${selectedId}:translations`" :report="analytics.translations"
                            :duration-ms="durationMs"/>
    </section>
    <section id="analytics-users" class="analytics-section mt-6" tabindex="-1"
             :aria-label="t('views.analytics.activeUsers')">
      <UserRanking v-if="analytics" :key="`${selectedId}:ranking`" :rankings="analytics.userRankings"/>
    </section>
    <section id="analytics-contributions" class="analytics-section mt-6" tabindex="-1"
             :aria-label="t('contributions.title')">
      <AnalyticsContributions v-if="selectedId" :key="`${selectedId}:contributions`" :session-id="selectedId" :duration-ms="durationMs" :playable="canPlay"
                              :playable-ranges="playbackRanges"
                              :range="appliedRange"/>
    </section>
  </div>
  <EmptyState v-else-if="!selectedId && !sessionLoading && !sessionError" :title="t('views.analytics.empty')"
              icon="mdi-chart-timeline-variant"/>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import {computed, onMounted, onScopeDispose, ref, watch} from 'vue'
import {useRoute, useRouter} from 'vue-router'
import {MediaAPI} from '@/apis/MediaAPI'
import {LiveArchiveAPI} from '@/apis/LiveArchiveAPI'
import {useAuthStore} from '@/stores/auth'
import {useContentResource} from '@/composables/useContentResource'
import {useSessionTimeline} from '@/composables/useSessionTimeline'
import type {Analytics} from '@/models/media'
import type {LiveArchiveSession} from '@/models/liveArchive'
import {formatDate, formatNumber} from '@/utilities/format'
import type {AnalyticsRange} from '@/models/analyticsRange'
import type {AnalyticsSection} from '@/models/analyticsSection'
import {clampAnalyticsRange} from '@/components/analytics/relationshipData'
import PageHeader from '@/components/common/PageHeader.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import AnalyticsOverview from '@/components/analytics/AnalyticsOverview.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import ActivityChart from '@/components/analytics/ActivityChart.vue'
import CategoryRevenueCard from '@/components/analytics/CategoryRevenueCard.vue'
import RevenueComposition from '@/components/analytics/RevenueComposition.vue'
import UserRanking from '@/components/analytics/UserRanking.vue'
import TranslationAnalytics from '@/components/analytics/TranslationAnalytics.vue'
import RelationshipCharts from '@/components/analytics/RelationshipCharts.vue'
import AnalyticsContents from '@/components/analytics/AnalyticsContents.vue'
import AnalyticsRangeToolbar from '@/components/analytics/AnalyticsRangeToolbar.vue'
import AnalyticsContributions from '@/components/analytics/AnalyticsContributions.vue'
import AnalyticsExportButton from '@/components/analytics/AnalyticsExportButton.vue'
import DataAnalysisNavigation from '@/components/analytics/DataAnalysisNavigation.vue'
import { isOperationsReportId } from '@/utilities/operationsReportLink'
import {useSessionPlayableRanges} from '@/composables/useSessionPlayableRanges'
import SessionPickerDialog from '@/components/library/SessionPickerDialog.vue'

const props = defineProps<{previewSessionId?: string}>()
const {t} = useI18n()
const auth = useAuthStore()
const route = useRoute()
const router = useRouter()
const sessionLoading = ref(false)
const sessionError = ref('')
const latestSession = ref<LiveArchiveSession>()
const sessionPickerOpen = ref(false)
const {data: streamers, error: streamerError, load: loadStreamers} = useContentResource(() => LiveArchiveAPI.streamers())
const selectedId = ref('')
const sourceReportId = computed(() => !props.previewSessionId && typeof route.query.sourceReport === 'string' && isOperationsReportId(route.query.sourceReport) ? route.query.sourceReport : undefined)
let appliedRouteRangeKey = ''
const selectedSession = ref<LiveArchiveSession>()
const canPlay = computed(() => auth.canViewRecordings && selectedSession.value?.id === selectedId.value && selectedSession.value?.mediaState === 'Available')
const playbackRanges = useSessionPlayableRanges(selectedId, canPlay, selectedSession)
const analytics = ref<Analytics>()
const fullAnalytics = ref<Analytics>()
const selectedRange = ref<AnalyticsRange>()
const appliedRange = ref<AnalyticsRange>()
const rangeBusy = ref(false)
const sessionEnded = computed(() => selectedSession.value?.id === selectedId.value && Boolean(selectedSession.value?.endedAtUtc))
const {
  timeline,
  loading: timelineLoading,
  error: timelineError,
  refresh: refreshTimeline
} = useSessionTimeline(selectedId, () => Boolean(selectedId.value && fullAnalytics.value), () => !sessionEnded.value, LiveArchiveAPI.timeline)
const durationMs = ref(0)
const busy = ref(false)
const waitingForReport = computed(() => !analytics.value && (busy.value || sessionLoading.value))
const reportError = ref('')
const detailLoading = ref(false)
const detailError = ref('')
const rangeError = ref('')
const failedRange = ref<AnalyticsRange>()
let sessionController: AbortController | undefined
let generation = 0
let disposed = false
let rangeGeneration = 0
let rangeController: AbortController | undefined
let rangeTimer: ReturnType<typeof setTimeout> | undefined
const controlsElement = ref<HTMLElement>()
const navigationElement = ref<HTMLElement>()
const controlsHeight = ref(100)
const navigationHeight = ref(40)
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

let controlsObserver: ResizeObserver | undefined
const sections = computed<AnalyticsSection[]>(() => [
  {id: 'analytics-overview', title: t('views.analytics.overview')},
  {id: 'analytics-relationships', title: t('replay.title')},
  {id: 'analytics-sources', title: t('views.analytics.amountSources')},
  {id: 'analytics-activity', title: t('views.analytics.activityTitle')},
  {id: 'analytics-distribution', title: t('views.analytics.distributions')},
  {id: 'analytics-translations', title: t('views.analytics.translationsTitle')},
  {id: 'analytics-users', title: t('views.analytics.activeUsers')},
  {id: 'analytics-contributions', title: t('contributions.title')},
])

watch([controlsElement, navigationElement], ([controls, navigation]) => {
  controlsObserver?.disconnect()
  if (controls && navigation?.firstElementChild) {
    const directory = navigation.firstElementChild
    const measure = () => {
      controlsHeight.value = Math.ceil(controls.getBoundingClientRect().height)
      navigationHeight.value = Math.ceil(directory.getBoundingClientRect().height)
    }
    measure()
    if (typeof ResizeObserver !== 'undefined') {
      controlsObserver = new ResizeObserver(measure)
      controlsObserver.observe(controls)
      controlsObserver.observe(directory)
    }
  }
}, {flush: 'post'})

const selectedSessionLabel = computed(() => {
  const session = selectedSession.value ?? (latestSession.value?.id === selectedId.value ? latestSession.value : undefined)
  return session ? [streamers.value?.find(streamer => streamer.id === session.streamerId)?.name, session.title || t('components.library.unnamedSession'), formatDate(session.startedAtUtc)].filter(Boolean).join(' · ') : ''
})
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
  const id = selectedId.value
  rangeTimer = setTimeout(async () => {
    rangeController = new AbortController()
    try {
      const report = await MediaAPI.analytics(id, next, rangeController.signal)
      if (operation === rangeGeneration && !disposed && selectedId.value === id) {
        analytics.value = report
        appliedRange.value = next
      }
    } catch (value) {
      if (operation === rangeGeneration && !disposed && !(value instanceof DOMException && value.name === 'AbortError')) {
        rangeError.value = value instanceof Error ? value.message : t('views.analytics.loadFailed')
        failedRange.value = next
        selectedRange.value = appliedRange.value
      }
    } finally {
      if (operation === rangeGeneration && !disposed) {
        rangeBusy.value = false
      }
    }
  }, 250)
}

function selectSession(id: string): void {
  sessionPickerOpen.value = false
  if (id && id !== selectedId.value) {
    void router.push({path: '/analytics', query: {...route.query, sessionId: id, fromMs: undefined, toMs: undefined, sourceReport: undefined}})
  }
}

watch(() => props.previewSessionId || route.query.sessionId, id => {
  selectedId.value = typeof id === 'string' && id ? id : latestSession.value?.id ?? ''
  if (selectedId.value) {
    sessionError.value = ''
  } else {
    void loadLatestSession()
  }
}, {immediate: true})

async function loadLatestSession(): Promise<void> {
  if (sessionLoading.value) {
    return
  }
  sessionLoading.value = true
  sessionError.value = ''
  try {
    const sessions = await LiveArchiveAPI.sessions({take: 50})
    if (!disposed) {
      latestSession.value = sessions.find(session => session.archiveState === 'Available' || session.archiveState === 'Legacy')
      const id = route.query.sessionId
      if (!(typeof id === 'string' && id)) {
        selectedId.value = latestSession.value?.id ?? ''
      }
    }
  } catch (value) {
    if (!disposed && !selectedId.value) {
      sessionError.value = value instanceof Error ? value.message : t('views.analytics.loadFailed')
    }
  } finally {
    if (!disposed) {
      sessionLoading.value = false
    }
  }
}

async function loadReport(): Promise<void> {
  if (!selectedId.value || busy.value) {
    return
  }
  const operation = generation
  const rangeAtStart = rangeGeneration
  busy.value = true
  reportError.value = ''
  try {
    const result = await MediaAPI.analytics(selectedId.value, undefined, sessionController?.signal)
    if (operation === generation) {
      fullAnalytics.value = result
      if (!appliedRange.value) {
        analytics.value = result
      } else if (rangeGeneration === rangeAtStart && !rangeBusy.value) {
        selectRange(appliedRange.value)
      }
    }
  } catch (value) {
    if (operation === generation) {
      reportError.value = value instanceof Error ? value.message : t('views.analytics.loadFailed')
    }
  } finally {
    if (operation === generation) {
      busy.value = false
    }
  }
}

async function loadDetails(): Promise<void> {
  if (!selectedId.value || detailLoading.value) {
    return
  }
  const operation = generation
  detailLoading.value = true
  detailError.value = ''
  try {
    const detail = await LiveArchiveAPI.session(selectedId.value, sessionController?.signal)
    if (operation === generation) {
      durationMs.value = detail.analysisDurationMs ?? detail.durationMs
      selectedSession.value = detail
    }
  } catch (value) {
    if (operation === generation) {
      detailError.value = value instanceof Error ? value.message : t('views.analytics.loadFailed')
    }
  } finally {
    if (operation === generation) {
      detailLoading.value = false
    }
  }
}

function refreshSession(): void {
  void loadReport()
  void loadDetails()
}

watch(selectedId, id => {
  sessionController?.abort()
  sessionController = id ? new AbortController() : undefined
  generation++
  rangeGeneration++
  rangeController?.abort()
  clearTimeout(rangeTimer)
  busy.value = detailLoading.value = rangeBusy.value = false
  reportError.value = detailError.value = rangeError.value = ''
  selectedRange.value = appliedRange.value = failedRange.value = undefined
  fullAnalytics.value = analytics.value = undefined
  selectedSession.value = undefined
  playbackRanges.value = []
  durationMs.value = 0
  if (id) {
    refreshSession()
  }
}, {immediate: true})
watch([() => route.query.fromMs, () => route.query.toMs, () => selectedSession.value?.id, fullAnalytics], () =>
{
  if (props.previewSessionId || !selectedSession.value || !fullAnalytics.value || selectedSession.value.id !== selectedId.value) { return }
  const key = [selectedId.value, route.query.fromMs, route.query.toMs].join(':')
  if (key === appliedRouteRangeKey) { return }
  appliedRouteRangeKey = key
  const from = typeof route.query.fromMs === 'string' ? Number(route.query.fromMs) : NaN
  const to = typeof route.query.toMs === 'string' ? Number(route.query.toMs) : NaN
  if (Number.isFinite(from) && Number.isFinite(to) && from >= 0 && to > from)
  {
    selectRange({fromMs: from, toMs: to})
  }
})
onMounted(() => { if (!props.previewSessionId) { void loadStreamers() } })
onScopeDispose(() => {
  generation++;
  rangeGeneration++;
  disposed = true;
  sessionController?.abort()
  clearTimeout(rangeTimer);
  rangeController?.abort();
  controlsObserver?.disconnect()
})
</script>

<style scoped>
.analytics-layout {
  position: relative;
  --analytics-navigation-offset: calc(var(--analytics-navigation-height) + 8px);
}

.analytics-navigation {
  position: sticky;
  top: calc(var(--v-layout-top, 0px) + 12px);
  z-index: 11;
  margin-bottom: 8px;
}

.analytics-controls {
  position: relative;
  z-index: 10;
  margin-bottom: 24px;
}

.analytics-controls.is-pinned {
  position: sticky;
  top: calc(var(--v-layout-top, 0px) + var(--analytics-navigation-offset) + 12px);
}

.analytics-section {
  scroll-margin-top: calc(var(--v-layout-top, 0px) + var(--analytics-navigation-offset) + var(--analytics-controls-height) + 28px);
  min-width: 0;
}

.analytics-section:focus {
  outline: none;
}

@media (min-width: 1280px) {
  .analytics-layout {
    margin-left: 212px;
    --analytics-navigation-offset: 0px;
  }

  .analytics-navigation {
    position: absolute;
    right: calc(100% + 24px);
    top: 0;
    bottom: 0;
    width: 188px;
    margin: 0;
  }

  .analytics-navigation > .analytics-contents {
    position: sticky;
    top: calc(var(--v-layout-top, 0px) + 12px);
  }
}

@media (min-width: 2240px) {
  .analytics-layout {
    margin-left: 0;
  }
}

.session-selector {
  min-width: 0;
  max-width: 440px;
}

.session-selector :deep(.v-btn__content) {
  min-width: 0;
}

.session-selector-label {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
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

  .session-selector {
    min-width: 0;
    width: 100%;
  }

}
.analytics-layout.analytics-preview {
  margin-left: 0;
}
.analytics-preview .analytics-controls.is-pinned {
  top: 0;
}
</style>
