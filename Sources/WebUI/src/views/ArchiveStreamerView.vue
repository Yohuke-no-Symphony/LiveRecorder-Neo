<template>
  <StreamerPageHeader :streamer="streamer" :loading="!streamers && !error" :fallback-title="t('archives.title')"
                      back-to="/archives" :back-label="t('archives.title')"/>
  <ContentLoadError v-if="error" :message="error" @retry="load"/>
  <EmptyState v-else-if="(streamers && !streamer) || !tabs.length" :title="t('archives.streamerUnavailable')" icon="mdi-archive-outline"/>
  <template v-else>
    <v-tabs show-arrows class="mb-5" color="primary" :aria-label="t('archives.tabs')">
      <v-tab v-for="tab in tabs" :key="tab.name" :to="{name: tab.name, params: {streamerId}}">
        {{ t(tab.label) }}
      </v-tab>
    </v-tabs>
    <ArchiveTabLoading v-if="!streamers"/>
    <router-view v-else-if="streamer" v-slot="{Component}">
      <component :is="Component" v-bind="platformTab ? {streamerName: streamer?.name} : {}" :show-loading-title="false" :loading-component="ArchiveTabLoading"/>
    </router-view>
  </template>
</template>

<script setup lang="ts">
import {computed, onMounted} from 'vue'
import {useI18n} from 'vue-i18n'
import {useRoute, useRouter} from 'vue-router'
import {LiveArchiveAPI} from '@/apis/LiveArchiveAPI'
import {useContentResource} from '@/composables/useContentResource'
import {useAuthStore} from '@/stores/auth'
import {canAccessRoute} from '@/router/access'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import ArchiveTabLoading from '@/components/archives/ArchiveTabLoading.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import StreamerPageHeader from '@/components/library/StreamerPageHeader.vue'

const {t} = useI18n()
const router = useRouter()
const route = useRoute()
const auth = useAuthStore()
const {data: streamers, error, load} = useContentResource(() => LiveArchiveAPI.streamers())
onMounted(load)
const streamerId = computed(() => String(route.params.streamerId))
const streamer = computed(() => streamers.value?.find(item => item.id === streamerId.value))
const platformTab = computed(() => ['archive-streamer-audience', 'archive-streamer-guards', 'archive-streamer-videos'].includes(String(route.name)))
const tabs = computed(() => [
  {name: 'archive-streamer-overview', label: 'archives.overviewTitle'},
  {name: 'archive-streamer-live', label: 'archives.live'},
  {name: 'archive-streamer-audience', label: 'archives.audience'},
  {name: 'archive-streamer-guards', label: 'archives.guards'},
  {name: 'archive-streamer-videos', label: 'archives.videos'},
].filter(tab => router.hasRoute(tab.name) && canAccessRoute(router.resolve({name: tab.name, params: {streamerId: streamerId.value}}).meta, auth)))
</script>
