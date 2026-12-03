<template>
  <StreamerPageHeader :streamer="streamer" :loading="!streamers && !streamerError"
                      :fallback-title="t('views.common.streamerRecordings')" back-to="/" :back-label="t('views.common.library')"/>
  <ContentLoadError v-if="streamerError" :message="streamerError" @retry="loadStreamers"/>
  <SessionLibrary :sessions="sessions" :loading="loading" @removed="removeSessions" @retention-changed="updateSessionRetention">
    <template #filters>
      <v-text-field v-model="search" class="session-search" :label="t('views.streamer.search')"
                    prepend-inner-icon="mdi-magnify" clearable hide-details density="compact"
                    @keydown.enter="applySearch"/>
    </template>
  </SessionLibrary>
  <ContentLoadError v-if="sessionError" :message="sessionError" @retry="retry"/>
  <SessionGridLoading v-if="loading && !ready" :show-actions="auth.canManageRecordings"/>
  <LoadMoreButton :has-more="hasMore" :loading="loadingMore" @load="loadMore"/>
  <EmptyState v-if="ready && !sessions.length"
              :title="searchQuery ? t('views.common.noMatchingRecordings') : t('views.common.noRecordings')"/>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import {computed, onBeforeUnmount, ref, watch} from 'vue'
import {useRoute} from 'vue-router'
import {MediaAPI} from '@/apis/MediaAPI'
import {useAuthStore} from '@/stores/auth'
import {useContentResource} from '@/composables/useContentResource'
import {usePolling} from '@/composables/usePolling'
import {useSessionPages} from '@/composables/useSessionPages'
import SessionGridLoading from '@/components/library/SessionGridLoading.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import StreamerPageHeader from '@/components/library/StreamerPageHeader.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import LoadMoreButton from '@/components/common/LoadMoreButton.vue'
import SessionLibrary from '@/components/library/SessionLibrary.vue'

const {t} = useI18n()
const auth = useAuthStore()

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
