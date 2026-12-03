<template>
  <PageHeader :title="t('views.library.title')">
    <v-text-field v-model="search" :label="t('views.library.search')" prepend-inner-icon="mdi-magnify" clearable
                  width="300" density="compact" @keydown.enter="applySearch"/>
  </PageHeader>
  <section v-if="!streamers || visibleStreamers.length || streamerError" class="mb-10">
    <div class="d-flex align-center justify-space-between mb-4"><h2 class="section-heading mb-0">{{
      t('views.library.streamers') }}</h2><span v-if="streamers"
      class="text-caption muted">{{ formatNumber(visibleStreamers.length) }}</span></div>
    <ContentLoadError v-if="streamerError" :message="streamerError" @retry="loadStreamers"/>
    <StreamerGridLoading v-if="!streamers && !streamerError"/>
    <div v-else-if="visibleStreamers.length" class="streamer-grid">
      <StreamerCard v-for="streamer in visibleStreamers" :key="streamer.id" :streamer="streamer"/>
    </div>
  </section>
  <SessionLibrary :title="searchQuery ? t('views.library.results') : t('views.library.recent')" :sessions="sessions"
                  :loading="loading" :streamer-names="streamerNames" @removed="removeSessions"
                  @retention-changed="updateSessionRetention"/>
  <ContentLoadError v-if="sessionError" :message="sessionError" @retry="retry"/>
  <SessionGridLoading v-if="loading && !ready" show-streamer :show-actions="auth.canManageRecordings"/>
  <LoadMoreButton :has-more="hasMore" :loading="loadingMore" @load="loadMore"/>
  <EmptyState v-if="ready && !sessions.length"
              :title="searchQuery ? t('views.common.noMatchingRecordings') : t('views.common.noRecordings')">
    <v-btn v-if="auth.isAdmin && !searchQuery" color="primary" to="/admin/targets" prepend-icon="mdi-plus">{{
      t('views.library.addRecording') }}
    </v-btn>
  </EmptyState>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import {computed, onBeforeUnmount, ref, watch} from 'vue'
import {formatNumber} from '@/utilities/format'
import {MediaAPI} from '@/apis/MediaAPI'
import {useAuthStore} from '@/stores/auth'
import {useContentResource} from '@/composables/useContentResource'
import {usePolling} from '@/composables/usePolling'
import {useSessionPages} from '@/composables/useSessionPages'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import PageHeader from '@/components/common/PageHeader.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import LoadMoreButton from '@/components/common/LoadMoreButton.vue'
import SessionLibrary from '@/components/library/SessionLibrary.vue'
import StreamerCard from '@/components/library/StreamerCard.vue'
import StreamerGridLoading from '@/components/library/StreamerGridLoading.vue'
import SessionGridLoading from '@/components/library/SessionGridLoading.vue'

const {t} = useI18n()

const auth = useAuthStore()
const search = ref<string | null>('')
const searchQuery = ref('')
const {data: streamers, error: streamerError, load: loadStreamers} = useContentResource(MediaAPI.streamers)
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
} = useSessionPages(() => ({search: searchQuery.value}))
const streamerNames = computed(() => Object.fromEntries((streamers.value ?? []).map(streamer => [streamer.id, streamer.name])))
const visibleStreamers = computed(() => (streamers.value ?? []).filter(streamer => !searchQuery.value || streamer.name.toLowerCase().includes(searchQuery.value.toLowerCase()) || String(streamer.roomId).includes(searchQuery.value)))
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
