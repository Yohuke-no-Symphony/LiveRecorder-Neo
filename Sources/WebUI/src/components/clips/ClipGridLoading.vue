<template>
  <ContentLoading :label="label">
    <div class="media-grid" aria-hidden="true">
      <VideoCardFrame v-for="card in 4" :key="card">
        <template #cover>
          <SkeletonBlock height="100%" rounded="0" class="cover-placeholder"/>
          <SkeletonBlock width="44px" height="22px" class="duration-placeholder"/>
        </template>
        <div class="title-placeholder"><SkeletonBlock width="72%" height=".85em"/></div>
        <div v-if="!compact" class="metadata-placeholder"><SkeletonBlock width="52%"/></div>
        <div class="metadata-placeholder"><SkeletonBlock width="17%"/><SkeletonBlock width="38%"/></div>
        <template v-if="!compact" #actions>
          <SkeletonBlock v-for="action in 4" :key="action" width="40px" height="40px" rounded="50%"
                         :class="{ 'ms-auto': action === 3 }"/>
        </template>
      </VideoCardFrame>
    </div>
  </ContentLoading>
</template>

<script setup lang="ts">
import VideoCardFrame from '@/components/common/VideoCardFrame.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import ContentLoading from '@/components/common/ContentLoading.vue'
defineProps<{ compact?: boolean; label?: string }>()
</script>

<style scoped>
.cover-placeholder { position: absolute; inset: 0; }
.duration-placeholder { position: absolute; right: 10px; bottom: 10px; }
.title-placeholder { display: flex; align-items: center; height: 1.4em; font-size: .94rem; }
.metadata-placeholder {
  display: flex;
  align-items: center;
  justify-content: space-between;
  height: 1.5em;
  font-size: .75rem;
}
</style>
