<template>
  <ContentCard :title="t('contributions.title')" class="analytics-contributions">
    <template #suffix><span class="text-caption muted">{{ rangeLabel }}</span></template>
    <template #header-actions>
      <div class="contribution-options contribution-view-options" role="group" :aria-label="t('contributions.views')">
        <v-btn data-contribution-view="events" :aria-pressed="view === 'events'"
               :variant="view === 'events' ? 'tonal' : 'text'" size="small" @click="view = 'events'">{{
          t('contributions.details') }}</v-btn>
        <v-btn data-contribution-view="users" :aria-pressed="view === 'users'"
               :variant="view === 'users' ? 'tonal' : 'text'" size="small" @click="view = 'users'">{{
          t('contributions.grouped') }}</v-btn>
      </div>
    </template>
    <div v-if="view === 'events'" class="contribution-toolbar">
      <div class="contribution-options" role="group" :aria-label="t('contributions.categories')">
        <v-btn v-for="option in categories" :key="option.value" :data-contribution-kind="option.value"
               :aria-pressed="kind === option.value" :variant="kind === option.value ? 'tonal' : 'text'"
               :color="kind === option.value ? option.color : undefined" size="small" @click="kind = option.value">
          <v-icon :icon="option.icon" size="18" class="mr-2"/>{{ t(option.label) }}
        </v-btn>
      </div>
    </div>
    <dl v-if="view === 'events' && (page || loading)" class="contribution-stats">
      <div v-for="stat in summaryStats" :key="stat.label">
        <dt>{{ t(stat.label) }}</dt>
        <dd>
          <SkeletonBlock v-if="stat.value === undefined" width="3.25rem" height="1em"/>
          <template v-else>{{ stat.value }}</template>
        </dd>
      </div>
    </dl>
    <div v-else-if="view === 'users' && (page || loading)" class="contribution-user-totals text-caption muted">
      <div v-for="stat in summaryStats" :key="stat.label">
        {{ t(stat.label) }}
        <SkeletonBlock v-if="stat.value === undefined" width="2.5rem"/>
        <b v-else>{{ stat.value }}</b>
      </div>
    </div>
    <div class="contribution-notes text-caption muted">
      <template v-if="page && (view === 'users' || kind !== 'RedPocket')">
        <p v-if="page.summary.quotedAmount > 0">{{ t('contributions.quote') }} {{ formatMoney(page.summary.quotedAmount)
          }}</p>
        <p v-if="page.summary.unknownAmountCount > 0">{{ t('contributions.unknownAmounts', { count:
          formatNumber(page.summary.unknownAmountCount) }) }}</p>
      </template>
    </div>
    <v-progress-linear v-if="loading && page" indeterminate color="primary" :aria-label="t('contributions.loading')"
                       class="my-3"/>
    <v-alert v-if="error" type="error" variant="tonal" density="compact" class="my-3">
      <div class="contribution-error"><span>{{ error }}</span>
        <v-btn size="small" variant="text" :disabled="loading" @click="retry">{{ t('contributions.retry') }}</v-btn>
      </div>
    </v-alert>
    <div ref="userGrid" class="contribution-user-grid" :class="{ 'has-users': view === 'users' && (page?.items.length || initialLoading) }"
         :role="view === 'users' && initialLoading ? 'status' : undefined" :aria-busy="view === 'users' ? loading : undefined"
         :aria-label="view === 'users' && initialLoading ? t('contributions.loading') : undefined">
      <template v-if="view === 'users' && initialLoading">
        <article v-for="card in gridColumns" :key="card" class="loading-user-card" aria-hidden="true">
          <div class="d-flex align-start justify-space-between ga-3">
            <div class="d-flex align-center ga-2">
              <SkeletonBlock width="28px" height="28px" rounded="50%"/>
              <SkeletonBlock width="5rem"/>
            </div>
            <div class="d-flex flex-column align-end ga-1">
              <SkeletonBlock width="2.5rem" height=".6rem"/>
              <SkeletonBlock width="3rem" height=".95rem"/>
            </div>
          </div>
          <div class="loading-user-categories">
            <div v-for="category in categories" :key="category.value" class="d-flex flex-column ga-1">
              <div class="d-flex align-center ga-1">
                <SkeletonBlock width="15px" height="15px"/>
                <SkeletonBlock width="40%"/>
              </div>
              <SkeletonBlock width="48%"/>
            </div>
          </div>
        </article>
      </template>
      <AnalyticsContributionUserCard v-for="item in view === 'users' ? page?.items ?? [] : []" :key="item.id"
                                     :user="item"/>
    </div>
    <ContentLoading v-if="view === 'events' && initialLoading" :label="t('contributions.loading')">
      <div class="contribution-list" aria-hidden="true">
        <article v-for="row in 3" :key="row" class="contribution-row">
          <div class="contribution-sender">
            <div class="d-flex align-center ga-2">
              <SkeletonBlock width="28px" height="28px" rounded="50%"/>
              <SkeletonBlock width="5rem"/>
            </div>
            <SkeletonBlock width="3.5rem" height=".65rem"/>
          </div>
          <div v-if="kind === 'SuperChat'" class="contribution-body loading-super-chat">
            <SkeletonBlock width="3.25rem"/>
            <SkeletonBlock width="72%"/>
          </div>
          <div v-else class="contribution-body d-flex align-start justify-space-between ga-3">
            <SkeletonBlock width="45%"/>
            <SkeletonBlock width="3.25rem"/>
          </div>
        </article>
      </div>
    </ContentLoading>
    <div v-if="view === 'events' && page?.items.length" class="contribution-list" :aria-busy="loading">
      <article v-for="item in page.items" :key="item.id" class="contribution-row" :data-contribution-id="item.id">
        <div class="contribution-sender">
          <AnalyticsUserIdentity :user-id="item.userId" :user-name="item.userName"/>
          <a v-if="canPlay(item.offsetMs)" :href="playbackUrl(item.offsetMs)" class="contribution-time mono"
             target="_blank" rel="noopener noreferrer"
             :aria-label="`${t('replay.play')} ${formatDuration(item.offsetMs, true)}`">{{ formatDuration(item.offsetMs,
            true) }} ↗</a>
          <span v-else class="contribution-time mono muted">{{ formatDuration(item.offsetMs, true) }}</span>
        </div>
        <div class="contribution-body">
          <template v-if="item.event">
            <ScContent v-if="kind === 'SuperChat'" :event="item.event" :session-id="sessionId"/>
            <GiftContent v-else-if="kind === 'Gift'" :event="item.event"/>
            <GuardContent v-else-if="kind === 'Guard'" :event="item.event"/>
            <RedPocketContent v-else :event="item.event"/>
            <p
              v-if="kind !== 'RedPocket' && item.amount === null && item.quotedAmount === null && item.coinType !== 'silver'"
              class="text-caption muted mt-2">{{ t('contributions.amountUnknown') }}</p>
            <p v-if="item.coinType === 'silver'" class="text-caption muted mt-2">{{ t('contributions.freeGift') }}</p>
          </template>
          <p v-else>{{ item.text }}</p>
        </div>
      </article>
    </div>
    <EmptyState v-if="!page?.items.length && !loading && !error"
                :title="t(view === 'events' ? 'contributions.empty' : 'contributions.emptyUsers')"
                icon="mdi-gift-outline"/>
    <div v-if="page?.totalCount" class="contribution-pagination">
      <span class="text-caption muted mono" aria-live="polite">{{ pageLabel }}</span>
      <div v-if="hasPrevious || hasNext" class="contribution-options">
        <v-btn data-contribution-page="previous" variant="text" size="small" :disabled="loading || !hasPrevious"
               @click="previous">{{ t('contributions.previous') }}</v-btn>
        <v-btn data-contribution-page="next" variant="tonal" size="small" :disabled="loading || !hasNext" @click="next">{{ t('contributions.next') }}</v-btn>
      </div>
      <span v-else class="text-caption muted">{{ t(view === 'events' ? 'contributions.allLoaded' : 'contributions.allGroupsLoaded') }}</span>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import {computed, ref, watch} from 'vue'
import {useRouter} from 'vue-router'
import {useI18n} from 'vue-i18n'
import type {AnalyticsRange} from '@/models/analyticsRange'
import type {ContributionFilter, ContributionKind, ContributionView} from '@/models/analyticsContributions'
import {useAnalyticsContributions} from '@/composables/useAnalyticsContributions'
import {formatDuration, formatMoney, formatNumber} from '@/utilities/format'
import {isPlayableOffset} from '@/utilities/playableSessionRanges'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import AnalyticsUserIdentity from './AnalyticsUserIdentity.vue'
import AnalyticsContributionUserCard from './AnalyticsContributionUserCard.vue'
import ScContent from '@/components/events/ScContent.vue'
import GiftContent from '@/components/events/GiftContent.vue'
import GuardContent from '@/components/events/GuardContent.vue'
import RedPocketContent from '@/components/events/RedPocketContent.vue'

const props = withDefaults(defineProps<{ sessionId: string; durationMs: number; range?: AnalyticsRange; refreshKey?: number; playable?: boolean;
  playableRanges?: readonly AnalyticsRange[] }>(), {playable: true, playableRanges: () => []})
const {t} = useI18n()
const router = useRouter()
const kind = ref<ContributionKind>('SuperChat')
const view = ref<ContributionView>('events')
const requestedKind = computed<ContributionFilter>(() => view.value === 'users' ? 'All' : kind.value)
const userGrid = ref<HTMLElement>()
const gridColumns = ref(1)
const pageSize = computed(() => view.value === 'users' ? Math.max(gridColumns.value, Math.floor(50 / gridColumns.value) * gridColumns.value) : 50)
const categories: { value: ContributionKind; label: string; icon: string; color: string }[] = [
  {value: 'SuperChat', label: 'views.common.superChat', icon: 'mdi-message-text-outline', color: 'info'},
  {value: 'Gift', label: 'views.common.gifts', icon: 'mdi-gift-outline', color: 'primary'},
  {value: 'RedPocket', label: 'views.common.redPocket', icon: 'mdi-wallet-giftcard', color: 'error'},
  {value: 'Guard', label: 'views.common.guard', icon: 'mdi-shield-crown-outline', color: 'warning'},
]
const {page, cursor, loading, error, hasPrevious, hasNext, next, previous, retry} = useAnalyticsContributions(
  () => props.sessionId, requestedKind, view, () => props.range, () => props.refreshKey, pageSize,
)
const initialLoading = computed(() => loading.value && !page.value)
const summaryStats = computed(() => {
  const summary = page.value?.summary
  const records = {label: 'contributions.records', value: summary && formatNumber(summary.count)}
  const senders = {label: 'contributions.senders', value: summary && formatNumber(summary.users)}
  const amount = summary && formatMoney(summary.amount)
  if (view.value === 'users') { return [senders, records, {label: 'contributions.knownTotal', value: amount}] }
  return [
    records, senders, {label: 'contributions.quantity', value: summary && formatNumber(summary.quantity)},
    kind.value === 'RedPocket' ? {label: 'contributions.battery', value: summary && batteryValue(summary.totalBattery)}
      : {label: 'contributions.amount', value: amount},
  ]
})

watch(userGrid, (element, _previous, onCleanup) => {
  if (!element) {
    return
  }
  const updateColumns = (): void => {
    const columns = getComputedStyle(element).gridTemplateColumns.trim().split(/\s+/)
    if (columns.length > 0 && columns.every(column => /^\d+(?:\.\d+)?px$/.test(column))) {
      gridColumns.value = columns.length
    }
  }
  const observer = new ResizeObserver(updateColumns)
  observer.observe(element)
  updateColumns()
  onCleanup(() => observer.disconnect())
}, {flush: 'post'})
const rangeLabel = computed(() => props.range
  ? t('contributions.range', {
    from: formatDuration(props.range.fromMs, true),
    to: formatDuration(props.range.toMs, true)
  })
  : t('replay.fullSession'))
const pageLabel = computed(() => page.value ? t(view.value === 'events' ? 'contributions.page' : 'contributions.groupedPage', {
  from: formatNumber(cursor.value + 1),
  to: formatNumber(cursor.value + page.value.items.length),
  total: formatNumber(page.value.totalCount),
}) : '')

function batteryValue(value: number | null): string {
  return value === null ? t('contributions.unknown') : formatNumber(value)
}

function canPlay(offsetMs: number): boolean {
  return props.playable && isPlayableOffset(offsetMs, props.playableRanges)
}

function playbackUrl(offsetMs: number): string {
  return router.resolve({path: `/sessions/${props.sessionId}`, query: {at: Math.floor(offsetMs)}}).href
}
</script>

<style scoped>
.contribution-toolbar, .contribution-options, .contribution-pagination, .contribution-error {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
}

.contribution-toolbar, .contribution-pagination, .contribution-error {
  justify-content: space-between;
}

.contribution-toolbar {
  gap: 12px 20px;
}

.contribution-stats {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  gap: 16px;
  padding: 18px 0 14px;
}

.contribution-stats dt {
  color: rgba(var(--v-theme-on-surface), .55);
  font-size: .73rem;
}

.contribution-stats dd {
  margin: 6px 0 0;
  font-size: 1.3rem;
  font-weight: 600;
  font-variant-numeric: tabular-nums;
  overflow-wrap: anywhere;
}

.contribution-notes {
  display: flex;
  flex-wrap: wrap;
  gap: 6px 18px;
  margin-bottom: 8px;
}

.contribution-notes p {
  margin: 0;
}

.contribution-user-totals {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 6px 18px;
  margin: 2px 0 8px;
}

.contribution-user-totals b {
  margin-left: 4px;
  font-weight: 500;
  color: rgb(var(--v-theme-on-surface));
  font-variant-numeric: tabular-nums;
}

.contribution-user-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(min(300px, 100%), 1fr));
  gap: 12px;
}

.contribution-user-grid.has-users {
  margin: 12px 0;
}

.loading-user-card {
  min-width: 0;
  padding: 12px;
  border: 1px solid rgba(var(--v-theme-on-surface), .1);
  border-radius: 10px;
  background: rgba(var(--v-theme-on-surface), .015);
}

.loading-user-categories {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 10px 12px;
  margin-top: 12px;
}

.loading-super-chat {
  display: grid;
  align-content: center;
  gap: 8px;
  padding: 8px 11px;
  border-inline-start: 3px solid rgb(var(--v-theme-info));
  border-radius: 4px;
  background: rgba(var(--v-theme-info), .065);
}

.contribution-row {
  display: grid;
  grid-template-columns: minmax(140px, 220px) minmax(0, 1fr);
  gap: 18px;
  padding: 18px 0;
  border-top: 1px solid rgba(var(--v-theme-on-surface), .07);
}

.contribution-sender {
  display: flex;
  align-items: flex-start;
  flex-direction: column;
  gap: 8px;
  min-width: 0;
}

.contribution-sender :deep(.analytics-user-name) {
  max-width: 100%;
  white-space: normal;
  overflow: visible;
  overflow-wrap: anywhere;
}

.contribution-time {
  font-size: .73rem;
}

a.contribution-time {
  color: rgb(var(--v-theme-primary));
}

a.contribution-time:hover {
  text-decoration: underline;
}

a.contribution-time:focus-visible {
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: 3px;
}

.contribution-body {
  min-width: 0;
  font-size: .86rem;
  line-height: 1.6;
  overflow-wrap: anywhere;
}

.contribution-pagination {
  border-top: 1px solid rgba(var(--v-theme-on-surface), .07);
  padding-top: 14px;
}

@media (max-width: 600px) {
  .contribution-stats {
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 12px;
  }

  .contribution-row {
    grid-template-columns: minmax(0, 1fr);
    gap: 12px;
  }

  .contribution-sender {
    flex-direction: row;
    align-items: center;
    justify-content: space-between;
  }

  .contribution-sender > :first-child {
    flex: 1;
  }

  .contribution-time {
    flex-shrink: 0;
  }

  .contribution-options {
    gap: 4px;
  }

  .contribution-toolbar > .contribution-options {
    width: 100%;
  }
}
</style>
