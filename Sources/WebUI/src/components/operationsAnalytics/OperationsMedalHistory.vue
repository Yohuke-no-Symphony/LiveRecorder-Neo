<template>
  <ContentCard :title="t('audienceMedals.history')">
    <template #header-actions>
      <v-btn :icon="expanded ? 'mdi-chevron-up' : 'mdi-chevron-down'" size="small" variant="text"
             :aria-expanded="expanded" :aria-controls="contentId" :aria-label="toggleLabel"
             :title="toggleLabel" @click="expanded = !expanded"/>
    </template>
    <div v-show="expanded" :id="contentId" class="medal-history">
      <MedalObservationTimeline v-if="markers.length > 1" v-model="selectedIndex" :markers="markers" :time-zone="timeZone"/>
      <div v-if="selected" class="observation-heading">
        <time :datetime="selected.observedAtUtc">{{ t('audienceMedals.observedAt', { time: date(selected.observedAtUtc) }) }}</time>
        <span class="observation-status" :class="{ 'text-error': selected.status === 'Failed' }">
          {{ t('audienceMedals.status.' + selected.status) }}
        </span>
      </div>
      <p v-if="failureReason" class="text-body-2 text-medium-emphasis">{{ medalFailureLabel(failureReason) }}</p>
      <v-alert v-if="error" type="error" role="alert">
        {{ error }}
        <v-btn size="small" variant="text" @click="retry">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-progress-linear v-if="loading" indeterminate :aria-label="t('audienceMedals.history')"/>
      <p v-else-if="!selected && !error" class="text-body-2 text-medium-emphasis">{{ t('audienceMedals.emptyHistory') }}</p>
      <template v-if="visible">
        <div v-if="selected?.status === 'Failed'" class="observation-heading">
          <time :datetime="visible.observedAtUtc">{{ t('audienceMedals.lastAvailable', { time: date(visible.observedAtUtc) }) }}</time>
          <span class="observation-status">{{ t('audienceMedals.status.' + visible.status) }}</span>
        </div>
        <ul v-if="visible.medals.length" class="medal-list" :aria-label="t('audienceMedals.visibleMedals')">
          <li v-for="medal in visible.medals" :key="medal.targetUid">
            <FanMedal :name="medal.name" :level="medal.level"/>
            <span class="medal-streamer">{{ medal.targetName || medal.targetUid }}</span>
            <span v-if="medal.targetName" class="medal-uid text-caption text-medium-emphasis">UID {{ medal.targetUid }}</span>
            <span v-if="medal.wearing" class="medal-worn text-caption">{{ t('audienceMedals.worn') }}</span>
          </li>
        </ul>
        <p v-else class="text-body-2 text-medium-emphasis">{{ emptyLabel }}</p>
        <template v-if="visible.changes.length && selected?.status !== 'Failed'">
          <h3 class="section-heading">{{ t('audienceMedals.sincePrevious') }}</h3>
          <MedalChangesTable :changes="visible.changes"/>
        </template>
      </template>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import { computed, onScopeDispose, ref, shallowRef, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { AudienceMedalsAPI } from '@/apis/AudienceMedalsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import FanMedal from '@/components/common/FanMedal.vue'
import type { AudienceMedalMarker, AudienceMedalSnapshot } from '@/models/audienceMedals'
import MedalChangesTable from './MedalChangesTable.vue'
import MedalObservationTimeline from './MedalObservationTimeline.vue'
import { medalFailureLabel, reportingTime } from './reportDisplay'

const props = defineProps<{ uid: string; timeZone: string }>()
const { t, locale } = useI18n()
const contentId = useId()
const expanded = ref(true)
const toggleLabel = computed(() => t(expanded.value ? 'audienceMedals.collapse' : 'audienceMedals.expand'))
const markers = shallowRef<AudienceMedalMarker[]>([])
const selectedIndex = ref(0)
const selected = computed(() => markers.value[selectedIndex.value])
const visible = shallowRef<AudienceMedalSnapshot>()
const failureReason = ref('')
const loading = ref(false)
const error = ref('')
const cache = new Map<string, AudienceMedalSnapshot>()
const date = (time: string) => reportingTime(time, locale.value, props.timeZone)
const emptyLabel = computed(() => t(visible.value?.status === 'Complete' ? 'audienceMedals.emptyWall'
  : visible.value?.status === 'WornOnly' ? 'audienceMedals.noWornMedal' : 'audienceMedals.noVisibleMedals'))
let timelineRequest: AbortController | undefined
let detailRequest: AbortController | undefined

watch(() => props.uid, loadTimeline, { immediate: true })
watch(selected, point => { if (point) { void loadSelection(point) } })
onScopeDispose(() => { timelineRequest?.abort(); detailRequest?.abort() })

async function loadTimeline(): Promise<void>
{
  timelineRequest?.abort()
  detailRequest?.abort()
  const controller = new AbortController()
  timelineRequest = controller
  markers.value = []
  visible.value = undefined
  failureReason.value = ''
  cache.clear()
  loading.value = true
  error.value = ''
  try
  {
    const result = await AudienceMedalsAPI.timeline(props.uid, controller.signal)
    if (controller.signal.aborted) { return }
    selectedIndex.value = Math.max(0, result.length - 1)
    markers.value = result
  }
  catch (cause)
  {
    if (!controller.signal.aborted) { error.value = errorMessage(cause) }
  }
  finally
  {
    if (!controller.signal.aborted) { loading.value = false }
  }
}

async function observation(id: string, signal: AbortSignal): Promise<AudienceMedalSnapshot>
{
  const cached = cache.get(id)
  if (cached) { return cached }
  const item = await AudienceMedalsAPI.observation(props.uid, id, signal)
  if (!signal.aborted)
  {
    if (cache.size >= 16) { cache.delete(cache.keys().next().value!) }
    cache.set(id, item)
  }
  return item
}

async function loadSelection(point: AudienceMedalMarker): Promise<void>
{
  detailRequest?.abort()
  const controller = new AbortController()
  const { signal } = controller
  detailRequest = controller
  visible.value = undefined
  failureReason.value = ''
  error.value = ''
  loading.value = point.status !== 'Hidden'
  if (point.status === 'Hidden') { return }
  try
  {
    const item = await observation(point.id, signal)
    if (signal.aborted) { return }
    if (item.status === 'Failed')
    {
      failureReason.value = item.error ?? ''
      for (let index = selectedIndex.value - 1; index >= 0; index--)
      {
        const previous = markers.value[index]!
        if (previous.status === 'Hidden' || previous.status === 'Failed') { continue }
        const fallback = await observation(previous.id, signal)
        if (!signal.aborted) { visible.value = fallback }
        break
      }
    }
    else { visible.value = item }
  }
  catch (cause)
  {
    if (!signal.aborted) { error.value = errorMessage(cause) }
  }
  finally
  {
    if (!signal.aborted) { loading.value = false }
  }
}

function errorMessage(cause: unknown): string
{
  return cause instanceof Error ? cause.message : t('operationsAnalytics.loadFailed')
}

function retry(): void
{
  if (selected.value) { void loadSelection(selected.value) }
  else { void loadTimeline() }
}
</script>

<style scoped>
.medal-history { display: grid; gap: 10px; min-width: 0; container-type: inline-size; }
.observation-heading, .medal-list li { display: flex; flex-wrap: wrap; align-items: center; gap: 4px 10px; }
.observation-heading { font-size: .875rem; font-variant-numeric: tabular-nums; }
.observation-status {
  padding: 1px 7px;
  background: rgba(var(--v-theme-on-surface), .07);
  border-radius: 4px;
  font-size: .75rem;
}
.medal-list { list-style: none; margin: 0; padding: 0; max-height: 22rem; overflow: auto; }
.medal-list li { padding-block: 5px; font-size: .875rem; }
.medal-list li + li { border-block-start: 1px solid rgba(var(--v-border-color), var(--v-border-opacity)); }
.medal-streamer, .medal-uid { min-width: 0; overflow-wrap: anywhere; }
.medal-worn { margin-inline-start: auto; color: rgb(var(--v-theme-primary)); }
@container (max-width: 440px) {
  .medal-list li {
    display: grid;
    grid-template-columns: fit-content(40%) minmax(0, 1fr) auto;
    row-gap: 0;
  }
  .medal-streamer { grid-column: 2; }
  .medal-worn { grid-area: 1 / 3; }
  .medal-uid { grid-row: 2; grid-column: 2 / -1; }
}
</style>
