<template>
  <v-card variant="outlined">
    <CardHeader :title="t('archives.live')"/>
    <ArchiveSessionGrid :key="streamerId" :sessions="sessions" :selectable="selectable"
                        :selected-id="selectedId" @select="$emit('select', $event)" @removed="removeSessions">
      <template #filters>
        <ArchiveDateFilter @apply="applyFilters">
          <v-text-field v-if="selectable" v-model="roomId" type="number" min="1" clearable hide-details density="compact" :label="t('archives.room')"/>
        </ArchiveDateFilter>
      </template>
      <template #status>
        <ContentLoadError v-if="error" :message="error" @retry="load(Boolean(sessions.length))"/>
        <SessionGridLoading v-if="loading && !sessions.length" class="card-content" :aria-label="t('archives.live')"/>
        <EmptyState v-else-if="!sessions.length && !error" :title="t('archives.sessionsEmpty')" icon="mdi-archive-outline"/>
      </template>
    </ArchiveSessionGrid>
    <CardActions v-if="hasMore && !error">
      <v-btn variant="text" :loading="loading" @click="load(true)">{{ t('components.common.loadMore') }}</v-btn>
    </CardActions>
  </v-card>
</template>

<script setup lang="ts">
import {onScopeDispose, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {LiveArchiveAPI} from '@/apis/LiveArchiveAPI'
import type {LiveArchiveSession, LiveArchiveFilters} from '@/models/liveArchive'
import ArchiveDateFilter from './ArchiveDateFilter.vue'
import ArchiveSessionGrid from './ArchiveSessionGrid.vue'
import CardActions from '@/components/common/CardActions.vue'
import CardHeader from '@/components/common/CardHeader.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import SessionGridLoading from '@/components/library/SessionGridLoading.vue'
import EmptyState from '@/components/common/EmptyState.vue'

const props = defineProps<{streamerId?: string; selectable?: boolean; selectedId?: string}>()
defineEmits<{select: [id: string]}>()
const {t} = useI18n()
const PAGE_SIZE = 50
const filters = ref<Pick<LiveArchiveFilters, 'fromUtc' | 'toUtc' | 'roomId'>>({})
const roomId = ref<string | null>(null)
function applyFilters(range: Pick<LiveArchiveFilters, 'fromUtc' | 'toUtc'>): void {
  filters.value = {...range, roomId: roomId.value ? Number(roomId.value) : undefined}
  void load()
}
const sessions = ref<LiveArchiveSession[]>([])
const nextCursor = ref<string>()
function removeSessions(ids: string[]): void {
  const removed = new Set(ids)
  sessions.value = sessions.value.filter(session => !removed.has(session.id))
  if (!sessions.value.length && hasMore.value && !loading.value) { void load(true) }
}
const hasMore = ref(false)
const loading = ref(false)
const error = ref('')
let request: AbortController | undefined

async function load(append = false): Promise<void> {
  request?.abort()
  error.value = ''
  if (!append) {
    sessions.value = []
    hasMore.value = false
  }
  request = new AbortController()
  const signal = request.signal
  loading.value = true
  try {
    const result = await LiveArchiveAPI.sessions({
      streamerId: props.streamerId,
      ...filters.value,
      before: append ? nextCursor.value : undefined,
      take: PAGE_SIZE,
    }, signal)
    if (!signal.aborted) {
      sessions.value = append ? [...sessions.value, ...result] : result
      nextCursor.value = result.at(-1)?.id
      hasMore.value = result.length === PAGE_SIZE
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

watch(() => props.streamerId, () => {
  roomId.value = null
  filters.value = {}
  void load()
}, {immediate: true})
onScopeDispose(() => request?.abort())
</script>
