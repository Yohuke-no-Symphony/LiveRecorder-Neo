<template>
  <v-card variant="outlined">
    <CardHeader :title="t('archives.events')"/>
    <div class="card-content d-flex flex-wrap align-center ga-3">
      <v-select v-model="kind" class="archive-event-filter" :items="kinds" :label="t('archives.eventKind')" hide-details/>
      <v-btn v-if="initialOffset || linkedSequence" variant="text" :to="{name: 'archive-live-session', params: {id: session.id}}">
        {{ t('archives.allEvents') }}
      </v-btn>
    </div>
    <ContentLoadError v-if="error" :message="error" @retry="load(Boolean(events.length))"/>
    <ContentLoading v-if="loading && !events.length" :label="t('archives.events')">
      <ArchiveEventRowsLoading/>
    </ContentLoading>
    <ul v-else-if="events.length" class="archive-events">
      <li v-for="event in events" :key="event.sequence" :class="{'linked-event': event.sequence === linkedSequence}">
        <EventMessageRow :session-id="session.id" :event="event" :read-only="!canPlayOffset(event.offsetMs)" @seek="play"/>
      </li>
    </ul>
    <EmptyState v-else-if="!error" :title="t('archives.eventsEmpty')" icon="mdi-message-text-outline"/>
    <CardActions v-if="nextCursor != null && !error">
      <v-btn variant="text" :loading="loading" @click="load(true)">{{ t('components.common.loadMore') }}</v-btn>
    </CardActions>
  </v-card>
</template>

<script setup lang="ts">
import {computed, onScopeDispose, ref, watch} from 'vue'
import {useRoute, useRouter} from 'vue-router'
import {useI18n} from 'vue-i18n'
import {LiveArchiveAPI} from '@/apis/LiveArchiveAPI'
import type {LiveArchiveSession} from '@/models/liveArchive'
import type {EventKind, RecordedEvent} from '@/models/media'
import type {AnalyticsRange} from '@/models/analyticsRange'
import {isPlayableOffset} from '@/utilities/playableSessionRanges'
import CardActions from '@/components/common/CardActions.vue'
import CardHeader from '@/components/common/CardHeader.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import EventMessageRow from '@/components/events/EventMessageRow.vue'
import ArchiveEventRowsLoading from './ArchiveEventRowsLoading.vue'

const props = withDefaults(defineProps<{session: LiveArchiveSession; canPlay: boolean; playableRanges?: readonly AnalyticsRange[]}>(), {playableRanges: () => []})
const route = useRoute()
const router = useRouter()
const {t} = useI18n()
const kind = ref<EventKind | null>(null)
const kinds = computed(() => [
  {title: t('archives.allEvents'), value: null},
  {title: t('components.events.danmu'), value: 'Danmu'},
  {title: t('components.events.superChat'), value: 'SuperChat'},
  {title: t('components.events.gift'), value: 'Gift'},
  {title: t('components.events.guard'), value: 'Guard'},
  {title: t('components.events.redPocket'), value: 'RedPocket'},
])
const linkedSequence = computed(() => {
  const value = Number(route.query.event)
  return Number.isSafeInteger(value) && value > 0 ? value : undefined
})
const eventDurationMs = computed(() => Math.max(props.session.durationMs, props.session.analysisDurationMs ?? 0))
const initialOffset = computed(() => {
  const value = Number(route.query.at)
  return Number.isFinite(value) && value > 0 ? Math.min(value, eventDurationMs.value) : 0
})
const events = ref<RecordedEvent[]>([])
const nextCursor = ref<number>()
const loading = ref(false)
const error = ref('')
let request: AbortController | undefined

function play(offsetMs: number): void {
  if (canPlayOffset(offsetMs)) {
    void router.push({path: `/sessions/${props.session.id}`, query: {at: Math.floor(offsetMs)}})
  }
}

function canPlayOffset(offsetMs: number): boolean {
  return props.canPlay && isPlayableOffset(offsetMs, props.playableRanges)
}

async function load(append = false): Promise<void> {
  request?.abort()
  request = new AbortController()
  const signal = request.signal
  if (!append) {
    events.value = []
    nextCursor.value = undefined
  }
  const linked = kind.value === null ? linkedSequence.value : undefined
  const cursor = append ? nextCursor.value : linked ? linked - 1 : undefined
  const fromMs = Math.max(0, initialOffset.value - 1000)
  loading.value = true
  error.value = ''
  try {
    const page = await LiveArchiveAPI.events(props.session.id, {
      fromMs,
      toMs: Math.max(fromMs, eventDurationMs.value),
      cursor,
      kind: kind.value ?? undefined,
      limit: 100,
    }, signal)
    if (!signal.aborted) {
      events.value = append ? [...events.value, ...page.items] : page.items
      nextCursor.value = page.nextCursor ?? undefined
    }
  } catch (value) {
    if (!signal.aborted) {
      error.value = value instanceof Error ? value.message : t('components.common.operationFailed')
    }
  } finally {
    if (!signal.aborted) {
      loading.value = false
    }
  }
}

watch([kind, linkedSequence, initialOffset], () => { void load() }, {immediate: true})
onScopeDispose(() => request?.abort())
</script>

<style scoped>
.archive-event-filter {
  min-width: 12rem;
  max-width: 20rem;
}

.archive-events {
  padding: 0;
  list-style: none;
}

.archive-events li {
  padding: 12px var(--ui-card-padding);
  border-bottom: 1px solid rgba(var(--v-theme-on-surface), .12);
}

.linked-event {
  background: rgba(var(--v-theme-primary), .10);
}
</style>
