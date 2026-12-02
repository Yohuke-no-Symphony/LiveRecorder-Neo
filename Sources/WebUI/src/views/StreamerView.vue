<template>
  <PageHeader :title="streamer?.name || t('views.common.streamerRecordings')"
              :eyebrow="streamer ? t('views.streamer.room', { roomId: streamer.roomId }) : undefined">
    <template #avatar>
      <v-avatar v-if="streamer || (!streamers && !streamerError)" size="66" color="surface-variant">
        <v-img v-if="streamer" :src="MediaAPI.avatar(streamer.id)"/>
        <SkeletonBlock v-else width="66px" height="66px" rounded="50%"/>
      </v-avatar>
    </template>
    <StatusChip v-if="streamer?.isLive" status="live"/>
    <v-btn variant="outlined" prepend-icon="mdi-arrow-left" to="/">{{ t('views.common.library') }}</v-btn>
  </PageHeader>
  <ContentLoadError v-if="streamerError" :message="streamerError" @retry="loadStreamers"/>
  <SessionLibrary :sessions="sessions" :loading="loading" @removed="removeSessions" @retention-changed="updateSessionRetention">
    <template #filters>
      <v-text-field v-model="search" class="session-search" :label="t('views.streamer.search')"
                    prepend-inner-icon="mdi-magnify" clearable hide-details density="compact"
                    @keydown.enter="applySearch"/>
    </template>
  </SessionLibrary>
  <ContentLoadError v-if="sessionError" :message="sessionError" @retry="retry"/>
  <SessionGridLoading v-if="loading && !ready"/>
  <LoadMoreButton :has-more="hasMore" :loading="loadingMore" @load="loadMore"/>
  <EmptyState v-if="ready && !sessions.length"
              :title="searchQuery ? t('views.common.noMatchingRecordings') : t('views.common.noRecordings')"/>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import {computed, onBeforeUnmount, ref, watch} from 'vue'
import {useRoute} from 'vue-router'
import {MediaAPI} from '@/apis/MediaAPI'
import {useContentResource} from '@/composables/useContentResource'
import {usePolling} from '@/composables/usePolling'
import {useSessionPages} from '@/composables/useSessionPages'
import SessionGridLoading from '@/components/library/SessionGridLoading.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import PageHeader from '@/components/common/PageHeader.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import LoadMoreButton from '@/components/common/LoadMoreButton.vue'
import StatusChip from '@/components/common/StatusChip.vue'
import SessionLibrary from '@/components/library/SessionLibrary.vue'

const {t} = useI18n()

const route = useRoute()
const {data: streamers, error: streamerError, load: loadStreamers} = useContentResource(MediaAPI.streamers)
const streamer = computed(() => streamers.value?.find(item => item.id === route.params.id))
const search = ref<string | null>('')
const searchQuery = ref('')
const {
  sessions,
  ready,
  loading,
  loadingMore,
  hasMore,
  error: sessionError,
  retry,
  loadMore,
  removeSessions,
  updateSessionRetention
} = useSessionPages(() => ({streamerId: String(route.params.id), search: searchQuery.value}))
let searchTimer: ReturnType<typeof setTimeout> | undefined

function applySearch(): void {
  clearTimeout(searchTimer)
  searchQuery.value = (search.value ?? '').trim()
}

watch(search, () => {
  clearTimeout(searchTimer)
  searchTimer = setTimeout(applySearch, 350)
})
usePolling(loadStreamers, 15000)
onBeforeUnmount(() => {
  clearTimeout(searchTimer)
})
</script>

<style scoped>
.session-search {
  flex: 1 1 180px;
  min-width: 160px;
  max-width: 360px;
}
</style>
