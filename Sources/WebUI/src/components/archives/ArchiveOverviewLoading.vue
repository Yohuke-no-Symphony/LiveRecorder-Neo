<template>
  <ContentLoading class="archive-overview-grid" :label="t('archives.overviewTitle')">
    <ContentCard v-for="key in metrics" :key="key" :title="t('archives.overview.' + key)" aria-hidden="true">
      <div class="stat-value mb-2"><SkeletonBlock width="3ch" height=".8em"/></div>
      <SkeletonBlock height="140px"/>
      <div class="mt-2"><SkeletonBlock width="6em"/></div>
    </ContentCard>
  </ContentLoading>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import {canAccessRoute} from '@/router/access'
import {archiveSnapshotRoutes} from '@/router/archiveSnapshotRoutes'
import {useAuthStore} from '@/stores/auth'

const {t} = useI18n()
const auth = useAuthStore()
const platformTab = archiveSnapshotRoutes.find(tab => tab.name === 'archive-streamer-videos')
const metrics = computed(() => [
  ...(auth.canViewLiveArchives ? ['sessions', 'duration'] : []),
  ...(platformTab?.meta && canAccessRoute(platformTab.meta, auth) ? ['followers', 'medals', 'guards', 'videos'] : []),
])
</script>
