<template>
  <template v-if="route.name === 'archive-streamer-overview'">
    <div class="d-flex justify-end mb-4" aria-hidden="true"><SkeletonBlock width="13rem" height="40px"/></div>
    <ArchiveOverviewLoading/>
  </template>
  <ContentCard v-else-if="route.name === 'archive-streamer-videos'" :title="t('archiveData.videos')">
    <div class="filter-bar" aria-hidden="true">
      <SkeletonBlock class="flex-grow-1" width="10rem" height="40px"/>
      <SkeletonBlock width="5rem" height="36px"/>
    </div>
    <ArchiveVideoGridLoading/>
  </ContentCard>
  <div v-else class="form-stack">
    <ContentCard v-for="kind in tableKinds" :key="kind" :title="t(kind === 'live' ? 'archives.live' : 'archiveData.kinds.' + kind)">
      <div class="loading-filters" aria-hidden="true">
        <SkeletonBlock v-for="field in (kind === 'live' ? 2 : 3)" :key="field" class="loading-field" height="40px"/>
        <SkeletonBlock width="6rem" height="36px"/>
      </div>
      <SessionGridLoading v-if="kind === 'live'" class="mt-4" :aria-label="t('archives.live')"/>
      <ArchiveTableLoading v-else :kind="kind"/>
    </ContentCard>
  </div>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import {useRoute} from 'vue-router'
import ContentCard from '@/components/common/ContentCard.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import SessionGridLoading from '@/components/library/SessionGridLoading.vue'
import ArchiveOverviewLoading from './ArchiveOverviewLoading.vue'
import ArchiveTableLoading from './ArchiveTableLoading.vue'
import ArchiveVideoGridLoading from './ArchiveVideoGridLoading.vue'

const route = useRoute()
const {t} = useI18n()
const tableKinds = computed(() => {
  switch (route.name) {
    case 'archive-streamer-live': return ['live'] as const
    case 'archive-streamer-audience': return ['followers', 'medals'] as const
    case 'archive-streamer-guards': return ['guards'] as const
    default: return []
  }
})
</script>

<style scoped>
.loading-filters {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px;
}
.loading-field { flex: 1 1 10rem; max-width: min(17rem, 100%); }
</style>
