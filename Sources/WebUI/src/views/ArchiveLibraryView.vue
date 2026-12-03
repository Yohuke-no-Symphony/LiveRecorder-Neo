<template>
  <PageHeader class="archive-directory-heading" :title="t('archives.title')">
    <v-text-field v-model="search" clearable hide-details density="compact"
                  prepend-inner-icon="mdi-magnify" :label="t('archives.searchStreamer')"/>
  </PageHeader>
  <ContentLoadError v-if="error" :message="error" @retry="load"/>
  <StreamerGridLoading v-else-if="!streamers"/>
  <div v-else-if="filtered.length" class="streamer-grid">
    <StreamerCard v-for="streamer in filtered" :key="streamer.id" :streamer="streamer"
                  :to="{name: 'archive-streamer-overview', params: {streamerId: streamer.id}}"/>
  </div>
  <EmptyState v-else :title="search?.trim() ? t('archives.noMatchingStreamers') : t('archives.streamersEmpty')" icon="mdi-archive-outline"/>
</template>

<script setup lang="ts">
import {computed, onMounted, ref} from 'vue'
import {useI18n} from 'vue-i18n'
import {LiveArchiveAPI} from '@/apis/LiveArchiveAPI'
import {useContentResource} from '@/composables/useContentResource'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import StreamerGridLoading from '@/components/library/StreamerGridLoading.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import PageHeader from '@/components/common/PageHeader.vue'
import StreamerCard from '@/components/library/StreamerCard.vue'

const {t} = useI18n()
const {data: streamers, error, load} = useContentResource(() => LiveArchiveAPI.streamers())
onMounted(load)
const search = ref('')
const filtered = computed(() => {
  const value = search.value?.trim().toLocaleLowerCase() ?? ''
  return (streamers.value ?? []).filter(item => !value || item.name.toLocaleLowerCase().includes(value) || String(item.roomId).includes(value))
})
</script>

<style scoped>
.archive-directory-heading {
  flex-wrap: nowrap;
}
.archive-directory-heading :deep(.page-actions) {
  flex: 0 1 300px;
  min-width: 0;
}
.archive-directory-heading :deep(.page-title) {
  white-space: nowrap;
}
</style>
