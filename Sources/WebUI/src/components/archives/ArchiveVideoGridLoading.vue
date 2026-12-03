<template>
  <ContentLoading :label="t('archiveData.videos')">
    <div class="media-grid" aria-hidden="true">
      <v-card v-for="card in 4" :key="card">
        <div class="cover">
          <SkeletonBlock class="cover-image" height="100%" rounded="0"/>
          <SkeletonBlock class="views" width="5ch" height="20px"/>
          <SkeletonBlock class="duration" width="5ch" height="20px"/>
        </div>
        <div class="video-info">
          <div><SkeletonBlock width="76%"/></div>
          <div class="text-caption"><SkeletonBlock width="15ch"/></div>
        </div>
      </v-card>
    </div>
  </ContentLoading>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import ContentLoading from '@/components/common/ContentLoading.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'

const {t} = useI18n()
</script>

<style scoped>
.cover { position: relative; aspect-ratio: 16 / 9; }
.cover-image { position: absolute; inset: 0; }
.views, .duration { position: absolute; bottom: 8px; }
.views { inset-inline-start: 8px; }
.duration { inset-inline-end: 8px; }
.video-info { display: grid; gap: 4px; padding: 10px var(--ui-card-padding); }
</style>
