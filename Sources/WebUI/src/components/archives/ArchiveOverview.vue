<template>
  <div class="overview-period mb-4">
    <v-btn-toggle v-model="days" mandatory divided variant="outlined" density="compact" color="primary"
                  :aria-label="t('archives.overview.range')">
      <v-btn v-for="period in periods" :key="period" :value="period" :aria-pressed="period === days">
        {{ t('archives.overview.days', {days: period}) }}
      </v-btn>
    </v-btn-toggle>
  </div>
  <ContentLoadError v-if="error" :message="error" @retry="load"/>
  <ContentLoading v-else-if="loading"/>
  <div v-else-if="overview" class="overview-grid">
    <ArchiveOverviewMetric v-for="{key, ...card} in cards" :key="key" v-bind="card"
                           :title="t('archives.overview.' + key)"/>
  </div>
</template>

<script setup lang="ts">
import {computed, onScopeDispose, ref, shallowRef, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {LiveArchiveAPI} from '@/apis/LiveArchiveAPI'
import {PERMISSIONS} from '@/models/auth'
import type {ArchiveOverview, ArchiveOverviewDays, ArchivePlatformDay} from '@/models/archiveOverview'
import {useAuthStore} from '@/stores/auth'
import {formatDate, formatNumber} from '@/utilities/format'
import {percent} from '@/components/operationsAnalytics/reportDisplay'
import ContentLoading from '@/components/common/ContentLoading.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ArchiveOverviewMetric from './ArchiveOverviewMetric.vue'

const props = defineProps<{streamerId: string}>()
const {t} = useI18n()
const auth = useAuthStore()
const liveAllowed = computed(() => auth.hasPermission(PERMISSIONS.viewLiveArchives))
const platformAllowed = computed(() => auth.hasPermission(PERMISSIONS.viewArchiveSnapshots))
const periods = [7, 30, 90] as const
const days = ref<ArchiveOverviewDays>(7)
const overview = shallowRef<ArchiveOverview>()
const error = ref('')
const loading = ref(false)
let controller: AbortController | undefined

const cards = computed(() => {
  const live = liveAllowed.value && overview.value?.live
  const platform = platformAllowed.value && overview.value?.platform
  const liveCards = live ? [
    {key: 'sessions', value: live.sessionCount, bars: true, points: live.daily.map(d => ({date: d.date, value: d.sessionCount}))},
    {key: 'duration', value: live.durationMs, bars: true, duration: true, points: live.daily.map(d => ({date: d.date, value: d.durationMs}))},
  ] : []
  if (!platform) { return liveCards }
  const {followers, medals, guards, videos} = platform
  const points = (key: Exclude<keyof ArchivePlatformDay, 'date'>) => platform.daily.map(d => ({date: d.date, value: d[key]}))
  const observed = (time?: string | null) => time ? t('archives.overview.observedAt', {time: formatDate(time)}) : undefined
  const note = (...lines: (string | undefined)[]) => lines.filter(Boolean).join(' · ')
  return [...liveCards,
    {key: 'followers', value: followers?.value, points: points('followers'), note: note(observed(followers?.observedAtUtc),
      followers?.change != null ? t('archives.overview.change', {value: formatNumber(followers.change, {signDisplay: 'exceptZero'})}) : undefined)},
    {key: 'medals', value: medals?.medalHolders, points: points('medalHolders'), note: note(observed(medals?.observedAtUtc),
      medals ? t('archives.overview.medalSample', {covered: formatNumber(medals.covered), total: formatNumber(medals.audience)}) : undefined)},
    {key: 'guards', value: guards?.memberCount, points: points('guardMembers'), note: note(observed(guards?.observedAtUtc),
      guards?.coverage != null ? t('archives.overview.coverage', {value: percent(guards.coverage)}) : undefined)},
    {key: 'videos', value: videos.publishedCount, bars: true, points: points('publishedVideos'), note: note(
      observed(videos.directoryObservedAtUtc),
      videos.directoryObservedAtUtc && !videos.isRangeCovered ? t('archives.overview.partialDirectory') : undefined,
      videos.coverageFromUtc ? t('archives.overview.directoryFrom', {date: formatDate(videos.coverageFromUtc)}) : undefined)},
  ]
})

async function load(): Promise<void> {
  controller?.abort()
  overview.value = undefined
  error.value = ''
  loading.value = liveAllowed.value || platformAllowed.value
  if (!loading.value) { return }
  controller = new AbortController()
  const {signal} = controller
  try {
    const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone
    const result = await LiveArchiveAPI.overview(props.streamerId, days.value, timeZone, signal)
    if (!signal.aborted) { overview.value = result }
  } catch (cause) {
    if (!signal.aborted) { error.value = cause instanceof Error ? cause.message : t('components.common.operationFailed') }
  } finally {
    if (!signal.aborted) { loading.value = false }
  }
}
watch([() => props.streamerId, days, liveAllowed, platformAllowed, () => auth.user?.id], load, {immediate: true})
onScopeDispose(() => controller?.abort())
</script>

<style scoped>
.overview-period {
  display: flex;
  justify-content: flex-end;
}
.overview-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: var(--ui-layout-gap);
  align-items: start;
}
@media (max-width: 760px) {
  .overview-grid {
    grid-template-columns: minmax(0, 1fr);
  }
}
</style>
