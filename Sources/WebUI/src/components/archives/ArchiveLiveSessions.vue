<template>
  <v-card variant="outlined">
    <CardHeader :title="t('archives.live')"/>
    <ArchiveDateFilter :key="streamerId" class="card-content" @apply="applyFilters">
      <v-text-field v-if="selectable" v-model="roomId" type="number" min="1" clearable hide-details density="compact" :label="t('archives.room')"/>
    </ArchiveDateFilter>
    <ContentLoadError v-if="error" :message="error" @retry="load(Boolean(sessions.length))"/>
    <ArchiveTableLoading v-if="loading && !sessions.length" kind="live"/>
    <v-table v-else-if="sessions.length" hover>
      <thead>
      <tr><th scope="col">{{ t('archives.session') }}</th><th scope="col">{{ t('archives.room') }}</th>
        <th scope="col">{{ t('archives.started') }}</th><th scope="col">{{ t('archives.recording') }}</th></tr>
      </thead>
      <tbody>
      <tr v-for="session in sessions" :key="session.id">
        <td>
          <v-btn v-if="selectable" :variant="selectedId === session.id ? 'tonal' : 'text'"
                 :disabled="session.archiveState === 'Missing'" :title="session.archiveState === 'Missing' ? t('archives.eventsMissing') : undefined"
                 :aria-current="selectedId === session.id ? 'true' : undefined" @click="$emit('select', session.id)">
            {{ session.title || t('components.library.unnamedSession') }}
          </v-btn>
          <router-link v-else :to="{name: 'archive-live-session', params: {id: session.id}}">{{ session.title || t('components.library.unnamedSession') }}</router-link>
        </td>
        <td>{{ session.roomId }}</td>
        <td class="archive-start">{{ formatDate(session.startedAtUtc) }}</td>
        <td>{{ t(`archives.media.${session.mediaState}`) }}</td>
      </tr>
      </tbody>
    </v-table>
    <EmptyState v-else-if="!error" :title="t('archives.sessionsEmpty')" icon="mdi-archive-outline"/>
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
import {formatDate} from '@/utilities/format'
import CardActions from '@/components/common/CardActions.vue'
import CardHeader from '@/components/common/CardHeader.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ArchiveTableLoading from './ArchiveTableLoading.vue'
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
      before: append ? sessions.value.at(-1)?.id : undefined,
      take: PAGE_SIZE,
    }, signal)
    if (!signal.aborted) {
      sessions.value = append ? [...sessions.value, ...result] : result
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

<style scoped>
.archive-start {
  white-space: nowrap;
}
</style>
